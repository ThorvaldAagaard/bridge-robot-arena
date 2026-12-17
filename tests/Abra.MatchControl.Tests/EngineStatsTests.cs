using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The Engines page's resources and response times (EngineStats.cs): an engine's containers found by its URLs in
    /// the hosts' agent reports, and its response times added up from the finished matches' *_timing.json files.
    /// </summary>
    public class EngineStatsTests
    {
        private static readonly DateTime Now = new(2026, 12, 12, 16, 0, 0, DateTimeKind.Utc);

        private static HostImageReport HostReport(string host = ".20") => new()
        {
            Host = host,
            Containers = new List<HostContainer>
            {
                new HostContainer { Name = "ben", Engine = "linux", MemUsedMiB = 700, MemLimitMiB = 4096, Cpus = 4 },
                new HostContainer { Name = "rr-gib-open", Engine = "windows", Ports = { 18625 }, MemUsedMiB = 300, MemLimitMiB = 12288, Cpus = 4 },
                new HostContainer { Name = "rr-gib-closed", Engine = "windows", Ports = { 18626 }, MemUsedMiB = 310, MemLimitMiB = 12288, Cpus = 4 },
                new HostContainer { Name = "gateway", Engine = "linux", Ports = { 18601 } },
            },
        };

        [Fact]
        public void A_compose_service_name_is_the_container_of_that_name_on_the_compose_host()
        {
            var ben = new EngineDef { Name = "BEN", Kind = "ben", Url = "http://ben:8085" };
            var c = Assert.Single(EngineStats.ContainersOf(ben, [HostReport(EngineStats.ComposeHost)]));
            Assert.Equal(("open", EngineStats.ComposeHost, "ben", 4096L), (c.Room, c.Host, c.Name, c.MemLimitMiB!.Value));
        }

        [Fact]
        public void A_match_pc_url_is_the_container_publishing_its_port_one_per_room()
        {
            var gib = new EngineDef { Name = "GIB", Kind = "seatapi", Url = "http://192.168.1.20:18625", ClosedUrl = "http://192.168.1.20:18626" };
            var list = EngineStats.ContainersOf(gib, [HostReport()]);
            Assert.Equal(new[] { ("open", "rr-gib-open"), ("closed", "rr-gib-closed") }, list.Select(c => (c.Room, c.Name)));
        }

        [Fact]
        public void An_authors_own_server_has_no_container()
        {
            var morty = new EngineDef { Name = "MortyAI", Kind = "seatapi", Url = "https://morty.7nt.info/seat/morty" };
            Assert.Empty(EngineStats.ContainersOf(morty, [HostReport()]));
        }

        [Fact]
        public void Host_row_adds_up_linux_limits_and_names_the_unlimited()
        {
            var row = Assert.Single(EngineStats.Hosts([HostReport()]));
            Assert.Equal(4096, row.LimitSumMiB);      // Windows containers are outside the Docker VM
            Assert.Equal(new[] { "gateway" }, row.Unlimited);
        }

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
