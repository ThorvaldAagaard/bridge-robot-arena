using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>The Robots page's response times (EngineStats.cs): added up from the finished matches' *_timing.json files.</summary>
    public class EngineStatsTests
    {
        private static readonly DateTime Now = new(2026, 12, 12, 16, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Response_times_come_from_the_timing_files_of_matches_finished_this_week()
        {
            string root = Path.Combine(Path.GetTempPath(), "enginestats-" + Guid.NewGuid().ToString("N"));
            try
            {
                var ben = new EngineDef { Name = "BENCB", Kind = "ben", Url = "http://bencb:8085" };
                var bnn = new EngineDef { Name = "BrilliaNN", Kind = "brill", Url = "http://192.168.1.20:5410" };
                MatchJob Job(string folder, int daysAgo, int played, string json)
                {
                    Directory.CreateDirectory(Path.Combine(root, folder));
                    File.WriteAllText(Path.Combine(root, folder, "x_timing.json"), json);
                    return new MatchJob { Home = "BENCB", Away = "BrilliaNN", Folder = folder, State = MatchState.Finished, EndedUtc = Now.AddDays(-daysAgo), Played = played };
                }
                const string Timing = """
                    [ { "name": "Brill/BBOGib (brill, service)", "transport": "http://192.168.1.20:5410", "bidCount": 100, "bidTimeMs": 2000, "playCount": 500, "playTimeMs": 100000 },
                      { "name": "BENCB", "transport": "http://bencb:8085", "bidCount": 100, "bidTimeMs": 200000, "playCount": 500, "playTimeMs": 250000 } ]
                    """;
                var jobs = new[] { Job("a", 1, 16, Timing), Job("old", 10, 16, Timing) };
                var t = EngineStats.ResponseTimes([ben, bnn], jobs, j => Path.Combine(root, j.Folder), Now);

                var b = t["BENCB"];
                Assert.Equal(1, b.Matches);                    // the 10-day-old match is outside the week
                Assert.Equal(2000, b.BidMs!.Value, 3);
                Assert.Equal(500, b.CardMs!.Value, 3);
                Assert.Equal(450.0 / 32, b.SecondsPerBoard!.Value, 3);   // 450 s over 16 boards x 2 rooms
                Assert.Equal(20, t["BrilliaNN"].BidMs!.Value, 3);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
