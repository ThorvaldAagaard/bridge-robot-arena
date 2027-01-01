using System.Text.Json.Nodes;

namespace Abra.MatchControl.Tests
{
    /// <summary>The analysis' figures in the header of a match's PBN.</summary>
    public class PbnAnalysisTests
    {
        private const string Header = "% PBN 2.1\n% EXPORT\n% Written by ABRA 1.0.0 - Aagaard's Bridge Robot Arena. x\n%\n% Home team: BEN\n%   Plays:   BEN-21GF\n%   Reads:   Lia as LIA-21GF -- the card they play\n";
        private const string Boards = "[Event \"Abra.SeatMatch\"]\n[Board \"1\"]\n% Times v2 (seconds with tenths; dummy's cards are declarer's time)\n\n";

        private static JsonNode Report(int far = 6, string team1 = "BEN") => JsonNode.Parse($$$"""
            {"generatedBy":"Cadabra 1.0.8","team1":"{{{team1}}}","team2":"Lia",
             "confidence":{"impsPerBoard":0.48,"margin95":1.65,"decided":false,"boardsNeeded":1464},
             "split":{"asPlayed":31,"bidding":71,"cardplay":-40,"boards":64,"unsolved":0},
             "contracts":{"same":{"boards":21,"imps":-37},"different":{"boards":43,"imps":68}},
             "teams":[{"name":"{{{team1}}}","declared":71,"made":38,"makeableDd":39,"gameAvailable":38,"gameBid":26,"slamAvailable":6,"slamBid":2,"doubled":9,"doubledDown":7,"declarerVsDd":2,"defenceVsDd":-9},
                      {"name":"Lia","declared":57}],
             "leads":[{"team":"{{{team1}}}","strain":"NT","leads":15,"ddolar":66.7,"tricksLost":8},{"team":"{{{team1}}}","strain":"all","leads":57,"ddolar":82.5,"tricksLost":14}],
             "describedCalls":[{"team":"{{{team1}}}","calls":721,"explained":721,"checked":713,"within":592,"near":115,"far":{{{far}}}},{"team":"Lia","calls":9,"explained":0,"checked":0,"within":0,"near":0,"far":0}],
             "mismatches":[{"team":"{{{team1}}}","call":"3C","explanation":"secret"}],"alerts":[{"team":"Lia","bids":5,"alerted":1}],"unalertedBids":[{"team":"Lia","call":"2D"}]}
            """)!;

        [Fact]
        public void The_figures_come_last_in_the_header()
        {
            string pbn = PbnAnalysis.Add(Header + Boards, Report());
            Assert.StartsWith(Header + "%\n% Analysis by Cadabra 1.0.8.", pbn);
            Assert.EndsWith("\n" + Boards, pbn);
            Assert.Contains("\n%   Result:    bidding +71, card play -40, together +31 IMPs (+ is good for BEN)\n", pbn);
            Assert.Contains("\n%   Contracts: the same on 21 boards (-37 IMPs), different on 43 (+68 IMPs)\n", pbn);
            Assert.Contains("\n%   Certainty: +0.48 IMPs a board, give or take 1.65 (95%): too few boards to say who is better\n", pbn);
            Assert.Contains("\n%     Explained: 721 of 721 calls; 713 could be checked: 592 (83.0%) as explained, 115 (16.1%) near (up to 2 points or 1 card outside), 6 (0.8%) far off\n", pbn);
            Assert.Contains("\n%     Explained: 0 of 9 calls; none could be checked\n", pbn);
            Assert.Contains("\n%     Leads:     57, 82.5% cost nothing double dummy, 14 tricks lost\n", pbn);
        }

        /// <summary>The PBN is on the live page, so it says no more about explanations and alerts than the page does.</summary>
        [Fact]
        public void Single_calls_and_alerts_are_not_told()
        {
            string pbn = PbnAnalysis.Add(Header + Boards, Report());
            Assert.DoesNotContain("secret", pbn);
            Assert.DoesNotContain("alert", pbn, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData("\n")]
        [InlineData("\r\n")]
        public void A_second_analysis_takes_the_place_of_the_first(string newline)
        {
            string file = (Header + Boards).Replace("\n", newline);
            string first = PbnAnalysis.Add(file, Report(far: 99));
            Assert.Equal(PbnAnalysis.Add(file, Report()), PbnAnalysis.Add(first, Report()));
            Assert.Equal(newline == "\r\n" ? first.Count(c => c == '\n') : 0, first.Count(c => c == '\r'));
        }

        [Fact]
        public void A_name_cannot_make_a_line_of_its_own()
        {
            string pbn = PbnAnalysis.Add(Header + Boards, Report(team1: "A\\n[Board \\\"9\\\"]"));
            Assert.Single(pbn.Split('\n'), l => l.StartsWith("[Board", StringComparison.Ordinal));
        }

        [Fact]
        public void Without_a_report_the_file_is_as_it_was()
        {
            Assert.Equal(Header + Boards, PbnAnalysis.Add(Header + Boards, null));
            Assert.Equal(Header + Boards, PbnAnalysis.Add(Header + Boards, new JsonObject()));
        }
    }
}
