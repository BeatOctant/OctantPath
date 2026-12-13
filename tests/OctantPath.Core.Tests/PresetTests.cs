using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OctantPath.Core.Connection;
using OctantPath.Core.Languages;
using OctantPath.Core.Presets;
using OctantPath.Core.Recommendations;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace OctantPath.Core.Tests
{
    // プリセット（OctantSpecs plans/presets.md）: 一覧をボタンにする決まりと、押したときの要求
    public class PresetTests
    {
        private static readonly List<string> AllOps = new List<string> { "any", "all", "none" };

        private static PresetsResponse Example() => JsonConvert.DeserializeObject<PresetsResponse>(OctantSpecsExamples.Text("presets.response.json"));

        [Fact]
        public void ReadsTheExampleListInOrder()
        {
            var list = Example();
            Assert.False(string.IsNullOrEmpty(list.Revision));
            Assert.Equal(new[] { "all", "song", "chart", "genre", "challenge", "again" }, list.Presets.Select(p => p.Id));
            var genre = list.Presets.Single(p => p.Id == "genre");
            Assert.Equal(new[] { "jpop", "rock" }, genre.Inputs[0].Options.Select(o => o.Value));
        }

        [Fact]
        public void ShowsAllExamplePresetsBesideTheSongList()
        {
            Assert.Equal(Example().Presets.Select(p => p.Id), PresetRules.Shown(Example().Presets, true).Select(p => p.Id));
        }

        [Fact]
        public void HidesPresetsThatNeedASeedWhereThereIsNone()
        {
            Assert.Equal(new[] { "genre", "challenge", "again" }, PresetRules.Shown(Example().Presets, false).Select(p => p.Id));
        }

        [Fact]
        public void HidesUnknownInputKindsUnlessOptional()
        {
            var presets = new List<Preset>
            {
                new Preset { Id = "future", Label = "未来", Inputs = { new PresetInput { Kind = "range" } } },
                new Preset { Id = "soft", Label = "任意", Inputs = { new PresetInput { Kind = "range", Optional = true } } },
                new Preset { Id = "empty", Label = "空", Inputs = { new PresetInput { Kind = PresetInput.Choice, Name = "genre" } } },
            };
            Assert.Equal(new[] { "soft" }, PresetRules.Shown(presets, true).Select(p => p.Id));
        }

        [Fact]
        public void WritesThePresetRequestInTheExampleShape()
        {
            var example = OctantSpecsExamples.Json("recommendations.request.preset.json");
            var genre = Example().Presets.Single(p => p.Id == "genre");
            var request = PresetRules.Request(genre, new ChartRef { Hash = "1111111111111111111111111111111111111111", Characteristic = "Standard", Difficulty = "Expert" },
                new Dictionary<string, string> { ["genre"] = "jpop" }, (int)example["count"]);
            request.Exclude = example["exclude"].ToObject<List<ExcludeEntry>>();
            request.Params = example["params"].ToObject<Dictionary<string, JToken>>();
            var written = JObject.Parse(JsonConvert.SerializeObject(request));
            // 起点を使わないプリセットには起点を送らない。重み・狙い・ジャンルの語も送らない
            Assert.True(JToken.DeepEquals(example, written), written.ToString());
        }

        [Fact]
        public void NamesTheGenreWordTheHandChoseByItsLabelOrTheWordItself()
        {
            var preset = JsonConvert.DeserializeObject<Preset>(@"{""id"":""your_genre"",""label"":""Your genre"",""genreLabels"":{""jazz music"":""Jazz""}}");
            Assert.Equal("Jazz", preset.GenreLabels["jazz music"]);
            CandidateReason Reason(string genre, string hand = null) => new CandidateReason { Genre = genre, Hand = hand };
            Assert.Equal("Jazz", PresetRules.GenreName(preset, new[] { Reason("jazz music"), Reason("jazz music") }));
            Assert.Equal("techno music", PresetRules.GenreName(preset, new[] { Reason("techno music") }));
            // 語がない・語が揃わない・手札を混ぜた・候補がない、のときは出さない
            Assert.Null(PresetRules.GenreName(preset, new[] { Reason(null) }));
            Assert.Null(PresetRules.GenreName(preset, new[] { Reason("jazz music"), Reason("techno music") }));
            Assert.Null(PresetRules.GenreName(preset, new[] { Reason("jazz music"), Reason(null) }));
            Assert.Null(PresetRules.GenreName(preset, new[] { Reason("jazz music", "your_genre") }));
            Assert.Null(PresetRules.GenreName(preset, new CandidateReason[0]));
            Assert.Equal("jazz music", PresetRules.GenreName(new Preset(), new[] { Reason("jazz music") }));
        }

        [Fact]
        public void SendsTheSeedOnlyForPresetsThatUseIt()
        {
            var seed = new ChartRef { Hash = "1111111111111111111111111111111111111111", Characteristic = "Standard", Difficulty = "Expert" };
            var song = JObject.Parse(JsonConvert.SerializeObject(PresetRules.Request(Example().Presets.Single(p => p.Id == "song"), seed, null, 30)));
            Assert.Equal("song", (string)song["preset"]);
            Assert.Equal(seed.Hash, (string)song["seed"]["hash"]);
            Assert.Null(song["difficulty"]);
            Assert.Null(song["weights"]);
            Assert.Null(song["choices"]);
            var again = JObject.Parse(JsonConvert.SerializeObject(PresetRules.Request(Example().Presets.Single(p => p.Id == "again"), seed, null, 30)));
            Assert.Null(again["seed"]);
        }

        [Fact]
        public void SendsTheChosenFiltersAsParams()
        {
            var song = Example().Presets.Single(p => p.Id == "song");
            var filters = new Dictionary<string, JToken> { ["player.known"] = "exclude", ["player.outOfRange"] = "exclude" };
            var sent = JObject.Parse(JsonConvert.SerializeObject(PresetRules.Request(song, null, null, 30, filters)));
            Assert.True(JToken.DeepEquals(JObject.FromObject(filters), sent["params"]["filters"]));
            Assert.Null(sent["difficulty"]);
            var none = JObject.Parse(JsonConvert.SerializeObject(PresetRules.Request(song, null, null, 30, new Dictionary<string, JToken>())));
            Assert.Null(none["params"]);
            var more = JObject.Parse(JsonConvert.SerializeObject(Mix.MixDraftRules.TopUpRequest(song, null, null, 5, new[] { "a" }, filters)));
            Assert.Equal("exclude", (string)more["params"]["filters"]["player.known"]);
        }

        [Fact]
        public void ReadsTheFilterList()
        {
            var filters = Example().Filters;
            Assert.Equal("player.known", filters[0].Id);
            Assert.Equal("player", filters[0].Source);
            Assert.Equal(FilterItem.Set, filters[0].Type);
            Assert.Equal(new[] { "exclude", "include", "only" }, filters[0].Modes);
            Assert.False(string.IsNullOrEmpty(filters[0].Label));
            var days = filters.Single(f => f.Id == "player.daysSincePlayed");
            Assert.Equal(FilterItem.Range, days.Type);
            Assert.Equal("days", days.Unit);
            Assert.Equal(new[] { "exclude", "include" }, filters.Single(f => f.Id == "player.outOfRange").Modes);
        }

        // 送るのは一覧にある id の、合う値だけ（一覧にない id・modes にない値・形の違う値・知らない type は送らない）
        [Fact]
        public void SendsOnlyListedFiltersWithFittingValues()
        {
            var listed = Example().Filters.Concat(new[]
            {
                new FilterItem { Id = "db.length", Source = "db", Type = FilterItem.Range, Unit = "seconds" },
                new FilterItem { Id = "db.tags", Source = "db", Type = FilterItem.Values, Ops = AllOps },
                new FilterItem { Id = "db.future", Source = "db", Type = "tree" },
            }).ToList();
            var chosen = new Dictionary<string, JToken>
            {
                ["player.known"] = "only",
                ["player.outOfRange"] = "only",
                ["player.deleted"] = JObject.Parse("{\"min\": 1}"),
                ["player.daysSincePlayed"] = JObject.Parse("{\"min\": 30}"),
                ["db.length"] = JObject.Parse("{\"min\": 200, \"max\": 100}"),
                ["db.tags"] = JObject.Parse("{\"any\": [\"tech\"]}"),
                ["db.future"] = "exclude",
                ["db.unlisted"] = JObject.Parse("{\"min\": 1}"),
            };
            var sent = FilterRules.ToSend(chosen, listed);
            Assert.Equal(new[] { "db.tags", "player.daysSincePlayed", "player.known" }, sent.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Empty(FilterRules.ToSend(chosen, null));
        }

        // 板の札の項目（遊んだマップ・難しさの上限・db の set と values）だけを外し、札のない項目はそのまま送る
        [Fact]
        public void LeavesOutOnlyPanelFilters()
        {
            var listed = Example().Filters.Concat(new[]
            {
                new FilterItem { Id = "player.deleted", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include" } },
                new FilterItem { Id = "db.tags", Source = "db", Type = FilterItem.Values, Ops = AllOps },
            }).ToList();
            var chosen = new Dictionary<string, JToken>
            {
                ["player.known"] = "exclude",
                ["player.outOfRange"] = "exclude",
                ["player.deleted"] = "exclude",
                ["player.daysSincePlayed"] = JObject.Parse("{\"min\": 30}"),
                ["db.tags"] = JObject.Parse("{\"any\": [\"tech\"]}"),
            };
            var sent = FilterRules.ToSendWithoutPanel(chosen, listed);
            Assert.Equal(new[] { "player.daysSincePlayed", "player.deleted" }, sent.Keys.OrderBy(k => k, StringComparer.Ordinal));
        }

        [Fact]
        public void CyclesThePlayedMapsTile()
        {
            Assert.Equal("exclude", FilterRules.Next("include"));
            Assert.Equal("only", FilterRules.Next("exclude"));
            Assert.Equal("include", FilterRules.Next("only"));
            Assert.Equal("exclude", FilterRules.Next("include", new[] { "exclude", "include" }));
            Assert.Equal("include", FilterRules.Mode(new Dictionary<string, JToken>(), "player.known"));
        }

        [Fact]
        public void CyclesTheModsTileThroughSameAsSeedThenEachChoice()
        {
            var choices = new[] { "Chroma", "Vivify" };
            var item = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Choices = choices.ToList() };
            var same = JObject.Parse("{\"all\": \"seed\"}");
            var withChroma = JObject.Parse("{\"any\": [\"Chroma\"]}");
            var withVivify = JObject.Parse("{\"any\": [\"Vivify\"]}");
            Assert.True(JToken.DeepEquals(same, FilterRules.NextValue(null, item)));
            Assert.True(JToken.DeepEquals(withChroma, FilterRules.NextValue(same, item)));
            Assert.True(JToken.DeepEquals(withVivify, FilterRules.NextValue(withChroma, item)));
            Assert.Null(FilterRules.NextValue(withVivify, item));
            // 選択肢が変わって今の値が回る値にないときは、絞らないの次から
            Assert.True(JToken.DeepEquals(same, FilterRules.NextValue(JObject.Parse("{\"any\": [\"Noodle Extensions\"]}"), item)));
            Assert.Null(FilterRules.Value(new Dictionary<string, JToken> { ["db.mods"] = "only" }, "db.mods"));
            // ops にない比べ方は回さない
            var anyOnly = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = new List<string> { "any" }, Choices = choices.ToList() };
            Assert.True(JToken.DeepEquals(withChroma, FilterRules.NextValue(null, anyOnly)));
        }

        [Fact]
        public void FitsValuesOpsTheListOffersWithListsOrTheSeed()
        {
            var item = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Choices = new List<string> { "Chroma" } };
            foreach (var good in new[] { "{}", "{\"any\": []}", "{\"all\": \"seed\"}", "{\"all\": [\"Chroma\"], \"none\": [\"Vivify\"]}" })
            {
                Assert.True(FilterRules.Fits(item, JObject.Parse(good)), good);
            }
            // 前の形、一覧にない比べ方、リストでも seed でもない値は合わない
            foreach (var bad in new[] { "{\"only\": [\"Chroma\"]}", "{\"exclude\": []}", "{\"sameAsSeed\": true}", "{\"any\": \"Chroma\"}", "{\"all\": [1]}" })
            {
                Assert.False(FilterRules.Fits(item, JObject.Parse(bad)), bad);
            }
            Assert.False(FilterRules.Fits(new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values }, JObject.Parse("{\"any\": []}")));
            Assert.False(FilterRules.Fits(new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = new List<string> { "any" } }, JObject.Parse("{\"all\": []}")));
        }

        [Fact]
        public void MakesTilesForTheListedPanelFiltersAndStepsThemByType()
        {
            var mods = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Label = "Mods", Choices = new List<string> { "Chroma" } };
            var known = new FilterItem { Id = "player.known", Source = "player", Type = FilterItem.Set, Label = "Played maps", Modes = new List<string> { "exclude", "include", "only" } };
            var future = new FilterItem { Id = "db.future", Source = "db", Type = FilterItem.Set, Label = "Future", Modes = new List<string> { "exclude", "include" } };
            var liked = new FilterItem { Id = "player.liked", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include", "only" } };
            var length = new FilterItem { Id = "db.length", Source = "db", Type = FilterItem.Range };
            Assert.True(FilterRules.OnPanel(mods) && FilterRules.OnPanel(known) && FilterRules.OnPanel(future));
            Assert.False(FilterRules.OnPanel(liked) || FilterRules.OnPanel(length));
            var chosen = new Dictionary<string, JToken> { ["player.known"] = "exclude" };
            Assert.Equal("only", (string)FilterRules.Step(chosen, known));
            Assert.Equal("exclude", (string)FilterRules.Step(chosen, future));  // include (not set) -> exclude
            Assert.True(FilterRules.IsOn(FilterRules.Current(chosen, known)) && !FilterRules.IsOn(FilterRules.Current(chosen, future)));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": \"seed\"}"), FilterRules.Step(chosen, mods)));
            // 一覧の modes に合わない値は送られないので、札も灯らず、絞らない値の次へ進む
            var cap = new FilterItem { Id = "player.outOfRange", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include" } };
            var odd = new Dictionary<string, JToken> { ["player.outOfRange"] = "only", ["db.mods"] = JObject.Parse("{\"sameAsSeed\": false}") };
            Assert.False(FilterRules.IsOn(FilterRules.Current(odd, cap)) || FilterRules.IsOn(FilterRules.Current(odd, mods)));
            Assert.Equal("exclude", (string)FilterRules.Step(odd, cap));
        }

        [Fact]
        public void PicksSeveralChoicesOfAValuesFilterInTheDrawer()
        {
            var mods = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Label = "Mods", Choices = new List<string> { "Chroma", "Noodle Extensions", "Vivify" } };
            var options = FilterRules.Options(mods);
            JToken Button(string label) => options.First(o => o.Label == label).Value;
            var chosen = new Dictionary<string, JToken>();

            // 選択肢のボタンは足したり外したりする。並びは choices の順
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Vivify"));
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Chroma"));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": [\"Chroma\", \"Vivify\"]}"), chosen["db.mods"]));
            Assert.True(FilterRules.IsChosen(chosen, mods, Button("Chroma")) && FilterRules.IsChosen(chosen, mods, Button("Vivify")));
            Assert.False(FilterRules.IsChosen(chosen, mods, Button("Noodle")) || FilterRules.IsChosen(chosen, mods, Button(Lang.T("drawer.sameAsSeed"))));
            Assert.Equal(Lang.T("tile.anyOf", new { label = "Mods", value = "Chroma, Vivify" }), FilterRules.Hint(mods, chosen["db.mods"]));

            // 最後の 1 つを外せば絞らない
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Chroma"));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": [\"Vivify\"]}"), chosen["db.mods"]));
            Assert.Null(FilterRules.Pick(chosen, mods, Button("Vivify")));

            // 起点と同じはその値だけにし、起点と同じから選択肢を押せばその選択肢だけになる。起点と同じをもう一度押せば絞らない
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button(Lang.T("drawer.sameAsSeed")));
            Assert.True(FilterRules.IsChosen(chosen, mods, Button(Lang.T("drawer.sameAsSeed"))));
            Assert.Null(FilterRules.Pick(chosen, mods, Button(Lang.T("drawer.sameAsSeed"))));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": [\"Noodle Extensions\"]}"), FilterRules.Pick(chosen, mods, Button("Noodle"))));

            // set のボタンはその値
            var known = new FilterItem { Id = "player.known", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include", "only" } };
            Assert.Equal("exclude", (string)FilterRules.Pick(chosen, known, "exclude"));
        }

        [Fact]
        public void SameAsSeedFollowsTheMatchSwitch()
        {
            var mods = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Label = "Mods", Choices = new List<string> { "Chroma", "Vivify" } };
            var options = FilterRules.Options(mods);
            JToken Button(string label) => options.First(o => o.Label == label).Value;
            var match = FilterRules.MatchOptions(mods);
            JToken Any = match[0].Value, All = match[1].Value;
            var chosen = new Dictionary<string, JToken>();

            // 比べ方が どれか のまま 起点と同じ を押すと {"any": "seed"}
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button(Lang.T("drawer.sameAsSeed")));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": \"seed\"}"), chosen["db.mods"]));
            Assert.True(FilterRules.IsChosen(chosen, mods, Button(Lang.T("drawer.sameAsSeed"))) && FilterRules.IsChosen(chosen, mods, Any));
            Assert.Equal(Lang.T("tile.sameAsSeedAny", new { label = "Mods" }), FilterRules.Hint(mods, chosen["db.mods"]));

            // 比べ方を替えても 起点と同じ のまま
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, All);
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": \"seed\"}"), chosen["db.mods"]));
            Assert.True(FilterRules.IsChosen(chosen, mods, Button(Lang.T("drawer.sameAsSeed"))) && FilterRules.IsChosen(chosen, mods, All));

            // 選択肢を押すと 起点と同じ は外れ、比べ方は残る
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Chroma"));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": [\"Chroma\"]}"), chosen["db.mods"]));

            // 起点と同じ を all で外すと、比べ方を覚えて絞らない
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button(Lang.T("drawer.sameAsSeed")));
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button(Lang.T("drawer.sameAsSeed")));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": []}"), chosen["db.mods"]));
            Assert.False(FilterRules.MatchActive(chosen, mods));
        }

        [Fact]
        public void SwitchesThePickedChoicesBetweenAnyAndAll()
        {
            var mods = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Label = "Mods", Choices = new List<string> { "Chroma", "Noodle Extensions", "Vivify" } };
            var options = FilterRules.Options(mods);
            JToken Button(string label) => options.First(o => o.Label == label).Value;
            var match = FilterRules.MatchOptions(mods);
            Assert.Equal(new[] { "any", "all" }, match.Select(m => (string)m.Value));
            Assert.Equal(new[] { Lang.T("drawer.matchAny"), Lang.T("drawer.matchAll") }, match.Select(m => m.Label));
            JToken Any = match[0].Value, All = match[1].Value;
            var chosen = new Dictionary<string, JToken>();

            // 何も選んでいなければ どれか が灯るが、切り替えは効かない
            Assert.True(FilterRules.IsChosen(chosen, mods, Any) && !FilterRules.IsChosen(chosen, mods, All));
            Assert.False(FilterRules.MatchActive(chosen, mods));
            Assert.Null(FilterRules.Pick(chosen, mods, All));

            // 選んでから すべて に替え、比べ方を保ったまま足す
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Vivify"));
            Assert.True(FilterRules.MatchActive(chosen, mods));
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, All);
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Chroma"));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": [\"Chroma\", \"Vivify\"]}"), chosen["db.mods"]));
            Assert.True(FilterRules.IsChosen(chosen, mods, Button("Chroma")) && FilterRules.IsOn(chosen["db.mods"]));
            Assert.Equal(Lang.T("tile.allOf", new { label = "Mods", value = "Chroma, Vivify" }), FilterRules.Hint(mods, chosen["db.mods"]));

            // 選んだ値はそのままで比べ方だけ替わる。どれかで最後を外すと絞らない
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Any);
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": [\"Chroma\", \"Vivify\"]}"), chosen["db.mods"]));
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, All);
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Chroma"));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": []}"), FilterRules.Pick(chosen, mods, Button("Vivify"))));

            // 起点と同じ（{"all": "seed"}）では すべて が灯り、どれか に替えると起点と同じのまま比べ方が替わる
            chosen["db.mods"] = FilterRules.SameAsSeed();
            Assert.True(FilterRules.IsChosen(chosen, mods, All));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": \"seed\"}"), FilterRules.Pick(chosen, mods, Any)));

            // 一覧の ops に all がないか、選択肢がなければ切り替えを出さない
            Assert.Empty(FilterRules.MatchOptions(new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = new List<string> { "any", "none" }, Choices = new List<string> { "Chroma" } }));
            Assert.Empty(FilterRules.MatchOptions(new FilterItem { Id = "db.mapper", Source = "db", Type = FilterItem.Values, Ops = AllOps }));
            // 帯: いくつもの比べ方は / でつなぎ、絞らない比べ方は書かない
            Assert.Equal(Lang.T("tile.allOf", new { label = "Mods", value = "Chroma" }) + " / " + Lang.T("tile.without", new { value = "Vivify" }),
                FilterRules.Hint(mods, JObject.Parse("{\"all\": [\"Chroma\"], \"none\": [\"Vivify\"]}")));
        }

        [Fact]
        public void TheDrawerKeepsTheOpsItDoesNotShow()
        {
            var mods = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Label = "Mods", Choices = new List<string> { "Chroma", "Noodle Extensions", "Vivify" } };
            var options = FilterRules.Options(mods);
            JToken Button(string label) => options.First(o => o.Label == label).Value;
            var match = FilterRules.MatchOptions(mods);
            JToken Any = match[0].Value, All = match[1].Value;
            var chosen = new Dictionary<string, JToken> { ["db.mods"] = JObject.Parse("{\"any\": [\"Chroma\"], \"none\": [\"Vivify\"]}") };

            // 引き出しは any・all だけを変え、設定に書いた none はそのまま
            Assert.True(FilterRules.IsChosen(chosen, mods, Button("Chroma")) && FilterRules.IsChosen(chosen, mods, Any));
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Noodle"));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": [\"Chroma\", \"Noodle Extensions\"], \"none\": [\"Vivify\"]}"), chosen["db.mods"]));
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, All);
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": [\"Chroma\", \"Noodle Extensions\"], \"none\": [\"Vivify\"]}"), chosen["db.mods"]));
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button(Lang.T("drawer.sameAsSeed")));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": \"seed\", \"none\": [\"Vivify\"]}"), chosen["db.mods"]));
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Any);
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": \"seed\", \"none\": [\"Vivify\"]}"), chosen["db.mods"]));
            // どれかで選んだものをすべて外しても none は残る
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button(Lang.T("drawer.sameAsSeed")));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"none\": [\"Vivify\"]}"), chosen["db.mods"]));
            Assert.True(FilterRules.IsOn(chosen["db.mods"]) && !FilterRules.MatchActive(chosen, mods));

            // none だけのときに選択肢を押すと、どれかが足される
            chosen["db.mods"] = FilterRules.Pick(chosen, mods, Button("Chroma"));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"none\": [\"Vivify\"], \"any\": [\"Chroma\"]}"), chosen["db.mods"]));

            // {"none": "seed"} の説明は「起点のものを除く」で、絞り込みなしにはならない
            Assert.Equal(Lang.T("tile.withoutSeed", new { label = "Mods" }), FilterRules.Hint(mods, JObject.Parse("{\"none\": \"seed\"}")));
            Assert.NotEqual(Lang.T("tile.off", new { label = "Mods" }), FilterRules.Hint(mods, JObject.Parse("{\"none\": \"seed\"}")));
        }

        [Fact]
        public void SummarizesTheFiltersInUseForTheStrip()
        {
            var known = new FilterItem { Id = "player.known", Source = "player", Type = FilterItem.Set, Label = "Played maps", Modes = new List<string> { "exclude", "include", "only" } };
            var cap = new FilterItem { Id = "player.outOfRange", Source = "player", Type = FilterItem.Set, Label = "Out of range", Modes = new List<string> { "exclude", "include" } };
            var mods = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Label = "Mods", Choices = new List<string> { "Chroma" } };
            var liked = new FilterItem { Id = "player.liked", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include", "only" } };
            var listed = new List<FilterItem> { known, cap, mods, liked, known };
            // 絞っていなければ何も出さない
            Assert.Empty(FilterRules.Summary(new Dictionary<string, JToken>(), listed));
            Assert.Empty(FilterRules.Summary(null, null));
            // 絞っているものだけを一覧の順に。板で切り替えない項目（player.liked）と、modes に合わない値は出さない
            var chosen = new Dictionary<string, JToken>
            {
                ["db.mods"] = JObject.Parse("{\"any\": [\"Chroma\"]}"),
                ["player.known"] = "exclude",
                ["player.outOfRange"] = "only",
                ["player.liked"] = "exclude",
            };
            Assert.Equal(new[] { FilterRules.Hint(known, "exclude"), FilterRules.Hint(mods, chosen["db.mods"]) }, FilterRules.Summary(chosen, listed));
        }

        [Fact]
        public void LaysOutTheDrawerRowsAndTheirValueButtons()
        {
            var known = new FilterItem { Id = "player.known", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "only", "exclude", "include" } };
            var cap = new FilterItem { Id = "player.outOfRange", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include" } };
            var mods = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Choices = new List<string> { "Chroma", "Vivify" } };
            var future = new FilterItem { Id = "db.future", Source = "db", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include" } };
            var liked = new FilterItem { Id = "player.liked", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include", "only" } };

            // set は 含む → 除く → だけ の順（modes の順によらない）。values は 起点と同じ → 選択肢（絞らないのボタンはない）
            Assert.Equal(new[] { "include", "exclude", "only" }, FilterRules.Options(known).Select(o => (string)o.Value));
            Assert.Equal(new[] { Lang.T("drawer.include"), Lang.T("drawer.exclude") }, FilterRules.Options(cap).Select(o => o.Label));
            var modOptions = FilterRules.Options(mods);
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"all\": \"seed\"}"), modOptions[0].Value));
            Assert.Equal(new[] { Lang.T("drawer.sameAsSeed"), "Chroma", "Vivify" }, modOptions.Select(o => o.Label));
            Assert.Empty(FilterRules.Options(new FilterItem { Id = "db.length", Source = "db", Type = FilterItem.Range }));
            // 選択肢の名前は末尾の " Extensions" を外して見せる（送る値は元のまま）
            var noodle = new FilterItem { Id = "db.mods", Source = "db", Type = FilterItem.Values, Ops = AllOps, Choices = new List<string> { "Noodle Extensions", "Mapping Extensions" } };
            Assert.Equal(new[] { "Noodle", "Mapping" }, FilterRules.Options(noodle).Skip(1).Select(o => o.Label));
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"any\": [\"Noodle Extensions\"]}"), FilterRules.Options(noodle)[1].Value));
            Assert.Equal(" Extensions", FilterRules.ChoiceLabel(" Extensions"));
            Assert.Equal(Lang.T("tile.anyOf", new { label = "db.mods", value = "Noodle" }), FilterRules.Hint(noodle, JObject.Parse("{\"any\": [\"Noodle Extensions\"]}")));

            // 値が 3 つまでの項目は 2 つで 1 行、4 つ以上は 1 行に 1 つ。板で切り替えない項目と、2 度目の id は入れない
            var rows = FilterRules.DrawerRows(new List<FilterItem> { known, mods, liked, cap, known, future });
            Assert.Equal(new[] { "player.known,player.outOfRange", "db.mods", "db.future" }, rows.Select(r => string.Join(",", r.Select(i => i.Id))));
            Assert.Empty(FilterRules.DrawerRows(null));

            // 選んでいる値: 設定の値（送る値）。設定になければ絞らない値
            var chosen = new Dictionary<string, JToken> { ["player.known"] = "exclude", ["db.mods"] = JObject.Parse("{\"any\": [\"Vivify\"]}") };
            Assert.True(FilterRules.IsChosen(chosen, known, "exclude") && !FilterRules.IsChosen(chosen, known, "include"));
            Assert.True(FilterRules.IsChosen(chosen, cap, "include"));
            Assert.True(FilterRules.IsChosen(chosen, mods, modOptions[2].Value) && !FilterRules.IsChosen(chosen, mods, null));
            Assert.True(FilterRules.IsChosen(new Dictionary<string, JToken>(), mods, null));
        }

        [Fact]
        public void UsesTheGameFiltersItCanSupplyAndSendsTheirSets()
        {
            var known = new FilterItem { Id = "player.known", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include", "only" } };
            var cap = new FilterItem { Id = "player.outOfRange", Source = "player", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include" } };
            var installed = new FilterItem { Id = "game.installed", Source = "game", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include", "only" } };
            var future = new FilterItem { Id = "game.future", Source = "game", Type = FilterItem.Set, Modes = new List<string> { "exclude", "include" } };
            var listed = new List<FilterItem> { known, cap, installed, future };
            var supplied = new[] { "game.installed" };

            // 集合を作れる game の項目は遊んだマップの次に並び、引き出しで同じ行になる。作れない項目は出さない
            var usable = GameFilters.Usable(listed, supplied);
            Assert.Equal(new[] { "player.known", "game.installed", "player.outOfRange" }, usable.Select(f => f.Id));
            Assert.Equal("player.known,game.installed", string.Join(",", FilterRules.DrawerRows(usable)[0].Select(i => i.Id)));
            Assert.Equal(new[] { "player.outOfRange" }, GameFilters.Usable(new List<FilterItem> { cap, installed }, null).Select(f => f.Id));
            Assert.Equal(new[] { "player.outOfRange", "game.installed" }, GameFilters.Usable(new List<FilterItem> { cap, installed }, supplied).Select(f => f.Id));
            Assert.Empty(GameFilters.Usable(null, supplied));
            Assert.Equal(4, listed.Count);

            // 値はほかの項目と同じく params.filters で送る。作れない項目の値は送らない
            var chosen = new Dictionary<string, JToken> { ["game.installed"] = "exclude", ["game.future"] = "exclude" };
            Assert.Equal(new[] { "game.installed" }, FilterRules.ToSend(chosen, usable).Keys);
            Assert.Empty(FilterRules.ToSendWithoutPanel(chosen, usable));

            // 集合は利用者の値によらず送る（手札が自分の値を書くことがある）
            var request = new RecommendationRequest();
            var sets = new Dictionary<string, Func<IEnumerable<string>>> { ["game.installed"] = () => new[] { "a", "b", "a", null } };
            GameFilters.AddSets(request, usable, sets);
            Assert.Equal(new[] { "a", "b" }, request.GameSets["game.installed"]);
            var none = new RecommendationRequest();
            GameFilters.AddSets(none, GameFilters.Usable(listed, null), sets);
            Assert.Null(none.GameSets);
            Assert.Contains("\"gameSets\"", Newtonsoft.Json.JsonConvert.SerializeObject(request));
            Assert.DoesNotContain("gameSets", Newtonsoft.Json.JsonConvert.SerializeObject(none));

            // 今は作れない集合（null、曲の読み込み中）は送らない。空の集合は 1 つもないという事実なので送る
            var loading = new RecommendationRequest();
            GameFilters.AddSets(loading, usable, new Dictionary<string, Func<IEnumerable<string>>> { ["game.installed"] = () => null });
            Assert.Null(loading.GameSets);
            var empty = new RecommendationRequest();
            GameFilters.AddSets(empty, usable, new Dictionary<string, Func<IEnumerable<string>>> { ["game.installed"] = () => new string[0] });
            Assert.Empty(empty.GameSets["game.installed"]);
        }

        [Fact]
        public void ReadsPresetsRevisionAndUnknownPreset()
        {
            var health = JsonConvert.DeserializeObject<HealthResponse>(OctantSpecsExamples.Text("health.ready.json"));
            Assert.Equal(Example().Revision, health.PresetsRevision);
            var error = JsonConvert.DeserializeObject<ErrorBody>(OctantSpecsExamples.Text("error.unknown_preset.json"));
            Assert.Equal("unknown_preset", error.Error.Code);
        }
    }

    // 手札の一覧を取り直す決まり（MOD の ConnectionService と Desktop が同じものを使う）
    public class PresetsCacheTests
    {
        private static readonly Uri Host = new Uri("http://127.0.0.1:23287/");
        private readonly FakeOctantCompass _host = new FakeOctantCompass();

        [Fact]
        public async Task ReloadsFirstAndWhenTheRevisionChanges()
        {
            var cache = new PresetsCache();
            Assert.True(cache.NeedsReload(new ConnectionStatus { State = ConnectionState.Ready }));
            Assert.False(cache.NeedsReload(new ConnectionStatus { State = ConnectionState.Loading }));

            Assert.True(cache.Update(await GetPresets(HttpStatusCode.OK, "presets.response.json")));
            var revision = cache.Presets.Revision;
            Assert.False(cache.NeedsReload(new ConnectionStatus { State = ConnectionState.Ready, PresetsRevision = revision }));
            Assert.True(cache.NeedsReload(new ConnectionStatus { State = ConnectionState.Ready, PresetsRevision = revision + "-next" }));
            // revision が来なければ比べない
            Assert.False(cache.NeedsReload(new ConnectionStatus { State = ConnectionState.Ready }));
            Assert.False(cache.NeedsReload(new ConnectionStatus { State = ConnectionState.Degraded, PresetsRevision = revision + "-next" }));
        }

        [Fact]
        public async Task KeepsTheLastListWhenAReloadFails()
        {
            var cache = new PresetsCache();
            Assert.True(cache.Update(await GetPresets(HttpStatusCode.OK, "presets.response.json")));
            Assert.Null(cache.Failure);
            var list = cache.Presets;

            Assert.False(cache.Update(await GetPresets(HttpStatusCode.ServiceUnavailable, "error.json")));
            Assert.Equal(PresetsFailure.Failed, cache.Failure);
            Assert.Equal((string)OctantSpecsExamples.Json("error.json")["error"]["message"], cache.FailureDetail);
            Assert.Same(list, cache.Presets);

            Assert.False(cache.Update(await GetPresets(HttpStatusCode.NotFound, "")));
            Assert.Equal("HTTP 404", cache.FailureDetail);

            Assert.False(cache.Update(null));
            Assert.Equal(PresetsFailure.NotConnected, cache.Failure);
            Assert.Same(list, cache.Presets);

            Assert.True(cache.Update(await GetPresets(HttpStatusCode.OK, "presets.response.json")));
            Assert.Null(cache.Failure);
            Assert.Null(cache.FailureDetail);
        }

        // 推薦の要求が失敗したあと: unknown_preset なら一覧を取り直す。接続を確かめ直すものは、確かめ直したあとの revision に任せる
        [Theory]
        [InlineData(400, "error.unknown_preset.json", true)]
        [InlineData(503, "error.json", false)]
        [InlineData(401, "error.unauthorized.json", false)]
        public async Task ReloadsAfterAnUnknownPresetOnly(int status, string example, bool reload)
        {
            _host.Other = (_, _) => ((HttpStatusCode)status, OctantSpecsExamples.Text(example));
            var result = await Client().RecommendAsync(Host, "t", new RecommendationRequest(), TimeSpan.FromSeconds(5), CancellationToken.None);
            Assert.Equal(reload, PresetsCache.NeedsReload(result));
            Assert.False(PresetsCache.NeedsReload<RecommendationResponse>(null));
        }

        private HostClient Client() => new HostClient(new HttpClient(_host));

        // example が空なら、本文のない応答
        private Task<HostResult<PresetsResponse>> GetPresets(HttpStatusCode status, string example)
        {
            _host.Other = (_, _) => (status, example.Length == 0 ? "" : OctantSpecsExamples.Text(example));
            return Client().GetPresetsAsync(Host, "t", TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }
}
