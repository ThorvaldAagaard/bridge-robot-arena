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

        private const string Page = "http://live/";

        private static MatchJob Cup(string id) => new() { Id = id, Home = "CardBot", Away = "Lia", Boards = 60, Tournament = "2026 Brill Cup", Stream = false, Parallel = true, StreamFallback = true, State = MatchState.Running };

        private static MatchJob Request() => new() { Id = "request", Home = "BridgeCup", Away = "Sid", Boards = 60, Stream = true, Requested = true };

        /// <summary>A request accepted while the cup's parallel matches took turns on the page took it from them (2026-12-29).</summary>
        [Fact]
        public void A_request_waits_while_a_tournament_match_may_be_on_the_page()
        {
            var onAir = Cup("on-air");
            onAir.OnAir = true;
            Assert.Equal("on-air", MatchRunner.HeldBy(Request(), new[] { Cup("other"), onAir }, Page)!.Id);
            Assert.Null(MatchRunner.HeldBy(Request(), Array.Empty<MatchJob>(), Page));
        }

        /// <summary>A request queued before the cup's final would have started first, and the final waited 64 boards (2026-12-30).</summary>
        [Fact]
        public void A_request_waits_for_a_tournament_match_queued_after_it()
        {
            var final = Cup("final"); final.State = MatchState.Queued; final.Stream = true; final.Parallel = final.StreamFallback = false;
            Assert.Equal("final", MatchRunner.HeldBy(Request(), new[] { final }, Page)!.Id);
            var beside = Cup("beside"); beside.State = MatchState.Queued;
            Assert.Equal("beside", MatchRunner.HeldBy(Request(), new[] { beside }, Page)!.Id);
            final.Postponed = true;
            Assert.Null(MatchRunner.HeldBy(Request(), new[] { final }, Page));
        }

        [Fact]
        public void What_does_not_use_the_page_holds_nothing_and_is_not_held()
        {
            var paused = Cup("paused"); paused.Paused = true;
            var offline = Cup("offline"); offline.OffAir = true;
            var ordinary = Cup("ordinary"); ordinary.Tournament = null;
            Assert.Null(MatchRunner.HeldBy(Request(), new[] { paused, offline, ordinary }, Page));
            Assert.Null(MatchRunner.HeldBy(Request(), new[] { Cup("a") }, null));   // no live page

            var beside = Request(); beside.Stream = false; beside.Parallel = true; beside.StreamFallback = true;
            Assert.Null(MatchRunner.HeldBy(beside, new[] { Cup("a") }, Page));
            var streamedCup = Request(); streamedCup.Tournament = "2026 Brill Cup";
            Assert.Null(MatchRunner.HeldBy(streamedCup, new[] { Cup("a") }, Page));
        }

        [Fact]
        public void A_tournament_match_goes_on_air_before_a_longer_match_of_its_own()
        {
            var cup = Cup("cup"); cup.Live = new LiveScore(0, 0, 50, 60, 0);
            Assert.Equal("cup", MatchRunner.PickOnAir(new[] { Job("request", 60, 1), cup })!.Id);
        }

        [Fact]
        public void A_tournaments_other_matches_stand_beside_the_one_on_the_page()
        {
            var ordinary = Cup("ordinary"); ordinary.Tournament = null;
            var paused = Cup("paused"); paused.Paused = true;
            var pausedThere = Cup("paused-there"); pausedThere.Paused = pausedThere.Beside = true;
            var offline = Cup("offline"); offline.OffAir = true;
            var over = Cup("over"); over.State = MatchState.Finished;
            var main = Cup("main");
            var all = new[] { main, Cup("a"), ordinary, paused, pausedThere, offline, over };
            Assert.Equal(new[] { "a", "paused-there" }, MatchRunner.PickBeside(all, main, Page).Select(j => j.Id));
            Assert.Empty(MatchRunner.PickBeside(all, null, Page));    // nothing on the page to stand beside
            Assert.Empty(MatchRunner.PickBeside(all, main, null));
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
