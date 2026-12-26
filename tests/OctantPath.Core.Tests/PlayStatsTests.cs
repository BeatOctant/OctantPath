using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OctantPath.Core.Signals;
using OctantPath.Core.Stats;
using Xunit;

namespace OctantPath.Core.Tests
{
    public class PlayStatsTests
    {
        private const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string C = "cccccccccccccccccccccccccccccccccccccccc";
        private static readonly DateTime Since = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime Now = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);

        private static DateTime Local(DateTime utc) => utc;

        private static Dictionary<string, JToken> Plain() => new Dictionary<string, JToken> { ["speed"] = 1.0, ["noFail"] = false };

        private static SignalEvent Play(string hash, DateTime at, string result = PlayResults.Clear, double? accuracy = 0.9, string characteristic = "Standard", Dictionary<string, JToken> modifiers = null) => new SignalEvent
        {
            Type = SignalTypes.Play,
            Hash = hash,
            Characteristic = characteristic,
            Difficulty = "Expert",
            Result = result,
            Accuracy = result == PlayResults.Clear || result == PlayResults.Fail ? accuracy : null,
            Modifiers = modifiers ?? Plain(),
            At = at,
        };

        private static PlayStats Build(IEnumerable<SignalEvent> events, Dictionary<string, MapperRecord> bs = null, Dictionary<string, MapperRecord> level = null, DateTime? since = null) =>
            PlayStats.Build(events, since ?? Since, bs, level, Now, Local);

        [Fact]
        public void CountsOnlyPlaysFromTheStartOfStats()
        {
            var stats = Build(new[]
            {
                Play(A, Since.AddDays(-1)),
                new SignalEvent { Type = SignalTypes.ImportedPlay, Hash = A, Count = 30, At = Since.AddDays(1) },
                Play(A, Since.AddDays(2), PlayResults.Quit),
                Play(A, Since.AddDays(2).AddHours(1), PlayResults.Restart),
                Play(A, Since.AddDays(5)),
            });
            var song = Assert.Single(stats.Songs);
            Assert.Equal(3, song.PlayCount);
            Assert.Equal(1, song.Clears);
            Assert.Equal(2, song.Days);
            Assert.Equal(Since.AddDays(2), song.Met);
            Assert.Equal(Since.AddDays(5), song.Last);
        }

        private static SignalEvent Practice(string hash, DateTime at, string result = PlayResults.Clear, double? accuracy = null) => new SignalEvent
        {
            Type = SignalTypes.PracticePlay,
            Hash = hash,
            Characteristic = "Standard",
            Difficulty = "Expert",
            Result = result,
            Accuracy = accuracy,
            Modifiers = Plain(),
            Practice = new PracticeSettingsRecord { StartSongTime = 60, Speed = 0.8 },
            At = at,
        };

        [Fact]
        public void CountsPracticeAsPlaysAndDaysButNotAsClears()
        {
            var noFail = new Dictionary<string, JToken> { ["speed"] = 1.0, ["noFail"] = true };
            var stats = Build(new[]
            {
                Practice(A, Since.AddDays(-1)),
                Practice(A, Since.AddDays(1)),
                Play(A, Since.AddDays(2), accuracy: 0.8),
                Play(A, Since.AddDays(2).AddHours(1), modifiers: noFail),
                Play(A, Since.AddDays(2).AddHours(2), modifiers: new Dictionary<string, JToken>(), result: PlayResults.Quit),
                Practice(A, Since.AddDays(3), PlayResults.Restart),
                Practice(A, Since.AddDays(4), accuracy: 0.99),
                Practice(B, Since.AddDays(5)),
            });
            var song = stats.Song(A);
            Assert.Equal(6, song.PlayCount);
            Assert.Equal(2, song.Clears);
            Assert.Equal(1, song.ModifiedCount);
            Assert.Equal(3, song.PracticeCount);
            Assert.Equal(4, song.Days);
            Assert.Equal(Since.AddDays(1), song.Met);
            Assert.Equal(Since.AddDays(4), song.Last);
            Assert.Equal(0.8, song.FirstClearAccuracy);
            Assert.Equal(0.9, song.BestClearAccuracy);

            // 練習だけの曲も一覧に出るが、実力の推移には入らない
            var practiced = stats.Song(B);
            Assert.Equal(1, practiced.PlayCount);
            Assert.Equal(0, practiced.Clears);
            Assert.Equal(new[] { Since.AddDays(2).Date }, stats.Trend.Days.Select(d => d.Key));
        }

        [Fact]
        public void IsEmptyBeforeAnyPlay()
        {
            var stats = Build(new[] { Play(A, Since.AddDays(-3)) });
            Assert.True(stats.IsEmpty);
            Assert.Null(stats.Trend);
            Assert.Empty(stats.Mappers);
        }

        [Fact]
        public void GroupsSongsByTheirBeatSaverAccountsAndNames()
        {
            var bs = new Dictionary<string, MapperRecord>
            {
                [A] = new MapperRecord { Hash = A, Source = MapperRecord.BeatSaver, Key = "1a", SongName = "Song A", Uploader = new MapperAccount { Id = 1, Name = "Kuro" }, Collaborators = new List<MapperAccount> { new MapperAccount { Id = 2, Name = "Nyri" } } },
            };
            var level = new Dictionary<string, MapperRecord>
            {
                [A] = new MapperRecord { Hash = A, Source = MapperRecord.Level, Names = new List<string> { "Kuro & Nyri" }, SongName = "Song A (as played)" },
                [B] = new MapperRecord { Hash = B, Source = MapperRecord.Level, Names = new List<string> { "kuro" } },
                [C] = new MapperRecord { Hash = C, Source = MapperRecord.Level, Names = new List<string> { "Mono" } },
            };
            var stats = Build(new[] { Play(A, Since.AddDays(1)), Play(B, Since.AddDays(2)), Play(B, Since.AddDays(3)), Play(C, Since.AddDays(4)) }, bs, level);

            // BeatSaver の応答があれば、譜面に書かれた名前より応答のアカウントを使う。共作は人ごと
            Assert.Equal(new[] { "beatsaver:1", "beatsaver:2" }, stats.Song(A).Mappers.Select(m => m.Key));
            // 遊んだときの曲名を先に使う
            Assert.Equal("Song A (as played)", stats.Song(A).SongName);
            Assert.Equal("1a", stats.Song(A).MapKey);
            // 名前だけの曲は、同じ名前のアカウントが 1 つだけあればそこにまとめる（大文字小文字は区別しない）
            Assert.Equal("beatsaver:1", Assert.Single(stats.Song(B).Mappers).Key);
            Assert.Equal("name:mono", Assert.Single(stats.Song(C).Mappers).Key);

            var kuro = stats.Mapper("beatsaver:1");
            Assert.Equal(3, kuro.PlayCount);
            Assert.Equal(2, kuro.Songs.Count);
            Assert.Equal(1, stats.Mapper("beatsaver:2").PlayCount);
            Assert.Equal(3, stats.Mappers.Count);
        }

        [Fact]
        public void DoesNotJoinANameThatTwoAccountsShare()
        {
            var bs = new Dictionary<string, MapperRecord>
            {
                [A] = new MapperRecord { Hash = A, Source = MapperRecord.BeatSaver, Uploader = new MapperAccount { Id = 1, Name = "Same" } },
                [B] = new MapperRecord { Hash = B, Source = MapperRecord.BeatSaver, Uploader = new MapperAccount { Id = 9, Name = "Same" } },
            };
            var level = new Dictionary<string, MapperRecord> { [C] = new MapperRecord { Hash = C, Source = MapperRecord.Level, Names = new List<string> { "Same" } } };
            var stats = Build(new[] { Play(A, Since.AddDays(1)), Play(B, Since.AddDays(1)), Play(C, Since.AddDays(1)) }, bs, level);
            Assert.Equal("name:same", Assert.Single(stats.Song(C).Mappers).Key);
        }

        [Fact]
        public void SortsByPlaysDaysMetAndLast()
        {
            var stats = Build(new[]
            {
                Play(A, Since.AddDays(10)), Play(A, Since.AddDays(10).AddHours(1)), Play(A, Since.AddDays(10).AddHours(2)),
                Play(B, Since.AddDays(1)), Play(B, Since.AddDays(20)),
                Play(C, Since.AddDays(30)),
            });
            Assert.Equal(new[] { A, B, C }, PlayStats.Sort(stats.Songs, ReviewSort.Plays).Select(s => s.Hash));
            // 日の数が同じなら回数の多いほう
            Assert.Equal(new[] { B, A, C }, PlayStats.Sort(stats.Songs, ReviewSort.Days).Select(s => s.Hash));
            Assert.Equal(new[] { B, A, C }, PlayStats.Sort(stats.Songs, ReviewSort.Met).Select(s => s.Hash));
            Assert.Equal(new[] { C, B, A }, PlayStats.Sort(stats.Songs, ReviewSort.Last).Select(s => s.Hash));
        }

        [Fact]
        public void TrendUsesPlainClearsOfTheMostPlayedStyle()
        {
            var day1 = Since.AddDays(1);
            var stats = Build(new[]
            {
                Play(A, day1, accuracy: 0.80),
                Play(A, day1.AddHours(1), accuracy: 0.84),
                Play(A, day1.AddHours(2), PlayResults.Fail, 0.5),
                Play(A, day1.AddHours(3), accuracy: 0.99, modifiers: new Dictionary<string, JToken> { ["speed"] = 1.2, ["noFail"] = false }),
                Play(A, day1.AddHours(4), accuracy: 0.99, modifiers: new Dictionary<string, JToken> { ["speed"] = 1.0, ["noFail"] = true }),
                Play(B, day1.AddHours(5), accuracy: 0.99, characteristic: "OneSaber"),
                Play(A, Since.AddDays(3), accuracy: 0.88),
            }, since: Now.AddDays(-20));
            // since を 20 日前にしたので、この記録は数え始めより前になる
            Assert.Null(stats.Trend);

            stats = Build(new[]
            {
                Play(A, Now.AddDays(-10), accuracy: 0.80),
                Play(A, Now.AddDays(-10).AddHours(1), accuracy: 0.84),
                Play(A, Now.AddDays(-10).AddHours(2), PlayResults.Fail, 0.5),
                Play(A, Now.AddDays(-10).AddHours(3), accuracy: 0.99, modifiers: new Dictionary<string, JToken> { ["speed"] = 1.2, ["noFail"] = false }),
                Play(A, Now.AddDays(-10).AddHours(4), accuracy: 0.99, modifiers: new Dictionary<string, JToken> { ["speed"] = 1.0, ["noFail"] = true }),
                Play(B, Now.AddDays(-9), accuracy: 0.99, characteristic: "OneSaber"),
                Play(A, Now.AddDays(-2), accuracy: 0.88),
            }, since: Now.AddDays(-20));
            var trend = stats.Trend;
            Assert.Equal("Standard", trend.Characteristic);
            Assert.True(trend.FromStart);
            Assert.Equal(0.82, trend.From, 6);
            Assert.Equal(0.88, trend.To, 6);
            Assert.Equal(2, trend.Days.Count);
            Assert.Equal(Now.AddDays(-20).Date, trend.RangeStart);
            Assert.Null(trend.ValueAt(Now.AddDays(-11).Date));
            Assert.Equal(0.82, trend.ValueAt(Now.AddDays(-5).Date).Value, 6);
        }

        [Fact]
        public void TrendComparesWithThreeMonthsAgoOnceTheRecordIsLongEnough()
        {
            var stats = Build(new[]
            {
                Play(A, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), accuracy: 0.70),
                Play(A, new DateTime(2026, 8, 20, 0, 0, 0, DateTimeKind.Utc), accuracy: 0.80),
                Play(A, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), accuracy: 0.85),
                Play(A, new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc), accuracy: 0.90),
            });
            var trend = stats.Trend;
            Assert.False(trend.FromStart);
            Assert.Equal(new DateTime(2026, 8, 27), trend.RangeStart);
            // 3 か月前の日（8/27）の階段の値は、その前の 8/20 の値
            Assert.Equal(0.80, trend.From, 6);
            Assert.Equal(0.90, trend.To, 6);
        }

        [Fact]
        public void PlayWithoutModifierRecordIsNotPlain()
        {
            var e = Play(A, Since, modifiers: null);
            e.Modifiers = null;
            Assert.False(new PlayRecord(e, e.At).Plain);
            Assert.True(new PlayRecord(Play(A, Since), Since).Plain);
            Assert.False(new PlayRecord(Play(A, Since, modifiers: new Dictionary<string, JToken> { ["speed"] = 1.0, ["noFail"] = false, ["ghostNotes"] = true }), Since).Plain);
        }

        [Fact]
        public void SongAccuracyGrowsOnlyWhenABetterClearCameLater()
        {
            var stats = Build(new[] { Play(A, Since.AddDays(1), accuracy: 0.9), Play(A, Since.AddDays(2), accuracy: 0.85), Play(B, Since.AddDays(1), accuracy: 0.8), Play(B, Since.AddDays(2), accuracy: 0.86) });
            Assert.False(stats.Song(A).AccuracyGrew);
            Assert.True(stats.Song(B).AccuracyGrew);
            Assert.Equal(0.8, stats.Song(B).FirstClearAccuracy);
            Assert.Equal(0.86, stats.Song(B).BestClearAccuracy);
        }

        [Fact]
        public void HeatPutsThisWeekOnTheRight()
        {
            // 2026-11-27 は金曜。今週は 11-23（月）から
            var today = new DateTime(2026, 11, 27);
            var days = new List<DateTime> { new DateTime(2026, 11, 23), new DateTime(2026, 11, 27), new DateTime(2026, 11, 22), new DateTime(2025, 1, 1) };
            var weeks = PlayHeat.ByWeek(days, today);
            Assert.Equal(2, weeks[PlayHeat.Weeks - 1]);
            Assert.Equal(1, weeks[PlayHeat.Weeks - 2]);
            Assert.Equal(3, weeks.Sum());
            var cells = PlayHeat.ByDay(days, today);
            Assert.True(cells[PlayHeat.Weeks - 1, 0]);
            Assert.True(cells[PlayHeat.Weeks - 1, 4]);
            Assert.True(cells[PlayHeat.Weeks - 2, 6]);
        }
    }
}
