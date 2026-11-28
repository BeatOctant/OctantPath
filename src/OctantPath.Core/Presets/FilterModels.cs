using System;
using System.Collections.Generic;
using System.Linq;
using OctantPath.Core.Languages;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OctantPath.Core.Presets
{
    // GET /v1/presets の filters の 1 つ（契約3 の Filter、2026-11-14）。推薦の母集団を決める絞り込みで、値を解釈するのは
    // OctantVector。OctantPath は利用者の値を id ごとに設定（settings の filters）に持ち、推薦の要求の params.filters で送る
    public sealed class FilterItem
    {
        public const string Set = "set";
        public const string Range = "range";
        public const string Values = "values";

        [JsonProperty("id")] public string Id { get; set; }
        // "player"（OctantVector が履歴から計算する）か "db"（DB の列）
        [JsonProperty("source")] public string Source { get; set; }
        [JsonProperty("type")] public string Type { get; set; }
        [JsonProperty("label")] private JToken LabelText { get; set; }
        [JsonProperty("hint")] private JToken HintText { get; set; }
        // set だけ。選べる値（exclude・include・only のうち）
        [JsonProperty("modes")] public List<string> Modes { get; set; }
        // range だけ。DB を作ったときの最小と最大、単位（seconds か days）
        [JsonProperty("min")] public double? Min { get; set; }
        [JsonProperty("max")] public double? Max { get; set; }
        [JsonProperty("unit")] public string Unit { get; set; }
        // values だけ。選べる文字列
        [JsonProperty("choices")] public List<string> Choices { get; set; }

        [JsonIgnore] public string Label { get => Lang.Pick(LabelText); set => LabelText = value; }
        [JsonIgnore] public string Hint { get => Lang.Pick(HintText); set => HintText = value; }
    }

    // 絞り込みの値の決まり。MOD と Desktop で同じものを使う
    public static class FilterRules
    {
        public const string Exclude = "exclude";
        public const string Include = "include";
        public const string Only = "only";

        // 絵を MOD が持つ項目（ほかの項目の札は汎用の絵）。遊んだマップ、難しさの上限、譜面が使う mod（契約2、2026-11-17）
        public const string Known = "player.known";
        public const string OutOfRange = "player.outOfRange";
        public const string Mods = "db.mods";

        // 板で切り替える項目（絞り込みの帯に出す。2026-11-22 までは上の段の札）: 遊んだマップと難しさの上限、db の set と values
        // （DB が足した項目を MOD を直さずに試せるように）。ほかの player の項目と range は板に出さず、設定の値だけを送る（2026-11-17）
        public static bool OnPanel(FilterItem item) =>
            item != null && !string.IsNullOrEmpty(item.Id)
            && (item.Id == Known || item.Id == OutOfRange
                || (item.Source == "db" && (item.Type == FilterItem.Set || item.Type == FilterItem.Values)));

        // 札の今の値: 送る値（ToSend と同じく Fits を通るもの）だけを見る。通らない値は絞らない値（set は include、values は null）
        // として扱い、札を灯さない（送らない値で灯ると、絞っているように見える）
        public static JToken Current(IDictionary<string, JToken> chosen, FilterItem item)
        {
            JToken raw = item.Type == FilterItem.Set ? (JToken)Mode(chosen, item.Id) : Value(chosen, item.Id);
            if (raw != null && Fits(item, raw))
            {
                return raw;
            }
            return item.Type == FilterItem.Set ? (JToken)Include : null;
        }

        // 札を押したときの次の値。set は Next、values は NextValue（今の値は Current: 送らない値は絞らないとして次へ）。
        // null は設定から消す（絞らない）
        public static JToken Step(IDictionary<string, JToken> chosen, FilterItem item) =>
            item.Type == FilterItem.Set ? (JToken)Next((string)Current(chosen, item), item.Modes) : NextValue(Current(chosen, item), item.Choices);

        // 札が灯っているか（絞らない値でない）
        public static bool IsOn(JToken value) =>
            value != null && !(value.Type == JTokenType.String && (string)value == Include);

        // 札の説明: 項目の名前と、今の値を表す語（文にしない。2026-11-17）
        public static string Hint(FilterItem item, JToken value)
        {
            var label = item.Label ?? item.Id;
            if (item.Type == FilterItem.Set)
            {
                switch (value?.Type == JTokenType.String ? (string)value : Include)
                {
                    case Exclude: return Lang.T("tile.exclude", new { label });
                    case Only: return Lang.T("tile.only", new { label });
                    default: return Lang.T("tile.all", new { label });
                }
            }
            if (value?[SameAsSeed] != null)
            {
                return Lang.T("tile.sameAsSeed", new { label });
            }
            if (value?[Only] is JArray only)
            {
                // {"only": []} は何も残さない（OctantVector の決まり）
                return only.Count > 0 ? Lang.T("tile.include", new { value = string.Join(", ", only.Select(t => ChoiceLabel((string)t))) }) : Lang.T("tile.none", new { label });
            }
            if (value?[Exclude] is JArray excluded && excluded.Count > 0)
            {
                return Lang.T("tile.without", new { value = string.Join(", ", excluded.Select(t => ChoiceLabel((string)t))) });
            }
            return Lang.T("tile.all", new { label });
        }

        // 板の絞り込みの帯に出す文: 板で切り替えられる項目（OnPanel）のうち、絞っているもの（IsOn）の説明（Hint）を一覧の順に。
        // 同じ id が 2 度あれば初めのものだけ（2026-11-22）
        public static List<string> Summary(IDictionary<string, JToken> chosen, IEnumerable<FilterItem> listed) =>
            (listed ?? Enumerable.Empty<FilterItem>()).Where(OnPanel).GroupBy(f => f.Id).Select(g => g.First())
                .Select(item => (Item: item, Value: Current(chosen, item)))
                .Where(p => IsOn(p.Value))
                .Select(p => Hint(p.Item, p.Value))
                .ToList();

        // 板の引き出しで、項目ごとに並べる値のボタン（値と語）。set は modes のうち すべて（絞らない）→ 除く → だけ の順、
        // values は 絞らない（null）→ 起点と同じ → 選択肢のそれぞれ「だけ」（ValuesCycle と同じ）。range など知らない type は出さない（2026-11-22）
        public static List<(JToken Value, string Label)> Options(FilterItem item)
        {
            if (item == null)
            {
                return new List<(JToken, string)>();
            }
            if (item.Type == FilterItem.Set)
            {
                return Cycle.Where(m => item.Modes != null && item.Modes.Contains(m))
                    .Select(m => ((JToken)m, m == Exclude ? Lang.T("drawer.exclude") : m == Only ? Lang.T("drawer.only") : Lang.T("drawer.include"))).ToList();
            }
            if (item.Type == FilterItem.Values)
            {
                return ValuesCycle(item.Choices).Select(v =>
                    (v, v == null ? Lang.T("drawer.all")
                        : v[SameAsSeed] != null ? Lang.T("drawer.sameAsSeed")
                        : ChoiceLabel((string)v[Only][0]))).ToList();
            }
            return new List<(JToken, string)>();
        }

        // 選択肢の見せる名前: 末尾の " Extensions" を外す（Noodle Extensions → Noodle、Mapping Extensions → Mapping。板の幅に収めるため。
        // 送る値は元のまま。2026-11-22）
        private const string ExtensionsSuffix = " Extensions";

        public static string ChoiceLabel(string choice) =>
            choice != null && choice.EndsWith(ExtensionsSuffix, StringComparison.Ordinal) && choice.Length > ExtensionsSuffix.Length
                ? choice.Substring(0, choice.Length - ExtensionsSuffix.Length)
                : choice;

        // 値のボタンがその値か（set は Current の語、values は Current の値と比べる）
        public static bool IsChosen(IDictionary<string, JToken> chosen, FilterItem item, JToken option) =>
            JToken.DeepEquals(Current(chosen, item), option);

        // 引き出しの行の組み方: 板で切り替える項目（OnPanel、同じ id は初めのもの）を一覧の順に、値が 3 つまでの項目は 2 つで 1 行、
        // 4 つ以上の項目は 1 つで 1 行にする（2026-11-22）
        public const int HalfRowOptions = 3;

        public static List<List<FilterItem>> DrawerRows(IEnumerable<FilterItem> listed)
        {
            var rows = new List<List<FilterItem>>();
            List<FilterItem> half = null;
            foreach (var item in (listed ?? Enumerable.Empty<FilterItem>()).Where(OnPanel).GroupBy(f => f.Id).Select(g => g.First()))
            {
                if (Options(item).Count > HalfRowOptions)
                {
                    rows.Add(new List<FilterItem> { item });
                    continue;
                }
                if (half != null)
                {
                    half.Add(item);
                    half = null;
                    continue;
                }
                half = new List<FilterItem> { item };
                rows.Add(half);
            }
            return rows;
        }

        // 板の札が回る順。項目の modes にないものは飛ばす
        private static readonly string[] Cycle = { Include, Exclude, Only };

        // 推薦の要求の params.filters に入れる値: 設定の値のうち、一覧にあり、値の形がその項目に合うものだけ。
        // 一覧にない id は送らない（契約3 の PresetsResponse.filters）。知らない type の項目も送らない
        public static Dictionary<string, JToken> ToSend(IDictionary<string, JToken> chosen, IEnumerable<FilterItem> listed)
        {
            var items = (listed ?? Enumerable.Empty<FilterItem>()).Where(f => !string.IsNullOrEmpty(f?.Id)).GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First());
            var send = new Dictionary<string, JToken>();
            foreach (var pair in chosen ?? new Dictionary<string, JToken>())
            {
                if (items.TryGetValue(pair.Key, out var item) && Fits(item, pair.Value))
                {
                    send[pair.Key] = pair.Value.DeepClone();
                }
            }
            return send;
        }

        // 値が項目の type と modes に合うか（OctantVector と同じ確かめ方。合わない値を送っても無視されるだけだが、送らない）
        public static bool Fits(FilterItem item, JToken value)
        {
            if (item == null || value == null)
            {
                return false;
            }
            switch (item.Type)
            {
                case FilterItem.Set:
                    return value.Type == JTokenType.String && item.Modes != null && item.Modes.Contains((string)value);
                case FilterItem.Range:
                    return value is JObject range && range.Properties().All(p => (p.Name == "min" || p.Name == "max") && IsNumber(p.Value))
                        && !(range["min"] != null && range["max"] != null && (double)range["min"] > (double)range["max"]);
                case FilterItem.Values:
                    return value is JObject values && values.Count <= 1 && values.Properties().All(p =>
                        (p.Name == SameAsSeed && p.Value.Type == JTokenType.Boolean && (bool)p.Value)
                        || ((p.Name == Only || p.Name == Exclude) && p.Value is JArray list && list.All(s => s.Type == JTokenType.String)));
                default:
                    return false;
            }
        }

        private static bool IsNumber(JToken token) =>
            (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) && !double.IsNaN((double)token) && !double.IsInfinity((double)token);

        // set の項目の今の値。設定になければ絞らない値（include）
        public static string Mode(IDictionary<string, JToken> chosen, string id) =>
            chosen != null && chosen.TryGetValue(id, out var value) && value?.Type == JTokenType.String ? (string)value : Include;

        // values の値「起点の譜面と同じ値の組」（契約1 の絞り込み、2026-11-17）
        public const string SameAsSeed = "sameAsSeed";

        // values の項目の札が回る値: 絞らない（null）→ 起点と同じ（{"sameAsSeed": true}）→ 選択肢のそれぞれ「だけ」
        // （{"only": [c]}）→ 絞らない
        public static List<JToken> ValuesCycle(IList<string> choices)
        {
            var cycle = new List<JToken> { null, new JObject { [SameAsSeed] = true } };
            var listed = (choices ?? new List<string>()).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            cycle.AddRange(listed.Select(c => (JToken)new JObject { [Only] = new JArray(c) }));
            return cycle;
        }

        // values の項目の今の値。設定になければ絞らない（null）
        public static JToken Value(IDictionary<string, JToken> chosen, string id) =>
            chosen != null && chosen.TryGetValue(id, out var value) && value is JObject ? value : null;

        // values の札を押したときの次の値。今の値が回る値のどれでもなければ（選択肢が変わった）、絞らないの次から
        public static JToken NextValue(JToken current, IList<string> choices)
        {
            var cycle = ValuesCycle(choices);
            var at = Math.Max(0, cycle.FindIndex(v => JToken.DeepEquals(v, current)));
            return cycle[(at + 1) % cycle.Count];
        }

        // 札を押したときの次の値（絞らない → 外す → だけ → 絞らない）。modes を渡せば、そこにない値は飛ばす
        public static string Next(string current, IEnumerable<string> modes = null)
        {
            var allowed = modes?.ToList();
            var order = Cycle.Where(m => allowed == null || allowed.Contains(m)).ToList();
            if (order.Count == 0)
            {
                return current;
            }
            var at = order.IndexOf(current);
            return order[(at + 1) % order.Count];
        }
    }
}
