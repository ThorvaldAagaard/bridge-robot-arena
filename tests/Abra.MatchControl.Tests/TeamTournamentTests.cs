using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    public class MatchPbnScorerTests
    {
        private static string Record(int board, string room, string contract, string declarer, string result, string score) =>
            $"[Event \"Abra.SeatMatch\"]\n[Board \"{board}\"]\n[Room \"{room}\"]\n[HomeTeam \"A\"]\n[VisitTeam \"B\"]\n"
            + $"[Dealer \"N\"]\n[Vulnerable \"None\"]\n[Deal \"N:AKQJ.AKQ.AKQ.AKQ T987.JT9.JT9.JT9 6543.876.876.876 2.5432.5432.5432\"]\n"
            + $"[Declarer \"{declarer}\"]\n[Contract \"{contract}\"]\n[Result \"{result}\"]\n[Score \"{score}\"]\n[Auction \"N\"]\nPass\n\n";

        [Fact]
        public void Scores_both_rooms_from_the_home_teams_side_and_counts_a_void_board()
        {
            string pbn = "% PBN 2.1\n"
                + Record(1, "Open", "4S", "N", "10", "NS 420")     // home NS makes 4S
                + Record(1, "Closed", "4S", "N", "9", "NS -50")    // away NS goes down: home +470 -> 10 IMPs
                + Record(2, "Open", "3N", "E", "9", "NS -400")     // home NS defends 3N
                + Record(2, "Closed", "2N", "E", "8", "NS -120")   // home sits EW in Closed and plays 2N: -400+120 -> -280 -> 7 to away
                + Record(3, "Open", "1N", "N", "7", "NS 90");      // Closed room missing: void

            var boards = MatchPbnScorer.Read(pbn);
            Assert.Equal(new[] { 1, 2, 3 }, boards.Select(b => b.Board));
            Assert.Equal(10, boards[0].HomeImps);
            Assert.Equal(-7, boards[1].HomeImps);
            Assert.Null(boards[2].HomeImps);
            Assert.Equal("4S", boards[0].Open!.Contract);
            Assert.Equal(10, boards[0].Open!.Tricks);

            var t = MatchPbnScorer.Totals(boards);
            Assert.Equal(10, t.HomeImps);
            Assert.Equal(7, t.AwayImps);
            Assert.Equal(2, t.Played);
            Assert.Equal(1, t.Void);
            // Home: Open NS +420, Closed EW +50 (NS -50), Closed EW +120 (NS -120). Away: Open EW +400.
            Assert.Equal(590, t.HomePoints);
            Assert.Equal(400, t.AwayPoints);
        }

        [Theory]
        [InlineData("NS 420", 420)]
        [InlineData("NS -50", -50)]
        [InlineData("EW 100", -100)]
        [InlineData("NS 0", 0)]
        [InlineData("", null)]
        public void Reads_the_score_tag(string tag, int? expected) => Assert.Equal(expected, MatchPbnScorer.ParseScore(tag));
    }

    public class TeamRankingTests
    {
        private static TeamResult R(string h, string a, int hi, int ai, int hp = 0, int ap = 0) => new(h, a, hi, ai, hp, ap, 16);

        [Fact]
        public void Ranks_by_VP_and_puts_a_team_without_a_result_last()
        {
            var rows = TeamRanking.Rank(new[] { "A", "B", "C", "D", "E" }, new[] { R("A", "B", 10, 40), R("C", "D", 25, 20) });
            Assert.Equal(new[] { "B", "C", "D", "A", "E" }, rows.Select(r => r.Team));
            Assert.Equal(5, rows[4].Rank);
            Assert.Equal(0, rows[4].Played);
            Assert.All(rows, r => Assert.False(r.TieUnresolved));
        }

        [Fact]
        public void Two_teams_level_on_VP_go_by_IMP_quotient_first()
        {
            // A and B both win by 20 (same VP); A's quotient 30/10 beats B's 50/30.
            var rows = TeamRanking.Rank(new[] { "B", "A", "C", "D" }, new[] { R("A", "C", 30, 10), R("B", "D", 50, 30) });
            Assert.Equal(new[] { "A", "B", "D", "C" }, rows.Select(r => r.Team));
            Assert.Equal(3.0, rows[0].ImpQuotient);
        }

        [Fact]
        public void Two_teams_level_on_VP_and_quotient_go_by_their_own_match()
        {
            // A beat B 25-15, then lost 15-25 to C; B beat D 25-15... built so A and B are level on VP
            // and on IMP quotient (40/40 each), with A ahead in their own match.
            var rows = TeamRanking.Rank(new[] { "B", "A", "C", "D" }, new[]
            {
                R("A", "B", 25, 15), R("C", "A", 25, 15),
                R("B", "D", 25, 15), R("C", "D", 15, 15), // C and D only fill the table
            });
            var a = rows.First(r => r.Team == "A");
            var b = rows.First(r => r.Team == "B");
            Assert.Equal(a.Vp, b.Vp);
            Assert.Equal(a.ImpQuotient, b.ImpQuotient);
            Assert.True(a.Rank < b.Rank);
        }

        [Fact]
        public void Three_teams_level_in_a_cycle_go_by_net_points_among_them()
        {
            // A beat B, B beat C, C beat A, each by 10 IMPs: level on VP, quotient (30/30), no "beat both",
            // net IMPs among them 0 each. Net total points among them: A +500, C 0, B -500.
            var rows = TeamRanking.Rank(new[] { "B", "C", "A" }, new[]
            {
                R("A", "B", 20, 10, 900, 300),
                R("A", "C", 10, 20, 400, 500),
                R("B", "C", 20, 10, 500, 400),
            });
            Assert.Equal(new[] { "A", "C", "B" }, rows.Select(r => r.Team));
            Assert.All(rows, r => Assert.False(r.TieUnresolved));
        }

        [Fact]
        public void Level_after_every_criterion_is_flagged_for_a_play_off()
        {
            // A and B never met and have identical records.
            var rows = TeamRanking.Rank(new[] { "A", "B", "C", "D" }, new[] { R("A", "C", 20, 10, 500, 300), R("B", "D", 20, 10, 500, 300) });
            Assert.True(rows[0].TieUnresolved);
            Assert.True(rows[1].TieUnresolved);
            Assert.Equal(new[] { "A", "B" }, rows.Take(2).Select(r => r.Team));   // order of entry
        }

        [Fact]
        public void Equal_quotients_in_different_terms_do_not_separate_two_teams()
        {
            // A and B each win by 8 and by 2 (same VPs) and each total 20 won, 10 lost, from different scores.
            var rows = TeamRanking.Rank(new[] { "B", "A", "C", "D", "E", "F" }, new[]
            {
                R("A", "C", 12, 4), R("A", "D", 8, 6),     // A: +8, +2; won 20, lost 10
                R("B", "E", 18, 10), R("B", "F", 2, 0),    // B: +8, +2; won 20, lost 10
            });
            // Same VP and same quotient (20/10 each), never met: still level after everything.
            Assert.True(rows.First(r => r.Team == "A").TieUnresolved);
            Assert.True(rows.First(r => r.Team == "B").TieUnresolved);
        }

        [Fact]
        public void Nothing_lost_ranks_above_any_finite_quotient()
        {
            // Both win by 2 (same VP); B lost no IMPs at all.
            var rows = TeamRanking.Rank(new[] { "A", "B", "C", "D" }, new[] { R("A", "C", 4, 2), R("B", "D", 2, 0) });
            Assert.Equal(new[] { "B", "A" }, rows.Take(2).Select(r => r.Team));
            Assert.Null(rows[0].ImpQuotient);
        }
    }
}

namespace Abra.MatchControl.Tests
{
    public class UploadedMatchTests
    {
        // Two deals of a "round", as SeatMatch --write-boards wrote them before 2026-12-01 (board = deal number, dealer first).
        private const string D1 = "N:AKQJ.AKQ.AKQ.AKQ T987.JT9.JT9.JT9 6543.876.876.876 2.5432.5432.5432";
        private const string D2 = "E:AKQJ2.AKQ.AKQ.AK T987.JT9.JT9.JT9 6543.876.876.876 .5432.5432.Q5432";
        private static readonly string Round =
            $"[Event \"Brill boards\"]\n[Board \"5001\"]\n[Dealer \"N\"]\n[Vulnerable \"None\"]\n[Deal \"{D1}\"]\n\n"
          + $"[Event \"Brill boards\"]\n[Board \"5002\"]\n[Dealer \"E\"]\n[Vulnerable \"EW\"]\n[Deal \"{D2}\"]\n\n";

        private static string Rec(int board, string room, string deal, string vul, string contract, string declarer, int result,
                                  string home = "Alpha", string visit = "Beta", string? score = null) =>
            $"[Event \"Club match\"]\n[Board \"{board}\"]\n[Room \"{room}\"]\n[HomeTeam \"{home}\"]\n[VisitTeam \"{visit}\"]\n"
          + $"[Vulnerable \"{vul}\"]\n[Deal \"{deal}\"]\n[Declarer \"{declarer}\"]\n[Contract \"{contract}\"]\n[Result \"{result}\"]\n"
          + (score != null ? $"[Score \"{score}\"]\n" : "") + "\n";

        [Fact]
        public void Reads_a_renumbered_file_from_another_program_and_scores_it_from_the_pairings_home_side()
        {
            // The file is Beta v Alpha (reversed), numbers its boards 1 and 2, writes D1 from West, and has no [Score].
            string d1FromWest = "W:2.5432.5432.5432 AKQJ.AKQ.AKQ.AKQ T987.JT9.JT9.JT9 6543.876.876.876";
            string upload =
                Rec(1, "Open", d1FromWest, "None", "4S", "N", 10, "Beta", "Alpha")     // Beta NS: +420 for Beta
              + Rec(1, "Closed", d1FromWest, "None", "4S", "N", 9, "Beta", "Alpha")    // Alpha NS: -50 for Alpha
              + Rec(2, "Open", D2, "EW", "3NX", "E", 7, "Beta", "Alpha")               // Beta NS defends 3NX vul, -2: +500 NS
              + Rec(2, "Closed", D2, "EW", "3N", "E", 9, "Beta", "Alpha");             // Alpha NS, EW make 3N vul: -600 NS

            var check = UploadedMatch.Check(upload, Round, "Alpha", "Beta");
            Assert.Null(check.Refused);
            Assert.Contains(check.Notes, n => n.Contains("read from Alpha's side"));
            var boards = check.Boards!;
            Assert.Equal(new[] { 5001, 5002 }, boards.Select(b => b.Board));   // the round's numbering
            // Alpha is home: Alpha's Open room is the file's Closed (Alpha NS).
            Assert.Equal(-50, boards[0].Open!.NsScore);
            Assert.Equal(-10, boards[0].HomeImps);   // -50 vs +420 -> -470
            // Board 2: Alpha NS -600 in its Open room; Beta NS +500 in Alpha's Closed room (Alpha EW -500).
            Assert.Equal(-600, boards[1].Open!.NsScore);
            Assert.Equal(500, boards[1].Closed!.NsScore);
            Assert.Equal(-15, boards[1].HomeImps);   // -1100
        }

        [Fact]
        public void Reads_round_deals_numbered_from_1_with_their_deal_numbers_on_percent_lines()
        {
            // --write-boards since 2026-12-01: boards 1..n, the dealer of that number, "% BoardNumber <deal>" in the record.
            string round =
                $"[Event \"Brill boards\"]\n[Board \"1\"]\n% BoardNumber 5001\n[Dealer \"N\"]\n[Vulnerable \"None\"]\n[Deal \"{D1}\"]\n\n"
              + $"[Event \"Brill boards\"]\n[Board \"2\"]\n% BoardNumber 5002\n[Dealer \"E\"]\n[Vulnerable \"NS\"]\n[Deal \"{D2}\"]\n\n";
            string upload =
                Rec(1, "Open", D1, "None", "4S", "N", 10, score: "NS 420") + Rec(1, "Closed", D1, "None", "4S", "N", 10, score: "NS 420")
              + Rec(2, "Open", D2, "NS", "3N", "E", 9, score: "NS -400") + Rec(2, "Closed", D2, "NS", "3N", "E", 9, score: "NS -400");

            var check = UploadedMatch.Check(upload, round, "Alpha", "Beta");
            Assert.Null(check.Refused);
            Assert.Equal(new[] { 1, 2 }, check.Boards!.Select(b => b.Board));
            Assert.Equal(new[] { "N", "E" }, check.Boards!.Select(b => b.Dealer));
            Assert.Equal(new[] { "None", "NS" }, check.Boards!.Select(b => b.Vulnerable));
        }

        [Fact]
        public void Warns_but_accepts_a_board_played_with_another_dealer_or_vulnerability()
        {
            // The round's cards, but board 5001 played as dealer E / NS vulnerable (round: N / None). Board 5002
            // keeps EW, only written in lower case: the same vulnerability, so no warning for it.
            string upload =
                Rec(1, "Open", D1, "NS", "4S", "N", 10, score: "NS 620").Replace("[Vulnerable", "[Dealer \"E\"]\n[Vulnerable")
              + Rec(1, "Closed", D1, "NS", "4S", "N", 10, score: "NS 620").Replace("[Vulnerable", "[Dealer \"E\"]\n[Vulnerable")
              + Rec(2, "Open", D2, "ew", "3N", "E", 9, score: "NS -600") + Rec(2, "Closed", D2, "ew", "3N", "E", 9, score: "NS -600");

            var check = UploadedMatch.Check(upload, Round, "Alpha", "Beta");
            Assert.Null(check.Refused);
            Assert.Equal(2, MatchPbnScorer.Totals(check.Boards!).Played);
            var warning = Assert.Single(check.Notes, n => n.StartsWith("Warning:"));
            Assert.Contains("1 board(s)", warning);
            Assert.Contains("5001 (dealer E, not N; vulnerable NS, not None)", warning);
            Assert.DoesNotContain("5002", warning);
        }

        [Fact]
        public void No_warning_when_the_file_has_the_rounds_conditions_or_leaves_them_out()
        {
            string upload = Rec(1, "Open", D1, "None", "4S", "N", 10, score: "NS 420") + Rec(1, "Closed", D1, "None", "4S", "N", 10, score: "NS 420")
                          + Rec(2, "Open", D2, "", "3N", "E", 9, score: "NS -600") + Rec(2, "Closed", D2, "", "3N", "E", 9, score: "NS -600");
            Assert.DoesNotContain(UploadedMatch.Check(upload, Round, "Alpha", "Beta").Notes, n => n.StartsWith("Warning:"));
        }

        [Fact]
        public void Refuses_a_deal_that_is_not_the_rounds()
        {
            string other = "N:AKQJ.AKQ.AKQ.AKT T987.JT9.JT9.J98 6543.876.876.765 2.5432.5432.Q432";
            string upload = Rec(1, "Open", other, "None", "1N", "N", 7, score: "NS 90") + Rec(1, "Closed", other, "None", "1N", "N", 7, score: "NS 90");
            var check = UploadedMatch.Check(upload, Round, "Alpha", "Beta");
            Assert.NotNull(check.Refused);
            Assert.Contains("not on this round's deals", check.Refused);
        }

        [Fact]
        public void Refuses_a_record_with_no_room_and_a_file_of_another_match()
        {
            string noRoom = Rec(1, "Open", D1, "None", "1N", "N", 7, score: "NS 90").Replace("[Room \"Open\"]\n", "");
            Assert.Contains("name no room", UploadedMatch.Check(noRoom, Round, "Alpha", "Beta").Refused);

            string wrong = Rec(1, "Open", D1, "None", "1N", "N", 7, "Gamma", "Beta", "NS 90");
            Assert.Contains("this match is Alpha v Beta", UploadedMatch.Check(wrong, Round, "Alpha", "Beta").Refused);
        }

        [Fact]
        public void A_board_missing_from_the_file_is_void()
        {
            string upload = Rec(1, "Open", D1, "None", "4S", "N", 10, score: "NS 420") + Rec(1, "Closed", D1, "None", "4S", "N", 10, score: "NS 420");
            var check = UploadedMatch.Check(upload, Round, "Alpha", "Beta");
            Assert.Null(check.Refused);
            var t = MatchPbnScorer.Totals(check.Boards!);
            Assert.Equal(1, t.Played);
            Assert.Equal(1, t.Void);
            Assert.Contains(check.Notes, n => n.Contains("void"));
        }

        [Theory]
        [InlineData("4S", "N", 10, "None", 420)]
        [InlineData("4S", "S", 9, "NS", -100)]
        [InlineData("3NX", "E", 7, "EW", 500)]
        [InlineData("6HXX", "W", 12, "None", -1620)]
        [InlineData("Pass", null, null, "All", 0)]
        public void Computes_the_score_when_the_file_has_none(string contract, string? declarer, int? tricks, string vul, int expected)
            => Assert.Equal(expected, MatchPbnScorer.ComputeNsScore(contract, declarer, tricks, vul));

        [Fact]
        public void A_deal_is_the_same_key_however_it_is_written()
        {
            string fromWest = "W:2.5432.5432.5432 AKQJ.AKQ.AKQ.AKQ T987.JT9.JT9.JT9 6543.876.876.876";
            string shuffled = "N:JQKA.QKA.AKQ.AKQ T987.JT9.JT9.JT9 6543.876.876.876 2.5432.5432.5432";
            Assert.Equal(MatchPbnScorer.DealKey(D1), MatchPbnScorer.DealKey(fromWest));
            Assert.Equal(MatchPbnScorer.DealKey(D1), MatchPbnScorer.DealKey(shuffled));
        }
    }
}
