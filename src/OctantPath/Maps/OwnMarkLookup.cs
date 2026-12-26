using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IPA.Utilities;
using OctantPath.Core.Maps;
using OctantPath.Core.Recommendations;
using OctantPath.Core.Signals;

namespace OctantPath.Maps
{
    // 推薦の行に出す自分の印を引く。お気に入りはゲームの今の PlayerData、投票は BeatSaverVoting の votedSongs.json（読めなければ記録）、
    // Good・Bad は記録の、その行の譜面の最後の印
    internal sealed class OwnMarkLookup
    {
        private readonly PlayerDataModel _playerDataModel;
        private readonly Signals.SignalService _signals;
        private HashSet<string> _favorites = new HashSet<string>();
        private Dictionary<string, string> _votes = new Dictionary<string, string>();

        public OwnMarkLookup(PlayerDataModel playerDataModel, Signals.SignalService signals)
        {
            _playerDataModel = playerDataModel;
            _signals = signals;
        }

        // 一覧を作るたびに呼ぶ。行ごとにファイルを読まないように、そのときのお気に入りと投票を写しておく
        public void Refresh()
        {
            _favorites = new HashSet<string>(_playerDataModel.playerData.favoritesLevelIds.Select(LevelIds.Hash).Where(h => h != null));
            Dictionary<string, string> file = null;
            try
            {
                file = VotedSongs.Read(Path.Combine(UnityGame.UserDataPath, "votedSongs.json"));
            }
            catch (Exception ex)
            {
                Plugin.Log.Warn($"[marks] votedSongs.json could not be read; showing the recorded votes: {ex.Message}");
            }
            _votes = RowMarks.CurrentVotes(_signals.LastVotes(), file);
        }

        public RowMarks Of(RecommendationItem item)
        {
            if (item?.Hash == null)
            {
                return RowMarks.None;
            }
            _votes.TryGetValue(item.Hash, out var vote);
            var rating = _signals.Rating(item.Hash, item.Candidate.Characteristic, item.Candidate.Difficulty);
            return new RowMarks(vote, rating, _favorites.Contains(item.Hash));
        }
    }
}
