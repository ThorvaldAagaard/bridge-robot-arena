using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The live page goes idle only when nothing is left to play (MatchRunner.NothingLeft): no match running or
    /// queued, a paused one or one waiting for its engine's hours included, and no tournament in progress.
    /// </summary>
    public class LivePageIdleTests
    {
        private static MatchJob Job(MatchState state, bool paused = false) => new() { Home = "BEN", Away = "Lia", State = state, Paused = paused };

        [Fact]
        public void Only_finished_and_stopped_matches_leave_nothing()
        {
            Assert.True(MatchRunner.NothingLeft([Job(MatchState.Finished), Job(MatchState.Failed)], 0));
            Assert.True(MatchRunner.NothingLeft([], null));
        }

        [Fact]
        public void A_queued_or_running_match_is_something_left_even_paused()
        {
            Assert.False(MatchRunner.NothingLeft([Job(MatchState.Finished), Job(MatchState.Queued, paused: true)], 0));
            Assert.False(MatchRunner.NothingLeft([Job(MatchState.Running, paused: true)], 0));
        }

        [Fact]
        public void A_tournament_between_rounds_is_something_left()
        {
            Assert.False(MatchRunner.NothingLeft([Job(MatchState.Finished)], 1));
        }
    }
}
