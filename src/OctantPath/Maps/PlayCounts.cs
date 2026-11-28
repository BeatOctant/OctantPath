using System.Collections.Generic;
using OctantPath.Core.Maps;

namespace OctantPath.Maps
{
    // ゲームの記録（PlayerData）の、マップごとのプレイ回数。全部の特性と難易度を足す（人はマップを難易度ごとには覚えていない）。
    // 途中でやめた回も入る、ゲームが数えたままの値。前に見たことがあるか、どれくらい遊んだかの目安として行のカバーに重ねる
    internal sealed class PlayCounts
    {
        private readonly PlayerDataModel _playerDataModel;
        private Dictionary<string, int> _byHash = new Dictionary<string, int>();

        public PlayCounts(PlayerDataModel playerDataModel)
        {
            _playerDataModel = playerDataModel;
        }

        // 一覧を作るたびに呼ぶ。行ごとに記録を全部たどらないように、そのときの回数を写しておく
        public void Refresh()
        {
            var byHash = new Dictionary<string, int>();
            foreach (var stats in _playerDataModel.playerData.levelsStatsData.Values)
            {
                var hash = LevelIds.Hash(stats.levelID);
                if (hash == null || stats.playCount <= 0)
                {
                    continue;
                }
                byHash.TryGetValue(hash, out var count);
                byHash[hash] = count + stats.playCount;
            }
            _byHash = byHash;
        }

        public int Of(string hash) => hash != null && _byHash.TryGetValue(hash, out var count) ? count : 0;
    }
}
