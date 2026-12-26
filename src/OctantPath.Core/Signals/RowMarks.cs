using System.Collections.Generic;

namespace OctantPath.Core.Signals
{
    // 推薦の行に出す、利用者が付けた印。BeatSaver の投票（マップ）、Good・Bad（その行の譜面）、ゲームのお気に入り（マップ）
    public sealed class RowMarks
    {
        public static readonly RowMarks None = new RowMarks(null, null, false);

        public RowMarks(string vote, string rating, bool favorite)
        {
            Vote = vote == SignalTypes.Upvote || vote == SignalTypes.Downvote ? vote : null;
            Rating = rating == Ratings.Good || rating == Ratings.Bad ? rating : null;
            Favorite = favorite;
        }

        // upvote・downvote か null
        public string Vote { get; }

        // good・bad か null
        public string Rating { get; }

        public bool Favorite { get; }

        public bool Any => Vote != null || Rating != null || Favorite;

        // hash ごとの今の投票。votedSongs.json が正本なので、記録に残した投票の上にファイルの投票を重ねる（ファイルが読めなければ記録だけ）
        public static Dictionary<string, string> CurrentVotes(IDictionary<string, string> logged, IDictionary<string, string> file)
        {
            var votes = logged == null ? new Dictionary<string, string>() : new Dictionary<string, string>(logged);
            if (file != null)
            {
                foreach (var pair in file)
                {
                    votes[pair.Key] = pair.Value;
                }
            }
            return votes;
        }
    }
}
