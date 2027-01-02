using Abra.SeatMatch;
using SeatApi;

namespace Abra.SeatMatch.Tests
{
    /// <summary>A robot read as another robot (CardBot as BEN) is told its own carding, unless its server prefers one.</summary>
    public class CardingTests
    {
        private static readonly TeamSpec CardBot = new()
        {
            Name = "CardBot", Kind = SeatRobotKind.SeatApi, BaseUrl = "http://c", ExtraQueryParams = new[] { "ourSystem=CardBot-RL" },
            SharedSystem = "BEN-21GF", SharedCarding = "BEN-21GF", OwnCarding = "CardBot-RL",
        };
        private static readonly TeamSpec Brill = new() { Name = "Brill", Kind = SeatRobotKind.BrillService, BaseUrl = "http://b", SharedSystem = "Brill-21GF" };
        private static readonly TeamSpec Other = new()
        {
            Name = "Other", Kind = SeatRobotKind.SeatApi, BaseUrl = "http://o", SharedSystem = "SAYC", ReadsOpponentsAsCarding = "CardBot-RL",
        };

        private static SeatApiCapabilities Caps(params (string Key, string Value)[] preferred) => new(
            new[] { "CardBot-RL", "BEN-21GF" }, new[] { "BEN-21GF", "Brill-21GF", "SAYC" }, new[] { "CardBot-RL", "BEN-21GF", "SAYC" },
            new Dictionary<string, string> { ["ourSystem"] = "CardBot-RL" })
        { Preferred = preferred.ToDictionary(p => p.Key, p => p.Value) };

        [Fact]
        public void The_request_and_the_shown_card_carry_its_own_card()
        {
            var request = Program.DescribeRequest(CardBot, Brill, CardBot.BaseUrl, Caps());
            Assert.Contains("ourSystem=CardBot-RL", request.Sent);
            Assert.Contains("ourCarding=CardBot-RL", request.Sent);
            Assert.DoesNotContain("ourCarding=BEN-21GF", request.Sent);
            // The live page shows Plays; the opponents are told SharedSystem.
            Assert.Equal("CardBot-RL", Program.CardsOf(CardBot, Brill, new[] { (CardBot.BaseUrl, request) }).Plays.Card);
        }

        /// <summary>The finish screen of a past match has the cards from its PBN's header, as TeamBlock writes it.</summary>
        [Fact]
        public void The_cards_played_and_read_come_back_from_the_match_file()
        {
            var lia = Brill with { Name = "Lia of two words", SharedSystem = "LIA-21GF", ExtraQueryParams = new[] { "system_{their}=Natural" } };
            string file = Path.GetTempFileName();
            try
            {
                File.WriteAllLines(file, Program.TeamBlock("Home", CardBot, lia, "1.0", Array.Empty<string>(), null, "LIA-21GF")
                    .Concat(Program.TeamBlock("Away", lia, CardBot, null, Array.Empty<string>(), null, "CardBot-RL")).Append("[Event \"x\"]"));
                Assert.Equal(("CardBot-RL", "1.0", "LIA-21GF"), ResumedMatch.ReadCard(file, "Home"));
                Assert.Equal(("LIA-21GF", null, "Natural"), ResumedMatch.ReadCard(file, "Away"));   // sent in its own way, and not the card they play
            }
            finally { File.Delete(file); }
        }

        [Fact]
        public void The_opponents_are_told_the_carding_it_leads_by()
        {
            var sent = Program.DescribeRequest(Other, CardBot, Other.BaseUrl, Caps()).Sent;
            Assert.Contains("theirSystem=BEN-21GF", sent);
            Assert.Contains("theirCarding=CardBot-RL", sent);
        }

        [Fact]
        public async Task A_carding_its_server_prefers_replaces_it_on_both_sides()
        {
            // CardBot's BEN-21GF system is what Brill reads the name as, so Brill can read the carding.
            var team = CardBot with { SystemName = SeatApiSystems.SystemFor("BEN-21GF")! };
            var after = await SessionPreferences.ApplyOneAsync(team, Brill, Caps(("ourCarding", "BEN-21GF")), CancellationToken.None);
            Assert.Equal("BEN-21GF", after.OurCarding);
            Assert.Null(SessionPreferences.ForgetOldCards(Other, null, team, after).ReadsOpponentsAsCarding);
            Assert.Equal("CardBot-RL", SessionPreferences.ForgetOldCards(Other, null, team, team).ReadsOpponentsAsCarding);
        }

        /// <summary>What a team is told was found for the card its opponents were entered with: another one is told by its own name.</summary>
        [Fact]
        public void What_it_is_told_goes_with_the_card_it_was_found_for()
        {
            var told = Other with { ReadsOpponentsAsSystem = "GIB-BBO" };
            var nothing = Other with { ReadsOpponentsAsSystem = null, ToldNothing = true };
            var another = CardBot with { SharedSystem = "SAYC" };
            Assert.Equal("GIB-BBO", told.TheirSystemFor(CardBot));
            Assert.Null(nothing.TheirSystemFor(CardBot));
            Assert.Equal("GIB-BBO", SessionPreferences.ForgetOldCards(told, null, CardBot, CardBot).TheirSystemFor(CardBot));
            Assert.Equal("SAYC", SessionPreferences.ForgetOldCards(told, null, CardBot, another).TheirSystemFor(another));
            Assert.Equal("SAYC", SessionPreferences.ForgetOldCards(nothing, null, CardBot, another).TheirSystemFor(another));
            // Unless its own server asked for the name.
            Assert.Equal("GIB-BBO", SessionPreferences.ForgetOldCards(told, Caps(("theirSystem", "GIB-BBO")), CardBot, another).TheirSystemFor(another));
        }
    }
}
