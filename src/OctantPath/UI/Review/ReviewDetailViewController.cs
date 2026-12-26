using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.ViewControllers;
using OctantPath.Core.Languages;
using OctantPath.Core.Stats;
using TMPro;
using UnityEngine;
using Zenject;

namespace OctantPath.UI.Review
{
    // 振り返りの右の画面。中央で選んだ曲か Mapper の詳細。
    // 上の帯（ほかの画面の題の位置）は、左半分が前に見ていたもの、右半分が次に見ていたもの（戻る・進むの言葉は出さず、行き先の名前だけ）。
    // 帯はいつも同じ位置にあり、行き先がない側は空。下の真ん中に「遊ぶ」
    [ViewDefinition("OctantPath.UI.Review.bsml")]
    internal class ReviewDetailViewController : BSMLAutomaticViewController
    {
        // 見た目で合わせた値（UI の単位）
        private const float Pad = 4f;
        // 戻る・進むの帯は、中央の画面の題と同じ高さに置く（ReviewViewController の TitleTop・TitleHeight）
        private const float BarTop = 4f;
        private const float BarHeight = 7f;
        private const float ContentTop = BarTop + BarHeight + 2f;
        private const float ColumnGap = 5f;
        // 「遊ぶ」はゲームの曲の詳細の PLAY に寄せる（下の真ん中、大きな文字）
        private const float PlayHeight = 10f;
        // 幅は板の幅に対する割合（ゲームの曲の詳細の PLAY と練習を並べた幅くらい）
        private const float PlayWidthShare = 0.7f;
        private const float HeadSize = 16f;
        private const float FactLine = 4.4f;

        private ReviewModel _model;
        private OctantPathFlowCoordinator _flow;
        private Core.Maps.BeatSaverClient _beatSaver;
        private Maps.DownloadService _downloads;
        private PreviewPlayer _preview;
        // 試聴を頼んだ曲（同じ曲をもう一度頼まない）
        private string _previewed;
        // 取得している曲（その間は「取得して遊ぶ」を押せない）と、取得できなかったときの文
        private string _fetching;
        private string _fetchError;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private RectTransform _root;

        [Inject]
        public void Construct(ReviewModel model, OctantPathFlowCoordinator flow, Core.Maps.BeatSaverClient beatSaver, Maps.DownloadService downloads, PreviewPlayer preview)
        {
            _preview = preview;
            _model = model;
            _flow = flow;
            _beatSaver = beatSaver;
            _downloads = downloads;
        }

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
            if (firstActivation)
            {
                _root = ReviewUi.Fill(ReviewUi.Rect(transform, "ReviewDetail"));
            }
            if (addedToHierarchy)
            {
                _model.SelectionChanged += Render;
                _model.SelectionChanged += Preview;
                Render();
                Preview();
            }
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            if (removedFromHierarchy)
            {
                _model.SelectionChanged -= Render;
                _model.SelectionChanged -= Preview;
                _previewed = null;
                _preview.Stop();
            }
            base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
        }

        protected override void OnDestroy()
        {
            _lifetime.Cancel();
            if (_model != null)
            {
                _model.SelectionChanged -= Render;
                _model.SelectionChanged -= Preview;
            }
            base.OnDestroy();
        }

        // 曲を選んだら試聴を流す。入っていない曲は BeatSaver の試聴。Mapper を選んだときは流れている曲をそのままにする
        private async void Preview()
        {
            var selected = _model.Selected;
            if (selected?.Kind != SelectionKind.Song || selected.Key == _previewed)
            {
                return;
            }
            var hash = selected.Key;
            _previewed = hash;
            var level = ReviewModel.Level(hash);
            if (level != null)
            {
                _preview.PlayLevel(level);
                return;
            }
            try
            {
                var version = (await _model.MapAsync(hash))?.Version(hash);
                if (_previewed != hash)
                {
                    return;
                }
                if (version?.PreviewUrl == null)
                {
                    _preview.Stop();
                    return;
                }
                _preview.Play(version.PreviewUrl);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"[review] preview {hash}: {ex.Message}");
            }
        }

        private Vector2 Size()
        {
            var size = _root.rect.size;
            return size.x > 1f && size.y > 1f ? size : new Vector2(110f, 80f);
        }

        private void Render()
        {
            if (_root == null || _model.Stats == null)
            {
                return;
            }
            ReviewUi.Clear(_root);
            var size = Size();
            var selected = _model.Selected;
            var song = selected?.Kind == SelectionKind.Song ? _model.Stats.Song(selected.Key) : null;
            var mapper = selected?.Kind == SelectionKind.Mapper ? _model.Stats.Mapper(selected.Key) : null;
            if (song == null && mapper == null)
            {
                var hint = ReviewUi.Label(_root, Lang.T(_model.Stats.IsEmpty ? "review.empty" : "review.detailEmpty"), 3.2f, ReviewUi.Muted, TextAlignmentOptions.Center);
                hint.enableWordWrapping = true;
                ReviewUi.PlaceText(hint, Pad, ContentTop, size.x - 2 * Pad, size.y - ContentTop - Pad);
                return;
            }
            History(size);
            if (song != null)
            {
                RenderSong(size, song);
            }
            else
            {
                RenderMapper(size, mapper);
            }
        }

        private void History(Vector2 size)
        {
            Half(0f, size.x / 2f, _model.Back, true, _model.GoBack);
            Half(size.x / 2f, size.x / 2f, _model.Forward, false, _model.GoForward);
        }

        // 左右の列の幅（板は横長なので、左に見出しと事実、右に升とグラフを置く）
        private static float ColumnWidth(Vector2 size) => (size.x - 2 * Pad - ColumnGap) / 2f;
        private static float RightX(Vector2 size) => Pad + ColumnWidth(size) + ColumnGap;

        private void Half(float x, float width, Selection target, bool left, Action go)
        {
            if (target == null)
            {
                return;
            }
            var half = ReviewUi.Rect(_root, left ? "Back" : "Forward");
            ReviewUi.Place(half, x, BarTop, width, BarHeight);
            var name = ReviewViewController.Escape(_model.NameOf(target));
            var label = ReviewUi.Label(half, left ? "‹ " + name : name + " ›", 3.4f, ReviewUi.Muted, left ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.MidlineRight);
            ReviewUi.Fill(label.rectTransform);
            label.rectTransform.offsetMin = new Vector2(Pad, 0f);
            label.rectTransform.offsetMax = new Vector2(-Pad, 0f);
            ReviewUi.Click(half, go, 0.5f, false);
        }

        private void RenderSong(Vector2 size, SongStats song)
        {
            var column = ColumnWidth(size);
            var right = RightX(size);
            var bottom = size.y - Pad - PlayHeight - 2f;
            var y = ContentTop;

            // 左の列: カバー、曲名・作曲者・作者のボタン、事実
            var cover = ReviewUi.Plate(_root, "Cover", ReviewUi.Cover, 1.2f);
            ReviewUi.Place(cover.rectTransform, Pad, y, HeadSize, HeadSize);
            LoadCover(cover, song.Hash);
            var nameX = Pad + HeadSize + 2.5f;
            var nameWidth = column - HeadSize - 2.5f;
            var author = ReviewModel.SongAuthor(song);
            var name = ReviewUi.Label(_root, ReviewViewController.Escape(ReviewModel.SongName(song)) + (string.IsNullOrWhiteSpace(author) ? "" : "\n" + ReviewUi.Small(ReviewViewController.Escape(author), 75, ReviewUi.MutedHex)), 4f, ReviewUi.Fg, TextAlignmentOptions.TopLeft);
            ReviewUi.PlaceText(name, nameX, y, nameWidth, 10f);
            MapperChips(nameX, y + 10.5f, nameWidth, song.Mappers);
            y += HeadSize + 3f;

            var facts = new List<(string, string)>
            {
                (Lang.T("review.met"), Day(song.Met)),
                (Lang.T("review.last"), Day(song.Last)),
                (Lang.T("review.plays"), Lang.T("review.songPlays", new { plays = song.PlayCount, clears = song.Clears })),
            };
            var breakdown = new List<string>();
            if (song.ModifiedCount > 0)
            {
                breakdown.Add(Lang.T("review.breakdownModified", new { count = song.ModifiedCount }));
            }
            if (song.PracticeCount > 0)
            {
                breakdown.Add(Lang.T("review.breakdownPractice", new { count = song.PracticeCount }));
            }
            if (breakdown.Count > 0)
            {
                facts.Add(("", string.Join(Lang.T("common.listSeparator"), breakdown)));
            }
            if (song.AccuracyGrew)
            {
                facts.Add((Lang.T("review.accuracy"), Lang.T("review.accuracyGrew", new { first = Percent(song.FirstClearAccuracy.Value), best = Percent(song.BestClearAccuracy.Value) })));
            }
            Facts(Pad, y, column, facts);

            // 右の列: 日ごとの升（列の幅いっぱい）と、遊ぶたびの精度
            var ry = BigHeat(right, ContentTop, column, song.PlayedDays) + 3f;
            var accuracies = song.Plays.Where(p => p.Accuracy != null).ToList();
            if (accuracies.Count > 0 && bottom - ry > 8f)
            {
                var cap = ReviewUi.Label(_root, Lang.T("review.accuracyEach"), 2.8f, ReviewUi.Faint);
                ReviewUi.PlaceText(cap, right, ry, column, 3.4f);
                ry += 3.8f;
                var dots = ReviewUi.Picture(_root, "Accuracy", AccuracyDots(accuracies), Color.white);
                ReviewUi.Place(dots.rectTransform, right, ry, column, Math.Min(16f, bottom - ry));
            }

            var last = song.LastPlay;
            if (ReviewModel.Level(song.Hash) != null)
            {
                PlayButton(size, Lang.T("review.play"), true, () => _flow.PlaySong(song.Hash, last.Characteristic, last.Difficulty));
                return;
            }
            var fetching = _fetching == song.Hash;
            PlayButton(size, Lang.T(fetching ? "review.fetching" : "review.fetchAndPlay"), _fetching == null, () => FetchAndPlay(song.Hash, last.Characteristic, last.Difficulty));
            if (_fetchError != null && !fetching)
            {
                var note = ReviewUi.Label(_root, _fetchError, 2.6f, ReviewUi.Muted, TextAlignmentOptions.Center);
                ReviewUi.PlaceText(note, Pad, size.y - Pad - PlayHeight - 4f, size.x - 2 * Pad, 3.5f);
            }
        }

        // 入っていない曲を BeatSaver から取り（遊んだのと同じ版だけ）、お試しの曲として入れてから曲選択で選ぶ。
        // 推薦から取ったのではないので、どの枠にも入れず、推薦の記録も残さない
        private async void FetchAndPlay(string hash, string characteristic, string difficulty)
        {
            if (_fetching != null)
            {
                return;
            }
            _fetching = hash;
            _fetchError = null;
            Render();
            try
            {
                var maps = await _beatSaver.MapsByHashAsync(new[] { hash }, _lifetime.Token);
                maps.TryGetValue(hash, out var map);
                var item = new Core.Recommendations.RecommendationItem(null, new Core.Recommendations.Candidate { Hash = hash, Characteristic = characteristic, Difficulty = difficulty }, map);
                if (item.Version == null)
                {
                    _fetchError = Lang.T("review.notOnBeatSaver");
                    return;
                }
                if (!_downloads.IsAvailable(item))
                {
                    _fetchError = Lang.T("review.notInSource");
                    return;
                }
                var outcome = (await _downloads.InstallManyAsync(new[] { item }, null, true, _lifetime.Token))?.FirstOrDefault();
                if (outcome == null)
                {
                    _fetchError = Lang.T("download.notWhilePlaying");
                    return;
                }
                if (outcome.Error != null || !item.Installed)
                {
                    _fetchError = Lang.T("download.failed", new { error = outcome.Error ?? Lang.T("download.notLoaded") });
                    return;
                }
                Plugin.Log.Info($"[review] fetched {hash} to play it");
                _fetching = null;
                _flow.PlaySong(hash, characteristic, difficulty);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Plugin.Log.Warn($"[review] could not fetch {hash}: {ex.Message}");
                _fetchError = Lang.T("download.failed", new { error = ex.Message });
            }
            finally
            {
                _fetching = null;
                if (_root != null)
                {
                    Render();
                }
            }
        }

        private void RenderMapper(Vector2 size, MapperStats mapper)
        {
            var column = ColumnWidth(size);
            var right = RightX(size);
            var y = ContentTop;

            // 左の列: アイコン、名前、事実
            var circle = ReviewUi.Plate(_root, "Avatar", ReviewUi.Cover, HeadSize / 2f);
            ReviewUi.Place(circle.rectTransform, Pad, y, HeadSize, HeadSize);
            var initial = ReviewUi.Label(circle.rectTransform, ReviewViewController.Escape(ReviewViewController.Initial(mapper.Name)), 7f, ReviewUi.Muted, TextAlignmentOptions.Center);
            ReviewUi.Fill(initial.rectTransform);
            LoadAvatar(circle, initial, mapper.Mapper);
            var name = ReviewUi.Label(_root, ReviewViewController.Escape(mapper.Name), 4.6f, ReviewUi.Fg);
            ReviewUi.PlaceText(name, Pad + HeadSize + 2.5f, y, column - HeadSize - 2.5f, HeadSize);
            y += HeadSize + 3f;
            Facts(Pad, y, column, new List<(string, string)>
            {
                (Lang.T("review.met"), Day(mapper.Met)),
                (Lang.T("review.last"), Day(mapper.Last)),
                (Lang.T("review.plays"), Lang.T("review.mapperPlays", new { plays = mapper.PlayCount })),
            });

            // 右の列: 日ごとの升と、その人のよく遊んだ曲
            y = BigHeat(right, ContentTop, column, mapper.PlayedDays) + 3f;
            var width = column;
            // その人の、よく遊んだ曲
            const float rowHeight = 7f;
            foreach (var song in PlayStats.Sort(mapper.Songs, ReviewSort.Plays).Take(3))
            {
                if (y + rowHeight > size.y - Pad)
                {
                    break;
                }
                var row = ReviewUi.Plate(_root, "Song", ReviewUi.Row, 1.5f);
                ReviewUi.Place(row.rectTransform, right, y, width, rowHeight);
                var heat = ReviewUi.Picture(row.rectTransform, "Heat", ReviewUi.WeekHeat(PlayHeat.ByWeek(song.PlayedDays, _model.Stats.Today), 0.16f), Color.white);
                ReviewUi.Fill(heat.rectTransform);
                var cover = ReviewUi.Plate(row.rectTransform, "Cover", ReviewUi.Cover, 0.8f);
                ReviewUi.Place(cover.rectTransform, 0.5f, 0.5f, rowHeight - 1f, rowHeight - 1f);
                LoadCover(cover, song.Hash);
                var label = ReviewUi.Label(row.rectTransform, ReviewViewController.Escape(ReviewModel.SongName(song)), 3f, ReviewUi.Fg);
                ReviewUi.PlaceText(label, rowHeight + 1.5f, 0f, width - rowHeight - 14f, rowHeight);
                var count = ReviewUi.Label(row.rectTransform, Lang.T("review.rowPlays", new { count = song.PlayCount }), 2.8f, ReviewUi.Muted, TextAlignmentOptions.MidlineRight);
                ReviewUi.PlaceText(count, width - 13f, 0f, 12f, rowHeight);
                var hash = song.Hash;
                ReviewUi.Click(row.rectTransform, () => _model.Choose(Selection.OfSong(hash)));
                y += rowHeight + 0.8f;
            }
        }

        // 作者ごとのボタン（共作は人ごと）。押すとその Mapper の詳細
        private void MapperChips(float x, float y, float width, IReadOnlyList<MapperRef> mappers)
        {
            const float height = 4.6f;
            var right = x + width;
            foreach (var mapper in mappers)
            {
                var text = ReviewViewController.Escape(mapper.Name) + ReviewUi.Small(" ›", 80, ReviewUi.FaintHex);
                var label = ReviewUi.Label(_root, text, 2.8f, ReviewUi.Muted, TextAlignmentOptions.Center);
                var w = Math.Min(width, label.GetPreferredValues(text).x + 3f);
                if (x + w > right && x > right - width)
                {
                    UnityEngine.Object.Destroy(label.gameObject);
                    break;
                }
                var chip = ReviewUi.Plate(_root, "Chip", new Color(1f, 1f, 1f, 0.04f), height / 2f);
                ReviewUi.Place(chip.rectTransform, x, y, w, height);
                label.rectTransform.SetParent(chip.rectTransform, false);
                ReviewUi.Fill(label.rectTransform);
                var key = mapper.Key;
                ReviewUi.Click(chip.rectTransform, () => _model.Choose(Selection.OfMapper(key)), height / 2f);
                x += w + 1f;
            }
        }

        private float Facts(float x, float y, float width, IEnumerable<(string Label, string Value)> facts)
        {
            const float labelWidth = 24f;
            foreach (var (label, value) in facts)
            {
                var l = ReviewUi.Label(_root, label, 3f, ReviewUi.Muted);
                ReviewUi.PlaceText(l, x, y, labelWidth, FactLine);
                var v = ReviewUi.Label(_root, value, 3f, ReviewUi.Fg);
                ReviewUi.PlaceText(v, x + labelWidth, y, width - labelWidth, FactLine);
                y += FactLine;
            }
            return y;
        }

        // 升は正方形のまま列の幅いっぱいに広げる
        private float BigHeat(float x, float y, float width, IReadOnlyCollection<DateTime> days)
        {
            var cell = width / PlayHeat.Weeks;
            var sprite = ReviewUi.DayHeat(PlayHeat.ByDay(days, _model.Stats.Today), 0.7f, 0.06f, true);
            var heat = ReviewUi.Picture(_root, "Heat", sprite, Color.white);
            ReviewUi.Place(heat.rectTransform, x, y, width, 7 * cell);
            return y + 7 * cell;
        }

        // 遊ぶたびの精度。横は遊んだ順、縦はこの曲の精度の幅。クリアは濃く、失敗は薄く
        private static Sprite AccuracyDots(IReadOnlyList<PlayRecord> plays)
        {
            var lo = plays.Min(p => p.Accuracy.Value);
            var hi = plays.Max(p => p.Accuracy.Value);
            var span = Math.Max(0.02, hi - lo);
            var n = plays.Count;
            var dots = plays.Select((p, i) => ((float)(n == 1 ? 0.5 : i / (double)(n - 1)), (float)((p.Accuracy.Value - lo) / span), p.Cleared ? 0.7f : 0.25f));
            return ReviewUi.Dots(dots, 240, 40, 2);
        }

        private void PlayButton(Vector2 size, string text, bool interactable, Action play)
        {
            var host = new PlayHost(play);
            BeatSaberMarkupLanguage.BSMLParser.Instance.Parse($"<action-button id='play' text='{System.Security.SecurityElement.Escape(text)}' font-size='5' on-click='play-click'/>", _root.gameObject, host);
            if (host.Button == null)
            {
                return;
            }
            var button = host.Button.GetComponent<UnityEngine.UI.Button>();
            if (button != null)
            {
                button.interactable = interactable;
            }
            var rect = (RectTransform)host.Button.transform;
            var layout = host.Button.GetComponent<UnityEngine.UI.LayoutElement>();
            if (layout != null)
            {
                layout.ignoreLayout = true;
            }
            var width = Math.Min(size.x * PlayWidthShare, size.x - 2 * Pad);
            ReviewUi.Place(rect, (size.x - width) / 2f, size.y - Pad - PlayHeight, width, PlayHeight);
        }

        private sealed class PlayHost
        {
            private readonly Action _play;

            public PlayHost(Action play)
            {
                _play = play;
            }

            [UIObject("play")]
            public GameObject Button;

            [UIAction("play-click")]
            private void Click() => _play?.Invoke();
        }

        private static string Day(DateTime local) => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static string Percent(double accuracy) => (accuracy * 100).ToString("0.0", CultureInfo.InvariantCulture);

        private async void LoadCover(HMUI.ImageView cover, string hash)
        {
            var sprite = await _model.CoverAsync(hash, _lifetime.Token);
            if (sprite != null && cover != null)
            {
                cover.sprite = sprite;
                cover.color = Color.white;
                cover.type = UnityEngine.UI.Image.Type.Simple;
            }
        }

        private async void LoadAvatar(HMUI.ImageView circle, TextMeshProUGUI initial, MapperRef mapper)
        {
            try
            {
                var sprite = await _model.AvatarAsync(mapper, _lifetime.Token);
                if (sprite != null && circle != null)
                {
                    circle.sprite = sprite;
                    circle.type = UnityEngine.UI.Image.Type.Simple;
                    circle.color = Color.white;
                    initial.gameObject.SetActive(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
