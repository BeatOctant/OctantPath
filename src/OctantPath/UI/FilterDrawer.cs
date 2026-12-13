using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using OctantPath.Core.Presets;
using Newtonsoft.Json.Linq;

namespace OctantPath.UI
{
    // 浮かぶ板の引き出しの中身: 絞り込みの行。項目は OctantCompass の一覧（GET /v1/presets の filters）から作り、
    // 一覧にない項目は出さない。行の組み方は FilterRules.DrawerRows（値が 3 つまでの項目は 2 つで 1 行）。
    // 各項目は名前と、値を切り替える 1 つの枠（中が値ごとに区切られ、選んでいる値だけが灯る。つながった形にして、どれが 1 組か分かるようにする）。
    // 押した値を設定に書くのは持ち主（RecommendationTab）。
    // 並びは手で置く（BSML の横並びを入れ子にすると、ゲームの中で幅が崩れる）
    internal sealed class FilterDrawer
    {
        // 行の高さ、行どうしの隙間、1 行に 2 つ並べるときの間、名前と枠の間、枠の高さ、区切りの中の文字の左右の余白、枠の角（UI の単位）
        public const float RowHeight = 5f;
        public const float RowGap = 0.6f;
        private const float CellGap = 2f;
        private const float LabelGap = 1f;
        private const float SwitchHeight = 4f;
        private const float SegmentPad = 1.2f;
        // 効かない比べ方の切り替えの濃さ
        private const float MatchFade = 0.35f;
        public const float Corner = 1f;
        private const float LabelFont = 2.25f;
        private const float SegmentFont = 2.2f;
        // 区切りの線の太さ
        private const float DividerWidth = 0.15f;
        // 名前に使ってよい幅の上限（項目の幅に対する割合）。枠が入りきらないときは、名前を先に詰める
        private const float LabelShareMax = 0.4f;

        private static readonly UnityEngine.Color LabelColor = new UnityEngine.Color32(0xBB, 0xBB, 0xBB, 0xFF);
        private static readonly UnityEngine.Color DividerColor = new UnityEngine.Color(1f, 1f, 1f, 0.12f);

        private readonly Action<FilterItem, JToken> _click;
        private readonly List<Switch> _switches = new List<Switch>();
        private List<string> _keys;

        public FilterDrawer(Action<FilterItem, JToken> click)
        {
            _click = click;
        }

        // 作った行の数（引き出しの高さを決める）
        public int Rows { get; private set; }

        // 行の並びの高さ
        public float Height => Rows == 0 ? 0f : Rows * RowHeight + (Rows - 1) * RowGap;

        // 一覧から行を作り直す。項目（id・名前・値）が前と同じなら作り直さない。作り直したら true
        public bool Build(UnityEngine.GameObject container, float width, IList<FilterItem> listed)
        {
            var rows = FilterRules.DrawerRows(listed);
            var keys = rows.SelectMany(r => r.Select(Key)).Append($"width={width}").ToList();
            if (_keys != null && _keys.SequenceEqual(keys))
            {
                return false;
            }
            _keys = keys;
            foreach (UnityEngine.Transform child in container.transform)
            {
                // Destroy はフレームの終わりに効くので、先に並びから外す
                child.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(child.gameObject);
            }
            container.transform.DetachChildren();
            _switches.Clear();
            Rows = 0;
            // 名前の幅は、同じ置き方（1 行に 1 つか 2 つか、左か右か）の項目どうしでそろえ、ボタンの始まりを縦にそろえる
            var placed = new List<(Switch Made, float X, float Width, int Group)>();
            foreach (var row in rows)
            {
                var rowObject = MakeRow(container, width);
                var cellWidth = row.Count == 1 ? width : (width - CellGap) / 2f;
                for (var i = 0; i < row.Count; i++)
                {
                    var made = new Switch(row[i], _click);
                    if (made.Create(rowObject))
                    {
                        _switches.Add(made);
                        placed.Add((made, i * (cellWidth + CellGap), cellWidth, row.Count == 1 ? 0 : 1 + i));
                    }
                }
                Rows++;
            }
            var labelWidths = placed.GroupBy(p => p.Group).ToDictionary(g => g.Key, g => g.Max(p => p.Made.LabelWidth));
            foreach (var p in placed)
            {
                p.Made.Layout(p.X, p.Width, labelWidths[p.Group]);
            }
            return true;
        }

        // 名前・選択肢が変わったら作り直す（一覧が同じ並びのまま項目だけ変わることがある）
        private static string Key(FilterItem item) =>
            $"{item.Id}|{item.Type}|{item.Label}|{string.Join(",", item.Modes ?? new List<string>())}|{string.Join(",", item.Choices ?? new List<string>())}|{string.Join(",", item.Ops ?? new List<string>())}";

        // 行: 並び（縦）の中では高さだけを持つ入れ物。中のものは手で置く
        private static UnityEngine.GameObject MakeRow(UnityEngine.GameObject container, float width)
        {
            var row = new UnityEngine.GameObject("OctantPathDrawerRow", typeof(UnityEngine.RectTransform), typeof(UnityEngine.UI.LayoutElement));
            row.layer = container.layer;
            row.transform.SetParent(container.transform, false);
            var layout = row.GetComponent<UnityEngine.UI.LayoutElement>();
            layout.preferredWidth = width;
            layout.preferredHeight = RowHeight;
            layout.flexibleWidth = 0f;
            return row;
        }

        // 今の設定の値に合わせて、選んでいる値の区切りを灯す
        public void Paint(IDictionary<string, JToken> chosen, UnityEngine.Color frame, UnityEngine.Color chosenFill, UnityEngine.Color text, UnityEngine.Color chosenText)
        {
            foreach (var made in _switches)
            {
                made.Paint(chosen, frame, chosenFill, text, chosenText);
            }
        }

        // 包んだ bg を行いっぱいに広げる（中のものの位置は行の左端から測る）
        private static void Stretch(UnityEngine.Transform wrapper)
        {
            var rect = wrapper as UnityEngine.RectTransform;
            if (rect == null)
            {
                return;
            }
            rect.anchorMin = UnityEngine.Vector2.zero;
            rect.anchorMax = UnityEngine.Vector2.one;
            rect.pivot = new UnityEngine.Vector2(0.5f, 0.5f);
            rect.sizeDelta = UnityEngine.Vector2.zero;
            rect.anchoredPosition = UnityEngine.Vector2.zero;
        }

        // 左寄せで、縦は行の真ん中に置く
        internal static void Place(UnityEngine.Component target, float x, float width, float height)
        {
            var layout = target.GetComponent<UnityEngine.UI.LayoutElement>() ?? target.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            layout.ignoreLayout = true;
            var rect = (UnityEngine.RectTransform)target.transform;
            rect.anchorMin = rect.anchorMax = new UnityEngine.Vector2(0f, 0.5f);
            rect.pivot = new UnityEngine.Vector2(0f, 0.5f);
            rect.sizeDelta = new UnityEngine.Vector2(width, height);
            rect.anchoredPosition = new UnityEngine.Vector2(x, 0f);
        }

        // 1 つの項目: 名前と、値を切り替える 1 つの枠
        private sealed class Switch
        {
            private readonly FilterItem _item;
            private readonly Action<FilterItem, JToken> _click;
            private readonly List<Segment> _segments = new List<Segment>();
            // values の行の名前の後の、比べ方の切り替え（どれか｜すべて。FilterRules.MatchOptions）。別の枠に入れる
            private readonly List<Segment> _matches = new List<Segment>();
            private HMUI.ImageView _frame;
            private HMUI.ImageView _matchFrame;

            public Switch(FilterItem item, Action<FilterItem, JToken> click)
            {
                _item = item;
                _click = click;
            }

            private TMPro.TextMeshProUGUI _label;

            // 名前の文字の幅に間を足したもの（Create の後）
            public float LabelWidth => _label.GetPreferredValues(_label.text).x + LabelGap;

            public bool Create(UnityEngine.GameObject row)
            {
                var options = FilterRules.Options(_item);
                if (options.Count == 0)
                {
                    return false;
                }
                // BSML は 1 つの根しか読めないので、行いっぱいに広がる bg（地も押せる範囲も持たない）で包む
                var parts = new Parts();
                BeatSaberMarkupLanguage.BSMLParser.Instance.Parse(
                    "<bg>" +
                    $"<text id='label' text='' font-size='{Core.UI.Popup.F(LabelFont)}' align='Left' word-wrapping='false' overflow-mode='Ellipsis'/>" +
                    "<image id='frame' src='#RoundRect10'/>" +
                    "</bg>", row, parts);
                if (parts.Label == null || parts.Frame == null)
                {
                    return false;
                }
                Stretch(parts.Label.transform.parent);
                parts.Label.text = _item.Label ?? _item.Id;
                parts.Label.color = LabelColor;
                parts.Label.raycastTarget = false;
                parts.Label.alignment = TMPro.TextAlignmentOptions.CaplineLeft;
                _label = parts.Label;
                _frame = parts.Frame;
                _frame.raycastTarget = false;
                foreach (var (value, label) in options)
                {
                    var segment = new Segment(_item, value, _click);
                    if (segment.Create(row, label))
                    {
                        _segments.Add(segment);
                    }
                }
                if (_segments.Count == 0)
                {
                    return false;
                }
                var matchOptions = FilterRules.MatchOptions(_item);
                if (matchOptions.Count > 0)
                {
                    var matchParts = new Parts();
                    BeatSaberMarkupLanguage.BSMLParser.Instance.Parse("<bg><image id='frame' src='#RoundRect10'/></bg>", row, matchParts);
                    if (matchParts.Frame != null)
                    {
                        Stretch(matchParts.Frame.transform.parent);
                        _matchFrame = matchParts.Frame;
                        _matchFrame.raycastTarget = false;
                        foreach (var (value, label) in matchOptions)
                        {
                            var segment = new Segment(_item, value, _click);
                            if (segment.Create(row, label))
                            {
                                _matches.Add(segment);
                            }
                        }
                    }
                }
                return true;
            }

            // 幅: 名前は labelWidth（そろえた幅、上限あり）、区切りは文字の幅に余白。入りきらなければ名前を先に詰め、それでも入らなければ区切りを同じ割合で詰める
            public void Layout(float x, float width, float labelWidth)
            {
                var widths = _segments.Select(s => s.TextWidth() + 2f * SegmentPad).ToList();
                var matchWidths = _matches.Select(s => s.TextWidth() + 2f * SegmentPad).ToList();
                var matchGap = _matches.Count > 0 ? CellGap : 0f;
                var needed = widths.Sum() + matchGap + matchWidths.Sum();
                labelWidth = UnityEngine.Mathf.Min(labelWidth, UnityEngine.Mathf.Max(width * LabelShareMax, width - needed));
                var room = width - labelWidth;
                if (needed > room)
                {
                    var shrink = UnityEngine.Mathf.Max(0f, room - matchGap) / (needed - matchGap);
                    Plugin.Log.Debug($"[drawer] the switch of {_item.Id} is narrowed to {shrink:0.##}");
                    widths = widths.Select(w => w * shrink).ToList();
                    matchWidths = matchWidths.Select(w => w * shrink).ToList();
                }
                Place(_label, x, labelWidth - LabelGap, RowHeight);
                var left = x + labelWidth;
                // 比べ方の切り替えは名前のすぐ後に置き、「Any of ScoreSaber, BeatLeader」と読めるようにする
                if (_matchFrame != null)
                {
                    Place(_matchFrame, left, matchWidths.Sum(), SwitchHeight);
                    PanelLook.ShapeCorners(_matchFrame, Corner, true, true, true, true);
                    for (var i = 0; i < _matches.Count; i++)
                    {
                        _matches[i].Place(left, matchWidths[i], i == 0, i == _matches.Count - 1, i > 0);
                        left += matchWidths[i];
                    }
                    left += matchGap;
                }
                Place(_frame, left, widths.Sum(), SwitchHeight);
                PanelLook.ShapeCorners(_frame, Corner, true, true, true, true);
                for (var i = 0; i < _segments.Count; i++)
                {
                    _segments[i].Place(left, widths[i], i == 0, i == _segments.Count - 1, i > 0);
                    left += widths[i];
                }
            }

            public void Paint(IDictionary<string, JToken> chosen, UnityEngine.Color frame, UnityEngine.Color chosenFill, UnityEngine.Color text, UnityEngine.Color chosenText)
            {
                if (_frame != null)
                {
                    _frame.color = frame;
                }
                if (_matchFrame != null)
                {
                    _matchFrame.color = frame;
                }
                PaintSegments(_segments, chosen, chosenFill, text, chosenText);
                if (FilterRules.MatchActive(chosen, _item))
                {
                    PaintSegments(_matches, chosen, chosenFill, text, chosenText);
                }
                else
                {
                    // 何も選んでいないあいだ、比べ方の切り替えは効かないので、どちらも灯さずに薄く出す
                    PaintSegments(_matches, chosen, Faded(chosenFill), Faded(text), Faded(chosenText), lit: false);
                }
            }

            private static UnityEngine.Color Faded(UnityEngine.Color color) => new UnityEngine.Color(color.r, color.g, color.b, color.a * MatchFade);

                        private void PaintSegments(List<Segment> segments, IDictionary<string, JToken> chosen, UnityEngine.Color chosenFill, UnityEngine.Color text, UnityEngine.Color chosenText, bool lit = true)
            {
                var on = segments.Select(s => lit && FilterRules.IsChosen(chosen, _item, s.Value)).ToList();
                for (var i = 0; i < segments.Count; i++)
                {
                    // 灯っている区切りの両脇の線は消す（灯った地と線が重なって見えないように）
                    var divider = i > 0 && !on[i] && !on[i - 1];
                    segments[i].Paint(on[i], divider, chosenFill, text, chosenText);
                }
            }

            private sealed class Parts
            {
                [UIComponent("label")]
                public TMPro.TextMeshProUGUI Label;

                [UIComponent("frame")]
                public HMUI.ImageView Frame;
            }
        }

        // 枠の中の 1 つの値: 灯ったときの地、左の区切りの線、押せる文字
        private sealed class Segment
        {
            private readonly FilterItem _item;
            private readonly Action<FilterItem, JToken> _click;

            [UIComponent("fill")]
            private HMUI.ImageView _fill;

            [UIComponent("divider")]
            private HMUI.ImageView _divider;

            [UIComponent("text")]
            private ClickableText _text;

            public Segment(FilterItem item, JToken value, Action<FilterItem, JToken> click)
            {
                _item = item;
                Value = value;
                _click = click;
            }

            public JToken Value { get; }

            public bool Create(UnityEngine.GameObject row, string label)
            {
                BeatSaberMarkupLanguage.BSMLParser.Instance.Parse(
                    "<bg>" +
                    "<image id='fill' src='#RoundRect10'/>" +
                    "<image id='divider' src='#RoundRect10'/>" +
                    $"<clickable-text id='text' text='' on-click='click' font-size='{Core.UI.Popup.F(SegmentFont)}' align='Center' word-wrapping='false' overflow-mode='Ellipsis'/>" +
                    "</bg>",
                    row, this);
                if (_fill == null || _divider == null || _text == null)
                {
                    return false;
                }
                Stretch(_fill.transform.parent);
                _text.text = label;
                // Center は行の箱（下の伸びも含む）の真ん中に置くので、字が上に寄って見える。大文字の真ん中を枠の真ん中にそろえる
                _text.alignment = TMPro.TextAlignmentOptions.Capline;
                _fill.raycastTarget = false;
                _divider.raycastTarget = false;
                _divider.sprite = DraftCell.SquareSprite();
                _divider.type = UnityEngine.UI.Image.Type.Simple;
                _divider.color = DividerColor;
                return true;
            }

            public float TextWidth() => _text.GetPreferredValues(_text.text).x;

            public void Place(float x, float width, bool first, bool last, bool divider)
            {
                Place(_fill, x, width, SwitchHeight);
                // 灯った地は枠の内側の形: 枠の端に当たる側だけ丸める
                PanelLook.ShapeCorners(_fill, Corner, first, last, first, last);
                Place(_divider, x - DividerWidth / 2f, DividerWidth, SwitchHeight * 0.6f);
                _divider.gameObject.SetActive(divider);
                Place(_text, x, width, SwitchHeight);
            }

            private static void Place(UnityEngine.Component target, float x, float width, float height) => FilterDrawer.Place(target, x, width, height);

            public void Paint(bool on, bool divider, UnityEngine.Color chosenFill, UnityEngine.Color text, UnityEngine.Color chosenText)
            {
                _fill.color = chosenFill;
                _fill.gameObject.SetActive(on);
                _divider.gameObject.SetActive(divider);
                _text.DefaultColor = on ? chosenText : text;
                _text.HighlightColor = UnityEngine.Color.Lerp(_text.DefaultColor, UnityEngine.Color.white, 0.5f);
                _text.color = _text.DefaultColor;
            }

            [UIAction("click")]
            private void Click() => _click(_item, Value?.DeepClone());
        }
    }
}
