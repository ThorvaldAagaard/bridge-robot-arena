using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The parallel pool's load budget and order: MatchRunner.MatchLoad / FitsLoad (engines.json "load",
    /// MAX_PARALLEL_LOAD) and PoolOrder / EngineRates (a round's slowest match first).
    /// </summary>
    public class LoadBudgetTests
    {
        private static readonly List<EngineDef> Engines = new()
        {
            new EngineDef { Name = "Lia", Url = "http://192.168.1.20:18651", ClosedUrl = "http://192.168.1.20:18652", Load = 4 },
            new EngineDef { Name = "Pidgin", Url = "http://pidgin:8080/apis/brill", Load = 0.5 },
            new EngineDef { Name = "Local", Url = "http://192.168.1.20:18613" },              // hosted here, no load: the default
            new EngineDef { Name = "Rusty", Url = "https://rusty-seat.bridge-craftwork.com" },  // an author's server: 0
        };

        private static MatchJob Job(string home, string away, string? tournament = null, int round = 0, int boards = 16)
            => new() { Home = home, Away = away, Parallel = true, TournamentId = tournament, Round = round, Boards = boards, Start = 1 };

        [Fact]
        public void A_match_counts_both_seats_with_the_defaults_for_hosted_and_remote_engines()
        {
            Assert.Equal(4.5, MatchRunner.MatchLoad(Job("Lia", "Pidgin"), Engines));
            Assert.Equal(EngineDef.DefaultHostedLoad, MatchRunner.MatchLoad(Job("Local", "Rusty"), Engines));
            Assert.Equal(1.0, MatchRunner.MatchLoad(Job("Pidgin", "Pidgin"), Engines));   // one engine, two seats
            Assert.Equal(0.0, MatchRunner.MatchLoad(Job("Rusty", "Gone"), Engines));      // unknown counts 0
        }

        [Fact]
        public void The_budget_counts_every_running_match()
        {
            var running = new[] { Job("Lia", "Local") };                                    // 6
            Assert.True(MatchRunner.FitsLoad(Job("Local", "Local"), running, Engines, 10)); // 6 + 4 = 10
            Assert.False(MatchRunner.FitsLoad(Job("Lia", "Rusty"), running, Engines, 9));   // 6 + 4 > 9
            Assert.True(MatchRunner.FitsLoad(Job("Rusty", "Rusty"), running, Engines, 6));  // remote: no load
        }

        [Fact]
        public void Engine_load_cannot_be_negative()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mc-load-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "engines.json"),
                    """[{ "name": "X", "kind": "brill", "url": "http://x:1", "load": -1 }]""");
                var ex = Assert.Throws<InvalidOperationException>(() => EngineCatalog.Load(dir));
                Assert.Contains("load", ex.Message);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void A_rounds_slowest_match_goes_first_and_rounds_keep_their_order()
        {
            var rates = new Dictionary<string, double> { ["Slow"] = 4, ["Fast"] = 0.2, ["Mid"] = 1 };
            var queued = new[]
            {
                Job("Fast", "Fast", "T", 1), Job("Mid", "Fast", "T", 1), Job("Slow", "Fast", "T", 1),
                Job("Slow", "Slow", "T", 2), Job("Fast", "Mid", "T", 2),
            };
            var order = MatchRunner.PoolOrder(queued, rates).Select(j => $"{j.Round}:{j.Home}-{j.Away}").ToList();
            Assert.Equal(new[] { "1:Slow-Fast", "1:Mid-Fast", "1:Fast-Fast", "2:Slow-Slow", "2:Fast-Mid" }, order);
        }

        [Fact]
        public void An_unknown_engine_gets_the_default_rate()
        {
            var rates = new Dictionary<string, double> { ["Fast"] = 0.2 };
            Assert.Equal(16 * MatchRunner.DefaultMinutesPerBoard, MatchRunner.ExpectedMinutes(Job("Fast", "New"), rates));
        }

        [Fact]
        public void Rates_are_each_engines_median_over_finished_matches()
        {
            var t0 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            MatchJob Done(string h, string a, double minutes, int played, MatchState state = MatchState.Finished)
                => new() { Home = h, Away = a, State = state, Played = played, StartedUtc = t0, EndedUtc = t0.AddMinutes(minutes) };
            var rates = MatchRunner.EngineRates(new[]
            {
                Done("Lia", "Pidgin", 16, 16),     // 1.0
                Done("Lia", "Rusty", 32, 16),      // 2.0
                Done("Lia", "Local", 48, 16),      // 3.0
                Done("Pidgin", "Local", 3, 2),     // under four boards: not counted
                Done("Lia", "Pidgin", 999, 16, MatchState.Failed),
            });
            Assert.Equal(2.0, rates["Lia"]);
            Assert.Equal(1.0, rates["Pidgin"]);
            Assert.Equal(3.0, rates["Local"]);         // only the 48-minute match counts
            Assert.Equal(2.0, rates["Rusty"]);
        }

        [Fact]
        public void A_single_match_and_an_event_round_are_groups_of_their_own()
        {
            Assert.NotEqual(MatchRunner.BatchOf(new MatchJob { Id = "1", Home = "A", Away = "B" }),
                            MatchRunner.BatchOf(new MatchJob { Id = "2", Home = "A", Away = "B" }));
            Assert.Equal(MatchRunner.BatchOf(Job("A", "B", "T", 3)), MatchRunner.BatchOf(Job("C", "D", "T", 3)));
            Assert.NotEqual(MatchRunner.BatchOf(Job("A", "B", "T", 3)), MatchRunner.BatchOf(Job("C", "D", "T", 4)));
        }
    }
}
