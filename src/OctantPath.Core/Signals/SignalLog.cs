using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using OctantPath.Core.Languages;
using OctantPath.Core.Maps;

namespace OctantPath.Core.Signals
{
    // signal の正本（UserData/OctantPath/signals.jsonl）。1 行 1 event、追記だけ。
    // 書き込みの途中で止まった最後の行は、書けなかったものとして切り捨てる。
    // 途中の行が読めないときは、正しい状態を作り上げず、読めなかったことを示す（OctantPath 法 5.5）
    public sealed class SignalLog
    {
        public const string FileName = "signals.jsonl";

        private readonly string _path;
        private readonly List<SignalEvent> _events = new List<SignalEvent>();
        // 書けなかった追記の残りを、その場で切れなかったときの切る位置。次の追記の前に切る
        private long? _truncateTo;

        // ファイルへの書き込み（テストで途中の失敗を起こすため差し替えられる）
        internal Action<FileStream, byte[]> WriteBytes = (file, data) =>
        {
            file.Write(data, 0, data.Length);
            file.Flush(true);
        };

        private SignalLog(string path)
        {
            _path = path;
        }

        public IReadOnlyList<SignalEvent> Events => _events;
        public int Count => _events.Count;

        // 読めないときは null と理由
        public static SignalLog Open(string directory, out string error)
        {
            error = null;
            var log = new SignalLog(Path.Combine(directory, FileName));
            if (!File.Exists(log._path))
            {
                return log;
            }

            var bytes = File.ReadAllBytes(log._path);
            var text = Encoding.UTF8.GetString(bytes);
            var lines = text.Split('\n');
            long validLength = 0;
            var offset = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var isLast = i == lines.Length - 1;
                var lineBytes = Encoding.UTF8.GetByteCount(line) + (isLast ? 0 : 1);
                if (line.Trim().Length == 0)
                {
                    offset += lineBytes;
                    if (!isLast)
                    {
                        validLength = offset;
                    }
                    continue;
                }
                SignalEvent e = null;
                try
                {
                    e = JsonConvert.DeserializeObject<SignalEvent>(line);
                }
                catch (JsonException)
                {
                }
                var complete = !isLast;
                if (e == null || string.IsNullOrEmpty(e.Type))
                {
                    if (!complete || IsOnlyBlankAfter(lines, i))
                    {
                        // 最後の行だけが壊れている: 書いている途中で止まったもの
                        break;
                    }
                    error = Lang.T("signals.lineUnreadable", new { line = i + 1 });
                    return null;
                }
                if (!complete)
                {
                    // 改行で終わっていない最後の行も、書いている途中で止まったものとして扱う
                    break;
                }
                log._events.Add(e);
                offset += lineBytes;
                validLength = offset;
            }

            if (validLength < bytes.Length)
            {
                using (var file = new FileStream(log._path, FileMode.Open, FileAccess.Write))
                {
                    file.SetLength(validLength);
                }
            }
            return log;
        }

        private static bool IsOnlyBlankAfter(string[] lines, int index)
        {
            for (var j = index + 1; j < lines.Length; j++)
            {
                if (lines[j].Trim().Length != 0)
                {
                    return false;
                }
            }
            return true;
        }

        // ファイルに書けてから記録に入れる
        public IReadOnlyList<SignalEvent> Append(IEnumerable<SignalEvent> events)
        {
            var added = new List<SignalEvent>();
            var builder = new StringBuilder();
            foreach (var e in events)
            {
                builder.Append(JsonConvert.SerializeObject(e)).Append('\n');
                added.Add(e);
            }
            if (added.Count == 0)
            {
                return added;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var data = new UTF8Encoding(false).GetBytes(builder.ToString());
            // 書き込みを溜めない（失敗したあと、閉じるときに残りが書かれないように）
            using (var file = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1))
            {
                if (_truncateTo != null && file.Length > _truncateTo.Value)
                {
                    file.SetLength(_truncateTo.Value);
                }
                _truncateTo = null;
                var start = file.Seek(0, SeekOrigin.End);
                try
                {
                    WriteBytes(file, data);
                }
                catch
                {
                    // 行の途中まで書けた残りは、書き始めた位置まで切る。
                    // 残りに続けて書くと、壊れた行が途中の行になり、次の Open で記録全体が読めなくなる。
                    // 切るのは自分が今書いた分だけで、ほかの書き手が書いた行には触れない
                    try
                    {
                        file.SetLength(start);
                    }
                    catch
                    {
                        _truncateTo = start;
                    }
                    throw;
                }
            }
            _events.AddRange(added);
            return added;
        }

        // 先頭から count 件のあとに残っているもの（OctantCompass にまだ送っていない分）
        public List<SignalEvent> After(int count) => _events.Skip(count).ToList();

        // 取り込んだ導入前のプレイ回数（imported_play）の譜面。取り込みが途中で止まったり、state.json に済んだと書く前に
        // 止まったりしたあと、もう一度取り込むときに、もう入っている譜面を飛ばす（数が二重にならないように）
        public HashSet<string> ImportedCharts() => new HashSet<string>(_events.Where(e => e.Type == SignalTypes.ImportedPlay).Select(ChartKey));

        public static string ChartKey(SignalEvent e) => ChartKey(e.Hash, e.Characteristic, e.Difficulty);

        public static string ChartKey(string hash, string characteristic, string difficulty) => $"{MapHash.Normalize(hash)}|{characteristic}|{difficulty}";

        // 最後に送ったお気に入りの状態（hash ごとに、最後の like / like_removed）
        public HashSet<string> Liked()
        {
            var liked = new HashSet<string>();
            foreach (var e in _events)
            {
                if (e.Type == SignalTypes.Like)
                {
                    liked.Add(e.Hash);
                }
                else if (e.Type == SignalTypes.LikeRemoved)
                {
                    liked.Remove(e.Hash);
                }
            }
            return liked;
        }

        // hash ごとの最後の投票
        public Dictionary<string, string> Votes()
        {
            var votes = new Dictionary<string, string>();
            foreach (var e in _events.Where(e => e.Type == SignalTypes.Upvote || e.Type == SignalTypes.Downvote))
            {
                votes[e.Hash] = e.Type;
            }
            return votes;
        }
    }
}
