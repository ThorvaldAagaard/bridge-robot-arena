using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// What a robot is told about its opponents' card: the card, where its server lists it; else what was answered, or what the
    /// opponents' server says is near; else somebody is asked. And what TeamArguments.For makes of it for SeatMatch.
    /// </summary>
    [Collection("CardAlignment")]   // some tests set the static hooks of TeamArguments
    public class CardAlignmentTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-cards-").FullName;
        public void Dispose()
        {
            TeamArguments.AdvertisedDefault = _ => null;
            TeamArguments.StatedNearest = (_, _) => Array.Empty<string>();
            Directory.Delete(_dir, true);
        }

        private static EngineDef Robot(string name, string system = "SAYC") => new() { Name = name, Kind = "seatapi", System = system, Url = "http://h" };
        private static readonly EngineDef Brill = new() { Name = "Brill", Kind = "brill", Url = "http://b" };
        private static EngineReads Lists(params string[] names) => new(names, false);
        private EngineReads Lists(CardMatches matches, params string[] names) => new(names, false, null, matches);
        private CardMatches Answered(params (string Reader, string Card, string Told)[] answers)
        {
            foreach (var (reader, card, told) in answers) CardMatches.Save(_dir, reader, card, told);
            return CardMatches.Load(_dir);
        }
        private static string? Value(List<string> args, string flag) => args.IndexOf(flag) is >= 0 and var i ? args[i + 1] : null;
        private static string? Param(List<string> args, string key) => args.FirstOrDefault(a => a.StartsWith(key + "="))?[(key.Length + 1)..];

        [Fact]
        public void A_card_the_server_lists_is_told_as_it_is()
        {
            var reads = Lists("GIB-BBO", "Brill-21GF");
            var r = CardAlignment.For(Robot("Reader"), Brill, null, reads);
            Assert.Equal(("exact", "Brill-21GF", false), (r.Quality, r.Told, r.Asks));
            // SeatMatch sends it: nothing to add.
            var args = TeamArguments.For("home", Robot("Reader"), Brill, reads: reads);
            Assert.DoesNotContain("--home-reads-system", args);
            Assert.DoesNotContain("--home-told-nothing", args);
        }

        [Fact]
        public void A_server_that_lists_an_older_name_of_the_card_is_told_that_name()
            => Assert.Equal(("exact", "21GF-GIB"), (CardAlignment.For(Robot("Reader"), Robot("Other", "GIB-BBO"), null, Lists("21GF-GIB")) is var r ? r.Quality : "", r.Told));

        /// <summary>The system at the end of a card's name is only a guess, so it is used but confirmed.</summary>
        [Theory]
        [InlineData("NewRobot-21GF", "21GF")]
        [InlineData("NewRobot-Sayc", "SAYC")]
        [InlineData("NewRobot-PolishClub", "POLISH")]
        [InlineData("New-Robot-Precision", "PRECISION")]
        [InlineData("NewRobot-Natural", null)]
        [InlineData("NewRobot", null)]
        public void A_card_it_does_not_list_is_asked_about(string card, string? general)
        {
            var reads = Lists("GIB-BBO", "21GF", "SAYC", "ACOL", "SEF", "PRECISION", "POLISH");
            var r = CardAlignment.For(Robot("Reader"), Robot("New", card), null, reads);
            Assert.True(r.Asks);
            Assert.Equal((general == null ? "none" : "generic", general, general), (r.Quality, r.Told, r.Suggest));
            var args = TeamArguments.For("home", Robot("Reader"), Robot("New", card), reads: reads);
            Assert.Equal(general, Value(args, "--home-reads-system"));
            Assert.Equal(general == null, args.Contains("--home-told-nothing"));
        }

        [Fact]
        public void A_general_name_is_matched_only_as_itself()
            => Assert.Equal("none", CardAlignment.For(Robot("Reader"), Robot("Other", "SAYC"), null, Lists("Robo-Sayc")).Quality);

        [Fact]
        public void An_answer_is_used_from_then_on()
        {
            var matches = Answered(("Reader", "New-Natural", "ACOL"));
            var reads = Lists(matches, "ACOL", "GIB-BBO");
            var r = CardAlignment.For(Robot("Reader"), Robot("New", "New-Natural"), null, reads);
            Assert.Equal(("saved", "ACOL", false), (r.Quality, r.Told, r.Asks));
            Assert.Equal("ACOL", Value(TeamArguments.For("away", Robot("Reader"), Robot("New", "New-Natural"), reads: reads), "--away-reads-system"));
            // The answer is for the card: the same robot on another card is asked about again.
            Assert.True(CardAlignment.For(Robot("Reader"), Robot("New", "New-Precision"), null, reads).Asks);
        }

        [Fact]
        public void An_answer_can_be_to_tell_nothing_and_goes_before_an_exact_match()
        {
            var matches = Answered(("Reader", "New-21GF", ""), ("Reader", "GIB-BBO", "GIB-21GF"));
            var nothing = CardAlignment.For(Robot("Reader"), Robot("New", "New-21GF"), null, Lists(matches, "21GF"));
            Assert.Equal(("saved", null, false), (nothing.Quality, nothing.Told, nothing.Asks));
            Assert.Contains("--home-told-nothing", TeamArguments.For("home", Robot("Reader"), Robot("New", "New-21GF"), reads: Lists(matches, "21GF")));
            Assert.Equal("GIB-21GF", CardAlignment.For(Robot("Reader"), Robot("Gib", "GIB-BBO"), null, Lists(matches, "GIB-BBO", "GIB-21GF")).Told);
        }

        /// <summary>A server answers 400 to a name it does not list, so an answer it has dropped is not sent: it is asked again.</summary>
        [Fact]
        public void An_answer_the_server_no_longer_lists_is_asked_about_again()
        {
            var matches = Answered(("Reader", "New", "ACOL"));
            var r = CardAlignment.For(Robot("Reader"), Robot("New", "New"), null, Lists(matches, "GIB-BBO"));
            Assert.Equal(("none", null, true), (r.Quality, r.Told, r.Asks));
        }

        [Fact]
        public void What_another_robot_is_told_is_only_suggested()
        {
            var matches = Answered(("A", "New", "SAYC"), ("B", "New", "SAYC"), ("C", "New", "GIB-BBO"), ("D", "New", ""));
            var r = CardAlignment.For(Robot("Reader"), Robot("New", "New"), null, Lists(matches, "SAYC", "GIB-BBO"));
            Assert.Equal(("none", null, "GIB-BBO", true), (r.Quality, r.Told, r.Suggest, r.Asks));   // a robot's card before a general name
            Assert.Equal("SAYC", CardAlignment.For(Robot("Reader"), Robot("New", "New"), null, Lists(matches, "SAYC")).Suggest);
        }

        /// <summary>A robot's author knows best what its card is near to, so that is used without asking.</summary>
        [Fact]
        public void The_opponents_server_may_say_which_cards_are_near()
        {
            var robot = Robot("New", "New-21GF");
            var cards = new EngineCards();
            cards.Learn(robot, EngineCards.ReadAnswer("{\"playsSystems\":[\"New-21GF\",\"New-Two\"],\"nearest\":{\"New-21GF\":[\"Other-21GF\",\"GIB-BBO\"],\"New-Two\":\"SAYC\"}}")!);
            TeamArguments.StatedNearest = cards.NearestOf;
            var r = CardAlignment.For(Robot("Reader"), robot, null, Lists("21GF", "GIB-BBO", "SAYC"));
            Assert.Equal(("nearest", "GIB-BBO", false), (r.Quality, r.Told, r.Asks));
            Assert.Equal("SAYC", CardAlignment.For(Robot("Reader"), robot, "New-Two", Lists("21GF", "SAYC")).Told);
        }

        [Fact]
        public void What_its_opponents_are_told_can_be_set_for_a_robot()
        {
            var novel = new EngineDef { Name = "Novel", Kind = "seatapi", System = "Team", ToldAs = "Novel", Url = "http://h" };
            Assert.Equal("Novel", CardAlignment.For(Robot("Reader"), novel, null, Lists("Team", "Novel")).Told);
            Assert.Equal("Team", CardAlignment.For(Robot("Reader"), novel, null, Lists("Team")).Told);
            Assert.Equal("Two", CardAlignment.For(Robot("Reader"), novel, "Two", Lists("Novel", "Two")).Told);   // a chosen card is that card
        }

        [Fact]
        public void A_server_that_lists_nothing_is_told_nothing_or_what_was_written_for_it()
        {
            var reader = Robot("Reader");
            var none = CardAlignment.For(reader, Robot("New", "New"), null, new EngineReads(null, false));
            Assert.Equal(("unlisted", null, false), (none.Quality, none.Told, none.Asks));

            var reads = new EngineReads(null, false, null, Answered(("Reader", "New", "its_word / UDCA"), ("Reader", "Other", "word")));
            var args = TeamArguments.For("home", reader, Robot("New", "New"), reads: reads);
            Assert.Equal(("its_word", "UDCA"), (Param(args, "theirSystem"), Param(args, "theirCarding")));
            Assert.Null(Param(TeamArguments.For("home", reader, Robot("Other", "Other"), reads: reads), "theirCarding"));
        }

        /// <summary>opponentCard is Abra.TmSeatApi's own parameter, so only a Table Manager robot is sent it; told nothing, it goes by the names.</summary>
        [Fact]
        public void A_Table_Manager_robot_is_told_by_opponentCard()
        {
            var tm = new EngineReads(new[] { "GIB-BBO" }, true);
            Assert.Equal("GIB-BBO", Param(TeamArguments.For("home", Robot("Tm"), Robot("Gib", "GIB-BBO"), reads: tm), "opponentCard"));
            Assert.Null(Param(TeamArguments.For("home", Robot("Tm"), Robot("New", "New"), reads: tm), "opponentCard"));
            Assert.Null(Param(TeamArguments.For("home", Robot("Tm"), Robot("Gib", "GIB-BBO"), reads: Lists("GIB-BBO")), "opponentCard"));
        }

        [Fact]
        public void Their_leads_and_signals_are_told_by_their_own_card_else_by_the_one_told()
        {
            var matches = Answered(("Reader", "New", "ACOL"));
            EngineReads Cardings(params string[] cardings) => new(new[] { "ACOL" }, false, cardings, matches);
            Assert.Null(Value(TeamArguments.For("home", Robot("Reader"), Robot("New", "New"), reads: Cardings("New", "ACOL")), "--home-reads-carding"));   // SeatMatch sends it
            Assert.Equal("ACOL", Value(TeamArguments.For("home", Robot("Reader"), Robot("New", "New"), reads: Cardings("ACOL")), "--home-reads-carding"));
            Assert.Null(Value(TeamArguments.For("home", Robot("Reader"), Robot("New", "New"), reads: Cardings("SAYC")), "--home-reads-carding"));
        }

        /// <summary>A Brill team reads by its model (--away-system); theirSystem or any of these beside it is refused by its server.</summary>
        [Fact]
        public void A_Brill_team_reads_by_its_models_and_is_told_nothing_else()
        {
            var args = TeamArguments.For("home", Brill, Robot("New", "New"), reads: Lists("GIB-BBO"));
            Assert.DoesNotContain(args, a => a.StartsWith("theirSystem=") || a is "--home-told-nothing" or "--home-reads-system" or "--home-reads-carding");
            Assert.False(CardAlignment.For(Brill, Robot("New", "New"), null, Lists("GIB-BBO")).Asks);
        }

        /// <summary>SeatMatch refuses an argument it does not know, and the match does not start.</summary>
        [Fact]
        public void SeatMatch_accepts_every_argument_it_is_given()
        {
            var matches = Answered(("Reader", "New", "ACOL"), ("Reader", "Off", ""), ("Writes", "New", "word / UDCA"));
            var readers = new (EngineDef Engine, EngineReads Reads)[]
            {
                (new() { Name = "Reader", Kind = "seatapi", System = "SAYC", Plays = "New", ToldAs = "X", Url = "http://h", ClosedUrl = "http://i", TokenEnv = "T", WithholdAlerts = true, Params = new() { ["a"] = "b" } },
                    new(new[] { "ACOL" }, true, new[] { "ACOL" }, matches)),
                (Robot("Writes"), new(null, false, null, matches)),
                (Brill, Lists("ACOL")),
            };
            foreach (string side in new[] { "home", "away" })
                foreach (var (engine, reads) in readers)
                    foreach (string card in new[] { "New", "Off", "Unknown" })
                    {
                        var args = TeamArguments.For(side, engine, Robot("Other", card), "GIB-BBO", reads: reads);
                        for (int i = 0; i < args.Count; i++)
                        {
                            Assert.Contains(args[i], SeatMatch.Program.KnownFlags);
                            if (SeatMatch.Program.FlagsTakingValue.Contains(args[i])) i++;
                        }
                    }
        }

        [Fact]
        public void The_request_form_gets_every_direction_on_every_card()
        {
            var two = new EngineDef { Name = "Two", Kind = "seatapi", System = "New", Url = "http://t", Cards = new[] { "New", "GIB-BBO" } };
            var reader = Robot("Reader", "ACOL");
            var cards = new EngineCards { DataDir = _dir };
            cards.Learn(reader, EngineCards.ReadAnswer("{\"playsSystems\":[\"ACOL\"],\"readsSystems\":[\"GIB-BBO\",\"ACOL\"]}")!);
            Answered(("Another", "New", "ACOL"));
            var reads = LiveHostRequests.ReadsFor(reader, new[] { reader, two }, cards);
            Assert.Equal(new LiveHostRequests.CardReadView("none", null, true, "ACOL"), reads["Two"]["New"]);
            Assert.Equal(new LiveHostRequests.CardReadView("exact", "GIB-BBO", false), reads["Two"]["GIB-BBO"]);
        }
    }
}
