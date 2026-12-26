using System;
using System.Collections.Generic;
using OctantPath.Core.Signals;
using Xunit;

namespace OctantPath.Core.Tests
{
    public class RatingTests
    {
        private static SignalEvent Rate(string value, string difficulty = "Hard", string hash = "AB") =>
            new SignalEvent { Type = SignalTypes.Rating, Hash = hash, Characteristic = "Standard", Difficulty = difficulty, Value = value, At = DateTime.UtcNow };

        [Fact]
        public void PressingTheMarkedOneTakesItBack()
        {
            Assert.Equal(Ratings.Good, Ratings.AfterPress(null, Ratings.Good));
            Assert.Equal(Ratings.None, Ratings.AfterPress(Ratings.Good, Ratings.Good));
            Assert.Equal(Ratings.Bad, Ratings.AfterPress(Ratings.Good, Ratings.Bad));
        }

        [Fact]
        public void TheLatestMarkOfTheSameChartWins()
        {
            var events = new List<SignalEvent> { Rate("good"), Rate("bad", "Expert"), Rate("none"), Rate("bad") };
            Assert.Equal(Ratings.Bad, Ratings.Last(events, "ab", "Standard", "Hard"));
            Assert.Equal(Ratings.Bad, Ratings.Last(events, "AB", "Standard", "Expert"));
            Assert.Null(Ratings.Last(events, "ab", "Standard", "Easy"));
            Assert.Null(Ratings.Last(new List<SignalEvent> { Rate("good"), Rate("none") }, "ab", "Standard", "Hard"));
        }

        [Fact]
        public void WritesTheValueOnlyForARating()
        {
            Assert.Equal("good", (string)Newtonsoft.Json.Linq.JObject.FromObject(Rate("good"))["value"]);
            Assert.False(Newtonsoft.Json.Linq.JObject.FromObject(new SignalEvent { Type = SignalTypes.Play, Hash = "a" }).ContainsKey("value"));
        }
    }
}
