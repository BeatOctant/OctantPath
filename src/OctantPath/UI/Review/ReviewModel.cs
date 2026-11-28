using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OctantPath.Core.Signals;
using OctantPath.Core.Stats;
using OctantPath.Maps;
using UnityEngine;

namespace OctantPath.UI.Review
{
    // 振り返りの中央と右の画面が共有する状態。数は開くたびに記録から作り直す。
    // 履歴は右で開いたものだけ。中央の中の移動（一覧を開く、並べ替え、スクロール）は履歴にしない
    internal sealed class ReviewModel
    {
        private readonly Signals.SignalService _signals;
        private readonly MapperLog _mappers;
        private readonly OctantPathFolders _folders;
        private readonly CoverCache _covers;
        private readonly Core.Maps.BeatSaverClient _beatSaver;
        // 入っていない曲の BeatSaver の情報（カバーと試聴に使う）。開いたときにまとめて頼み、閉じるまで持つ
        private Task<Dictionary<string, Core.Maps.BeatSaverMap>> _missing;
        private readonly Dictionary<string, Sprite> _rounded = new Dictionary<string, Sprite>();
        private readonly Stack<Selection> _back = new Stack<Selection>();
        private readonly Stack<Selection> _forward = new Stack<Selection>();

        public ReviewModel(Signals.SignalService signals, MapperLog mappers, OctantPathFolders folders, CoverCache covers, Core.Maps.BeatSaverClient beatSaver)
        {
            _beatSaver = beatSaver;
            _signals = signals;
            _mappers = mappers;
            _folders = folders;
            _covers = covers;
        }

        public PlayStats Stats { get; private set; }

        // 中央: カード、曲の一覧、Mapper の一覧
        public CenterView View { get; private set; } = CenterView.Cards;
        public ReviewSort Sort { get; private set; } = ReviewSort.Plays;

        public Selection Selected { get; private set; }
        public Selection Back => _back.Count > 0 ? _back.Peek() : null;
        public Selection Forward => _forward.Count > 0 ? _forward.Peek() : null;

        public event Action CenterChanged;
        public event Action SelectionChanged;

        // 開いたときに呼ぶ。記録を読み直し、右には最後に遊んだ曲を出す
        public void Reload()
        {
            Build();
            _back.Clear();
            _forward.Clear();
            // 入っていない曲（カバーと試聴に要る）と、BeatSaver の作者の記録がない曲（作者のアイコンと曲名に要る）を BeatSaver に頼む
            var known = _mappers.FromBeatSaver;  // 読むたびに写しを作るので、1 回だけ読む
            var lookup = Stats.Songs.Where(s => Level(s.Hash) == null || !known.ContainsKey(s.Hash)).Select(s => s.Hash).ToList();
            _missing = FetchMissing(lookup);
            var last = Stats.Songs.OrderByDescending(s => s.Last).FirstOrDefault();
            Selected = last != null ? Selection.OfSong(last.Hash) : null;
            View = CenterView.Cards;
            CenterChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        private void Build()
        {
            var state = ImportState.Load(_folders.Root, out var readable);
            var since = readable ? state?.StatsSince : null;
            Stats = PlayStats.Build(since == null ? Enumerable.Empty<SignalEvent>() : _signals.Events, since ?? DateTime.MaxValue, _mappers.FromBeatSaver, _mappers.FromLevel, DateTime.UtcNow, utc => utc.ToLocalTime());
            Plugin.Log.Info($"[review] {Stats.Songs.Count} songs and {Stats.Mappers.Count} mappers since {since?.ToString("o") ?? "(not started)"}");
        }

        public void Open(CenterView view)
        {
            View = view;
            Sort = ReviewSort.Plays;
            CenterChanged?.Invoke();
        }

        public void SortBy(ReviewSort sort)
        {
            if (Sort == sort)
            {
                return;
            }
            Sort = sort;
            CenterChanged?.Invoke();
        }

        // 並べ替えを 1 つ進める・戻す。端まで行ったら反対の端へ回る
        public void StepSort(int direction)
        {
            var all = (ReviewSort[])Enum.GetValues(typeof(ReviewSort));
            var index = Array.IndexOf(all, Sort);
            SortBy(all[(index + direction + all.Length) % all.Length]);
        }

        public void Choose(Selection selection)
        {
            if (selection == null || selection.Equals(Selected))
            {
                return;
            }
            if (Selected != null)
            {
                _back.Push(Selected);
            }
            _forward.Clear();
            Selected = selection;
            SelectionChanged?.Invoke();
            // 選んだ行の印を付け直す
            CenterChanged?.Invoke();
        }

        public void GoBack()
        {
            if (_back.Count == 0)
            {
                return;
            }
            _forward.Push(Selected);
            Selected = _back.Pop();
            SelectionChanged?.Invoke();
            CenterChanged?.Invoke();
        }

        public void GoForward()
        {
            if (_forward.Count == 0)
            {
                return;
            }
            _back.Push(Selected);
            Selected = _forward.Pop();
            SelectionChanged?.Invoke();
            CenterChanged?.Invoke();
        }

        public string NameOf(Selection selection)
        {
            if (selection == null || Stats == null)
            {
                return "";
            }
            return selection.Kind == SelectionKind.Song ? SongName(Stats.Song(selection.Key)) : Stats.Mapper(selection.Key)?.Name ?? "";
        }

        // 曲名。入っている曲はゲームが読んだ名前、なければ記録にある名前
        public static string SongName(SongStats song)
        {
            if (song == null)
            {
                return "";
            }
            var level = Level(song.Hash);
            var name = level?.songName ?? song.SongName;
            return string.IsNullOrWhiteSpace(name) ? Core.Languages.Lang.T("review.unknownSong") : name;
        }

        public static string SongAuthor(SongStats song)
        {
            var level = song == null ? null : Level(song.Hash);
            return level?.songAuthorName ?? song?.SongAuthor;
        }

        public static BeatmapLevel Level(string hash)
        {
            try
            {
                return hash == null ? null : SongCore.Loader.GetLevelByHash(hash);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // 曲のカバー。入っている曲はゲームが読んだもの、入っていない曲は BeatSaver のその版のもの。どちらもなければ null
        public async Task<Sprite> CoverAsync(string hash, CancellationToken cancellationToken)
        {
            var level = Level(hash);
            if (level != null)
            {
                try
                {
                    return await level.previewMediaData.GetCoverSpriteAsync();
                }
                catch (Exception)
                {
                    return null;
                }
            }
            var version = (await MapAsync(hash))?.Version(hash);
            return string.IsNullOrEmpty(version?.CoverUrl) ? null : await _covers.GetAsync(version.CoverUrl, cancellationToken);
        }

        // 入っていない曲の BeatSaver の情報。開いたときに頼んだものから返す。BeatSaver にない曲や取れなかったときは null
        public async Task<Core.Maps.BeatSaverMap> MapAsync(string hash)
        {
            var missing = _missing == null ? null : await _missing;
            var key = Core.Maps.MapHash.Normalize(hash);
            return key != null && missing != null && missing.TryGetValue(key, out var map) ? map : null;
        }

        private async Task<Dictionary<string, Core.Maps.BeatSaverMap>> FetchMissing(IReadOnlyList<string> hashes)
        {
            if (hashes.Count == 0)
            {
                return new Dictionary<string, Core.Maps.BeatSaverMap>();
            }
            try
            {
                // 1 回の問い合わせ（50 件）ごとに受け取って残す。途中で失敗しても、取れた分は画面と mappers.jsonl に残り、次に開いたときに頼み直さない。
                // 失敗したら、残りは頼まずに止める
                var maps = new Dictionary<string, Core.Maps.BeatSaverMap>();
                var added = 0;
                for (var i = 0; i < hashes.Count; i += Core.Maps.BeatSaverClient.MaxHashesPerRequest)
                {
                    Dictionary<string, Core.Maps.BeatSaverMap> batch;
                    try
                    {
                        batch = await _beatSaver.MapsByHashAsync(hashes.Skip(i).Take(Core.Maps.BeatSaverClient.MaxHashesPerRequest), CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.Warn($"[review] could not look up songs not installed: {ex.Message}");
                        break;
                    }
                    foreach (var m in batch)
                    {
                        maps[m.Key] = m.Value;
                        // 作者と曲名は mappers.jsonl に残す（取得したときと同じ記録）。書けなくても、取れた分は画面に出す
                        if (!Plugin.RecordsWritable)
                        {
                            continue;
                        }
                        try
                        {
                            if (_mappers.Add(MapperRecord.FromBeatSaver(m.Key, m.Value, DateTime.UtcNow)))
                            {
                                added++;
                            }
                        }
                        catch (Exception ex)
                        {
                            Plugin.Log.Warn($"[review] {MapperLog.FileName} could not be written: {ex.Message}");
                        }
                    }
                }
                Plugin.Log.Info($"[review] {maps.Count} of {hashes.Count} songs looked up found on BeatSaver");
                // 作者の記録が増えたら数を作り直して画面を描き直す
                if (added > 0)
                {
                    Build();
                    if (Selected != null && (Selected.Kind == SelectionKind.Song ? Stats.Song(Selected.Key) == null : Stats.Mapper(Selected.Key) == null))
                    {
                        Selected = null;
                    }
                }
                CenterChanged?.Invoke();
                SelectionChanged?.Invoke();
                return maps;
            }
            catch (Exception ex)
            {
                Plugin.Log.Warn($"[review] could not look up songs not installed: {ex.Message}");
                return null;
            }
        }

        // Mapper のアイコン（丸く切り抜いたもの）。取るのは beatsaver.com とその下からだけ（CoverCache）
        public async Task<Sprite> AvatarAsync(MapperRef mapper, CancellationToken cancellationToken)
        {
            var url = mapper?.Avatar;
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            if (_rounded.TryGetValue(url, out var done))
            {
                return done;
            }
            var sprite = await _covers.GetAsync(url, cancellationToken);
            var round = sprite == null ? null : ReviewUi.Round(sprite) ?? sprite;
            _rounded[url] = round;
            return round;
        }
    }

    internal enum CenterView
    {
        Cards,
        Songs,
        Mappers,
    }

    internal enum SelectionKind
    {
        Song,
        Mapper,
    }

    internal sealed class Selection : IEquatable<Selection>
    {
        private Selection(SelectionKind kind, string key)
        {
            Kind = kind;
            Key = key;
        }

        public SelectionKind Kind { get; }
        public string Key { get; }

        public static Selection OfSong(string hash) => new Selection(SelectionKind.Song, hash);
        public static Selection OfMapper(string key) => new Selection(SelectionKind.Mapper, key);

        public bool Equals(Selection other) => other != null && other.Kind == Kind && other.Key == Key;
        public override bool Equals(object obj) => Equals(obj as Selection);
        public override int GetHashCode() => ((int)Kind * 397) ^ (Key?.GetHashCode() ?? 0);
    }
}
