using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>engines.json "hours" (EngineHours, MatchRunner.ClosedEngines): DownTwo plays 06:00-12:00 Danish time.</summary>
    public class EngineHoursTests
    {
        private static DateTime Utc(int y, int mo, int d, int h, int mi) => new(y, mo, d, h, mi, 0, DateTimeKind.Utc);

        [Fact]
        public void Winter_window_is_UTC_plus_one()
        {
            var hours = EngineHours.Parse("06:00-12:00")!;
            // 2026-11-24: CET. 05:00 UTC = 06:00 Danish.
            Assert.False(hours.IsOpen(Utc(2026, 11, 24, 4, 59)));
            Assert.True(hours.IsOpen(Utc(2026, 11, 24, 5, 0)));
            Assert.True(hours.IsOpen(Utc(2026, 11, 24, 10, 59)));
            Assert.False(hours.IsOpen(Utc(2026, 11, 24, 11, 0)));
        }

        [Fact]
        public void Summer_window_is_UTC_plus_two()
        {
            var hours = EngineHours.Parse("06:00-12:00")!;
            Assert.True(hours.IsOpen(Utc(2026, 7, 1, 4, 0)));
            Assert.False(hours.IsOpen(Utc(2026, 7, 1, 10, 0)));
        }

        [Fact]
        public void A_window_past_midnight_and_several_windows()
        {
            var hours = EngineHours.Parse("06:00-08:00, 22:00-02:00")!;
            Assert.True(hours.IsOpen(Utc(2026, 11, 24, 22, 30)));   // 23:30 Danish
            Assert.True(hours.IsOpen(Utc(2026, 11, 24, 0, 30)));    // 01:30
            Assert.False(hours.IsOpen(Utc(2026, 11, 24, 2, 0)));    // 03:00
            Assert.True(hours.IsOpen(Utc(2026, 11, 24, 6, 30)));    // 07:30
        }

        [Fact]
        public void Next_open_is_the_next_window_start()
        {
            var hours = EngineHours.Parse("06:00-12:00")!;
            Assert.Equal(Utc(2026, 11, 25, 5, 0), hours.NextOpen(Utc(2026, 11, 24, 13, 0)));
        }

        [Theory]
        [InlineData("6-12")]
        [InlineData("06:00")]
        [InlineData("06:00-06:00")]
        [InlineData("25:00-12:00")]
        public void A_bad_window_is_refused(string text) => Assert.Throws<FormatException>(() => EngineHours.Parse(text));

        [Theory]
        [InlineData("http://brill-service:5200", true)]                  // a compose container
        [InlineData("http://192.168.1.20:18661", true)]                // the match PC's container pairs
        [InlineData("https://rusty-seat.bridge-craftwork.com", false)]   // an author's own server
        [InlineData("https://robot.example.net:8443", false)]
        [InlineData("http://ml01.bridgebase.com:8090", false)]           // BBO's
        public void Only_engines_on_our_site_are_hosted_here(string url, bool hosted)
            => Assert.Equal(hosted, new EngineDef { Name = "x", Url = url }.IsHostedHere);

        [Fact]
        public void A_match_waits_only_for_its_own_closed_engine()
        {
            var engines = new List<EngineDef>
            {
                new() { Name = "Brill", Url = "http://b" },
                new() { Name = "DownTwo", Url = "http://d", Hours = "06:00-12:00" },
            };
            var job = new MatchJob { Home = "Brill", Away = "DownTwo" };
            Assert.Null(MatchRunner.ClosedEngines(job, engines, Utc(2026, 11, 24, 8, 0)));
            Assert.StartsWith("DownTwo closed until", MatchRunner.ClosedEngines(job, engines, Utc(2026, 11, 24, 14, 0)));
            Assert.Null(MatchRunner.ClosedEngines(new MatchJob { Home = "Brill", Away = "BEN" }, engines, Utc(2026, 11, 24, 14, 0)));
        }

        [Fact]
        public void Ignore_hours_lets_a_closed_or_out_of_hours_engine_play()
        {
            var engines = new List<EngineDef>
            {
                new() { Name = "BBA", Url = "http://b" },
                new() { Name = "BBAZBridge", Url = "http://z", Hours = "closed" },
                new() { Name = "DownTwo", Url = "http://d", Hours = "06:00-12:00" },
            };
            var at = Utc(2026, 11, 24, 14, 0);
            Assert.NotNull(MatchRunner.ClosedEngines(new MatchJob { Home = "BBA", Away = "BBAZBridge" }, engines, at));
            Assert.Null(MatchRunner.ClosedEngines(new MatchJob { Home = "BBA", Away = "BBAZBridge", IgnoreHours = true }, engines, at));
            Assert.Null(MatchRunner.ClosedEngines(new MatchJob { Home = "BBA", Away = "DownTwo", IgnoreHours = true }, engines, at));
        }
    }
}
