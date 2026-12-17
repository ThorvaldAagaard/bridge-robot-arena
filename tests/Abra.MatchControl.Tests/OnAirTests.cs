using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// Which playing match goes on the live page when the streamed lane falls idle (MatchRunner.PickOnAir):
    /// the most boards still to play, then the earlier round, then the one that started first.
    /// </summary>
    public class OnAirTests
    {
        private static MatchJob Job(string id, int boards, int played, int round = 1, int startedMinute = 0) => new()
        {
            Id = id,
            Boards = boards,
            Round = round,
            StartedUtc = new DateTime(2026, 12, 10, 13, startedMinute, 0, DateTimeKind.Utc),
            Live = played > 0 ? new LiveScore(0, 0, played, boards, 0) : null,
        };

        [Fact]
        public void The_match_with_most_boards_left_goes_on_air()
        {
            var pick = MatchRunner.PickOnAir(new[] { Job("a", 16, 12), Job("b", 16, 5), Job("c", 16, 9) });
            Assert.Equal("b", pick!.Id);
        }

        [Fact]
        public void A_match_with_no_board_played_yet_counts_all_its_boards()
        {
            var pick = MatchRunner.PickOnAir(new[] { Job("a", 16, 3), Job("b", 16, 0) });
            Assert.Equal("b", pick!.Id);
        }

        [Fact]
        public void A_tie_goes_to_the_earlier_round_then_the_first_started()
        {
            Assert.Equal("r1", MatchRunner.PickOnAir(new[] { Job("r2", 16, 4, round: 2), Job("r1", 16, 4, round: 1) })!.Id);
            Assert.Equal("early", MatchRunner.PickOnAir(new[] { Job("late", 16, 4, startedMinute: 5), Job("early", 16, 4, startedMinute: 1) })!.Id);
        }

        [Fact]
        public void None_running_picks_none()
        {
            Assert.Null(MatchRunner.PickOnAir(Array.Empty<MatchJob>()));
        }

        /// <summary>A streamed match counts as filed only when the live host's list has this run of it.</summary>
        [Theory]
        [InlineData("a", 0, true)]
        [InlineData("a", 1, false)]   // filed by an earlier run: continued since to replay its void boards
        [InlineData("b", 0, false)]
        public void The_past_matches_tell_whether_the_host_filed_the_run(string id, int startedMinutesAfter, bool filed)
        {
            var finished = new DateTime(2026, 12, 13, 2, 39, 33, DateTimeKind.Utc);
            string index = $$"""[{"id":"a","home":"Brill","finishedAt":{{new DateTimeOffset(finished).ToUnixTimeMilliseconds()}}}]""";
            Assert.Equal(filed, MatchRunner.FiledSince(index, id, finished.AddMinutes(startedMinutesAfter)));
            Assert.False(MatchRunner.FiledSince("[]", id, finished));
        }
    }
}
