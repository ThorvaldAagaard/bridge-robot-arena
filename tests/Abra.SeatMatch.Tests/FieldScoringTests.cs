using Abra.Pbn;

namespace Abra.SeatMatch.Tests
{
    /// <summary>
    /// One table scored against a field (FieldScoring, SeatMatch --field-scoring). The field is two boards and three
    /// entrants, one of whom (C) missed a board and so is no part of the comparison pool; every figure below is
    /// worked out by hand from the WBF IMP scale.
    /// </summary>
    public class FieldScoringTests
    {
        private const string Deal1 = "N:JT7.753.K952.AQT AQ2.KQ6.A87.9532 K643.J842.43.J86 985.AT9.QJT6.K74";
        private const string Deal2 = "N:AQ2.KQ6.A87.9532 K643.J842.43.J86 985.AT9.QJT6.K74 JT7.753.K952.AQT";

        private static string Record(string board, string dealer, string vul, string deal, string south, string? contract, string? declarer, string? result,
                                     string scoring = "IMP", string? playMode = null)
            => $"[Event \"Test field\"]\n[Board \"{board}\"]\n[West \"Robot\"]\n[North \"Robot\"]\n[East \"Robot\"]\n[South \"{south}\"]\n"
             + $"[Dealer \"{dealer}\"]\n[Vulnerable \"{vul}\"]\n[Deal \"{deal}\"]\n"
             + (scoring.Length > 0 ? $"[Scoring \"{scoring}\"]\n" : "")
             + (playMode != null ? $"[PlayMode \"{playMode}\"]\n" : "")
             + (declarer != null ? $"[Declarer \"{declarer}\"]\n" : "")
             + (contract != null ? $"[Contract \"{contract}\"]\n" : "")
             + (result != null ? $"[Result \"{result}\"]\n" : "")
             + "\n";

        /// <summary>Board 1 (nobody vulnerable): A +50, B -400, C -120. Board 2 (N/S vulnerable): A +620, B passed out; C has none.</summary>
        private static string Field(string scoring = "IMP", string? playMode = null) =>
            Record("1", "N", "None", Deal1, "A", "3NT", "E", "8", scoring, playMode)
          + Record("1", "N", "None", Deal1, "B", "3NT", "E", "9", scoring, playMode)
          + Record("1", "N", "None", Deal1, "C", "2NT", "E", "8", scoring, playMode)
          + Record("2", "E", "NS", Deal2, "A", "4S", "N", "10", scoring, playMode)
          + Record("2", "E", "NS", Deal2, "B", "Pass", null, null, scoring, playMode);

        private static string Key(string deal) => FieldScoring.DealKey(new SimplePbnParser().ParseDealString(deal)!);

        [Fact]
        public void Reads_the_field_and_its_comparison_pool()
        {
            var f = FieldScoring.Read(Field());
            Assert.Equal(FieldScoring.Imp, f.Method);
            Assert.True(f.MethodStated);
            Assert.Null(f.PlayMode);
            Assert.True(f.FullPlay);
            Assert.Equal("Test field", f.Event);
            Assert.Equal(2, f.Boards.Count);
            Assert.Equal(new[] { "A", "B", "C" }, f.Entrants);
            Assert.Equal(new[] { "A", "B" }, f.Complete);   // C missed board 2
            Assert.Equal(50, f.ScoreOf(Key(Deal1), "A"));
            Assert.Equal(-400, f.ScoreOf(Key(Deal1), "B"));
            Assert.Equal(620, f.ScoreOf(Key(Deal2), "A"));
            Assert.Equal(0, f.ScoreOf(Key(Deal2), "B"));    // passed out
            Assert.Null(f.ScoreOf(Key(Deal2), "C"));
        }

        [Fact]
        public void Cross_imps_a_table_board_by_board_and_places_it()
        {
            var table = new FieldScoring.FieldTable(FieldScoring.Read(Field()));
            // -120 against +50 (-170: -5) and -400 (+280: +7): the mean, +1.
            Assert.Equal(1.0, table.Board(Key(Deal1), -120));
            var running = table.Standing();
            Assert.False(running.Finished);
            Assert.Null(running.Rank);
            Assert.Equal("+1.00 IMPs against the field over 1 of 2 boards so far", running.Describe());

            // +620 against +620 (0) and 0 (+12): +6.
            Assert.Equal(6.0, table.Board(Key(Deal2), 620));
            var final = table.Standing();
            Assert.True(final.Finished);
            Assert.Equal(7.0, final.Figure);
            // A: 7.5 + 6 = 13.5; the table 7; B: -8.5 - 12 = -20.5.
            Assert.Equal(2, final.Rank);
            Assert.Equal(3, final.Of);
            Assert.Equal("+7.00 IMPs against the field, 2nd of 3", final.Describe(final: true));
        }

        [Fact]
        public void Lists_the_field_tables_of_a_board_best_first()
        {
            var table = new FieldScoring.FieldTable(FieldScoring.Read(Field()));
            var tables = table.Tables(Deal1, -120);
            // C missed board 2, so it is no part of the field; A (+50) before B (-400).
            Assert.Equal(new[] { "A", "B" }, tables.Select(t => t.Entrant));
            Assert.Equal(("3NT", "E", 8, 50, -5.0), (tables[0].Contract, tables[0].Declarer, tables[0].Tricks, tables[0].NsScore, tables[0].Versus));
            Assert.Equal(7.0, tables[1].Versus);
            Assert.Equal("Pass", table.Tables(Deal2, 620)[1].Contract);
            Assert.Empty(table.Tables("N:AKQJ.AKQ.AKQ.AKQ T987.JT9.JT9.JT9 6543.876.876.876 2.5432.5432.5432", 0));
        }

        [Fact]
        public void Matchpoints_a_table_as_a_percentage()
        {
            var table = new FieldScoring.FieldTable(FieldScoring.Read(Field(scoring: "MP")));
            Assert.Equal(50.0, table.Board(Key(Deal1), -120));   // beats B, loses to A: 2 of 4
            Assert.Equal(75.0, table.Board(Key(Deal2), 620));    // ties A, beats B: 3 of 4
            var s = table.Standing();
            Assert.Equal(62.5, s.Figure);
            Assert.Equal("62.5%", s.FigureText);
        }

        [Fact]
        public void A_table_that_misses_a_board_has_no_place()
        {
            var table = new FieldScoring.FieldTable(FieldScoring.Read(Field()));
            table.Board(Key(Deal1), -120);
            var s = table.Standing();
            Assert.Null(s.Rank);
            Assert.EndsWith("not finished: a table is placed only when it plays every board", s.Describe(final: true));
        }

        [Fact]
        public void A_field_played_from_a_given_auction_is_not_full_play()
        {
            Assert.False(FieldScoring.Read(Field(playMode: "declare_only")).FullPlay);
            Assert.False(FieldScoring.Read(Field(playMode: "defend_only")).FullPlay);
            Assert.True(FieldScoring.Read(Field(playMode: "full")).FullPlay);
        }

        [Fact]
        public void A_file_without_scoring_is_cross_imp_and_says_so()
        {
            var f = FieldScoring.Read(Field(scoring: ""));
            Assert.Equal(FieldScoring.Imp, f.Method);
            Assert.False(f.MethodStated);
        }

        [Fact]
        public void The_field_tag_is_labelled_by_the_side_that_gains()
        {
            var f = FieldScoring.Read(Field());
            Assert.Equal("[ScoreIMP \"NS 1.25\"]", Program.FieldTag(f, 1.25));
            Assert.Equal("[ScoreIMP \"EW 3.50\"]", Program.FieldTag(f, -3.5));
            Assert.Null(Program.FieldTag(f, null));
            Assert.Equal("[ScorePercentage \"NS 62.5\"]", Program.FieldTag(FieldScoring.Read(Field(scoring: "MP")), 62.5));
        }

        [Fact]
        public void Cross_imp_and_matchpoint_boards_follow_the_event()
        {
            Assert.Equal(new[] { 7.5, -8.5, 1.0 }, FieldScoring.CrossImpBoard(new[] { 50, -400, -120 }));
            Assert.Equal(new[] { 100.0, 0.0, 50.0 }, FieldScoring.CrossMpBoard(new[] { 50, -400, -120 }));
            Assert.Equal(new[] { 50.0 }, FieldScoring.CrossMpBoard(new[] { 420 }));
        }
    }
}
