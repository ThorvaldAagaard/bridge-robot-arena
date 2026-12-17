using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The live page's "Streaming next: X around 14:30": MatchRunner.NextOnStream (which queued match the streamed
    /// lane starts next, and when) and MinutesLeft (how long the streamed match now playing still needs).
    /// </summary>
    public class StreamingNextTests
    {
        private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        private static readonly Dictionary<string, double> Rates = new(StringComparer.OrdinalIgnoreCase) { ["BEN"] = 1.0, ["Lia"] = 2.0 };

        private static MatchJob Queued(string title, bool stream = true, bool parallel = false)
            => new() { Title = title, Home = "BEN", Away = "Lia", Boards = 32, Start = 1, State = MatchState.Queued, Stream = stream, Parallel = parallel };

        private static MatchJob Running(int played, int total, double minutesSinceStart, int continued = 0)
            => new()
            {
                Title = "Now", Home = "BEN", Away = "Lia", Boards = total, Start = 1, State = MatchState.Running, Stream = true,
                StartedUtc = Now.AddMinutes(-minutesSinceStart), Continued = continued,
                Live = new LiveScore(0, 0, played, total, 0),
            };

        private static (MatchJob Job, DateTime? AtUtc)? Next(IReadOnlyList<MatchJob> jobs, Func<MatchJob, bool>? blocked = null)
            => MatchRunner.NextOnStream(jobs, j => j.Stream, blocked ?? (_ => false), Rates, Now);

        [Fact]
        public void A_running_match_ends_at_its_own_speed_so_far()
        {
            // 8 boards in 40 minutes: 5 a board, 24 left = 120 minutes (not the history's 2).
            Assert.Equal(120, MatchRunner.MinutesLeft(Running(8, 32, 40), Rates, Now), 6);
        }

        [Fact]
        public void Too_few_boards_or_a_continued_match_goes_by_the_slower_engines_history()
        {
            Assert.Equal(29 * 2.0, MatchRunner.MinutesLeft(Running(3, 32, 40), Rates, Now), 6);
            Assert.Equal(16 * 2.0, MatchRunner.MinutesLeft(Running(16, 32, 600, continued: 1), Rates, Now), 6);
        }

        [Fact]
        public void The_next_is_the_first_queued_streamed_match_that_may_start()
        {
            var jobs = new List<MatchJob>
            {
                Running(8, 32, 40),
                Queued("Quiet", stream: false),
                Queued("Pool", parallel: true),
                Queued("Held by hours"),
                Queued("BEN v Lia"),
                Queued("Later"),
            };
            var next = Next(jobs, j => j.Title == "Held by hours");
            Assert.NotNull(next);
            Assert.Equal("BEN v Lia", next!.Value.Job.Title);
            Assert.Equal(Now.AddMinutes(120), next.Value.AtUtc);
        }

        [Fact]
        public void No_time_when_nothing_streamed_runs_or_a_match_is_paused()
        {
            Assert.Null(Next(new List<MatchJob> { Queued("A") })!.Value.AtUtc);
            var paused = Running(8, 32, 40);
            paused.Paused = true;
            Assert.Null(Next(new List<MatchJob> { paused, Queued("A") })!.Value.AtUtc);
            var queuedPaused = Queued("A");
            queuedPaused.Paused = true;
            Assert.Null(Next(new List<MatchJob> { Running(8, 32, 40), queuedPaused })!.Value.AtUtc);
        }

        [Fact]
        public void Nothing_queued_on_the_stream_announces_nothing()
        {
            Assert.Null(Next(new List<MatchJob> { Running(8, 32, 40), Queued("Quiet", stream: false) }));
        }
    }
}
