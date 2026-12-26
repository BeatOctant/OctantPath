using System;
using System.Collections.Generic;
using System.Linq;
using OctantPath.Core.Recommendations;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using HMUI;
using OctantPath.Core.Languages;

namespace OctantPath.UI
{
    // 結果画面の上に浮かぶ小さな板。遊んだ譜面を起点にしたおすすめを数曲だけ出す。題の行は「次のおすすめ（手札） ▾」で、「次のおすすめ」を押すと同じ手札で入れ替え、
    // 「（手札） ▾」を押すと手札の一覧が開き、押した手札に替える。右端の絞り込みの絵（filter.png。入は青い絵と下端の点、切は灰色の絵）で、曲選択の板の絞り込みを効かせるかを替える。
    // 行を押すと試聴だけを流し、行の ▶ でそれを次の曲にする（押しただけで曲選択へ移ると、聞いてから決められなかった）。
    // 曲は 1 列に 3 曲か、2 列に 6 曲（設定の upNextCount）。2 列のときは板を横に広げ、左から右へ、上の段から並べる（1 2 / 3 4 / 5 6）。
    // 結果画面が出ている間だけ出す。行は下見の小窓と同じ（DraftCell。外す・入れ替え・取得は出さない）。
    // 選んだ曲を取っている間は、下見の「作成」と同じ帯で進み具合を出す。
    // Continue を押すところだけはゲームの公開のメソッドでは届かず、結果画面の非公開のボタン（_continueButton）を reflection で押す（PressContinue）。
    // 見つからなければ押すのは人に任せるので、ゲームの版が変わっても壊れはしない
    internal sealed class ResultsPanel : NotifiableBase
    {
        // 板の寸法は中身から決める（余った高さが下に空かないように）。行は下見より高くして、カバーと次の行の間を空ける。
        // 説明の文は 1 行分の高さで上に揃える（折り返したときは下の余白にはみ出す）。上の余白は下より少し広くして、題が板の縁に寄らないようにする
        // 余白（pad-*）は BSML が整数でしか読めない。小数を渡すと板の中身が丸ごと読めない
        private const int Pad = 2;
        private const int PadTop = 3;
        private const int PadBottom = 2;
        private const float Gap = 0.5f;
        // 1 列のときの列の幅と、2 列のときの 1 列の幅（2 列で 1 列と同じ幅にすると、板が横に広すぎた）
        private const float ColumnWidth = 80f;
        private const float WideColumnWidth = 60f;
        // 2 列のときの列の間
        private const float ColumnGap = 2f;
        private const float TitleHeight = 5f;
        private const float CellSize = 9f;
        private const int VisibleCells = 3;
        private const float ListHeight = VisibleCells * CellSize;
        // 今の曲の行（曲名とお気に入り・Good・Bad）の高さ
        private const float PlayedHeight = 5f;
        // 曲名の枠の幅。左は行のカバーの左端まで空け、右にお気に入り・Good・Bad の絵（絞り込みの絵と同じ幅）を並べて、Bad の絵の中心を右の列の ▶ にそろえる
        private static float PlayedTextWidth(float inner) => inner - DraftCell.CoverLeft - 3 * FilterWidth - FilterRightPad;
        private const float FilterWidth = 7.4f;
        // 絞り込みの絵の中心を、下の行の ▶ の中心（行の右端から 3.25 + 5.5 / 2。DraftCell）にそろえる右の空き
        private const float FilterRightPad = 3.25f + 5.5f / 2f - FilterWidth / 2f;
        private const float SideWidth = FilterWidth + FilterRightPad;

        // 手札の一覧の幅と 1 行の高さ、縁から行までの空き
        private const float HandsWidth = 36f;
        private const float HandRowHeight = 5f;
        private const float HandsPad = 1f;

        private static float InnerWidthFor(int columns) => columns == 1 ? ColumnWidth : columns * WideColumnWidth + (columns - 1) * ColumnGap;

        private static UnityEngine.Vector2 PanelSizeFor(int columns) => new UnityEngine.Vector2(InnerWidthFor(columns) + 2 * Pad,
            PadTop + PadBottom + TitleHeight + ListHeight + PlayedHeight + Core.UI.Popups.ProgressHeight + 3 * Gap);

        // 題の行の押せる場所の横の余白。文字だけでなく、文字の幅にこれを足した枠全体で押下を受ける
        private const float AreaPad = 3f;

        // 「（手札）」の後ろの山形の絵とその間（HandArea の spacing と絵の幅）。中央にそろえるのは文字だけなので、
        // 「次のおすすめ」の前にも同じ幅を空けて、山形の絵を数えずに「次のおすすめ（手札）」を板の中央に置く
        private const float MarkSpacing = 0.5f;
        private static float MarkSide => MarkSpacing + TitleHeight;

        // 「次のおすすめ」と「（手札） ▾」。どちらも文字の幅に合わせた枠で、2 つ並べて板の中央に置く（手札の名前の長さで位置が動く）。
        // 押下は枠全体で受ける（透明な押せる絵を敷き、文字と絵は押下を受けない）。指し棒を当てると枠がうっすら明るくなる。
        // 外側（「次のおすすめ」の左、「▾」の右）に AreaPad の余白を取って押しやすくし、2 つの間は詰める
        private static string TitleArea() =>
            "<stack preferred-height='" + Core.UI.Popup.F(TitleHeight) + "'>" +
            "<clickable-image id='title-area' on-click='title-click' hover-hint='~title-hint' default-color='" + AreaColor + "' highlight-color='" + AreaHighlight + "'/>" +
            "<horizontal child-control-width='true' child-expand-width='false' child-align='MiddleRight' pad-left='" + Core.UI.Popup.F(AreaPad) + "' pad-right='0'>" +
            "<text id='title-text' text='~title-text' font-size='3' align='Right' word-wrapping='false'/>" +
            "</horizontal>" +
            "</stack>";

        // 「（手札） ▾」。手札の名前のすぐ右に山形の絵（back.png を下向きに回す）
        private static string HandArea() =>
            "<stack id='hand-box' preferred-height='" + Core.UI.Popup.F(TitleHeight) + "'>" +
            "<clickable-image id='hand-area' on-click='hand-click' hover-hint='~hand-hint' default-color='" + AreaColor + "' highlight-color='" + AreaHighlight + "'/>" +
            "<horizontal child-control-width='true' child-expand-width='false' child-align='MiddleLeft' spacing='" + Core.UI.Popup.F(MarkSpacing) + "' pad-left='1' pad-right='" + Core.UI.Popup.F(AreaPad) + "'>" +
            "<text id='hand-text' text='~hand-text' font-size='3' align='Left' word-wrapping='false'/>" +
            "<image id='hand-mark' src='OctantPath.Icons.back.png' preserve-aspect='true' preferred-width='" + Core.UI.Popup.F(TitleHeight) + "' preferred-height='" + Core.UI.Popup.F(TitleHeight) + "'/>" +
            "</horizontal>" +
            "</stack>";

        // 押せる絵の色。ふだんはほぼ透明（透明そのものだと押下を受けないことがあるので、わずかに色を残す）、指し棒を当てるとうっすら明るい
        private const string AreaColor = "#FFFFFF03";
        private const string AreaHighlight = "#FFFFFF1A";

        // 手札の一覧の地の色（下の行が透けないように、ほぼ不透明）
        private const string HandsColor = "#1E1E1EF5";

        private static string List(string id, string contents, float width) =>
            "<custom-list id='" + id + "' active='~list-visible' contents='" + contents + "' select-cell='select-cell' visible-cells='" + VisibleCells + "' cell-size='" + Core.UI.Popup.F(CellSize) + "' clickable-cells='true' list-width='" + Core.UI.Popup.F(width) + "' list-height='" + Core.UI.Popup.F(ListHeight) + "' preferred-width='" + Core.UI.Popup.F(width) + "' preferred-height='" + Core.UI.Popup.F(ListHeight) + @"'>
        " + DraftCell.PlayOnlyTemplate + @"
      </custom-list>";

        private static string Markup(int columns)
        {
            var inner = InnerWidthFor(columns);
            // 「次のおすすめ（手札）」の文字を、左右に絞り込みの絵の幅を空けた残りの中央に置く（= 板の中央。山形の絵は数えない）
            var middle = inner - 2 * SideWidth;
            var lists = columns == 1 ? List("list", "cells", ColumnWidth)
                : "<horizontal active='~list-visible' preferred-width='" + Core.UI.Popup.F(inner) + "' preferred-height='" + Core.UI.Popup.F(ListHeight) + "' spacing='" + Core.UI.Popup.F(ColumnGap) + "' child-control-width='true' child-expand-width='false' child-align='MiddleCenter'>" +
                  List("list", "cells", WideColumnWidth) + List("list-right", "cells-right", WideColumnWidth) + "</horizontal>";
            // 手札の一覧は題の行のすぐ下から、曲の行に重ねて開く
            var handsPlace = "pivot-y='1' anchor-pos-y='" + Core.UI.Popup.F(-(PadTop + TitleHeight)) + "'";
            return @"<bg>
  <vertical child-control-height='true' child-expand-height='false' child-align='UpperCenter' spacing='" + Core.UI.Popup.F(Gap) + "' pad-left='" + Core.UI.Popup.F(Pad) + "' pad-right='" + Core.UI.Popup.F(Pad) + "' pad-top='" + Core.UI.Popup.F(PadTop) + "' pad-bottom='" + Core.UI.Popup.F(PadBottom) + @"'>
    <horizontal preferred-width='" + Core.UI.Popup.F(inner) + "' preferred-height='" + Core.UI.Popup.F(TitleHeight) + @"' child-control-width='true' child-expand-width='false' child-align='MiddleCenter'>
      <horizontal preferred-width='" + Core.UI.Popup.F(SideWidth) + "' preferred-height='" + Core.UI.Popup.F(TitleHeight) + @"'/>
      <horizontal preferred-width='" + Core.UI.Popup.F(middle) + "' preferred-height='" + Core.UI.Popup.F(TitleHeight) + @"' child-control-width='true' child-expand-width='false' child-align='MiddleCenter'>
        <horizontal preferred-width='" + Core.UI.Popup.F(MarkSide) + "' preferred-height='" + Core.UI.Popup.F(TitleHeight) + @"'/>
        " + TitleArea() + @"
        " + HandArea() + @"
      </horizontal>
      <stack preferred-width='" + Core.UI.Popup.F(FilterWidth) + "' preferred-height='" + Core.UI.Popup.F(TitleHeight) + @"'>
        <clickable-image id='filter-icon' src='OctantPath.Icons.filter.png' on-click='filter-click' preserve-aspect='true' hover-hint='-'/>
        <image id='filter-dot' src='OctantPath.Icons.dot.png' preserve-aspect='true'/>
      </stack>
      <horizontal preferred-width='" + Core.UI.Popup.F(FilterRightPad) + "' preferred-height='" + Core.UI.Popup.F(TitleHeight) + @"'/>
    </horizontal>
    <horizontal active='~notice-visible' preferred-width='" + Core.UI.Popup.F(inner) + "' preferred-height='" + Core.UI.Popup.F(ListHeight) + @"' child-control-width='true' child-expand-width='true' child-control-height='true' child-expand-height='true'>
      <text text='~notice-text' font-size='3' color='#BBBBBB' align='Center' word-wrapping='true'/>
    </horizontal>
    " + lists + @"
    <horizontal preferred-width='" + Core.UI.Popup.F(inner) + "' preferred-height='" + Core.UI.Popup.F(PlayedHeight) + @"' child-control-width='true' child-expand-width='false' child-align='MiddleCenter'>
      <horizontal preferred-width='" + Core.UI.Popup.F(DraftCell.CoverLeft) + "' preferred-height='" + Core.UI.Popup.F(PlayedHeight) + @"'/>
      <horizontal preferred-width='" + Core.UI.Popup.F(PlayedTextWidth(inner)) + "' preferred-height='" + Core.UI.Popup.F(PlayedHeight) + @"' child-control-width='true' child-expand-width='true' child-align='MiddleLeft'>
        <text id='played-text' text='~played-text' font-size='3' align='Left' word-wrapping='false' overflow-mode='Ellipsis'/>
      </horizontal>
      <stack preferred-width='" + Core.UI.Popup.F(FilterWidth) + "' preferred-height='" + Core.UI.Popup.F(PlayedHeight) + @"'>
        <clickable-image id='favorite-icon' active='~favorite-visible' src='OctantPath.Icons.favorite.png' on-click='favorite-click' preserve-aspect='true' hover-hint='~favorite-hint'/>
      </stack>
      <stack preferred-width='" + Core.UI.Popup.F(FilterWidth) + "' preferred-height='" + Core.UI.Popup.F(PlayedHeight) + @"'>
        <clickable-image id='good-icon' active='~rate-visible' src='OctantPath.Icons.good.png' on-click='good-click' preserve-aspect='true' hover-hint='~good-hint'/>
      </stack>
      <stack preferred-width='" + Core.UI.Popup.F(FilterWidth) + "' preferred-height='" + Core.UI.Popup.F(PlayedHeight) + @"'>
        <clickable-image id='bad-icon' active='~rate-visible' src='OctantPath.Icons.bad.png' on-click='bad-click' preserve-aspect='true' hover-hint='~bad-hint'/>
      </stack>
      <horizontal preferred-width='" + Core.UI.Popup.F(FilterRightPad) + "' preferred-height='" + Core.UI.Popup.F(PlayedHeight) + @"'/>
    </horizontal>
    <horizontal id='progress-track' bg='round-rect-panel' bg-color='" + Core.UI.Popups.ProgressTrackColor + @"' preferred-width='" + Core.UI.Popup.F(inner) + @"' preferred-height='" + Core.UI.Popup.F(Core.UI.Popups.ProgressHeight) + @"' child-align='MiddleLeft' child-expand-width='false' child-control-width='true'>
      <horizontal id='progress-fill' bg='round-rect-panel' bg-color='" + Core.UI.Popups.ProgressFillColor + @"' preferred-width='0' preferred-height='" + Core.UI.Popup.F(Core.UI.Popups.ProgressHeight) + @"'/>
    </horizontal>
  </vertical>
  <clickable-image id='hands-catcher' on-click='hands-close' anchor-min-x='0' anchor-max-x='1' anchor-min-y='0' anchor-max-y='1' size-delta-x='0' size-delta-y='0' default-color='" + AreaColor + "' highlight-color='" + AreaColor + @"'/>
  <bg id='hands' bg='round-rect-panel' bg-color='" + HandsColor + @"' anchor-min-x='0.5' anchor-max-x='0.5' anchor-min-y='1' anchor-max-y='1' pivot-x='0' anchor-pos-x='0' " + handsPlace + " size-delta-x='" + Core.UI.Popup.F(HandsWidth) + @"' size-delta-y='" + Core.UI.Popup.F(HandRowHeight) + @"'/>
</bg>";
        }

        private readonly Action<RecommendationItem> _chosen;
        private readonly Action<RecommendationItem> _previewed;
        private readonly Action _again;
        private readonly Action<string> _pickHand;
        private readonly Func<List<(string Id, string Label)>> _hands;
        private readonly Func<string> _currentHand;
        private readonly Func<int> _count;
        private readonly Action _toggleFilters;
        private readonly Func<bool> _filtersOn;
        private readonly Func<string> _filtersHint;
        private readonly Func<float> _scale;
        private readonly Func<double> _opacity;
        private readonly Action<string> _rate;
        private readonly Action<bool> _setFavorite;
        // 今の曲（いま遊び終えた曲）の名前と Good・Bad。押せないとき（記録に書けない、カスタム曲でない）は絵を出さない。
        // お気に入りはゲームのお気に入りそのものなので、記録に書けなくても曲が分かれば出す
        private string _played = "";
        private bool _favorite;
        private bool _favoriteVisible;
        private string _rating;
        private bool _rateVisible;
        private readonly CoverCache _covers;
        private readonly Maps.PlayCounts _playCounts;
        private readonly Maps.OwnMarkLookup _marks;
        private readonly PreviewPlayer _preview;
        private BeatSaberMarkupLanguage.FloatingScreen.FloatingScreen _panel;
        private ResultsViewController _results;
        private float _nextSearch;
        private bool _failed;
        private List<RecommendationItem> _items = new List<RecommendationItem>();

        // 試聴中か、次の曲に選んだ行。下見の小窓の試聴中の行と同じく、左端の帯と薄い塗りで出す（押したことが分かるように。2026-10-18）
        private RecommendationItem _chosenItem;
        // いまの並びで試聴を記録した曲（同じ曲を何度押しても 1 回だけ記録する）
        private readonly HashSet<RecommendationItem> _previewedItems = new HashSet<RecommendationItem>();
        // この板で試聴を流したか（板を隠すときに止める）
        private bool _previewing;
        private string _title = "";
        // おすすめを出せないときの理由。null でなければ、一覧の場所にこれを出して板（枠）は残す（2026-10-25）
        private string _notice;

        [UIComponent("list")]
        private CustomCellListTableData _list;

        // 板に出している行（2 列のときは両方の列）。左の列と右の列に分けて渡す
        private List<object> _cells = new List<object>();

        [UIValue("cells")]
        private List<object> _leftCells = new List<object>();

        [UIValue("cells-right")]
        private List<object> _rightCells = new List<object>();

        [UIComponent("list-right")]
        private CustomCellListTableData _rightList;

        // 板を作ったときの列の数（設定が変わったら板を作り直す）
        private int _columns;
        private UnityEngine.Vector2 _panelSize;

        [UIObject("progress-track")]
        private UnityEngine.GameObject _progressTrack;

        [UIObject("progress-fill")]
        private UnityEngine.GameObject _progressFill;

        // 取得の進み具合（0〜1）。取っていないときは負。取得の途中で別のスレッドから書かれるので、Tick で画面に移す
        private volatile float _progress = -1f;
        private volatile bool _hideProgress;
        // 見せている帯（伸び方は下見の試聴の行と同じ）。取るのにかかった時間の目安は、取り終えるたびに混ぜて更新する（最初の値は推測）
        private readonly SmoothProgress _smooth = new SmoothProgress();
        private float _typicalSeconds = 3f;
        private float _startedAt;
        private bool _trackShown = true;

        // scale は板の大きさ（推薦の板と同じ、設定の倍率をかけたもの）、opacity は背景の不透明度（設定の値）。
        // 置き場所は曲選択の板と同じ: baseOf はその板の下の縁（まだなければ null で、そのときは結果画面のすぐ上）。
        // 板は結果画面のすぐ上に固定する。曲選択の板とは結びつけない（曲選択の板を小さくしたので、そろえる意味がなくなった。2026-11-03）
        // previewed は行を押して試聴を流したとき（並びを出すたびに 1 曲 1 回）、again は題を押したとき（別の曲に入れ替える）。
        // hands は手札の一覧に出す手札（id と名前、並べる順）、currentHand は今の手札の id、pickHand は一覧で手札を押したとき。
        // count は出す曲の数（6 なら 2 列）。toggleFilters は右端の切り替えを押したとき。
        // filtersOn はその切り替えが入か、filtersHint は切り替えに指し棒を当てたときの説明（効いている絞り込み）
        public ResultsPanel(CoverCache covers, PreviewPlayer preview, Maps.PlayCounts playCounts, Maps.OwnMarkLookup marks, Action<RecommendationItem> chosen, Action<RecommendationItem> previewed, Action again, Func<List<(string Id, string Label)>> hands, Func<string> currentHand, Action<string> pickHand, Func<int> count, Action toggleFilters, Func<bool> filtersOn, Func<string> filtersHint, Func<float> scale, Func<double> opacity, Action<string> rate, Action<bool> setFavorite)
        {
            _rate = rate;
            _setFavorite = setFavorite;
            _hands = hands;
            _currentHand = currentHand;
            _pickHand = pickHand;
            _count = count;
            _toggleFilters = toggleFilters;
            _filtersOn = filtersOn;
            _filtersHint = filtersHint;
            _covers = covers;
            _preview = preview;
            _playCounts = playCounts;
            _marks = marks;
            _chosen = chosen;
            _previewed = previewed;
            _again = again;
            _scale = scale;
            _opacity = opacity;
        }

        // いま出している（出そうとしている）おすすめが items か。次に遊び始めると空に替わる
        public bool Holds(List<RecommendationItem> items) => _items == items;

        // 「次のおすすめ」（押すと入れ替え）
        [UIValue("title-text")]
        public string TitleText => Lang.T("next.titlePlain");

        // 「（手札の名前）」。手札が決まっていなければ空（山形の絵だけ）
        [UIValue("hand-text")]
        public string HandText => string.IsNullOrEmpty(_title) ? "" : Lang.T("next.hand", new { preset = _title });

        [UIAction("filter-click")]
        private void FilterClick()
        {
            CloseHands();
            _toggleFilters();
            ShowFilterSwitch();
        }

        [UIValue("hand-hint")]
        public string HandHint => Lang.T("next.handHint");

        [UIComponent("filter-icon")]
        private ClickableImage _filterIcon;

        [UIComponent("filter-dot")]
        private HMUI.ImageView _filterDot;

        [UIComponent("title-text")]
        private TMPro.TextMeshProUGUI _titleText;

        [UIComponent("hand-text")]
        private TMPro.TextMeshProUGUI _handText;

        [UIComponent("hand-mark")]
        private HMUI.ImageView _handMark;

        [UIObject("hand-box")]
        private UnityEngine.GameObject _handBox;

        [UIObject("hands")]
        private UnityEngine.GameObject _handsBox;

        [UIObject("hands-catcher")]
        private UnityEngine.GameObject _handsCatcher;

        // 山形の絵の大きさ（枠の高さに対する割合）。見た目で合わせた値
        private const float MarkScale = 0.7f;

        // 文字と山形の絵は押下を受けない（下の押せる絵が受ける）
        private void LetTextsPassClicks()
        {
            foreach (var graphic in new UnityEngine.UI.Graphic[] { _titleText, _handText, _handMark })
            {
                if (graphic != null)
                {
                    graphic.raycastTarget = false;
                }
            }
            // 山形の絵（左向き）を、一覧の開く下向きに回す
            if (_handMark != null)
            {
                _handMark.rectTransform.localScale = new UnityEngine.Vector3(MarkScale, MarkScale, 1f);
                _handMark.rectTransform.localRotation = UnityEngine.Quaternion.Euler(0f, 0f, 90f);
            }
        }

        // 「（手札） ▾」を押した: 手札の一覧を開く（開いていれば閉じる）
        [UIAction("hand-click")]
        private void HandClick()
        {
            if (_handsBox == null)
            {
                return;
            }
            if (_handsBox.activeSelf)
            {
                CloseHands();
                return;
            }
            OpenHands();
        }

        // 一覧の外（板の上）を押した: 閉じるだけ
        [UIAction("hands-close")]
        private void HandsCatcherClick() => CloseHands();

        private void OpenHands()
        {
            foreach (UnityEngine.Transform child in _handsBox.transform)
            {
                UnityEngine.Object.Destroy(child.gameObject);
            }
            var hands = _hands();
            var current = _currentHand();
            // 板の外は描かれない（見切れる）ので、題の行の下から板の下の縁までに収まる行の数で折り返し、列を増やす。
            // 列は上から下へ埋め、列ごとの行の数はそろえる。列の幅は板の幅に収まるまで縮める（長い名前は … で切る）
            var panel = PanelSizeFor(_columns);
            var maxRows = Math.Max(1, (int)Math.Floor((panel.y - PadTop - TitleHeight - PadBottom - 2 * HandsPad) / HandRowHeight));
            var columns = Math.Max(1, (hands.Count + maxRows - 1) / maxRows);
            var rows = Math.Max(1, (hands.Count + columns - 1) / columns);
            var columnWidth = Math.Min(HandsWidth, (panel.x - 2 * Pad - 2 * HandsPad) / columns);
            for (var i = 0; i < hands.Count; i++)
            {
                var row = new HandRow(hands[i].Id, hands[i].Label, PickHand);
                BeatSaberMarkupLanguage.BSMLParser.Instance.Parse(
                    "<stack anchor-min-x='0' anchor-max-x='0' anchor-min-y='1' anchor-max-y='1' pivot-x='0' pivot-y='1' anchor-pos-x='" + Core.UI.Popup.F(HandsPad + i / rows * columnWidth) +
                    "' anchor-pos-y='" + Core.UI.Popup.F(-(HandsPad + i % rows * HandRowHeight)) +
                    "' size-delta-x='" + Core.UI.Popup.F(columnWidth) + "' size-delta-y='" + Core.UI.Popup.F(HandRowHeight) + "'>" +
                    "<clickable-image on-click='pick' default-color='" + AreaColor + "' highlight-color='" + AreaHighlight + "'/>" +
                    "<text id='label' text='~label' font-size='3' align='Left' word-wrapping='false' overflow-mode='Ellipsis'/>" +
                    "</stack>", _handsBox, row);
                row.Paint(hands[i].Id == current);
            }
            var rect = (UnityEngine.RectTransform)_handsBox.transform;
            var width = columns * columnWidth + 2 * HandsPad;
            rect.sizeDelta = new UnityEngine.Vector2(width, rows * HandRowHeight + 2 * HandsPad);
            // 「（手札） ▾」は手札の名前の長さで動くので、一覧の左端を開くたびにその左端にそろえる。板の右の縁を越えるなら左へずらす
            if (_handBox != null && rect.parent is UnityEngine.RectTransform parent)
            {
                var corners = new UnityEngine.Vector3[4];
                ((UnityEngine.RectTransform)_handBox.transform).GetWorldCorners(corners);
                var left = parent.InverseTransformPoint(corners[0]).x;
                left = Math.Max(parent.rect.xMin + Pad, Math.Min(left, parent.rect.xMax - Pad - width));
                rect.anchoredPosition = new UnityEngine.Vector2(left - parent.rect.center.x, rect.anchoredPosition.y);
            }
            _handsCatcher.SetActive(true);
            _handsBox.SetActive(true);
        }

        private void CloseHands()
        {
            if (_handsBox != null)
            {
                _handsBox.SetActive(false);
            }
            if (_handsCatcher != null)
            {
                _handsCatcher.SetActive(false);
            }
        }

        private void PickHand(string id)
        {
            CloseHands();
            if (id != _currentHand())
            {
                _pickHand(id);
            }
        }

        // 手札の一覧の 1 行。押すとその手札に替える。今の手札は青い字
        private sealed class HandRow
        {
            private readonly string _id;
            private readonly Action<string> _picked;

            public HandRow(string id, string label, Action<string> picked)
            {
                _id = id;
                _picked = picked;
                Label = " " + label;
            }

            [UIValue("label")]
            public string Label { get; }

            [UIComponent("label")]
            private TMPro.TextMeshProUGUI _text;

            [UIAction("pick")]
            private void Pick() => _picked(_id);

            public void Paint(bool current)
            {
                if (_text != null)
                {
                    _text.raycastTarget = false;
                    _text.color = current ? RecommendationTab.TileOnText : UnityEngine.Color.white;
                }
            }
        }

        // 絞り込みの切り替えの色（入は青、切は灰）と、指し棒を当てたときの説明（効いている絞り込み）を、今の設定に合わせる
        public void ShowFilterSwitch()
        {
            if (_filterIcon == null)
            {
                return;
            }
            var on = _filtersOn();
            _filterIcon.DefaultColor = on ? RecommendationTab.TileOnText : RecommendationTab.TileOffText;
            _filterIcon.HighlightColor = UnityEngine.Color.Lerp(_filterIcon.DefaultColor, UnityEngine.Color.white, 0.5f);
            _filterIcon.color = _filterIcon.DefaultColor;
            if (_filterDot != null)
            {
                RecommendationTab.PlaceDot(_filterDot);
                _filterDot.color = RecommendationTab.TileOnText;
                _filterDot.raycastTarget = false;
                _filterDot.gameObject.SetActive(on);
            }
            var hint = _filterIcon.GetComponent<HMUI.HoverHint>();
            if (hint != null)
            {
                hint.text = _filtersHint();
            }
        }

        [UIValue("title-hint")]
        public string TitleHint => Lang.T("next.againHint");

        // 題を押した: 別の曲に入れ替える。ボタンは足さず、題を隠しボタンにする（曲選択の板の接続の段と同じ。2026-11-04）
        [UIAction("title-click")]
        private void TitleClick() => _again();

        [UIValue("played-text")]
        public string PlayedText => _played;

        [UIValue("rate-visible")]
        public bool RateVisible => _rateVisible;

        [UIValue("favorite-visible")]
        public bool FavoriteVisible => _favoriteVisible;

        [UIValue("favorite-hint")]
        public string FavoriteHint => Lang.T("next.favoriteHint");

        [UIComponent("favorite-icon")]
        private ClickableImage _favoriteIcon;

        [UIAction("favorite-click")]
        private void FavoriteClick()
        {
            CloseHands();
            _favorite = !_favorite;
            _setFavorite(_favorite);
            PaintRating();
        }

        [UIValue("good-hint")]
        public string GoodHint => Lang.T("next.goodHint");

        [UIValue("bad-hint")]
        public string BadHint => Lang.T("next.badHint");

        [UIComponent("good-icon")]
        private ClickableImage _goodIcon;

        [UIComponent("bad-icon")]
        private ClickableImage _badIcon;

        [UIAction("good-click")]
        private void GoodClick() => Press(Core.Signals.Ratings.Good);

        [UIAction("bad-click")]
        private void BadClick() => Press(Core.Signals.Ratings.Bad);

        private void Press(string pressed)
        {
            CloseHands();
            var next = Core.Signals.Ratings.AfterPress(_rating, pressed);
            _rate(next);
            _rating = next == Core.Signals.Ratings.None ? null : next;
            PaintRating();
        }

        // 今の曲の行。rating は今の印（good・bad か null）、canRate が偽なら Good・Bad の絵を出さない。
        // favorite はゲームのお気に入りに入っているか（null なら曲が分からないので絵を出さない）
        public void SetPlayed(string title, string rating, bool canRate, bool? favorite)
        {
            _played = title ?? "";
            _rating = rating;
            _rateVisible = canRate;
            _favorite = favorite == true;
            _favoriteVisible = favorite != null;
            NotifyPropertyChanged(nameof(PlayedText));
            NotifyPropertyChanged(nameof(RateVisible));
            NotifyPropertyChanged(nameof(FavoriteVisible));
            PaintRating();
        }

        // 押している方は塗った絵を白で、押していない方は輪郭を灰で出す
        private void PaintRating()
        {
            Paint(_favoriteIcon, _favorite, Icons.Favorite, Icons.FavoriteOn);
            Paint(_goodIcon, _rating == Core.Signals.Ratings.Good, Icons.Good, Icons.GoodOn);
            Paint(_badIcon, _rating == Core.Signals.Ratings.Bad, Icons.Bad, Icons.BadOn);
        }

        private void Paint(ClickableImage icon, bool pressed, string off, string on)
        {
            if (icon == null)
            {
                return;
            }
            var sprite = Icons.Find(pressed ? on : off);
            if (sprite != null)
            {
                icon.sprite = sprite;
            }
            icon.DefaultColor = pressed ? UnityEngine.Color.white : RecommendationTab.TileOffText;
            icon.HighlightColor = UnityEngine.Color.Lerp(icon.DefaultColor, UnityEngine.Color.white, 0.5f);
            icon.color = icon.DefaultColor;
        }

        [UIValue("notice-text")]
        public string NoticeText => _notice ?? "";

        [UIValue("notice-visible")]
        public bool NoticeVisible => _notice != null;

        [UIValue("list-visible")]
        public bool ListVisible => _notice == null;

        // hand は題の後ろに括弧で出す手札の名前（空なら出さない）
        public void Show(string hand, List<RecommendationItem> items)
        {
            CloseHands();
            RebuildIfColumnsChanged();
            _loading = false;
            SetNotice(null);
            _title = hand;
            _items = items ?? new List<RecommendationItem>();
            _chosenItem = null;
            _previewedItems.Clear();
            // 前の結果画面で埋めている途中だった帯は残さない
            _smooth.Stop();
            SetSearching(false);
            Fill();
            NotifyPropertyChanged(nameof(HandText));
            ShowFilterSwitch();
        }

        // おすすめを出せない譜面でも板は出し、一覧の場所に「出せない」と理由を出す（結果画面の間だけ。次に遊び始めると Show で消える）
        public void ShowUnavailable(string hand, string reason)
        {
            Show(hand, new List<RecommendationItem>());
            SetNotice(Lang.T("next.unavailable") + (string.IsNullOrEmpty(reason) ? "" : $"\n<size=85%>{reason}</size>"));
        }

        // 推薦を待っている間も板（枠と題）は出し、一覧の場所に「探しています」と出す（理由の文と同じ高さの枠なので、板の中の行は動かない）
        public void ShowLoading(string hand)
        {
            Show(hand, new List<RecommendationItem>());
            SetNotice(Lang.T("next.loading"));
            _loading = true;
        }

        // 推薦を待っているところ（一覧が空でも板を出す）
        private bool _loading;

        private void SetNotice(string notice)
        {
            _notice = notice;
            NotifyPropertyChanged(nameof(NoticeText));
            NotifyPropertyChanged(nameof(NoticeVisible));
            NotifyPropertyChanged(nameof(ListVisible));
        }

        // 別の曲を探している間は、今の並びを薄くする（文字は出さない。板の高さを変えないため）
        public void SetSearching(bool searching)
        {
            foreach (var list in new UnityEngine.Component[] { _list, _rightList })
            {
                if (list == null)
                {
                    continue;
                }
                var group = list.GetComponent<UnityEngine.CanvasGroup>() ?? list.gameObject.AddComponent<UnityEngine.CanvasGroup>();
                group.alpha = searching ? 0.35f : 1f;
            }
        }

        private UnityEngine.CanvasGroup TrackGroup() =>
            _progressTrack.GetComponent<UnityEngine.CanvasGroup>() ?? _progressTrack.AddComponent<UnityEngine.CanvasGroup>();

        // カバーが届いたら、行の絵だけを差し替える（一覧は作り直さない）
        public void Refresh()
        {
            foreach (var cell in _cells.OfType<DraftCell>())
            {
                cell.RefreshCover();
            }
        }

        // 進み具合の帯を出す（0〜1）。null で隠す。どのスレッドから呼んでもよい
        public void SetProgress(double? fraction)
        {
            _progress = fraction.HasValue ? (float)Math.Max(0.0, Math.Min(1.0, fraction.Value)) : -1f;
        }

        // 取れなかったときは、残りを埋めずにすぐ消す。メインスレッドで呼ぶ
        public void HideProgress()
        {
            _hideProgress = true;
        }

        // 結果画面の Continue を押す（押したのと同じ流れで曲選択に戻る）。結果画面が出ていなければ何もしない。
        // ボタンはゲームの非公開のもの（_continueButton）。見つからなければ、押すのは人に任せる
        public void PressContinue()
        {
            if (_results == null || !_results.isActivated || !_results.isInViewControllerHierarchy)
            {
                return;
            }
            var field = typeof(ResultsViewController).GetField("_continueButton", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (!(field?.GetValue(_results) is UnityEngine.UI.Button button) || !button.interactable)
            {
                Plugin.Log.Warn("[results] the continue button was not found");
                return;
            }
            Plugin.Log.Debug("[results] pressing continue");
            button.onClick.Invoke();
        }

        public void Tick()
        {
            if (_failed)
            {
                return;
            }
            if (_results == null)
            {
                if (UnityEngine.Time.unscaledTime < _nextSearch)
                {
                    return;
                }
                _nextSearch = UnityEngine.Time.unscaledTime + 1f;
                _results = UnityEngine.Resources.FindObjectsOfTypeAll<ResultsViewController>().FirstOrDefault();
                if (_results == null)
                {
                    return;
                }
            }
            var show = _results.isActivated && _results.isInViewControllerHierarchy && (_items.Count > 0 || _notice != null || _loading);
            if (_panel == null)
            {
                if (!show)
                {
                    return;
                }
                try
                {
                    Create();
                }
                catch (Exception ex)
                {
                    _failed = true;
                    Plugin.Log.Error($"[results] the panel could not be created: {ex}");
                    return;
                }
            }
            if (_panel.gameObject.activeSelf != show)
            {
                if (show)
                {
                    // 曲選択の板を動かしたかもしれないので、出すたびに置き直す
                    Place();
                }
                if (!show)
                {
                    CloseHands();
                }
                _panel.gameObject.SetActive(show);
                Plugin.Log.Debug($"[results] panel {(show ? "shown" : "hidden")}");
                if (!show && _previewing)
                {
                    // 結果画面を離れたら、板で流した試聴は止める（次の曲は曲選択に戻ってから選ぶ）
                    _previewing = false;
                    _preview.Stop();
                }
            }
            if (show)
            {
                TickPreviewLoading();
            }
            ShowProgress();
        }

        private void ShowProgress()
        {
            if (_progressTrack == null || _progressFill == null)
            {
                return;
            }
            var progress = _progress;
            if (_hideProgress)
            {
                _hideProgress = false;
                _smooth.Stop();
            }
            else
            {
                var wasVisible = _smooth.Visible;
                var finished = progress < 0f;
                if (!_smooth.Update(finished ? (float?)null : progress, _typicalSeconds) && _trackShown == _smooth.Visible)
                {
                    return;
                }
                if (!wasVisible && _smooth.Visible)
                {
                    _startedAt = UnityEngine.Time.unscaledTime;
                }
                else if (wasVisible && finished && !_smooth.Visible)
                {
                    _typicalSeconds = UnityEngine.Mathf.Lerp(_typicalSeconds, UnityEngine.Mathf.Max(0.3f, UnityEngine.Time.unscaledTime - _startedAt - SmoothFinishGuess), 0.3f);
                }
            }
            _trackShown = _smooth.Visible;
            // 場所は取ったままにして、見せるかどうかだけを変える（出し入れで板の中の行が上下に動かないように）
            TrackGroup().alpha = _trackShown ? 1f : 0f;
            PanelLook.SetFill(_progressFill, _smooth.Shown, InnerWidthFor(_columns));
        }

        // 取り終えてから帯を埋め終わるまでのおよその時間（目安の時間から引く）
        private const float SmoothFinishGuess = 0.2f;

        // 設定画面で大きさや不透明度を変えたら、その場で板に反映する。下の縁がそろうように置き直す
        public void Rescale()
        {
            if (_panel == null || _results == null)
            {
                return;
            }
            _panel.transform.localScale = UnityEngine.Vector3.one * _scale();
            PanelLook.MakeTranslucent(_panel, _opacity());
            // 結果画面を離れている間は、結果画面の screen が null になる。置き直すのは出ている間だけ（出すときは Update が置き直す）。
            // ここで落ちると、設定を保存した手札の選択（RememberPreset）まで止まり、種類の小窓のタイルが効かなかった（2026-11-12）
            if (_panel.gameObject.activeSelf && _results.screen != null)
            {
                Place();
            }
        }

        // 結果画面のすぐ上
        private (UnityEngine.Vector3 Position, UnityEngine.Quaternion Rotation, float Radius) Where() => PanelLook.Above(_results.screen, PanelSizeFor(1).y * _scale());

        private void Place()
        {
            var (position, rotation, _) = Where();
            _panel.transform.SetPositionAndRotation(position, rotation);
        }

        public void Destroy()
        {
            if (_panel != null)
            {
                UnityEngine.Object.Destroy(_panel.gameObject);
            }
        }

        // 結果画面のすぐ上に、結果画面と同じ曲がり方で置く。持ち手は出さない（動かさない）
        private void Create()
        {
            var rect = (UnityEngine.RectTransform)_results.screen.transform;
            var panelScale = _scale();
            var (position, rotation, radius) = Where();
            _columns = ColumnsWanted();
            _panelSize = PanelSizeFor(_columns);
            _panel = BeatSaberMarkupLanguage.FloatingScreen.FloatingScreen.CreateFloatingScreen(_panelSize, false, position, rotation, radius, true);
            _panel.name = "OctantPathResults";
            PanelLook.MakeTranslucent(_panel, _opacity());
            _panel.transform.localScale = UnityEngine.Vector3.one * panelScale;
            // 読めなかったら枠だけが残り続けるので、板ごと消す（2026-11-03 に余白の小数で起きた）
            try
            {
                BeatSaberMarkupLanguage.BSMLParser.Instance.Parse(Lang.Fill(Markup(_columns)), _panel.gameObject, this);
            }
            catch
            {
                UnityEngine.Object.Destroy(_panel.gameObject);
                _panel = null;
                throw;
            }
            PanelLook.Brighten(_progressTrack);
            PanelLook.Brighten(_progressFill);
            LetTextsPassClicks();
            GrowIconsOnHover();
            CloseHands();
            ShowFilterSwitch();
            PaintRating();
            _panel.gameObject.SetActive(false);
            Fill();
            Plugin.Log.Debug($"[results] panel created at {position} (results screen at {rect.position})");
        }

        // 絞り込みの切り替え・♡・Good・Bad は、指し棒を当てると枠ごと少し大きくする（絞り込みの点も一緒に）
        private void GrowIconsOnHover()
        {
            foreach (var icon in new[] { _filterIcon, _favoriteIcon, _goodIcon, _badIcon })
            {
                if (icon != null)
                {
                    HoverGrow.Attach(icon, icon.transform.parent);
                }
            }
        }

        // 6 曲なら 2 列、ほかは 1 列
        private int ColumnsWanted() => _count() >= 6 ? 2 : 1;

        // 設定で曲の数を変えたら、次に出すときに板を作り直す（板の幅と列の数は作るときに決まる）
        private void RebuildIfColumnsChanged()
        {
            if (_panel == null || ColumnsWanted() == _columns)
            {
                return;
            }
            Destroy();
            _panel = null;
            _list = null;
            _rightList = null;
            _progressTrack = null;
            _progressFill = null;
            _handsBox = null;
            _handBox = null;
            _handsCatcher = null;
        }

        private void Fill()
        {
            if (_list == null)
            {
                return;
            }
            var actions = new DraftCell.Actions { Play = item => _chosen(item), PlayHint = "next.playHint" };
            _playCounts.Refresh();
            _marks.Refresh();
            _cells = _items.Select(i => (object)new DraftCell(i, i == _chosenItem, false, true, _ => "", _covers, actions, _playCounts.Of(i.Hash), _marks.Of(i))).ToList();
            if (_rightList == null)
            {
                _leftCells = _cells;
                _rightCells = new List<object>();
            }
            else
            {
                // 左から右へ、上の段から
                _leftCells = _cells.Where((c, i) => i % 2 == 0).ToList();
                _rightCells = _cells.Where((c, i) => i % 2 == 1).ToList();
            }
            foreach (var (list, cells) in new[] { (_list, _leftCells), (_rightList, _rightCells) })
            {
                if (list == null)
                {
                    continue;
                }
                list.Data = cells;
                list.TableView.ReloadData();
                list.TableView.ClearSelection();
            }
            _trackShown = !_smooth.Visible;
            ShowProgress();
        }

        // custom-list は選んだ行のデータ（DraftCell）を渡してくる。押した行は試聴だけを流す（次の曲にするのは行の ▶）
        // 選んだ見た目は MarkChosen で出すので、一覧そのものの選択は戻す（受け付けなかった行が選ばれたままにならないように）
        [UIAction("select-cell")]
        private void SelectCell(TableView tableView, object cell)
        {
            tableView.ClearSelection();
            if (!(cell is DraftCell draftCell) || draftCell.Item == null)
            {
                return;
            }
            var url = draftCell.Item.Version?.PreviewUrl;
            if (url != null)
            {
                _preview.Play(url);
                _previewing = true;
                if (_previewedItems.Add(draftCell.Item))
                {
                    _previewed(draftCell.Item);
                }
            }
            Mark(draftCell.Item, _preview.Progress(url).HasValue);
        }

        // 選んだ曲を受け付けたら、その行を選んだ見た目にする
        public void MarkChosen(RecommendationItem item) => Mark(item, false);

        private void Mark(RecommendationItem item, bool loading)
        {
            _chosenItem = item;
            foreach (var cell in _cells.OfType<DraftCell>())
            {
                cell.SetPlaying(cell.Item == item, loading);
            }
        }

        // 試聴の音源を取っている間、その行に進み具合を出す（下見の小窓と同じ。DraftCell.ShowLoading）
        private void TickPreviewLoading()
        {
            if (_chosenItem == null)
            {
                return;
            }
            foreach (var cell in _cells.OfType<DraftCell>())
            {
                if (cell.Item == _chosenItem)
                {
                    cell.ShowLoading(_preview.Progress(_chosenItem.Version?.PreviewUrl), _preview.TypicalSeconds);
                }
            }
        }
    }
}
