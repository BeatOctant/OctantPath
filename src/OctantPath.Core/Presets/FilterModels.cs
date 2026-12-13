using System;
using System.Collections.Generic;
using System.Linq;
using OctantPath.Core.Languages;
using OctantPath.Core.Recommendations;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OctantPath.Core.Presets
{
    // GET /v1/presets の filters の 1 つ（契約3 の Filter）。推薦の母集団を決める絞り込みで、値を解釈するのは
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
        // values だけ。使える比べ方（any・all・none のうち。契約1 の絞り込み）。MOD は知っていてここにある比べ方だけを使う
        [JsonProperty("ops")] public List<string> Ops { get; set; }

        public bool Offers(string op) => Ops != null && Ops.Contains(op);

        [JsonIgnore] public string Label { get => Lang.Pick(LabelText); set => LabelText = value; }
        [JsonIgnore] public string Hint { get => Lang.Pick(HintText); set => HintText = value; }
    }

    // 絞り込みの値の決まり。MOD と Desktop で同じものを使う
    public static class FilterRules
    {
        public const string Exclude = "exclude";
        public const string Include = "include";
        public const string Only = "only";

        // values の比べ方（契約1 の絞り込み）: どれかを持つ、すべてを持つ、どれも持たない。比べ方の値は文字列のリストか Seed
        public const string Any = "any";
        public const string All = "all";
        public const string NoneOf = "none";
        // values の比べ方の値で、起点の譜面の値を指すもの
        public const string Seed = "seed";

        // 絵を MOD が持つ項目（ほかの項目の札は汎用の絵）。遊んだマップ、難しさの上限、譜面が使う mod（契約2）
        public const string Known = "player.known";
        public const string OutOfRange = "player.outOfRange";
        public const string Mods = "db.mods";

        // 板で切り替える項目（絞り込みの帯に出す）: 遊んだマップと難しさの上限、ゲーム側の項目（GameFilters）、db の set と values
        // （DB が足した項目を MOD を直さずに試せるように）。ほかの player の項目と range は板に出さず、設定の値だけを送る
        public static bool OnPanel(FilterItem item) =>
            item != null && !string.IsNullOrEmpty(item.Id)
            && (item.Id == Known || item.Id == OutOfRange || item.Source == GameFilters.Source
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
            item.Type == FilterItem.Set ? (JToken)Next((string)Current(chosen, item), item.Modes) : NextValue(Current(chosen, item), item);

        // 札が灯っているか（絞らない値でない）。values は、絞る比べ方を 1 つでも持てば灯る（{"all": []} と {"none": []} は
        // 絞らない。{"any": []} は何も残さないので絞る）
        public static bool IsOn(JToken value)
        {
            if (value == null)
            {
                return false;
            }
            if (value.Type == JTokenType.String)
            {
                return (string)value != Include;
            }
            if (value is JObject ops)
            {
                return ops.Properties().Any(p => p.Name == Any || !(p.Value is JArray list && list.Count == 0));
            }
            return true;
        }

        // 札の説明: 項目の名前と、今の値を表す語（文にしない）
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
            var parts = (value as JObject)?.Properties().Select(p => OpHint(label, p.Name, p.Value)).Where(t => t != null).ToList();
            return parts != null && parts.Count > 0 ? string.Join(" / ", parts) : Lang.T("tile.off", new { label });
        }

        // values の比べ方 1 つの説明。絞らない比べ方は null。どれかは「Mods: Any of A, B only」、すべては「Mods: All of A, B only」
        private static string OpHint(string label, string op, JToken listed)
        {
            if (listed.Type == JTokenType.String)
            {
                return (string)listed != Seed ? null
                    : op == All ? Lang.T("tile.sameAsSeed", new { label })
                    : op == Any ? Lang.T("tile.sameAsSeedAny", new { label })
                    : op == NoneOf ? Lang.T("tile.withoutSeed", new { label })
                    : null;
            }
            var names = (listed as JArray)?.Select(t => ChoiceLabel((string)t)).ToList() ?? new List<string>();
            switch (op)
            {
                case Any:
                    // {"any": []} は何も残さない（OctantVector の決まり）
                    return names.Count > 0 ? Lang.T("tile.anyOf", new { label, value = string.Join(", ", names) }) : Lang.T("tile.none", new { label });
                case All:
                    return names.Count > 0 ? Lang.T("tile.allOf", new { label, value = string.Join(", ", names) }) : null;
                case NoneOf:
                    return names.Count > 0 ? Lang.T("tile.without", new { value = string.Join(", ", names) }) : null;
                default:
                    return null;
            }
        }

        // 板の絞り込みの帯に出す文: 板で切り替えられる項目（OnPanel）のうち、絞っているもの（IsOn）の説明（Hint）を一覧の順に。
        // 同じ id が 2 度あれば初めのものだけ
        public static List<string> Summary(IDictionary<string, JToken> chosen, IEnumerable<FilterItem> listed) =>
            (listed ?? Enumerable.Empty<FilterItem>()).Where(OnPanel).GroupBy(f => f.Id).Select(g => g.First())
                .Select(item => (Item: item, Value: Current(chosen, item)))
                .Where(p => IsOn(p.Value))
                .Select(p => Hint(p.Item, p.Value))
                .ToList();

        // 板の引き出しで、項目ごとに並べる値のボタン（値と語）。set は modes のうち すべて（絞らない）→ 除く → だけ の順、
        // values は 起点と同じ → 選択肢のそれぞれ（ValuesCycle から絞らないを除いたもの。何も選ばなければ絞らない）。range など知らない type は出さない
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
                return ValuesCycle(item).Where(v => v != null).Select(v =>
                    (v, ChoiceOf(item, v) is string choice ? ChoiceLabel(choice) : Lang.T("drawer.sameAsSeed"))).ToList();
            }
            return new List<(JToken, string)>();
        }

        // 引き出しの values の行の右に並べる、選んだ値の比べ方の切り替え（どれか｜すべて）。一覧の ops がどちらも持ち、選択肢が
        // あるときだけ。値は比べ方の名前（文字列）で、Pick と IsChosen が values の値に読み替える
        public static List<(JToken Value, string Label)> MatchOptions(FilterItem item) =>
            item?.Type == FilterItem.Values && item.Offers(Any) && item.Offers(All) && Listed(item.Choices).Count > 0
                ? new List<(JToken, string)> { (Any, Lang.T("drawer.matchAny")), (All, Lang.T("drawer.matchAll")) }
                : new List<(JToken, string)>();

        // 選択肢の見せる名前: 末尾の " Extensions" を外す（Noodle Extensions → Noodle、Mapping Extensions → Mapping。板の幅に収めるため。
        // 送る値は元のまま）
        private const string ExtensionsSuffix = " Extensions";

        public static string ChoiceLabel(string choice) =>
            choice != null && choice.EndsWith(ExtensionsSuffix, StringComparison.Ordinal) && choice.Length > ExtensionsSuffix.Length
                ? choice.Substring(0, choice.Length - ExtensionsSuffix.Length)
                : choice;

        // 値のボタンが灯るか。set は Current の語、values は Current の値と比べる。values の選択肢のボタン（{"any": [c]}）は、
        // 今の値の選んだ値（any か all のリスト）がその選択肢を含めば灯る（複数を選べる）。比べ方の切り替えは、今の比べ方
        // （選んだ値も起点と同じもなければ any）なら灯る。起点と同じのボタンは、比べ方によらず今の値が起点と同じなら灯る
        public static bool IsChosen(IDictionary<string, JToken> chosen, FilterItem item, JToken option)
        {
            var current = Current(chosen, item);
            if (MatchOf(item, option) is string match)
            {
                return (CurrentOp(current) ?? Any) == match;
            }
            if (ChoiceOf(item, option) is string choice)
            {
                return PickedOp(current) is string op && ((JArray)current[op]).Any(t => (string)t == choice);
            }
            if (item?.Type == FilterItem.Values && IsSeedButton(option))
            {
                return CurrentOp(current) is string seedOp && current[seedOp].Type == JTokenType.String;
            }
            return JToken.DeepEquals(current, option);
        }

        // 引き出しの値のボタンを押したときの次の値。
        // - 選択肢のボタン: 今の選んだ値（any か all）にその選択肢を足すか外す。並びは一覧の choices の順。比べ方は今のまま
        //   （選んだ値がなければ any）。最後の 1 つを外すと、any なら絞らない（null）、all なら {"all": []}（絞らずに比べ方を覚える）
        // - 比べ方の切り替え: 選んだ値（起点と同じも）はそのままで比べ方を替える。何も選んでいなければ替えない（MatchActive）
        // - 起点と同じ: 今の比べ方（なければ any）で {"<比べ方>": "seed"}。選んだ値は外す。もう起点と同じなら外す（絞らない）
        // - set の値: その値だけにする
        // values で引き出しが変えるのは選んだ値の比べ方（any か all）だけ。ほかの比べ方（設定に書いた none など）はそのまま残す
        public static JToken Pick(IDictionary<string, JToken> chosen, FilterItem item, JToken option)
        {
            var current = Current(chosen, item);
            var op = CurrentOp(current);
            var picked = PickedOp(current) == null ? new List<string>() : ((JArray)current[op]).Select(t => (string)t).ToList();
            var seeded = op != null && current[op].Type == JTokenType.String;
            if (MatchOf(item, option) is string match)
            {
                return seeded ? Keep(current, new JObject { [match] = Seed }, op, match)
                    : picked.Count > 0 ? Keep(current, Picked(item, match, picked), op, match)
                    : current?.DeepClone();
            }
            if (item?.Type == FilterItem.Values && IsSeedButton(option))
            {
                return seeded ? Keep(current, Picked(item, op, new List<string>()), op)
                    : Keep(current, new JObject { [SeedOp(item, op)] = Seed }, op, SeedOp(item, op));
            }
            if (!(ChoiceOf(item, option) is string choice))
            {
                return option?.DeepClone();
            }
            if (!picked.Remove(choice))
            {
                picked.Add(choice);
            }
            return Keep(current, Picked(item, op ?? Any, picked), op);
        }

        private static JObject Picked(FilterItem item, string op, List<string> picked)
        {
            if (picked.Count == 0)
            {
                return op == All ? new JObject { [All] = new JArray() } : null;
            }
            var order = Listed(item.Choices).Where(picked.Contains).ToList();
            order.AddRange(picked.Where(c => !order.Contains(c)).Distinct().OrderBy(c => c, StringComparer.Ordinal));
            return new JObject { [op] = new JArray(order) };
        }

        // 今の値の比べ方のうち、変える比べ方（replaced）を外して next の比べ方を足した値。何も残らなければ絞らない（null）
        private static JToken Keep(JToken current, JObject next, params string[] replaced)
        {
            var kept = current is JObject o ? (JObject)o.DeepClone() : new JObject();
            foreach (var name in replaced.Where(n => n != null))
            {
                kept.Remove(name);
            }
            foreach (var p in next?.Properties() ?? Enumerable.Empty<JProperty>())
            {
                kept[p.Name] = p.Value.DeepClone();
            }
            return kept.Count > 0 ? kept : null;
        }

        // 比べ方の切り替えが効くか: 選択肢か起点と同じを選んでいるとき。効かないあいだ、引き出しは切り替えを薄く出す
        public static bool MatchActive(IDictionary<string, JToken> chosen, FilterItem item)
        {
            var current = Current(chosen, item);
            return CurrentOp(current) is string op && (current[op].Type == JTokenType.String || ((JArray)current[op]).Count > 0);
        }

        // values の値が比べ方 1 つ（any か all）で、その値が文字列のリストか起点と同じなら、その比べ方。ほかは null
        // values の値の、引き出しで選ぶ比べ方（any か all で、値が文字列のリストか起点と同じのもの。初めのもの）。ほかの比べ方は見ない
        private static string CurrentOp(JToken value) =>
            (value as JObject)?.Properties().FirstOrDefault(p => (p.Name == Any || p.Name == All)
                && (p.Value is JArray || (p.Value.Type == JTokenType.String && (string)p.Value == Seed)))?.Name;

        // 起点と同じのボタンの値（ValuesCycle の SameAsSeed）か
        private static bool IsSeedButton(JToken option) => JToken.DeepEquals(option, SameAsSeed());

        // 起点と同じに使う比べ方: 今の比べ方（なければ any）。項目がその比べ方を持たなければ、持っているほう
        private static string SeedOp(FilterItem item, string op)
        {
            var wanted = op ?? Any;
            return item.Offers(wanted) ? wanted : wanted == Any ? All : Any;
        }

        // 引き出しで選ぶ比べ方（CurrentOp）が選んだ値（文字列のリスト）なら、その比べ方。ほかは null
        private static string PickedOp(JToken value) =>
            CurrentOp(value) is string op && value[op] is JArray ? op : null;

        // values の選択肢のボタンの値（{"any": [c]}）なら、その選択肢 c。ほかは null
        private static string ChoiceOf(FilterItem item, JToken option) =>
            item?.Type == FilterItem.Values && option is JObject o && o.Count == 1 && o[Any] is JArray list && list.Count == 1 && list[0].Type == JTokenType.String
                ? (string)list[0]
                : null;

        // values の比べ方の切り替えのボタンの値（"any" か "all"）なら、その比べ方。ほかは null
        private static string MatchOf(FilterItem item, JToken option) =>
            item?.Type == FilterItem.Values && option?.Type == JTokenType.String && ((string)option == Any || (string)option == All)
                ? (string)option
                : null;

        private static List<string> Listed(IList<string> choices) =>
            (choices ?? new List<string>()).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();

        // 引き出しの行の組み方: 板で切り替える項目（OnPanel、同じ id は初めのもの）を一覧の順に、値（比べ方の切り替えも数える）が 3 つまでの項目は 2 つで 1 行、
        // 4 つ以上の項目は 1 つで 1 行にする
        public const int HalfRowOptions = 3;

        public static List<List<FilterItem>> DrawerRows(IEnumerable<FilterItem> listed)
        {
            var rows = new List<List<FilterItem>>();
            List<FilterItem> half = null;
            foreach (var item in (listed ?? Enumerable.Empty<FilterItem>()).Where(OnPanel).GroupBy(f => f.Id).Select(g => g.First()))
            {
                if (Options(item).Count + MatchOptions(item).Count > HalfRowOptions)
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

        // ToSend から、板で切り替える項目（OnPanel）を除いたもの。結果画面の Up next で絞り込みを切ったときに送る。
        // 板に札のない項目（削除したマップ・Downvote したマップなど）は、切っても設定の値のまま送る
        public static Dictionary<string, JToken> ToSendWithoutPanel(IDictionary<string, JToken> chosen, IEnumerable<FilterItem> listed)
        {
            var onPanel = new HashSet<string>((listed ?? Enumerable.Empty<FilterItem>()).Where(OnPanel).Select(f => f.Id));
            return ToSend(chosen, listed).Where(p => !onPanel.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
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
                    // 比べ方は一覧の ops にあるもの、比べ方の値は文字列のリストか Seed。2 つ以上の比べ方はすべてを満たすもの
                    return value is JObject values && values.Properties().All(p => item.Offers(p.Name)
                        && ((p.Value.Type == JTokenType.String && (string)p.Value == Seed)
                            || (p.Value is JArray list && list.All(s => s.Type == JTokenType.String))));
                default:
                    return false;
            }
        }

        private static bool IsNumber(JToken token) =>
            (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) && !double.IsNaN((double)token) && !double.IsInfinity((double)token);

        // set の項目の今の値。設定になければ絞らない値（include）
        public static string Mode(IDictionary<string, JToken> chosen, string id) =>
            chosen != null && chosen.TryGetValue(id, out var value) && value?.Type == JTokenType.String ? (string)value : Include;

        // values の値「起点の譜面の値をすべて持つ」（契約1 の絞り込み）
        public static JObject SameAsSeed() => new JObject { [All] = Seed };

        // values の項目の札が回る値: 絞らない（null）→ 起点と同じ（{"all": "seed"}、ops に all があるとき）→ 選択肢のそれぞれ
        // （{"any": [c]}、ops に any があるとき）→ 絞らない
        public static List<JToken> ValuesCycle(FilterItem item)
        {
            var cycle = new List<JToken> { null };
            if (item != null && item.Offers(All))
            {
                cycle.Add(SameAsSeed());
            }
            if (item != null && item.Offers(Any))
            {
                cycle.AddRange(Listed(item.Choices).Select(c => (JToken)new JObject { [Any] = new JArray(c) }));
            }
            return cycle;
        }

        // values の項目の今の値。設定になければ絞らない（null）
        public static JToken Value(IDictionary<string, JToken> chosen, string id) =>
            chosen != null && chosen.TryGetValue(id, out var value) && value is JObject ? value : null;

        // values の札を押したときの次の値。今の値が回る値のどれでもなければ（選択肢が変わった）、絞らないの次から
        public static JToken NextValue(JToken current, FilterItem item)
        {
            var cycle = ValuesCycle(item);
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

    // ゲーム側の事実の項目（契約1 の絞り込みの元 game）。OctantVector の一覧に来て、値の扱いはほかの項目と同じ（設定の filters に持ち、
    // params.filters で送り、手札の値が勝つ）。集合は OctantVector には分からないので、MOD が作って要求の gameSets で渡す
    public static class GameFilters
    {
        public const string Source = "game";
        // 持っているマップ（曲選択に入っているマップ）
        public const string Installed = "game.installed";

        // 使える一覧: 集合を作れない game の項目（supplied にない id）を除き、作れる game の項目を遊んだマップ（player.known）の次に並べる
        // （引き出しで同じ行に並ぶ）。遊んだマップがなければ元の位置のまま
        public static List<FilterItem> Usable(IEnumerable<FilterItem> listed, ICollection<string> supplied)
        {
            var list = (listed ?? Enumerable.Empty<FilterItem>()).Where(f => f != null).ToList();
            var game = list.Where(f => f.Source == Source).ToList();
            list.RemoveAll(f => f.Source == Source);
            var usable = game.Where(f => supplied != null && supplied.Contains(f.Id)).ToList();
            var at = list.FindIndex(f => f.Id == FilterRules.Known);
            if (at < 0)
            {
                return (listed ?? Enumerable.Empty<FilterItem>()).Where(f => f != null && (f.Source != Source || usable.Contains(f))).ToList();
            }
            list.InsertRange(at + 1, usable);
            return list;
        }

        // 要求の gameSets に、使える一覧にある game の項目の集合を入れる。手札が自分の値を書くこともあるので、利用者の値によらず送る。
        // 集合を今は作れない項目（作る関数が null を返す。曲の読み込み中など）は入れない: OctantVector はその絞り込みを使わず ignoredFilters に
        // 入れる。空の集合（[]）は「1 つもない」という事実なので送る
        public static void AddSets(RecommendationRequest request, IEnumerable<FilterItem> usable, IDictionary<string, Func<IEnumerable<string>>> sets)
        {
            if (request == null || sets == null)
            {
                return;
            }
            foreach (var item in (usable ?? Enumerable.Empty<FilterItem>()).Where(f => f?.Source == Source))
            {
                if (sets.TryGetValue(item.Id, out var make) && make() is IEnumerable<string> set)
                {
                    request.GameSets = request.GameSets ?? new Dictionary<string, List<string>>();
                    request.GameSets[item.Id] = set.Where(h => h != null).Distinct().ToList();
                }
            }
        }
    }
}
