using System;
using System.IO;

namespace OctantPath.Core.Signals
{
    // UserData/OctantPath の記録（signals.jsonl・ledger.json・state.json・mappers.jsonl など）を書けるのは、このロックを持つ 1 つのゲームだけ。
    // 同じ UserData でゲームを 2 つ起動しても、2 つ目は記録に書かない（書き手が 2 つだと、互いが書いた行や変更を消しうる）。
    // ファイルを排他で開いたまま持つ。プロセスが終われば OS が外すので、残りっぱなしにならない
    public sealed class RecordLock : IDisposable
    {
        public const string FileName = "records.lock";

        private readonly FileStream _file;

        private RecordLock(FileStream file)
        {
            _file = file;
        }

        // ほかのゲームが持っていれば null
        public static RecordLock TryAcquire(string directory)
        {
            Directory.CreateDirectory(directory);
            try
            {
                return new RecordLock(new FileStream(Path.Combine(directory, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException)
            {
                return null;
            }
        }

        public void Dispose() => _file.Dispose();
    }
}
