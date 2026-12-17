using Abra.MatchControl;
using Microsoft.Extensions.Logging.Abstractions;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// A round robin's entries are robot + card: "Engine=Card" in the field, kept on the event for the engines
    /// not on their default card, and played by every match of that engine.
    /// </summary>
    public class RoundRobinCardTests
    {
        [Theory]
        [InlineData("BBA-SeatApi", "BBA-SeatApi", null)]
        [InlineData("BBA-SeatApi=BBA-Sayc", "BBA-SeatApi", "BBA-Sayc")]
        [InlineData(" BBA-SeatApi = BBA-Sayc ", "BBA-SeatApi", "BBA-Sayc")]
        [InlineData("BBA-SeatApi=", "BBA-SeatApi", null)]
        public void An_entry_is_an_engine_and_an_optional_card(string entry, string engine, string? card)
        {
            Assert.Equal((engine, card), RoundRobinPlan.Entry(entry));
        }

        [Fact]
        public void The_label_names_a_chosen_card_only()
        {
            var evt = new RoundRobinEvent { Engines = new() { "Brill", "BBA-SeatApi" }, Cards = new() { ["BBA-SeatApi"] = "BBA-Sayc" } };
            Assert.Equal("BBA-SeatApi (BBA-Sayc)", evt.Label("BBA-SeatApi"));
            Assert.Equal("Brill", evt.Label("Brill"));
            Assert.Null(evt.CardOf("Brill"));
        }

        [Fact]
        public async Task Every_match_of_an_engine_plays_its_card()
        {
            using var dir = new TempDir();
            var runner = new MatchRunner(new MatchRunnerOptions { DataDir = dir.Path }, NullLogger<MatchRunner>.Instance);
            var field = new List<string> { "Brill", "BBA-SeatApi", "PowerShark" };
            var evt = new RoundRobinEvent
            {
                Title = "Cards",
                Engines = field,
                Cards = new() { ["BBA-SeatApi"] = "BBA-Sayc", ["PowerShark"] = "Brill-21GF" },
                Boards = 2,
            };
            var created = await runner.EnqueueEventAsync(evt, RoundRobinPlan.Plan(field, 2, 1, 1, false), null);

            var jobs = runner.MatchesOf(created.Id);
            Assert.Equal(3, jobs.Count);
            foreach (var job in jobs)
            {
                Assert.Equal(created.CardOf(job.Home), job.HomeCard);
                Assert.Equal(created.CardOf(job.Away), job.AwayCard);
            }
            var shark = jobs.Single(j => j.Home == "BBA-SeatApi" && j.Away == "PowerShark");
            Assert.Equal(("BBA-Sayc", "Brill-21GF"), (shark.HomeCard, shark.AwayCard));
            Assert.Contains(jobs, j => j.Home == "Brill" && j.HomeCard == null);

            // The event keeps its cards over a restart (events.json).
            var reloaded = new MatchRunner(new MatchRunnerOptions { DataDir = dir.Path }, NullLogger<MatchRunner>.Instance);
            Assert.Equal("Brill-21GF", reloaded.FindEvent(created.Id)!.CardOf("PowerShark"));
        }

        [Fact]
        public async Task One_robot_on_two_cards_is_two_entrants_with_standings_and_files_of_their_own()
        {
            using var dir = new TempDir();
            var runner = new MatchRunner(new MatchRunnerOptions { DataDir = dir.Path }, NullLogger<MatchRunner>.Instance);
            var field = new List<string> { "Brill", "BBA", "BBA=BBA-Sayc" };
            var evt = await runner.EnqueueEventAsync(new RoundRobinEvent { Title = "Two cards", Engines = field, Boards = 2 },
                RoundRobinPlan.Plan(field, 2, 1, 1, false), null);

            var jobs = runner.MatchesOf(evt.Id);
            Assert.Equal(3, jobs.Count);
            // The jobs play the engine; the entry's card is the job's card.
            Assert.All(jobs, j => Assert.DoesNotContain("=", j.Home + j.Away));
            var both = jobs.Single(j => j.Home == "BBA" && j.Away == "BBA");
            Assert.Equal((null, "BBA-Sayc"), (both.HomeCard, both.AwayCard));
            Assert.Equal(("BBA", "BBA=BBA-Sayc"), (evt.HomeOf(both), evt.AwayOf(both)));
            Assert.Equal("BBA (BBA-Sayc)", evt.Label("BBA=BBA-Sayc"));
            Assert.Equal("bba-vs-bba-bba-sayc.pbn", RoundRobinPlan.EventFileName(both));
            Assert.Equal(3, jobs.Select(RoundRobinPlan.EventFileName).Distinct().Count());

            // Each result counts for the entry that played it.
            foreach (var j in jobs) { j.State = MatchState.Finished; j.Played = 2; }
            both.HomeImps = 10; both.AwayImps = 0;
            var brillBba = jobs.Single(j => j.Away == "BBA" && j.AwayCard == null && j.Home == "Brill");
            brillBba.HomeImps = 0; brillBba.AwayImps = 0;
            var brillSayc = jobs.Single(j => j.AwayCard == "BBA-Sayc" && j.Home == "Brill");
            brillSayc.HomeImps = 0; brillSayc.AwayImps = 5;
            var rows = RoundRobinPlan.Standings(evt, jobs).ToDictionary(r => r.Engine);
            Assert.Equal((10, 2), (rows["BBA"].Net, rows["BBA"].Matches));
            Assert.Equal((-5, 2), (rows["BBA=BBA-Sayc"].Net, rows["BBA=BBA-Sayc"].Matches));
            Assert.Equal((-5, 2), (rows["Brill"].Net, rows["Brill"].Matches));
        }

        [Fact]
        public void An_event_from_before_finds_its_entries_by_its_card_map()
        {
            var evt = new RoundRobinEvent { Engines = new() { "Brill", "BBA-SeatApi" }, Cards = new() { ["BBA-SeatApi"] = "BBA-Sayc" } };
            Assert.Equal("BBA-SeatApi", evt.EntryOf("BBA-SeatApi", "BBA-Sayc"));
            Assert.Null(evt.EntryOf("BBA-SeatApi", null));
        }

        [Fact]
        public void A_robot_against_itself_on_another_card_is_named_by_its_cards()
        {
            var bba = new EngineDef { Name = "BBA", Kind = "seatapi", Url = "http://x", Reads = "ben", Cards = new[] { "BBA-21GF", "BBA-Sayc" } };
            Assert.Equal("BBA (home)", TeamArguments.TeamName("home", bba, bba, null, "BBA-Sayc"));
            Assert.Equal("BBA (BBA-Sayc)", TeamArguments.TeamName("away", bba, bba, "BBA-Sayc", null));
            Assert.Equal("BBA (away)", TeamArguments.TeamName("away", bba, bba, "BBA-Sayc", "BBA-Sayc"));
        }

        [Fact]
        public void A_reads_none_robot_against_itself_on_another_card_gets_two_names()
        {
            // MortyAINovel default v MortyAINovel (MortyAI-Precision), 2026-12-11: both teams were plain "MortyAINovel",
            // and SeatMatch, which keys each team's requests by name, wrote one team's into both header blocks.
            var morty = new EngineDef { Name = "MortyAINovel", Kind = "seatapi", Url = "http://x", Reads = "none", Cards = new[] { "MortyAI", "MortyAI-Precision" } };
            Assert.Equal("MortyAINovel", TeamArguments.TeamName("home", morty, morty, null, "MortyAI-Precision"));
            Assert.Equal("MortyAINovel (MortyAI-Precision)", TeamArguments.TeamName("away", morty, morty, "MortyAI-Precision", null));
            // On one card both keep the plain name: a reads: none server may pick the card from the players' names.
            Assert.Equal("MortyAINovel", TeamArguments.TeamName("away", morty, morty, "MortyAI-Precision", "MortyAI-Precision"));
        }


        private sealed class TempDir : IDisposable
        {
            public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mc-rrcards-" + Guid.NewGuid().ToString("N")[..8]);
            public TempDir() => Directory.CreateDirectory(Path);
            public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
        }
    }
}
