using System.Collections.Generic;
using OctantPath.Core.Signals;
using Xunit;

namespace OctantPath.Core.Tests
{
    public class RowMarksTests
    {
        [Fact]
        public void FileVotesWinOverRecordedVotes()
        {
            var logged = new Dictionary<string, string> { ["a"] = SignalTypes.Upvote, ["b"] = SignalTypes.Downvote };
            var file = new Dictionary<string, string> { ["a"] = SignalTypes.Downvote, ["c"] = SignalTypes.Upvote };
            var votes = RowMarks.CurrentVotes(logged, file);
            Assert.Equal(SignalTypes.Downvote, votes["a"]);
            Assert.Equal(SignalTypes.Downvote, votes["b"]);
            Assert.Equal(SignalTypes.Upvote, votes["c"]);
        }

        [Fact]
        public void UnreadableFileKeepsRecordedVotes()
        {
            var votes = RowMarks.CurrentVotes(new Dictionary<string, string> { ["a"] = SignalTypes.Upvote }, null);
            Assert.Equal(SignalTypes.Upvote, votes["a"]);
        }

        [Fact]
        public void UnknownValuesAreNotShown()
        {
            var marks = new RowMarks("like", Ratings.None, false);
            Assert.Null(marks.Vote);
            Assert.Null(marks.Rating);
            Assert.False(marks.Any);
            Assert.True(new RowMarks(null, Ratings.Bad, false).Any);
        }
    }
}
