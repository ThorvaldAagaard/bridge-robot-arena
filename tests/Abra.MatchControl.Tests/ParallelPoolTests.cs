using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>The engine limits the parallel pool (and the lanes) start matches under: MatchRunner.EnginesFree.</summary>
    public class ParallelPoolTests
    {
        private static readonly List<EngineDef> Engines = new()
        {
            new EngineDef { Name = "Brill", Url = "http://brill-service:5200" },                                  // one server: no limit
            new EngineDef { Name = "BEN", Url = "http://ben:8085" },
            new EngineDef { Name = "Lia", Url = "http://h:18651", ClosedUrl = "http://h:18652" },                // a pair: one match
            new EngineDef { Name = "BBA", Url = "http://h:18691", ClosedUrl = "http://h:18692" },
            new EngineDef { Name = "Wide", Url = "http://h:1", ClosedUrl = "http://h:2", MaxMatches = 2 },       // a pair told it can take two
            new EngineDef { Name = "Single", Url = "http://h:3", MaxMatches = 1 },                               // a server held to one
        };

        private static MatchJob Job(string home, string away) => new() { Home = home, Away = away, Parallel = true };

        [Fact]
        public void A_container_pair_plays_one_match_at_a_time()
        {
            var running = new[] { Job("Lia", "Brill") };
            Assert.False(MatchRunner.EnginesFree(Job("BBA", "Lia"), running, Engines));
            Assert.True(MatchRunner.EnginesFree(Job("BBA", "BEN"), running, Engines));
        }

        [Fact]
        public void A_shared_server_plays_any_number_of_matches()
        {
            var running = new[] { Job("Brill", "Lia"), Job("BEN", "Brill"), Job("Brill", "BBA") };
            Assert.True(MatchRunner.EnginesFree(Job("Brill", "BEN"), running, Engines));
        }

        [Fact]
        public void MaxMatches_overrides_the_default_either_way()
        {
            Assert.True(MatchRunner.EnginesFree(Job("Wide", "Brill"), new[] { Job("Wide", "BEN") }, Engines));
            Assert.False(MatchRunner.EnginesFree(Job("Wide", "Brill"), new[] { Job("Wide", "BEN"), Job("BBA", "Wide") }, Engines));
            Assert.False(MatchRunner.EnginesFree(Job("Single", "Brill"), new[] { Job("BEN", "Single") }, Engines));
        }

        [Fact]
        public void An_engine_missing_from_the_catalog_does_not_block()
        {
            // RunAsync fails such a job with the reason; holding it in the queue would hide that.
            Assert.True(MatchRunner.EnginesFree(Job("Gone", "Lia"), new[] { Job("Gone", "BEN") }, Engines));
        }

        [Fact]
        public void Names_match_case_insensitively_as_the_catalog_does()
        {
            Assert.False(MatchRunner.EnginesFree(Job("lia", "Brill"), new[] { Job("BEN", "LIA") }, Engines));
        }

        [Fact]
        public void A_round_robin_round_runs_whole_when_nothing_else_plays()
        {
            // Eight teams, one round: every team in exactly one match, so the pool can start all four.
            var round = new[] { Job("Lia", "BBA"), Job("Brill", "BEN"), Job("Wide", "Single") };
            var busy = new List<MatchJob>();
            foreach (var m in round)
            {
                Assert.True(MatchRunner.EnginesFree(m, busy, Engines));
                busy.Add(m);
            }
        }

        [Fact]
        public void Default_limit_follows_closedUrl()
        {
            Assert.Equal(1, Engines.Single(e => e.Name == "Lia").MatchLimit);
            Assert.Equal(0, Engines.Single(e => e.Name == "Brill").MatchLimit);
        }
    }
}
