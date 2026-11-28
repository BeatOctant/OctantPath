using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using OctantPath.Core.Maps;

namespace OctantPath.Core.Stats
{
    // 振り返りで譜面の作者と曲名を出すための手元の記録（UserData/OctantPath/mappers.jsonl。1 行 1 件、追記だけ）。
    // 1 行は、取得したときの BeatSaver の応答の作者（source = beatsaver）か、遊んだときの譜面に書かれた作者名（source = level）のどちらか。
    // 曲名と作曲者も一緒に残す（お試しの曲は期限で消えるので、消えたあとも振り返りに名前を出せるように）。
    // 外へは送らない。正本ではないので、読めない行は飛ばす
    public sealed class MapperRecord
    {
        public const string BeatSaver = "beatsaver";
        public const string Level = "level";

        [JsonProperty("hash")] public string Hash { get; set; }
        [JsonProperty("source")] public string Source { get; set; }
        [JsonProperty("key", NullValueHandling = NullValueHandling.Ignore)] public string Key { get; set; }
        [JsonProperty("uploader", NullValueHandling = NullValueHandling.Ignore)] public MapperAccount Uploader { get; set; }
        [JsonProperty("collaborators", NullValueHandling = NullValueHandling.Ignore)] public List<MapperAccount> Collaborators { get; set; }
        // source = level のとき、譜面に書かれた作者名（ゲームが読んだまま）
        [JsonProperty("names", NullValueHandling = NullValueHandling.Ignore)] public List<string> Names { get; set; }
        [JsonProperty("songName", NullValueHandling = NullValueHandling.Ignore)] public string SongName { get; set; }
        [JsonProperty("songAuthor", NullValueHandling = NullValueHandling.Ignore)] public string SongAuthor { get; set; }
        [JsonProperty("at")] public DateTime At { get; set; }

        // 応答に作者がなければ null（書かない）
        public static MapperRecord FromBeatSaver(string hash, BeatSaverMap map, DateTime at)
        {
            var normalized = MapHash.Normalize(hash);
            var uploader = MapperAccount.From(map?.Uploader);
            var collaborators = (map?.Collaborators ?? new List<BeatSaverUser>()).Select(MapperAccount.From).Where(a => a != null).ToList();
            if (normalized == null || (uploader == null && collaborators.Count == 0))
            {
                return null;
            }
            return new MapperRecord
            {
                Hash = normalized,
                Source = BeatSaver,
                Key = map.Key,
                Uploader = uploader,
                Collaborators = collaborators.Count > 0 ? collaborators : null,
                SongName = Text(map.Metadata?.SongName),
                SongAuthor = Text(map.Metadata?.SongAuthorName),
                At = at,
            };
        }

        // 名前がなければ null（書かない）
        public static MapperRecord FromLevel(string hash, IEnumerable<string> names, DateTime at, string songName = null, string songAuthor = null)
        {
            var normalized = MapHash.Normalize(hash);
            var kept = (names ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            if (normalized == null || kept.Count == 0)
            {
                return null;
            }
            return new MapperRecord { Hash = normalized, Source = Level, Names = kept, SongName = Text(songName), SongAuthor = Text(songAuthor), At = at };
        }

        private static string Text(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public sealed class MapperAccount
    {
        [JsonProperty("id")] public long Id { get; set; }
        [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)] public string Name { get; set; }
        [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)] public string Avatar { get; set; }

        // 契約2 の mapper_ids、契約1 の charts の mappers と同じ形
        [JsonIgnore] public string MemberId => "beatsaver:" + Id;

        // ID のないアカウントは、ほかの記録と結び付けられないので持たない
        public static MapperAccount From(BeatSaverUser user) => user?.Id == null ? null : new MapperAccount { Id = user.Id.Value, Name = user.Name, Avatar = user.Avatar };
    }

    public sealed class MapperLog
    {
        public const string FileName = "mappers.jsonl";

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings { Formatting = Formatting.None, DateTimeZoneHandling = DateTimeZoneHandling.Utc };

        private readonly string _path;
        private readonly object _gate = new object();
        private Dictionary<string, MapperRecord> _beatSaver;
        private Dictionary<string, MapperRecord> _level;

        public MapperLog(string directory)
        {
            _path = Path.Combine(directory, FileName);
        }

        // hash ごとの最後の行（BeatSaver の応答）。キーは小文字の hash
        public IReadOnlyDictionary<string, MapperRecord> FromBeatSaver
        {
            get { lock (_gate) { EnsureLoaded(); return new Dictionary<string, MapperRecord>(_beatSaver); } }
        }

        // hash ごとの最初の行（遊んだときの譜面の作者名）
        public IReadOnlyDictionary<string, MapperRecord> FromLevel
        {
            get { lock (_gate) { EnsureLoaded(); return new Dictionary<string, MapperRecord>(_level); } }
        }

        // 同じ hash の同じ中身がもうあれば書かない。書いたら true
        public bool Add(MapperRecord record)
        {
            if (record == null || record.Hash == null)
            {
                return false;
            }
            lock (_gate)
            {
                EnsureLoaded();
                if (record.Source == MapperRecord.Level)
                {
                    // 遊んだときの名前は、初めの 1 回だけ残す
                    if (_level.ContainsKey(record.Hash))
                    {
                        return false;
                    }
                }
                else if (_beatSaver.TryGetValue(record.Hash, out var known) && SameAccounts(known, record))
                {
                    return false;
                }
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                // 最後の行が改行で終わっていない（書いている途中で止まった）ときは、新しい行から書く。続けて書くと、この行も一緒に読めなくなる
                var line = JsonConvert.SerializeObject(record, Settings) + "\n";
                File.AppendAllText(_path, (EndsWithoutNewline() ? "\n" : "") + line, new UTF8Encoding(false));
                Remember(record);
                return true;
            }
        }

        private bool EndsWithoutNewline()
        {
            if (!File.Exists(_path))
            {
                return false;
            }
            using (var file = new FileStream(_path, FileMode.Open, FileAccess.Read))
            {
                if (file.Length == 0)
                {
                    return false;
                }
                file.Seek(-1, SeekOrigin.End);
                return file.ReadByte() != '\n';
            }
        }

        private void EnsureLoaded()
        {
            if (_beatSaver != null)
            {
                return;
            }
            // 読み終えてから読み込み済みにする（途中で読めなかったら、次に読み直す。空のまま読み込み済みにしない）
            var lines = File.Exists(_path) ? File.ReadAllLines(_path, Encoding.UTF8) : new string[0];
            _beatSaver = new Dictionary<string, MapperRecord>();
            _level = new Dictionary<string, MapperRecord>();
            foreach (var line in lines)
            {
                if (line.Trim().Length == 0)
                {
                    continue;
                }
                MapperRecord record = null;
                try
                {
                    record = JsonConvert.DeserializeObject<MapperRecord>(line, Settings);
                }
                catch (JsonException)
                {
                }
                if (record == null)
                {
                    continue;
                }
                record.Hash = MapHash.Normalize(record.Hash);
                if (record.Hash != null)
                {
                    Remember(record);
                }
            }
        }

        private void Remember(MapperRecord record)
        {
            if (record.Source == MapperRecord.Level)
            {
                if (!_level.ContainsKey(record.Hash))
                {
                    _level[record.Hash] = record;
                }
            }
            else if (record.Source == MapperRecord.BeatSaver)
            {
                _beatSaver[record.Hash] = record;
            }
        }

        private static bool SameAccounts(MapperRecord a, MapperRecord b)
        {
            string Key(MapperRecord r) => string.Join("|", new[] { r.Uploader }.Concat(r.Collaborators ?? new List<MapperAccount>())
                .Select(x => x == null ? "" : $"{x.Id}\u001f{x.Name}\u001f{x.Avatar}"));
            return a.Key == b.Key && Key(a) == Key(b) && a.SongName == b.SongName && a.SongAuthor == b.SongAuthor;
        }
    }
}
