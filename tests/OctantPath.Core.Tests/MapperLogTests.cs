using System;
using System.Collections.Generic;
using System.IO;
using OctantPath.Core.Maps;
using OctantPath.Core.Signals;
using OctantPath.Core.Stats;
using Newtonsoft.Json;
using Xunit;

namespace OctantPath.Core.Tests
{
    public class MapperLogTests : IDisposable
    {
        private const string Hash = "0123456789ABCDEF0123456789ABCDEF01234567";
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "octantpath-mappers-" + Guid.NewGuid().ToString("N"));
        private static readonly DateTime At = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);

        public void Dispose()
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, true);
            }
        }

        private static BeatSaverMap Map(string uploaderName = "A") => JsonConvert.DeserializeObject<BeatSaverMap>(
            "{\"id\":\"1a2b\",\"uploader\":{\"id\":1001,\"name\":\"" + uploaderName + "\",\"avatar\":\"https://cdn.beatsaver.com/avatar/x.png\"}," +
            "\"collaborators\":[{\"id\":1002,\"name\":\"B\"},{\"name\":\"no id\"}],\"versions\":[]}");

        [Fact]
        public void ReadsUploaderAndCollaboratorsFromTheBeatSaverResponse()
        {
            var record = MapperRecord.FromBeatSaver(Hash, Map(), At);
            Assert.Equal(Hash.ToLowerInvariant(), record.Hash);
            Assert.Equal("1a2b", record.Key);
            Assert.Equal("beatsaver:1001", record.Uploader.MemberId);
            Assert.Equal("https://cdn.beatsaver.com/avatar/x.png", record.Uploader.Avatar);
            // ID のない共作者は持たない
            Assert.Equal(new[] { "beatsaver:1002" }, record.Collaborators.ConvertAll(c => c.MemberId));
        }

        [Fact]
        public void WritesNothingWithoutAccountsOrNames()
        {
            Assert.Null(MapperRecord.FromBeatSaver(Hash, new BeatSaverMap(), At));
            Assert.Null(MapperRecord.FromBeatSaver("not a hash", Map(), At));
            Assert.Null(MapperRecord.FromLevel(Hash, new[] { " ", "" }, At));
            Assert.Null(MapperRecord.FromLevel(Hash, null, At));
            Assert.False(new MapperLog(_dir).Add(null));
            Assert.False(File.Exists(Path.Combine(_dir, MapperLog.FileName)));
        }

        [Fact]
        public void KeepsTheFirstLevelNamesAndTheLastBeatSaverAccounts()
        {
            var log = new MapperLog(_dir);
            Assert.True(log.Add(MapperRecord.FromLevel(Hash, new[] { "First" }, At)));
            Assert.False(log.Add(MapperRecord.FromLevel(Hash, new[] { "Second" }, At)));
            Assert.True(log.Add(MapperRecord.FromBeatSaver(Hash, Map(), At)));
            Assert.False(log.Add(MapperRecord.FromBeatSaver(Hash, Map(), At.AddDays(1))));
            Assert.True(log.Add(MapperRecord.FromBeatSaver(Hash, Map("Renamed"), At.AddDays(2))));

            var reread = new MapperLog(_dir);
            var key = Hash.ToLowerInvariant();
            Assert.Equal(new List<string> { "First" }, reread.FromLevel[key].Names);
            Assert.Equal("Renamed", reread.FromBeatSaver[key].Uploader.Name);
            Assert.Equal(3, File.ReadAllLines(Path.Combine(_dir, MapperLog.FileName)).Length);
        }

        [Fact]
        public void StartsANewLineAfterAHalfWrittenLastLine()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, MapperLog.FileName), "{\"hash\":");
            var hash = new string('a', 40);
            Assert.True(new MapperLog(_dir).Add(MapperRecord.FromLevel(hash, new[] { "Someone" }, DateTime.UtcNow)));
            Assert.Equal(new[] { "Someone" }, new MapperLog(_dir).FromLevel[hash].Names);
        }

        [Fact]
        public void ReadsAgainAfterAReadThatFailed()
        {
            var hash = new string('a', 40);
            Assert.True(new MapperLog(_dir).Add(MapperRecord.FromLevel(hash, new[] { "Someone" }, DateTime.UtcNow)));
            var log = new MapperLog(_dir);
            using (new FileStream(Path.Combine(_dir, MapperLog.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => log.FromLevel);
            }
            Assert.Equal(new[] { "Someone" }, log.FromLevel[hash].Names);
        }

        [Fact]
        public void SkipsUnreadableLines()
        {
            Directory.CreateDirectory(_dir);
            var good = JsonConvert.SerializeObject(MapperRecord.FromLevel(Hash, new[] { "A" }, At));
            File.WriteAllText(Path.Combine(_dir, MapperLog.FileName), "{ broken\nnull\n" + good + "\n{\"hash\":\"x\",\"source\":\"level\"}\n");
            var log = new MapperLog(_dir);
            Assert.Single(log.FromLevel);
            Assert.Empty(log.FromBeatSaver);
        }
    }

    public class StatsSinceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "octantpath-state-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, true);
            }
        }

        [Fact]
        public void StartsOnceAndSurvivesASave()
        {
            var first = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc);
            var state = ImportState.Load(_dir, out _);
            Assert.Null(state.StatsSince);
            Assert.True(state.StartStats(first));
            Assert.False(state.StartStats(first.AddDays(1)));
            state.Save(_dir);

            var reread = ImportState.Load(_dir, out var readable);
            Assert.True(readable);
            Assert.Equal(first, reread.StatsSince.Value.ToUniversalTime());
            // 前の版が書いた state.json（statsSince がない）も読める
            File.WriteAllText(Path.Combine(_dir, ImportState.FileName), "{\"importedAt\":null,\"launchDays\":[\"2026-11-01\"]}");
            Assert.Null(ImportState.Load(_dir, out _).StatsSince);
        }
    }
}
