using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OctantPath.Connection;
using OctantPath.Core.Connection;
using OctantPath.Core.Maps;
using OctantPath.Core.Signals;
using OctantPath.Installers;
using OctantPath.Maps;
using IPA.Utilities;
using Newtonsoft.Json.Linq;
using Zenject;
using OctantPath.Core.Languages;

namespace OctantPath.Signals
{
    // signal を集めて正本に残し、OctantCompass に送る（契約3（OctantPath to OctantCompass）の /v1/signals）。
    // プレイ中は書かず送らず、メニューに戻ってからまとめて残す
    internal sealed class SignalService : IInitializable, IDisposable
    {
        private readonly GameScenesManager _gameScenesManager;
        private readonly PlayerDataModel _playerDataModel;
        private readonly ConnectionService _connection;
        private readonly OwnershipLedger _ledger;
        private readonly OctantPathFolders _folders;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly List<SignalEvent> _pending = new List<SignalEvent>();
        private readonly List<Core.Stats.MapperRecord> _pendingMappers = new List<Core.Stats.MapperRecord>();
        private readonly Core.Stats.MapperLog _mappers;
        private readonly SemaphoreSlim _syncLock = new SemaphoreSlim(1, 1);

        private SignalLog _log;
        private StandardLevelScenesTransitionSetupDataSO _subscribed;
        // つないでいる OctantCompass の起動（/v1/health の instanceId。null なら確かめ直すまで送らない）と、
        // その起動が持っている件数（正本の先頭から。null なら丸ごと送り直す）
        private string _hostInstance;
        private int? _sent;
        private bool _stopped;
        // user_delete を足したマップ。signal を書けたら台帳を削除済みにする
        private readonly List<OwnedMap> _deletesToMark = new List<OwnedMap>();

        public SignalService(GameScenesManager gameScenesManager, PlayerDataModel playerDataModel, ConnectionService connection, OwnershipLedger ledger, OctantPathFolders folders, Core.Stats.MapperLog mappers)
        {
            _mappers = mappers;
            _gameScenesManager = gameScenesManager;
            _playerDataModel = playerDataModel;
            _connection = connection;
            _ledger = ledger;
            _folders = folders;
        }

        public string Problem { get; private set; }

        // signals.jsonl の event（推薦のまとめが読む）。読めなかったときは空
        public IReadOnlyList<SignalEvent> Events => _log?.Events ?? new List<SignalEvent>();

        public event Action ProblemChanged;

        public void Initialize()
        {
            if (!Plugin.RecordsWritable)
            {
                Stop(Lang.T("records.otherGame"));
                return;
            }
            _log = SignalLog.Open(_folders.Root, out var error);
            if (_log == null)
            {
                Stop(Lang.T("signals.logUnreadable", new { error }));
                return;
            }
            Plugin.Log.Info($"[signals] {_log.Count} events in signals.jsonl");
            _gameScenesManager.transitionDidFinishEvent += HandleTransitionDidFinish;
            _playerDataModel.playerData.favoriteLevelsSetDidChangeEvent += HandleFavoritesChanged;
            _connection.StatusChanged += HandleConnectionChanged;
            SongCore.Loader.SongsLoadedEvent += HandleSongsLoaded;
            ReadHost(_connection.Status);
            if (SongCore.Loader.AreSongsLoaded)
            {
                HandleSongsLoaded(SongCore.Loader.Instance, null);
            }
        }

        public void Dispose()
        {
            _lifetime.Cancel();
            if (_log == null)
            {
                return;
            }
            _gameScenesManager.transitionDidFinishEvent -= HandleTransitionDidFinish;
            _playerDataModel.playerData.favoriteLevelsSetDidChangeEvent -= HandleFavoritesChanged;
            _connection.StatusChanged -= HandleConnectionChanged;
            SongCore.Loader.SongsLoadedEvent -= HandleSongsLoaded;
            if (_subscribed != null)
            {
                _subscribed.didFinishEvent -= HandleLevelDidFinish;
            }
        }

        public Dictionary<string, string> LastVotes() => _log?.Votes() ?? new Dictionary<string, string>();

        // 正本に残したお気に入りと、ゲームの今のお気に入り（まだ正本に書いていないものも含める）
        public HashSet<string> Liked()
        {
            var liked = _log?.Liked() ?? new HashSet<string>();
            liked.UnionWith(_playerDataModel.playerData.favoritesLevelIds.Select(LevelIds.Hash).Where(h => h != null));
            return liked;
        }

        // 記録に書けるか（二重起動の 2 つ目や、記録が読めなかったときは書かない）
        public bool CanRecord => !_stopped && _log != null;

        // 譜面の今の Good・Bad（まだ正本に書いていないものも含める）。印がないか外したなら null
        public string Rating(string hash, string characteristic, string difficulty) =>
            Ratings.Last((_log?.Events ?? Enumerable.Empty<SignalEvent>()).Concat(_pending), hash, characteristic, difficulty);

        // どれか 1 つの譜面に今 Good が付いているマップ（まだ正本に書いていないものも含める）
        public HashSet<string> GoodMaps() =>
            Ratings.GoodMaps((_log?.Events ?? Enumerable.Empty<SignalEvent>()).Concat(_pending));

        // 結果画面の Good・Bad。value は good・bad・none（外した）
        public void RecordRating(string hash, string characteristic, string difficulty, string value)
        {
            Record(new SignalEvent
            {
                Type = SignalTypes.Rating,
                Hash = MapHash.Normalize(hash),
                Characteristic = characteristic,
                Difficulty = difficulty,
                Value = value,
                At = DateTime.UtcNow,
            });
        }

        // 推薦のその後の出来事（shown、downloaded など）
        public void RecordRecommendation(string requestId, string preset, string hand, string hash, string characteristic, string difficulty, string stage)
        {
            Record(new SignalEvent
            {
                Type = SignalTypes.Recommendation,
                RequestId = requestId,
                Preset = preset,
                Hand = hand,
                Hash = MapHash.Normalize(hash),
                Characteristic = characteristic,
                Difficulty = difficulty,
                Stage = stage,
                At = DateTime.UtcNow,
            });
        }

        private void Record(SignalEvent e)
        {
            if (_stopped || _log == null || e.Hash == null)
            {
                return;
            }
            _pending.Add(e);
            if (!_gameScenesManager.InGameplay())
            {
                FlushAndSync();
            }
        }

        private void HandleSongsLoaded(SongCore.Loader loader, System.Collections.Concurrent.ConcurrentDictionary<string, BeatmapLevel> levels)
        {
            // 最初の読み込みのあとに一度だけ: 導入前の記録の取り込みと、起動していない間の変化
            SongCore.Loader.SongsLoadedEvent -= HandleSongsLoaded;
            if (_stopped)
            {
                return;
            }
            ImportOnce();
            CollectMenuChanges();
            FlushAndSync();
        }

        private void HandleTransitionDidFinish(GameScenesManager.SceneTransitionType type, ScenesTransitionSetupDataSO setupData, DiContainer container)
        {
            if (setupData is StandardLevelScenesTransitionSetupDataSO standard && _subscribed != standard)
            {
                if (_subscribed != null)
                {
                    _subscribed.didFinishEvent -= HandleLevelDidFinish;
                }
                standard.didFinishEvent += HandleLevelDidFinish;
                _subscribed = standard;
            }
            if (type == GameScenesManager.SceneTransitionType.Pop && !_gameScenesManager.InGameplay())
            {
                // メニューに戻った: 投票（結果画面を閉じたあと）、お気に入りの変化も見る
                CollectMenuChanges();
                FlushAndSync();
            }
        }

        private void HandleLevelDidFinish(StandardLevelScenesTransitionSetupDataSO setupData, LevelCompletionResults results)
        {
            try
            {
                var play = PlayEvent(setupData, results);
                if (play != null)
                {
                    // プレイ中なので、ここでは書かない
                    _pending.Add(play);
                    var names = MapperNames(setupData, play.Hash);
                    if (names != null)
                    {
                        _pendingMappers.Add(names);
                    }
                }
            }
            catch (Exception ex)
            {
                // 観測に失敗してもゲームを妨げない（OctantPath 法 4.5）
                Plugin.Log.Warn($"[signals] play could not be observed: {ex.Message}");
            }
        }

        // 振り返りのために、遊んだ譜面に書かれた作者名と曲名を残す（BeatSaver から取っていない曲でも作者でまとめられ、消えた曲にも名前を出せるように）
        private static Core.Stats.MapperRecord MapperNames(StandardLevelScenesTransitionSetupDataSO setupData, string hash)
        {
            try
            {
                var level = setupData.beatmapLevel;
                return Core.Stats.MapperRecord.FromLevel(hash, level?.allMappers, DateTime.UtcNow, level?.songName, level?.songAuthorName);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static SignalEvent PlayEvent(StandardLevelScenesTransitionSetupDataSO setupData, LevelCompletionResults results)
        {
            if (results == null)
            {
                return null;
            }
            var practice = setupData.practiceSettings;
            var key = setupData.beatmapKey;
            var hash = LevelIds.Hash(key.levelId);
            var result = PlayResults.From(results.levelEndStateType.ToString(), results.levelEndAction.ToString());
            if (hash == null || result == null || key.beatmapCharacteristic == null)
            {
                return null;
            }
            var e = new SignalEvent
            {
                // 練習モードは普通のプレイと分けて記録する（OctantPath 法 4.6）
                Type = practice != null ? SignalTypes.PracticePlay : SignalTypes.Play,
                Hash = hash,
                Characteristic = key.beatmapCharacteristic.serializedName,
                Difficulty = key.difficulty.ToString(),
                Result = result,
                Modifiers = Modifiers(results.gameplayModifiers ?? setupData.gameplayModifiers),
                At = DateTime.UtcNow,
            };
            if (practice != null)
            {
                // 途中から始めた練習の精度は、譜面全体の最大スコアで割っても意味を持たないので記録しない
                e.Practice = new PracticeSettingsRecord
                {
                    StartSongTime = Math.Round(practice.startSongTime, 3),
                    Speed = Math.Round(practice.songSpeedMul, 3),
                };
            }
            else if (result == PlayResults.Clear || result == PlayResults.Fail)
            {
                e.Accuracy = Accuracy(setupData, results);
            }
            return e;
        }

        // 精度は、修飾をかける前のスコアを、その譜面の最大のスコアで割ったもの。取れなければ省く（OctantPath 法 4.4）
        private static double? Accuracy(StandardLevelScenesTransitionSetupDataSO setupData, LevelCompletionResults results)
        {
            try
            {
                var data = setupData.transformedBeatmapData;
                if (data == null)
                {
                    return null;
                }
                var max = ScoreModel.ComputeMaxMultipliedScoreForBeatmap(data);
                return max > 0 ? Math.Round((double)results.multipliedScore / max, 4) : (double?)null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Dictionary<string, JToken> Modifiers(GameplayModifiers m)
        {
            if (m == null)
            {
                return null;
            }
            var modifiers = new Dictionary<string, JToken>
            {
                ["speed"] = Math.Round(m.songSpeedMul, 3),
                ["noFail"] = m.noFailOn0Energy,
            };
            // 契約3 の例にない修飾も、付いているものは落とさずに送る
            void Flag(string name, bool on)
            {
                if (on)
                {
                    modifiers[name] = true;
                }
            }
            Flag("instaFail", m.instaFail);
            Flag("batteryEnergy", m.energyType == GameplayModifiers.EnergyType.Battery);
            Flag("failOnSaberClash", m.failOnSaberClash);
            Flag("noObstacles", m.enabledObstacleType == GameplayModifiers.EnabledObstacleType.NoObstacles);
            Flag("noBombs", m.noBombs);
            Flag("fastNotes", m.fastNotes);
            Flag("strictAngles", m.strictAngles);
            Flag("disappearingArrows", m.disappearingArrows);
            Flag("noArrows", m.noArrows);
            Flag("ghostNotes", m.ghostNotes);
            Flag("proMode", m.proMode);
            Flag("zenMode", m.zenMode);
            Flag("smallCubes", m.smallCubes);
            return modifiers;
        }

        private void HandleFavoritesChanged()
        {
            if (!_gameScenesManager.InGameplay())
            {
                CollectFavorites(null);
                FlushAndSync();
            }
        }

        private void HandleConnectionChanged(ConnectionStatus status)
        {
            if (ReadHost(status))
            {
                FlushAndSync();
            }
        }

        // OctantCompass の起動が変わった（起動し直した、別の OctantCompass につないだ）か、持っている件数がこちらの覚えと違えば、丸ごと送り直す
        private bool ReadHost(ConnectionStatus status)
        {
            if (status.HostInstance == null)
            {
                _hostInstance = null;
                return false;
            }
            if (status.HostInstance != _hostInstance || status.Signals != _sent)
            {
                _hostInstance = status.HostInstance;
                _sent = null;
            }
            return true;
        }

        private void ImportOnce()
        {
            var state = ImportState.Load(_folders.Root, out var readable);
            if (!readable)
            {
                Plugin.Log.Warn("[signals] state.json could not be read; not importing");
                return;
            }
            if (state.ImportedAt != null)
            {
                return;
            }
            var at = DateTime.UtcNow;

            CollectFavorites("PlayerData");
            CollectVotes("votedSongs");

            // PlayerData のプレイ回数。途中終了も含むが、初めの手がかりとして取り込む（契約1（OctantCompass to OctantVector）の好みの判定ルール）。
            // スコアがあれば（validScore）一度はクリアした譜面として cleared を付ける。日付と修飾は分からない。
            // 前の起動の取り込みが途中で止まっていたら、記録にもう入っている譜面は飛ばす（お気に入りと投票は、もともと記録との差分だけを足す）
            var imported = _log.ImportedCharts();
            foreach (var stats in _playerDataModel.playerData.levelsStatsData.Values)
            {
                var hash = LevelIds.Hash(stats.levelID);
                if (hash == null || stats.playCount <= 0 || stats.beatmapCharacteristic == null)
                {
                    continue;
                }
                var play = new SignalEvent
                {
                    Type = SignalTypes.ImportedPlay,
                    Source = "PlayerData",
                    Hash = hash,
                    Characteristic = stats.beatmapCharacteristic.serializedName,
                    Difficulty = stats.difficulty.ToString(),
                    Count = stats.playCount,
                    Cleared = stats.validScore,
                    At = at,
                };
                if (!imported.Contains(SignalLog.ChartKey(play)))
                {
                    _pending.Add(play);
                }
            }

            if (!Flush())
            {
                return;
            }
            state.ImportedAt = at;
            state.Save(_folders.Root);
            Plugin.Log.Info($"[signals] imported records from before OctantPath; the log now has {_log.Count} events");
        }

        private void CollectMenuChanges()
        {
            CollectFavorites(null);
            CollectVotes(null);
            CollectUserDeletes();
        }

        private void CollectFavorites(string source)
        {
            var liked = new HashSet<string>(_log.Liked());
            foreach (var e in _pending)
            {
                if (e.Type == SignalTypes.Like) liked.Add(e.Hash);
                if (e.Type == SignalTypes.LikeRemoved) liked.Remove(e.Hash);
            }
            var current = _playerDataModel.playerData.favoritesLevelIds.Select(LevelIds.Hash).Where(h => h != null);
            _pending.AddRange(SignalDiff.Favorites(current, liked, DateTime.UtcNow, source));
        }

        private void CollectVotes(string source)
        {
            var path = Path.Combine(UnityGame.UserDataPath, "votedSongs.json");
            if (!File.Exists(path))
            {
                return;
            }
            Dictionary<string, string> current;
            try
            {
                current = JObject.Parse(File.ReadAllText(path)).Properties()
                    .Where(p => p.Value.Type == JTokenType.Object)
                    .ToDictionary(p => p.Name, p => (string)p.Value["voteType"]);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warn($"[signals] votedSongs.json could not be read: {ex.Message}");
                return;
            }
            var sent = _log.Votes();
            foreach (var e in _pending.Where(e => e.Type == SignalTypes.Upvote || e.Type == SignalTypes.Downvote))
            {
                sent[e.Hash] = e.Type;
            }
            _pending.AddRange(SignalDiff.Votes(current, sent, DateTime.UtcNow, source));
        }

        // 台帳にあるのに OctantPath が消していないマップがなくなっていたら、ユーザーによる削除
        private void CollectUserDeletes()
        {
            var ledger = _ledger.Load();
            if (ledger == null)
            {
                return;
            }
            foreach (var map in ledger.Maps.Where(m => m.State == "trial"))
            {
                if (Directory.Exists(Path.Combine(_folders.Levels, map.Folder)) || MovedByOctantPath(map) || _deletesToMark.Any(m => m.Hash == map.Hash && m.Folder == map.Folder))
                {
                    continue;
                }
                // 前の起動で user_delete を書けたあと、台帳に書く前に止まっていたら、signal はもう足さない
                var logged = _log.Events.Concat(_pending).Any(e => e.Type == SignalTypes.UserDelete && e.Hash == map.Hash && e.At >= map.AcquiredAt);
                if (!logged)
                {
                    _pending.Add(new SignalEvent { Type = SignalTypes.UserDelete, Hash = map.Hash, At = DateTime.UtcNow });
                }
                _deletesToMark.Add(map);
            }
        }

        // 整理（Janitor）が CustomLevels か脇の置き場へ移したあと、台帳に書く前に止まったもの。利用者が消したのではない
        private bool MovedByOctantPath(OwnedMap map)
        {
            if (Directory.Exists(Path.Combine(UnityGame.InstallPath, "Beat Saber_Data", "CustomLevels", map.Folder)))
            {
                return true;
            }
            var aside = Path.Combine(_folders.Root, Core.Trials.Janitor.DeletingFolderName);
            return Directory.Exists(aside) && Directory.EnumerateDirectories(aside, map.Folder + ".*").Any();
        }

        private bool Flush()
        {
            FlushMappers();
            if (_pending.Count == 0 || _stopped)
            {
                return !_stopped;
            }
            try
            {
                var added = _log.Append(_pending);
                _pending.Clear();
                // user_delete を書けてから、台帳を削除済みにする（先に台帳に書いて止まると、その user_delete が欠ける）
                foreach (var map in _deletesToMark)
                {
                    _ledger.MarkDeletedByUser(map.Hash, map.Folder);
                }
                _deletesToMark.Clear();
                foreach (var e in added)
                {
                    Plugin.Log.Info($"[signals] {e.Type} {e.Hash} {e.Characteristic} {e.Difficulty} {e.Result}{e.Stage}{(e.Source != null ? " source=" + e.Source : "")}");
                }
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.Error($"[signals] could not write signals.jsonl: {ex.Message}");
                return false;
            }
        }

        // 作者の記録は正本ではないので、書けなくても signal の書き込みは止めない
        private void FlushMappers()
        {
            if (_pendingMappers.Count == 0)
            {
                return;
            }
            // 1 件ずつ書く。書けなかったものは残して、次に書く
            var failed = new List<Core.Stats.MapperRecord>();
            foreach (var record in _pendingMappers)
            {
                try
                {
                    _mappers.Add(record);
                }
                catch (Exception ex)
                {
                    if (failed.Count == 0)
                    {
                        Plugin.Log.Warn($"[signals] {Core.Stats.MapperLog.FileName} could not be written: {ex.Message}");
                    }
                    failed.Add(record);
                }
            }
            _pendingMappers.Clear();
            _pendingMappers.AddRange(failed);
        }

        private void FlushAndSync()
        {
            if (_gameScenesManager.InGameplay() || _stopped)
            {
                return;
            }
            Flush();
            _ = SyncAsync();
        }

        private async Task SyncAsync()
        {
            if (_hostInstance == null || !await _syncLock.WaitAsync(0).ConfigureAwait(true))
            {
                return;
            }
            try
            {
                // 送っている間に足されたものも、続けて送る
                while (_hostInstance != null && _sent != _log.Count && !await SyncOnceAsync().ConfigureAwait(true))
                {
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _syncLock.Release();
            }
        }

        // 続けて送れないときは true
        private async Task<bool> SyncOnceAsync()
        {
            var result = await SignalSync.SyncAsync(_log, _connection.Connection, _sent, _lifetime.Token).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                Plugin.Log.Warn($"[signals] not sent: {result.Error}");
                // 接続を確かめ直して、OctantCompass の起動と件数が分かるまで送らない。次は丸ごと送り直す
                _hostInstance = null;
                _sent = null;
                return true;
            }
            _sent = result.Sent;
            if (result.Added > 0)
            {
                Plugin.Log.Info($"[signals] sent {result.Added}{(result.Replaced ? " (the whole record)" : "")}, OctantCompass holds {result.Sent}, rejected={result.RejectedEvents.Count}");
            }
            foreach (var r in result.RejectedEvents)
            {
                Plugin.Log.Warn($"[signals] rejected index={r.Index}: {r.Reason}");
            }
            return result.Added == 0;
        }

        private void Stop(string problem)
        {
            _stopped = true;
            SetProblem(problem);
        }

        private void SetProblem(string problem)
        {
            if (Problem == problem)
            {
                return;
            }
            Problem = problem;
            if (problem != null)
            {
                Plugin.Log.Warn($"[signals] {problem}");
            }
            else
            {
                Plugin.Log.Info("[signals] sending resumed");
            }
            ProblemChanged?.Invoke();
        }
    }
}
