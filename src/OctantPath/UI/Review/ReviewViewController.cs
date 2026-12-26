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
    // 振り返りの中央の画面。カード 3 枚（よく遊んだ曲、よく遊んだ Mapper、実力の推移）と、題を押すと広がる一覧。
    // 一覧では、指し棒が画面に乗っている間、スティックの上下でスクロール、左右で並べ替えを替える
    [ViewDefinition("OctantPath.UI.Review.bsml")]
    internal class ReviewViewController : BSMLAutomaticViewController
    {
        // 見た目で合わせた値（UI の単位）
        private const float Pad = 4f;
        private const float TitleTop = 4f;
        private const float TitleHeight = 7f;
        private const float CardGap = 1.5f;
        private const float CardPad = 1.5f;
        private const float HeadHeight = 5f;
        private const float RowGap = 0.8f;
        private const float ListRowHeight = 8f;
        private const float SortBarHeight = 5f;
        private const int CardRows = 3;

        // スティック: 倒しはじめの遊びと、左右で並べ替えを 1 つ進める倒し方・戻ったとみなす倒し方。スクロールは倒した量に比例する（単位/秒）
        private const float StickDeadZone = 0.2f;
        private const float StickStep = 0.7f;
        private const float StickRelease = 0.3f;
        private const float ScrollSpeed = 60f;

        private ReviewModel _model;
        private IVRPlatformHelper _vr;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();

        private RectTransform _root;
        private PointerInside _pointer;
        private RectTransform _listContent;
        private RectTransform _listViewport;
        private RectTransform _scrollThumb;
        // つまみは角を丸めない縦長の長方形（細いと丸めた角の絵が崩れて両端がとがって見える）
        private const float ThumbWidth = 1f;
        private static readonly Color ThumbIdle = new Color(1f, 1f, 1f, 0.25f);
        private static readonly Color ThumbActive = new Color(1f, 1f, 1f, 0.5f);
        // つまみを掴んだ位置（つまみの上端から）
        private float _grab;
        // つまみで動かしている先。一覧はここへ少し遅れて追いつく（手のぶれで細かく揺れないように）
        private float? _dragTarget;
        // 追いつく速さの時定数（秒、推測で決めた値）
        private const float DragSmoothing = 0.1f;
        private float _scroll;
        private bool _stickArmed = true;
        // 同じ一覧を描き直すとき（選んだ行の印を付け直すとき）はスクロールの位置を残す
        private (CenterView View, ReviewSort Sort)? _shown;

        [Inject]
        public void Construct(ReviewModel model, IVRPlatformHelper vr)
        {
            _model = model;
            _vr = vr;
        }

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
            if (firstActivation)
            {
                _root = ReviewUi.Fill(ReviewUi.Rect(transform, "Review"));
                // 画面全体で指し棒を受ける（スティックを一覧に向けるため）
                var catcher = _root.gameObject.AddComponent<HMUI.ImageView>();
                catcher.material = BeatSaberMarkupLanguage.Utilities.ImageResources.NoGlowMat;
                catcher.sprite = BeatSaberMarkupLanguage.Utilities.ImageResources.WhitePixel;
                catcher.color = Color.clear;
                _pointer = _root.gameObject.AddComponent<PointerInside>();
            }
            if (addedToHierarchy)
            {
                _model.CenterChanged += Render;
                Render();
            }
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            if (removedFromHierarchy)
            {
                _model.CenterChanged -= Render;
            }
            base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
        }

        protected override void OnDestroy()
        {
            _lifetime.Cancel();
            if (_model != null)
            {
                _model.CenterChanged -= Render;
            }
            base.OnDestroy();
        }

        private Vector2 Size()
        {
            var size = _root.rect.size;
            // 置かれる前は大きさが 0 のことがある。ゲームの画面のおおよその大きさで組む
            return size.x > 1f && size.y > 1f ? size : new Vector2(150f, 80f);
        }

        private void Render()
        {
            if (_root == null || _model.Stats == null)
            {
                return;
            }
            ReviewUi.Clear(_root);
            _listContent = null;
            _listViewport = null;
            _scrollThumb = null;
            var size = Size();
            Plugin.Log.Info($"[review] center screen {size.x:0.#} x {size.y:0.#}");
            if (_model.View == CenterView.Cards)
            {
                _shown = null;
                RenderCards(size);
            }
            else
            {
                RenderList(size);
            }
        }

        private void Title(Vector2 size, string text)
        {
            var title = ReviewUi.Label(_root, text, 5f, ReviewUi.Fg, TextAlignmentOptions.Center);
            ReviewUi.PlaceText(title, Pad, TitleTop, size.x - 2 * Pad, TitleHeight);
        }

        private void RenderCards(Vector2 size)
        {
            Title(size, Lang.T("review.title"));
            var stats = _model.Stats;
            var top = TitleTop + TitleHeight + 1f;
            var width = size.x - 2 * Pad;
            if (stats.IsEmpty)
            {
                var empty = ReviewUi.Label(_root, Lang.T("review.empty"), 3.6f, ReviewUi.Muted, TextAlignmentOptions.Center);
                ReviewUi.PlaceText(empty, Pad, top, width, size.y - top - Pad);
                return;
            }
            // ゲームの画面は横長なので、上の段に曲と Mapper を左右に並べ、下の段に実力の推移を全幅で置く。
            // 行の高さは、2 段が画面の高さに収まるように決める（実力の推移は行 2.5 本ぶん）
            var available = size.y - top - Pad - CardGap - 2 * (HeadHeight + 2 * CardPad) - (CardRows - 1) * RowGap;
            var rowHeight = Mathf.Clamp(available / (CardRows + 2.5f), 5f, 8f);
            var half = (width - CardGap) / 2f;
            var rowsHeight = CardRows * rowHeight + (CardRows - 1) * RowGap;

            var songs = PlayStats.Sort(stats.Songs, ReviewSort.Plays).Take(CardRows).ToList();
            var height = Card(Pad, top, half, Lang.T("review.songs"), () => _model.Open(CenterView.Songs), body =>
            {
                var rowY = 0f;
                foreach (var song in songs)
                {
                    SongRow(body, rowY, body.rect.width, rowHeight, song, false);
                    rowY += rowHeight + RowGap;
                }
            }, rowsHeight);

            var mappers = PlayStats.Sort(stats.Mappers, ReviewSort.Plays).Take(CardRows).ToList();
            Card(Pad + half + CardGap, top, half, Lang.T("review.mappers"), () => _model.Open(CenterView.Mappers), body =>
            {
                var rowY = 0f;
                foreach (var mapper in mappers)
                {
                    MapperRow(body, rowY, body.rect.width, rowHeight, mapper, false);
                    rowY += rowHeight + RowGap;
                }
            }, rowsHeight);

            ProgressCard(top + height + CardGap, width, rowHeight * 2.5f, stats.Trend);
        }

        // カードを置き、その高さを返す。題を押すと open
        private float Card(float x, float y, float width, string title, Action open, Action<RectTransform> fill, float bodyHeight, string period = null)
        {
            var height = HeadHeight + bodyHeight + 2 * CardPad;
            var card = ReviewUi.Plate(_root, "Card", ReviewUi.Card, 2f);
            ReviewUi.Place(card.rectTransform, x, y, width, height);

            var head = ReviewUi.Rect(card.rectTransform, "Head");
            ReviewUi.Place(head, 0f, 0f, width, HeadHeight + CardPad);
            var name = ReviewUi.Label(head, title + (period == null ? "" : "  " + ReviewUi.Small(period, 75, ReviewUi.FaintHex)), 3.4f, ReviewUi.Fg);
            ReviewUi.Fill(name.rectTransform);
            name.rectTransform.offsetMin = new Vector2(CardPad + 0.5f, 0f);
            if (open != null)
            {
                var more = ReviewUi.Label(head, Lang.T("review.seeAll"), 2.8f, ReviewUi.Faint, TextAlignmentOptions.MidlineRight);
                ReviewUi.Fill(more.rectTransform);
                more.rectTransform.offsetMax = new Vector2(-CardPad - 0.5f, 0f);
                ReviewUi.Click(head, open, 2f, false);
            }

            var body = ReviewUi.Rect(card.rectTransform, "Body");
            ReviewUi.Place(body, CardPad, HeadHeight + CardPad, width - 2 * CardPad, bodyHeight);
            fill(body);
            return height;
        }

        // 実力の推移（今は精度だけ）。背景に日ごとの中央値の階段のグラフ、下に「前 → 今」
        private void ProgressCard(float y, float width, float bodyHeight, AccuracyTrend trend)
        {
            string period = null;
            if (trend != null)
            {
                period = Lang.T(trend.FromStart ? "review.periodStart" : "review.periodThreeMonths") + " · " + trend.Characteristic + " · " + Lang.T("review.plain");
            }
            Card(Pad, y, width, Lang.T("review.progress"), null, body =>
            {
                if (trend == null)
                {
                    var empty = ReviewUi.Label(body, Lang.T("review.empty"), 3f, ReviewUi.Muted, TextAlignmentOptions.Center);
                    ReviewUi.Fill(empty.rectTransform);
                    return;
                }
                var graph = ReviewUi.Picture(body, "Graph", TrendGraph(trend), Color.white);
                ReviewUi.Fill(graph.rectTransform);
                graph.rectTransform.offsetMin = new Vector2(-CardPad, -CardPad);
                graph.rectTransform.offsetMax = new Vector2(CardPad, 0f);

                var cap = ReviewUi.Label(body, Lang.T("review.clearAccuracy"), 2.6f, ReviewUi.Faint);
                ReviewUi.PlaceText(cap, 1f, body.rect.height * 0.25f, body.rect.width / 2f, 3f);
                var pair = ReviewUi.Label(body, Pair(trend.From * 100, trend.To * 100, "%"), 6f, ReviewUi.Fg, TextAlignmentOptions.BottomLeft);
                ReviewUi.PlaceText(pair, 1f, body.rect.height * 0.25f + 2.5f, body.rect.width / 2f, body.rect.height * 0.75f - 2.5f);
            }, bodyHeight, period);
        }

        // 「87.2 → 89.5 %」。数字は大きく、矢印と単位は小さく
        private static string Pair(double from, double to, string unit)
        {
            string N(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
            return $"{N(from)} {ReviewUi.Small("→", 55, ReviewUi.MutedHex)} {N(to)}{ReviewUi.Small(unit, 40, ReviewUi.MutedHex)}";
        }

        // 精度のグラフ。縦は見えている値の幅に合わせる（上下に少し余白）
        private static Sprite TrendGraph(AccuracyTrend trend)
        {
            const int width = 240;
            const int height = 48;
            var days = Math.Max(1, (trend.RangeEnd - trend.RangeStart).TotalDays);
            var values = new List<double?>();
            for (var x = 0; x < width; x++)
            {
                var day = trend.RangeStart.AddDays(Math.Floor(x / (double)(width - 1) * days));
                var value = trend.ValueAt(day);
                if (value == null && day >= trend.RangeStart && trend.Days.Count > 0 && trend.Days[0].Key < trend.RangeStart)
                {
                    value = trend.From;
                }
                values.Add(value);
            }
            var shown = values.Where(v => v != null).Select(v => v.Value).ToList();
            var lo = shown.Count > 0 ? shown.Min() : 0.0;
            var hi = shown.Count > 0 ? shown.Max() : 1.0;
            var margin = Math.Max(0.01, (hi - lo) * 0.25);
            lo -= margin;
            hi += margin;
            return ReviewUi.StepGraph(values.Select(v => v == null ? (float?)null : (float)((v.Value - lo) / (hi - lo)) * 0.8f).ToList(), height, 0.06f, 0.3f, false);
        }

        private void SongRow(RectTransform parent, float y, float width, float height, SongStats song, bool big)
        {
            var row = ReviewUi.Plate(parent, "Song", ReviewUi.Row, 1.5f);
            ReviewUi.Place(row.rectTransform, 0f, y, width, height);
            Heat(row.rectTransform, song.PlayedDays, big);
            var cover = ReviewUi.Plate(row.rectTransform, "Cover", ReviewUi.Cover, 0.8f);
            var coverSize = height - (big ? 1.6f : 1f);
            ReviewUi.Place(cover.rectTransform, 1f, (height - coverSize) / 2f, coverSize, coverSize);
            LoadCover(cover, song.Hash);
            var mapper = string.Join(", ", song.Mappers.Select(m => m.Name));
            var name = ReviewUi.Label(row.rectTransform, Escape(ReviewModel.SongName(song)) + (mapper.Length > 0 ? ReviewUi.Small(" · " + Escape(mapper), 80, ReviewUi.MutedHex) : ""), big ? 3.4f : 3f, ReviewUi.Fg);
            ReviewUi.PlaceText(name, coverSize + 2.5f, 0f, width - coverSize - 2.5f - CountsWidth(big), height);
            Counts(row.rectTransform, width, height, song.PlayCount, song.PracticeCount, song.ModifiedCount, big);
            Selectable(row, Selection.OfSong(song.Hash));
        }

        private void MapperRow(RectTransform parent, float y, float width, float height, MapperStats mapper, bool big)
        {
            var row = ReviewUi.Plate(parent, "Mapper", ReviewUi.Row, 1.5f);
            ReviewUi.Place(row.rectTransform, 0f, y, width, height);
            Heat(row.rectTransform, mapper.PlayedDays, big);
            var size = height - (big ? 1.6f : 1f);
            Avatar(row.rectTransform, 1f, (height - size) / 2f, size, mapper.Mapper);
            var name = ReviewUi.Label(row.rectTransform, Escape(mapper.Name), big ? 3.4f : 3f, ReviewUi.Fg);
            ReviewUi.PlaceText(name, size + 2.5f, 0f, width - size - 2.5f - CountsWidth(big), height);
            Counts(row.rectTransform, width, height, mapper.PlayCount, mapper.PracticeCount, mapper.ModifiedCount, big);
            Selectable(row, Selection.OfMapper(mapper.Key));
        }

        private void Selectable(HMUI.ImageView row, Selection selection)
        {
            if (selection.Equals(_model.Selected))
            {
                var line = ReviewUi.Plate(row.rectTransform, "Selected", ReviewUi.Muted);
                ReviewUi.Fill(line.rectTransform);
                PanelLook.ShapeOutline(line, 1.5f, 0.25f);
            }
            ReviewUi.Click(row.rectTransform, () => _model.Choose(selection));
        }

        // 一覧の行の右の数の列の幅
        private const float CountColumn = 13f;
        private const int CountColumns = 3;

        private static float CountsWidth(bool big) => big ? CountColumn * CountColumns + 1f : 12f;

        // 回数。一覧の行では、右から練習・回数・修飾つきの列に、数を大きく、何の数かを小さく並べる。0 の列は詰めずに空ける
        private static void Counts(RectTransform row, float width, float height, int plays, int practice, int modified, bool big)
        {
            if (!big)
            {
                var label = ReviewUi.Label(row, Lang.T("review.rowPlays", new { count = plays }), 2.8f, ReviewUi.Muted, TextAlignmentOptions.MidlineRight);
                ReviewUi.PlaceText(label, width - 13f, 0f, 12f, height);
                return;
            }
            var columns = new[] { (practice, "review.colPractice", ReviewUi.Muted), (plays, "review.colPlays", ReviewUi.Fg), (modified, "review.colModified", ReviewUi.Muted) };
            for (var i = 0; i < columns.Length; i++)
            {
                var (count, key, color) = columns[i];
                if (count == 0)
                {
                    continue;
                }
                var text = count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + ReviewUi.Small(Lang.T(key), 55, ReviewUi.FaintHex);
                var label = ReviewUi.Label(row, text, 4.2f, color, TextAlignmentOptions.MidlineRight);
                ReviewUi.PlaceText(label, width - 1f - CountColumn * (i + 1), 0f, CountColumn - 1f, height);
            }
        }

        // 行の背景のうっすらした濃淡。カードでは週ごと、一覧では日ごとの升
        private void Heat(RectTransform row, IReadOnlyCollection<DateTime> days, bool big)
        {
            var today = _model.Stats.Today;
            var sprite = big ? ReviewUi.DayHeat(PlayHeat.ByDay(days, today), 0.22f, 0f, true) : ReviewUi.WeekHeat(PlayHeat.ByWeek(days, today), 0.16f);
            var heat = ReviewUi.Picture(row, "Heat", sprite, Color.white);
            ReviewUi.Fill(heat.rectTransform);
        }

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

        private void Avatar(RectTransform parent, float x, float y, float size, MapperRef mapper)
        {
            var circle = ReviewUi.Plate(parent, "Avatar", ReviewUi.Cover, size / 2f);
            ReviewUi.Place(circle.rectTransform, x, y, size, size);
            var initial = ReviewUi.Label(circle.rectTransform, Escape(Initial(mapper.Name)), size * 0.5f, ReviewUi.Muted, TextAlignmentOptions.Center);
            ReviewUi.Fill(initial.rectTransform);
            LoadAvatar(circle, initial, mapper);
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

        public static string Initial(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "?";
            }
            var info = new StringInfo(name.Trim());
            return info.SubstringByTextElements(0, 1).ToUpperInvariant();
        }

        // TextMeshPro の書式として読まれないようにする
        public static string Escape(string text) => (text ?? "").Replace("<", "<​");

        private void RenderList(Vector2 size)
        {
            var songs = _model.View == CenterView.Songs;
            var width = size.x - 2 * Pad;

            // 上の帯: 左に「‹ 振り返り」（カードへ戻るだけ）、真ん中に一覧の名前
            var back = ReviewUi.Rect(_root, "Up");
            ReviewUi.Place(back, Pad, TitleTop, 30f, TitleHeight);
            var backText = ReviewUi.Label(back, Lang.T("review.up"), 3f, ReviewUi.Muted);
            ReviewUi.Fill(backText.rectTransform, 1f);
            ReviewUi.Click(back, () => _model.Open(CenterView.Cards));
            var title = ReviewUi.Label(_root, Lang.T(songs ? "review.songs" : "review.mappers"), 4f, ReviewUi.Fg, TextAlignmentOptions.Center);
            ReviewUi.PlaceText(title, Pad + 30f, TitleTop, width - 60f, TitleHeight);

            // 並べ替え
            var sorts = (ReviewSort[])Enum.GetValues(typeof(ReviewSort));
            var x = Pad;
            var y = TitleTop + TitleHeight + 1f;
            foreach (var sort in sorts)
            {
                var text = SortName(sort);
                var label = ReviewUi.Label(_root, text, 2.8f, sort == _model.Sort ? ReviewUi.Fg : ReviewUi.Muted, TextAlignmentOptions.Center);
                var w = label.GetPreferredValues(text).x + 4f;
                var tab = ReviewUi.Rect(_root, "Sort");
                ReviewUi.Place(tab, x, y, w, SortBarHeight);
                label.rectTransform.SetParent(tab, false);
                ReviewUi.Fill(label.rectTransform);
                if (sort == _model.Sort)
                {
                    var line = ReviewUi.Plate(tab, "On", ReviewUi.Muted);
                    ReviewUi.Fill(line.rectTransform);
                    PanelLook.ShapeOutline(line, 1.2f, 0.25f);
                }
                var chosen = sort;
                ReviewUi.Click(tab, () => _model.SortBy(chosen), 1.2f);
                x += w + 1f;
            }

            // 一覧（見える欄の外は切る）
            var top = y + SortBarHeight + 1.5f;
            var listBack = ReviewUi.Plate(_root, "ListBack", ReviewUi.Card, 2f);
            ReviewUi.Place(listBack.rectTransform, Pad - CardPad, top - CardPad, width + 2 * CardPad, size.y - top - Pad + 2 * CardPad);
            _listViewport = ReviewUi.Rect(_root, "Viewport");
            ReviewUi.Place(_listViewport, Pad, top, width, size.y - top - Pad);
            _listViewport.gameObject.AddComponent<UnityEngine.UI.RectMask2D>();
            _listContent = ReviewUi.Rect(_listViewport, "Content");
            var rowWidth = width - 2.5f;
            var rows = 0;
            if (songs)
            {
                foreach (var song in PlayStats.Sort(_model.Stats.Songs, _model.Sort))
                {
                    SongRow(_listContent, rows++ * (ListRowHeight + RowGap), rowWidth, ListRowHeight, song, true);
                }
            }
            else
            {
                foreach (var mapper in PlayStats.Sort(_model.Stats.Mappers, _model.Sort))
                {
                    MapperRow(_listContent, rows++ * (ListRowHeight + RowGap), rowWidth, ListRowHeight, mapper, true);
                }
            }
            var contentHeight = Math.Max(0f, rows * (ListRowHeight + RowGap) - RowGap);
            ReviewUi.Place(_listContent, 0f, 0f, rowWidth, contentHeight);

            // スクロールの位置の印（右端の細い帯）
            var viewHeight = _listViewport.rect.height > 0f ? _listViewport.rect.height : size.y - top - Pad;
            if (contentHeight > viewHeight)
            {
                var thumb = ReviewUi.Plate(_root, "Thumb", ThumbIdle);
                _scrollThumb = thumb.rectTransform;
                // 掴む場所は、つまみの通る右端の帯（行の右の隙間）全体。つまみの外を押したら、そこへつまみの真ん中を寄せて掴む
                var track = ReviewUi.Plate(_root, "Track", Color.clear);
                track.raycastTarget = true;
                ReviewUi.Place(track.rectTransform, Pad + rowWidth, top, width - rowWidth, viewHeight);
                var drag = track.gameObject.AddComponent<Draggable>();
                drag.Pressed = GrabThumb;
                drag.Dragged = DragThumb;
                drag.Highlight = on => thumb.color = on ? ThumbActive : ThumbIdle;
            }
            if (_shown != (_model.View, _model.Sort))
            {
                _scroll = 0f;
                _dragTarget = null;
            }
            _shown = (_model.View, _model.Sort);
            ApplyScroll();
        }

        private static string SortName(ReviewSort sort)
        {
            switch (sort)
            {
                case ReviewSort.Days:
                    return Lang.T("review.sort.days");
                case ReviewSort.Met:
                    return Lang.T("review.sort.met");
                case ReviewSort.Last:
                    return Lang.T("review.sort.last");
                default:
                    return Lang.T("review.sort.plays");
            }
        }

        // つまみの長さと、通り道の中での上端の位置
        private (float View, float Length, float Offset) ThumbPlace()
        {
            var max = MaxScroll();
            var view = _listViewport.rect.height;
            var content = _listContent.sizeDelta.y;
            var length = Math.Max(4f, view * view / Math.Max(content, view));
            var offset = max > 0f ? (_scroll / max) * (view - length) : 0f;
            return (view, length, offset);
        }

        private void GrabThumb(float y)
        {
            if (_listContent == null || _listViewport == null)
            {
                return;
            }
            var (_, length, offset) = ThumbPlace();
            _grab = y >= offset && y <= offset + length ? y - offset : length / 2f;
            DragThumb(y);
        }

        private void DragThumb(float y)
        {
            if (_listContent == null || _listViewport == null)
            {
                return;
            }
            var (view, length, _) = ThumbPlace();
            var travel = view - length;
            _dragTarget = travel > 0f ? Mathf.Clamp01((y - _grab) / travel) * MaxScroll() : 0f;
        }

        private float MaxScroll()
        {
            if (_listContent == null || _listViewport == null)
            {
                return 0f;
            }
            return Math.Max(0f, _listContent.sizeDelta.y - _listViewport.rect.height);
        }

        private void ApplyScroll()
        {
            if (_listContent == null)
            {
                return;
            }
            var max = MaxScroll();
            _scroll = Mathf.Clamp(_scroll, 0f, max);
            _listContent.anchoredPosition = new Vector2(0f, _scroll);
            if (_scrollThumb != null && _listViewport != null)
            {
                var (_, length, offset) = ThumbPlace();
                var viewTop = -_listViewport.anchoredPosition.y;
                ReviewUi.Place(_scrollThumb, _listViewport.anchoredPosition.x + _listViewport.rect.width - ThumbWidth - 0.2f, viewTop + offset, ThumbWidth, length);
            }
        }

        private void Update()
        {
            if (_dragTarget != null && _listContent != null)
            {
                var target = _dragTarget.Value;
                _scroll = Mathf.Lerp(_scroll, target, 1f - Mathf.Exp(-Time.deltaTime / DragSmoothing));
                if (Math.Abs(_scroll - target) < 0.01f)
                {
                    _scroll = target;
                    _dragTarget = null;
                }
                ApplyScroll();
                return;
            }
            if (_listContent == null || _pointer == null || !_pointer.Inside || _vr == null || !_vr.hasInputFocus)
            {
                _stickArmed = true;
                return;
            }
            var stick = _vr.GetAnyJoystickMaxAxis();
            if (Math.Abs(stick.y) > StickDeadZone)
            {
                var speed = (Math.Abs(stick.y) - StickDeadZone) / (1f - StickDeadZone) * ScrollSpeed;
                _scroll -= Math.Sign(stick.y) * speed * Time.deltaTime;
                ApplyScroll();
            }
            if (_stickArmed && Math.Abs(stick.x) > StickStep && Math.Abs(stick.x) > Math.Abs(stick.y))
            {
                _stickArmed = false;
                _model.StepSort(Math.Sign(stick.x));
            }
            else if (Math.Abs(stick.x) < StickRelease)
            {
                _stickArmed = true;
            }
        }
    }
}
