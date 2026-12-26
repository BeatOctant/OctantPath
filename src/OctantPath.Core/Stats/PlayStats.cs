using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OctantPath.Core.Maps;
using OctantPath.Core.Signals;

namespace OctantPath.Core.Stats
{
    // 振り返りの数。signals.jsonl の play のうち、数え始め（state.json の statsSince）以降のものだけから作る。
    // 回数は Play を押して終わった回数（clear・fail・quit・restart）。練習モードの回（practice_play）も回数と遊んだ日に数え、
    // クリア・精度・実力の推移には数えない（途中から始めた練習のクリアは通しのクリアと違う）。日付はこの PC の暦の日で数える。
    // 表示だけに使い、推薦の並べ替えには使わない（憲法の原則 6）
    public sealed class PlayStats
    {
        // 実力の推移で比べる長さ
        public const int TrendMonths = 3;

        private PlayStats(DateTime since, DateTime today)
        {
            Since = since;
            Today = today;
        }

        public DateTime Since { get; }

        // この PC の暦の今日
        public DateTime Today { get; }

        public List<SongStats> Songs { get; } = new List<SongStats>();
        public List<MapperStats> Mappers { get; } = new List<MapperStats>();

        // クリアした回がなければ null
        public AccuracyTrend Trend { get; private set; }

        public bool IsEmpty => Songs.Count == 0;

        public SongStats Song(string hash) => Songs.FirstOrDefault(s => s.Hash == MapHash.Normalize(hash));
        public MapperStats Mapper(string key) => Mappers.FirstOrDefault(m => m.Key == key);

        // toLocal は UTC の時刻をこの PC の時刻にする
        public static PlayStats Build(IEnumerable<SignalEvent> events, DateTime since, IReadOnlyDictionary<string, MapperRecord> fromBeatSaver, IReadOnlyDictionary<string, MapperRecord> fromLevel, DateTime nowUtc, Func<DateTime, DateTime> toLocal)
        {
            fromBeatSaver = fromBeatSaver ?? new Dictionary<string, MapperRecord>();
            fromLevel = fromLevel ?? new Dictionary<string, MapperRecord>();
            var stats = new PlayStats(since, toLocal(nowUtc).Date);
            var plays = (events ?? Enumerable.Empty<SignalEvent>())
                .Where(e => (e.Type == SignalTypes.Play || e.Type == SignalTypes.PracticePlay) && e.At >= since && e.Result != null)
                .Select(e => new PlayRecord(e, toLocal(e.At)))
                .Where(p => p.Hash != null)
                .OrderBy(p => p.At)
                .ToList();

            var accounts = KnownAccounts(fromBeatSaver.Values);
            foreach (var group in plays.GroupBy(p => p.Hash))
            {
                fromBeatSaver.TryGetValue(group.Key, out var bs);
                fromLevel.TryGetValue(group.Key, out var level);
                stats.Songs.Add(new SongStats(group.Key, group.ToList(), bs, level, MappersOf(bs, level, accounts)));
            }

            foreach (var group in stats.Songs.SelectMany(s => s.Mappers.Select(m => (Mapper: m, Song: s))).GroupBy(x => x.Mapper.Key))
            {
                var songs = group.Select(x => x.Song).Distinct().ToList();
                stats.Mappers.Add(new MapperStats(group.First().Mapper, songs));
            }

            stats.Trend = AccuracyTrend.Of(plays, since, toLocal, stats.Today);
            return stats;
        }

        // BeatSaver の応答に出てきたアカウント（名前 → ID）。同じ名前が 2 つ以上の ID にあるときは結び付けない
        private static Dictionary<string, MapperAccount> KnownAccounts(IEnumerable<MapperRecord> records)
        {
            var byName = new Dictionary<string, List<MapperAccount>>(StringComparer.OrdinalIgnoreCase);
            foreach (var account in records.SelectMany(Accounts))
            {
                if (string.IsNullOrWhiteSpace(account.Name))
                {
                    continue;
                }
                if (!byName.TryGetValue(account.Name.Trim(), out var list))
                {
                    byName[account.Name.Trim()] = list = new List<MapperAccount>();
                }
                if (list.All(a => a.Id != account.Id))
                {
                    list.Add(account);
                }
            }
            return byName.Where(kv => kv.Value.Count == 1).ToDictionary(kv => kv.Key, kv => kv.Value[0], StringComparer.OrdinalIgnoreCase);
        }

        private static IEnumerable<MapperAccount> Accounts(MapperRecord record) =>
            new[] { record?.Uploader }.Concat(record?.Collaborators ?? new List<MapperAccount>()).Where(a => a != null);

        // BeatSaver の応答があればそのアカウント（投稿者と共作者）、なければ遊んだときの譜面に書かれた名前。
        // 名前は、同じ名前のアカウントが BeatSaver の応答に 1 つだけあれば、そのアカウントにまとめる
        private static List<MapperRef> MappersOf(MapperRecord bs, MapperRecord level, Dictionary<string, MapperAccount> accounts)
        {
            var found = Accounts(bs).Select(MapperRef.Of).ToList();
            if (found.Count == 0 && level?.Names != null)
            {
                foreach (var name in level.Names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()))
                {
                    found.Add(accounts.TryGetValue(name, out var account) ? MapperRef.Of(account) : MapperRef.Named(name));
                }
            }
            return found.GroupBy(m => m.Key).Select(g => g.First()).ToList();
        }

        // 一覧の並べ替え。回数・遊んだ日の数・最後に遊んだ日は多い・新しい順、出会った日は古い順
        public static IEnumerable<T> Sort<T>(IEnumerable<T> items, ReviewSort sort) where T : IPlayed
        {
            switch (sort)
            {
                case ReviewSort.Days:
                    return items.OrderByDescending(x => x.Days).ThenByDescending(x => x.PlayCount).ThenByDescending(x => x.Last).ThenBy(x => x.Key, StringComparer.Ordinal);
                case ReviewSort.Met:
                    return items.OrderBy(x => x.Met).ThenBy(x => x.Key, StringComparer.Ordinal);
                case ReviewSort.Last:
                    return items.OrderByDescending(x => x.Last).ThenBy(x => x.Key, StringComparer.Ordinal);
                default:
                    return items.OrderByDescending(x => x.PlayCount).ThenByDescending(x => x.Days).ThenByDescending(x => x.Last).ThenBy(x => x.Key, StringComparer.Ordinal);
            }
        }
    }

    public enum ReviewSort
    {
        Plays,
        Days,
        Met,
        Last,
    }

    public interface IPlayed
    {
        string Key { get; }
        int PlayCount { get; }
        int Days { get; }
        // この PC の時刻
        DateTime Met { get; }
        DateTime Last { get; }
        IReadOnlyCollection<DateTime> PlayedDays { get; }
    }

    public sealed class PlayRecord
    {
        public PlayRecord(SignalEvent e, DateTime localAt)
        {
            Hash = MapHash.Normalize(e.Hash);
            Characteristic = e.Characteristic;
            Difficulty = e.Difficulty;
            Result = e.Result;
            Accuracy = e.Type == SignalTypes.PracticePlay ? null : e.Accuracy;
            At = localAt;
            Modifiers = e.Modifiers;
            Practice = e.Type == SignalTypes.PracticePlay;
        }

        public string Hash { get; }
        public string Characteristic { get; }
        public string Difficulty { get; }
        public string Result { get; }
        public double? Accuracy { get; }
        // この PC の時刻
        public DateTime At { get; }
        public Dictionary<string, JToken> Modifiers { get; }

        // 練習モードの回
        public bool Practice { get; }

        // 通しで遊んでクリアした回。練習のクリアは含めない
        public bool Cleared => Result == PlayResults.Clear && !Practice;

        // 修飾の付いた、練習でない回。修飾の記録がない回は分からないので含めない
        public bool Modified => !Practice && Modifiers != null && !Plain;

        // 修飾が何もない回。修飾の記録がない回は分からないので含めない
        public bool Plain
        {
            get
            {
                if (Modifiers == null)
                {
                    return false;
                }
                foreach (var pair in Modifiers)
                {
                    if (pair.Key == "speed")
                    {
                        if (pair.Value.Type != JTokenType.Float && pair.Value.Type != JTokenType.Integer || Math.Abs(pair.Value.Value<double>() - 1.0) > 1e-9)
                        {
                            return false;
                        }
                    }
                    else if (pair.Value.Type != JTokenType.Boolean || pair.Value.Value<bool>())
                    {
                        return false;
                    }
                }
                return true;
            }
        }
    }

    public sealed class MapperRef
    {
        private MapperRef(string key, string name, long? id, string avatar)
        {
            Key = key;
            Name = name;
            Id = id;
            Avatar = avatar;
        }

        // BeatSaver の ID があれば beatsaver:<ID>、なければ name:<名前の小文字>
        public string Key { get; }
        public string Name { get; }
        public long? Id { get; }
        // どこの URL でもあり得る。取るときに BeatSaverUrls で確かめる
        public string Avatar { get; }

        public static MapperRef Of(MapperAccount account) => new MapperRef(account.MemberId, account.Name ?? account.MemberId, account.Id, account.Avatar);
        public static MapperRef Named(string name) => new MapperRef("name:" + name.ToLowerInvariant(), name, null, null);
    }

    public sealed class SongStats : IPlayed
    {
        public SongStats(string hash, List<PlayRecord> plays, MapperRecord fromBeatSaver, MapperRecord fromLevel, List<MapperRef> mappers)
        {
            Hash = hash;
            Plays = plays;
            Mappers = mappers;
            MapKey = fromBeatSaver?.Key;
            SongName = FirstText(fromLevel?.SongName, fromBeatSaver?.SongName);
            SongAuthor = FirstText(fromLevel?.SongAuthor, fromBeatSaver?.SongAuthor);
            PlayedDays = new HashSet<DateTime>(plays.Select(p => p.At.Date));
            var clears = plays.Where(p => p.Cleared && p.Accuracy != null).ToList();
            if (clears.Count > 0)
            {
                FirstClearAccuracy = clears[0].Accuracy;
                BestClearAccuracy = clears.Max(p => p.Accuracy);
            }
        }

        private static string FirstText(params string[] texts) => texts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

        public string Hash { get; }
        public string Key => Hash;
        // 古い順
        public List<PlayRecord> Plays { get; }
        public List<MapperRef> Mappers { get; }
        // BeatSaver のマップの key（MOD が取った曲だけ）
        public string MapKey { get; }
        // 記録にある曲名と作曲者。記録になければ null
        public string SongName { get; }
        public string SongAuthor { get; }

        public int PlayCount => Plays.Count;
        public int Clears => Plays.Count(p => p.Cleared);
        // 回数の内訳
        public int ModifiedCount => Plays.Count(p => p.Modified);
        public int PracticeCount => Plays.Count(p => p.Practice);
        public int Days => PlayedDays.Count;
        public DateTime Met => Plays[0].At;
        public DateTime Last => Plays[Plays.Count - 1].At;
        public PlayRecord LastPlay => Plays[Plays.Count - 1];
        public IReadOnlyCollection<DateTime> PlayedDays { get; }

        // クリアした回の精度。初めてのクリアと、いちばん高いもの
        public double? FirstClearAccuracy { get; }
        public double? BestClearAccuracy { get; }
        public bool AccuracyGrew => FirstClearAccuracy != null && BestClearAccuracy > FirstClearAccuracy;
    }

    public sealed class MapperStats : IPlayed
    {
        public MapperStats(MapperRef mapper, List<SongStats> songs)
        {
            Mapper = mapper;
            Songs = songs;
            var plays = songs.SelectMany(s => s.Plays).ToList();
            PlayCount = plays.Count;
            PracticeCount = plays.Count(p => p.Practice);
            ModifiedCount = plays.Count(p => p.Modified);
            Met = plays.Min(p => p.At);
            Last = plays.Max(p => p.At);
            PlayedDays = new HashSet<DateTime>(plays.Select(p => p.At.Date));
        }

        public MapperRef Mapper { get; }
        public string Key => Mapper.Key;
        public string Name => Mapper.Name;
        public List<SongStats> Songs { get; }
        public int PlayCount { get; }
        // 回数の内訳
        public int PracticeCount { get; }
        public int ModifiedCount { get; }
        public int Days => PlayedDays.Count;
        public DateTime Met { get; }
        public DateTime Last { get; }
        public IReadOnlyCollection<DateTime> PlayedDays { get; }
    }

    // 実力の推移の精度。いちばん遊んだプレイスタイル（characteristic）の、修飾なしでクリアした回だけを使う。
    // 日ごとの中央値をとり、クリアのない日は直前の値を引き継ぐ（階段）。
    // 3 か月前の値と今の値を比べる。数え始めから 3 か月たっていなければ、はじめの値と今の値を比べる
    public sealed class AccuracyTrend
    {
        private AccuracyTrend()
        {
        }

        public string Characteristic { get; private set; }

        // 日（この PC の暦）と、その日の中央値。古い順
        public List<KeyValuePair<DateTime, double>> Days { get; } = new List<KeyValuePair<DateTime, double>>();

        // グラフの左端と右端（この PC の暦の日）
        public DateTime RangeStart { get; private set; }
        public DateTime RangeEnd { get; private set; }

        // 比べる前の値と今の値
        public double From { get; private set; }
        public double To { get; private set; }

        // 前の値が、はじめの値か（数え始めから 3 か月たっていない）
        public bool FromStart { get; private set; }

        public static AccuracyTrend Of(IReadOnlyList<PlayRecord> plays, DateTime since, Func<DateTime, DateTime> toLocal, DateTime today)
        {
            var style = plays.GroupBy(p => p.Characteristic)
                .Where(g => g.Key != null)
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Max(p => p.At))
                .Select(g => g.Key)
                .FirstOrDefault();
            var clears = plays.Where(p => p.Characteristic == style && p.Cleared && p.Accuracy != null && p.Plain).ToList();
            if (clears.Count == 0)
            {
                return null;
            }
            var trend = new AccuracyTrend { Characteristic = style };
            foreach (var day in clears.GroupBy(p => p.At.Date).OrderBy(g => g.Key))
            {
                trend.Days.Add(new KeyValuePair<DateTime, double>(day.Key, Median(day.Select(p => p.Accuracy.Value))));
            }
            var cut = today.AddMonths(-PlayStats.TrendMonths);
            var start = toLocal(since).Date;
            trend.RangeEnd = today;
            trend.To = trend.Days[trend.Days.Count - 1].Value;
            if (start > cut)
            {
                trend.FromStart = true;
                trend.RangeStart = start;
                trend.From = trend.Days[0].Value;
                return trend;
            }
            trend.RangeStart = cut;
            var before = trend.Days.LastOrDefault(d => d.Key <= cut);
            // 3 か月前より前にクリアがなければ、その間で最初の値から比べる
            trend.From = before.Key == default ? trend.Days.First(d => d.Key > cut).Value : before.Value;
            return trend;
        }

        // グラフの x の位置での値（階段）。最初のクリアより前は null
        public double? ValueAt(DateTime day)
        {
            double? value = null;
            foreach (var d in Days)
            {
                if (d.Key > day)
                {
                    break;
                }
                value = d.Value;
            }
            return value;
        }

        public static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            var n = sorted.Count;
            return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
        }
    }

    // 遊んだ日の升。列は週（月曜から日曜）、右端が今週。左が古い
    public static class PlayHeat
    {
        public const int Weeks = 26;

        public static DateTime WeekStart(DateTime day)
        {
            var offset = ((int)day.DayOfWeek + 6) % 7;
            return day.Date.AddDays(-offset);
        }

        // 週ごとに遊んだ日の数（0〜7）
        public static int[] ByWeek(IReadOnlyCollection<DateTime> days, DateTime today, int weeks = Weeks)
        {
            var counts = new int[weeks];
            var first = WeekStart(today).AddDays(-7 * (weeks - 1));
            foreach (var day in days)
            {
                var index = (int)Math.Floor((day.Date - first).TotalDays / 7.0);
                if (index >= 0 && index < weeks)
                {
                    counts[index]++;
                }
            }
            return counts;
        }

        // 日ごとに遊んだか。[週, 曜日（月曜が 0）]
        public static bool[,] ByDay(IReadOnlyCollection<DateTime> days, DateTime today, int weeks = Weeks)
        {
            var cells = new bool[weeks, 7];
            var first = WeekStart(today).AddDays(-7 * (weeks - 1));
            foreach (var day in days)
            {
                var offset = (int)(day.Date - first).TotalDays;
                if (offset >= 0 && offset < weeks * 7)
                {
                    cells[offset / 7, offset % 7] = true;
                }
            }
            return cells;
        }
    }
}
