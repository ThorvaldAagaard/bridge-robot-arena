using System.Text.Json.Nodes;

namespace Abra.MatchControl.Tests
{
    public class TournamentReportsTests
    {
        private static MatchJob Job(string id, string home, string away, MatchState state = MatchState.Finished, int day = 1) => new()
        {
            Id = id, Home = home, Away = away, State = state, Title = $"{home} v {away}",
            HomeImps = state == MatchState.Finished ? 10 : null, AwayImps = state == MatchState.Finished ? 5 : null, Played = state == MatchState.Finished ? 8 : null,
            EndedUtc = state == MatchState.Finished ? new DateTime(2027, 1, day, 0, 0, 0, DateTimeKind.Utc) : null,
        };

        [Fact]
        public void The_matches_are_gathered_by_tournament_and_others_left_out()
        {
            MatchJob a = Job("a", "BEN", "Lia"), b = Job("b", "Lia", "GIB", MatchState.Queued), c = Job("c", "BBA", "BBA", day: 2), d = Job("d", "BEN", "GIB"), e = Job("e", "BEN", "GIB");
            a.Tournament = "Winter Cup"; b.Tournament = "winter cup"; c.EventId = "rr"; (c.HomeCard, c.AwayCard) = ("BBA-Sayc", null); e.Tournament = "Winter Cup"; e.Recorded = true;
            var evt = new RoundRobinEvent { Id = "rr", Title = "Robots", Engines = { "BBA=BBA-Sayc", "BBA" } };
            var groups = TournamentReports.GroupsOf(new[] { a, b, c, d, e }, new[] { evt });
            Assert.Equal(new[] { ("event:rr", "Robots", 1, 0), ("name:Winter Cup", "Winter Cup", 1, 1) }, groups.Select(g => (g.Key, g.Title, g.Finished.Count, g.Waiting)));
            Assert.Equal(("BBA (BBA-Sayc)", "BBA"), TournamentReports.TeamsOf(c, evt));
        }

        [Fact]
        public void A_robots_page_shows_its_patterns_and_trusts_no_text()
        {
            var report = (JsonObject)JsonNode.Parse("""
                {"title":"Cup","generatedBy":"Cadabra","waiting":1,"robots":[
                 {"name":"BEN","boards":8,"imps":5,"analysed":0,"figures":null,"describedCalls":{"calls":20,"explained":20,"checked":10,"within":7,"near":1,"far":2},
                  "mismatches":[{"call":"1NT","situation":"overcall","explanation":"<script>15-18 HCP","far":2,"uses":2,"pattern":true,
                   "examples":[{"board":"5","room":"Open","player":"E","auction":"1S","hand":"2.Q642.T954.AT76","difference":"HCP 15-18 described, 6 held","match":"Round 1"}]}],
                  "alerts":{"team":"BEN","bids":9,"alerted":4},"unalertedBids":[{"call":"2D","after":"1NT-Pass","evidence":"explanation","explanation":"Transfer","times":2,"uses":2,"alsoAlerted":1,
                   "examples":[{"board":"6","room":"Open","player":"E","hand":"Q43.T9542.95.T63","difference":"The explanation names a convention","match":"Round 1"}]}],
                  "matches":[{"title":"Round 1","opponent":"Lia","boards":8,"imps":5,"bidding":null,"cardplay":null}]},
                 {"name":"Lia","boards":8,"imps":-5,"analysed":0,"figures":null,"describedCalls":{"calls":20,"explained":0,"checked":0,"within":0,"near":0,"far":0},"mismatches":[],"matches":[]}]}
                """)!;
            string ben = TournamentReports.Page(report, "BEN")!;
            Assert.Contains("Too often to be chance", ben);
            Assert.Contains("2.Q642.T954.AT76 after 1S: HCP 15-18 described, 6 held", ben);
            Assert.Contains("The tournament is not over", ben);
            Assert.Contains("4 of the 9 bids were alerted", ben);
            Assert.Contains("2D after 1NT-Pass", ben);
            Assert.Contains("alerted 1 other time", ben);
            Assert.DoesNotContain("<script>", ben);
            Assert.Contains("the calls had no explanations", TournamentReports.Page(report, "Lia"));
            Assert.Null(TournamentReports.Page(report, "GIB"));
        }

        /// <summary>What Cadabra says about explanations and alerts stays in Match Control; the sentence is the one Cadabra writes.</summary>
        [Fact]
        public void The_live_page_is_not_sent_which_calls_were_not_as_explained()
        {
            var report = JsonNode.Parse("""
                {"team1":"BEN","insights":[{"headline":"BEN's 1NT (overcall) is often not what its explanation says.","detail":"x"},{"headline":"BEN won.","detail":""}],
                 "describedCalls":[{"team":"BEN","checked":10,"far":2}],"mismatches":[{"team":"BEN"}],"alerts":[{"team":"BEN"}],"unalertedBids":[{"team":"BEN"}]}
                """)!;
            var sent = (JsonObject)MatchRunner.ForLivePage(report)!;
            Assert.Equal(new[] { "team1", "insights", "describedCalls" }, sent.Select(p => p.Key));
            Assert.Equal("BEN won.", (string?)Assert.Single(sent["insights"]!.AsArray())!["headline"]);
            Assert.Equal(2, report["insights"]!.AsArray().Count);   // the report that is kept has it all
        }
    }
}
