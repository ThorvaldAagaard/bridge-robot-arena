using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The Engines box's Update button (ImageUpdates.cs): a request per host whose agent reported the robot, refused
    /// without Force while a match or a part-played daily uses it, and followed through the agent's reports.
    /// </summary>
    public class ImageUpdatesTests
    {
        private static readonly DateTime T0 = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);

        private static HostImageReport Host(string host, string robot, string? daily = null, string state = "Ready", DateTime? lastRun = null, int result = 0)
            => new() { Host = host, Robots = { new RobotImageStatus { Robot = robot, State = state, LastRunUtc = lastRun, LastResult = result, Daily = daily, LastLine = "log" } } };

        private static ImageUpdates WithHosts(params HostImageReport[] hosts)
        {
            var u = new ImageUpdates();
            foreach (var h in hosts) u.Report(h, T0);
            return u;
        }

        [Fact]
        public void One_request_per_host_that_reported_the_robot()
        {
            var u = WithHosts(Host(".20", "RoboBridge"), Host(".21", "RoboBridge"), Host(".7", "Lia"));
            var (created, refused, _) = u.Request("RoboBridge", false, [], T0.AddMinutes(1));
            Assert.Null(refused);
            Assert.Equal(new[] { ".20", ".21" }, created!.Select(r => r.Host).OrderBy(h => h));
        }

        [Fact]
        public void No_agent_lately_is_refused_and_force_does_not_help()
        {
            var u = WithHosts(Host(".20", "RoboBridge"));
            var (created, refused, forceHelps) = u.Request("RoboBridge", true, [], T0 + ImageUpdates.AgentStale + TimeSpan.FromMinutes(1));
            Assert.Null(created);
            Assert.Contains("agent", refused);
            Assert.False(forceHelps);
        }

        [Fact]
        public void A_match_playing_an_engine_of_the_image_needs_force()
        {
            // BENCB is BEN's image: a BENCB match holds back a BEN update.
            var u = WithHosts(Host(".20", "BEN"));
            var playing = new MatchJob { Home = "Brill", Away = "BENCB", State = MatchState.Running };
            var (created, refused, forceHelps) = u.Request("BEN", false, [playing], T0);
            Assert.Null(created);
            Assert.Contains("Brill v BENCB", refused);
            Assert.True(forceHelps);
            Assert.NotNull(u.Request("BEN", true, [playing], T0).Created);
        }

        [Fact]
        public void A_paused_match_does_not_hold_it_back()
        {
            var u = WithHosts(Host(".20", "Lia"));
            var paused = new MatchJob { Home = "Lia", Away = "Brill", State = MatchState.Running, Paused = true };
            Assert.NotNull(u.Request("Lia", false, [paused], T0).Created);
        }

        [Fact]
        public void A_part_played_daily_needs_force()
        {
            var u = WithHosts(Host(".20", "RoboBridge"), Host(".21", "RoboBridge", daily: "an open daily is not fully played yet"));
            var (created, refused, forceHelps) = u.Request("RoboBridge", false, [], T0);
            Assert.Null(created);
            Assert.StartsWith(".21: an open daily", refused);
            Assert.True(forceHelps);
        }

        [Fact]
        public void A_second_click_while_one_runs_is_refused()
        {
            var u = WithHosts(Host(".20", "Creole"));
            Assert.NotNull(u.Request("Creole", false, [], T0).Created);
            var (created, refused, _) = u.Request("Creole", false, [], T0);
            Assert.Null(created);
            Assert.Contains("already", refused);
        }

        [Fact]
        public void Offered_started_then_done_when_the_run_after_it_ends()
        {
            var u = WithHosts(Host(".20", "RoboBridge", lastRun: T0.AddHours(-1)));
            var id = u.Request("RoboBridge", true, [], T0).Created!.Single().Id;

            var due = u.Report(Host(".20", "RoboBridge", lastRun: T0.AddHours(-1)), T0.AddMinutes(1));
            Assert.Equal(id, due.Single().Id);
            Assert.True(due.Single().Force);
            Assert.Empty(u.Report(Host(".20", "RoboBridge", lastRun: T0.AddHours(-1)), T0.AddMinutes(1)));   // offered once

            u.Acknowledge(id, started: true, retry: false, "started", T0.AddMinutes(1));
            u.Report(Host(".20", "RoboBridge", state: "Running", lastRun: T0.AddMinutes(1)), T0.AddMinutes(2));
            Assert.Equal(ImageUpdateState.Started, u.Snapshot().Requests.Single().State);

            u.Report(Host(".20", "RoboBridge", lastRun: T0.AddMinutes(1)), T0.AddMinutes(6));
            var done = u.Snapshot().Requests.Single();
            Assert.Equal(ImageUpdateState.Done, done.State);
            Assert.Equal("log", done.Message);
        }

        [Fact]
        public void A_failed_run_is_failed()
        {
            var u = WithHosts(Host(".21", "Lia"));
            var id = u.Request("Lia", false, [], T0).Created!.Single().Id;
            u.Report(Host(".21", "Lia"), T0.AddMinutes(1));
            u.Acknowledge(id, true, false, null, T0.AddMinutes(1));
            u.Report(Host(".21", "Lia", lastRun: T0.AddMinutes(1), result: 1), T0.AddMinutes(3));
            Assert.Equal(ImageUpdateState.Failed, u.Snapshot().Requests.Single().State);
        }

        [Fact]
        public void Busy_task_and_unacknowledged_offers_are_offered_again()
        {
            var u = WithHosts(Host(".20", "Rusty"));
            var id = u.Request("Rusty", false, [], T0).Created!.Single().Id;
            Assert.Single(u.Report(Host(".20", "Rusty"), T0.AddMinutes(1)));
            u.Acknowledge(id, started: false, retry: true, "running already", T0.AddMinutes(1));
            Assert.Single(u.Report(Host(".20", "Rusty"), T0.AddMinutes(2)));
            // No answer at all: offered again after the timeout.
            Assert.Empty(u.Report(Host(".20", "Rusty"), T0.AddMinutes(3)));
            Assert.Single(u.Report(Host(".20", "Rusty"), T0.AddMinutes(3) + ImageUpdates.OfferTimeout));
        }

        [Fact]
        public void An_engine_without_an_image_job_is_refused()
            => Assert.Contains("not updated", new ImageUpdates().Request("Brill", true, [], T0).Refused);
    }
}
