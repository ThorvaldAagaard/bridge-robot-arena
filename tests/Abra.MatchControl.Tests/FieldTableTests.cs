using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// A table against a field (MatchJob.EntrantSeat): SeatMatch's FIELD lines, which Match Control keeps as the
    /// table's running and final result -- a field table scores no IMPs, so without them it would count as failed.
    /// </summary>
    public class FieldTableTests
    {
        [Fact]
        public void Reads_the_running_field_line_without_the_board()
        {
            var f = MatchRunner.ParseField("  FIELD +3.10 IMPs against the field over 3 of 8 boards so far (board 3: +1.25 IMPs)");
            Assert.Equal(("+3.10 IMPs against the field over 3 of 8 boards so far", false), f);
        }

        [Fact]
        public void Reads_the_final_field_line()
        {
            var f = MatchRunner.ParseField("  FIELD RESULT +12.40 IMPs against the field, 5th of 37");
            Assert.Equal(("+12.40 IMPs against the field, 5th of 37", true), f);
        }

        [Theory]
        [InlineData("  RESULT  N/S +420 across 8 boards, OpenBridge at S  -- a field table: score it against the rest of the field, not against Brill.")]
        [InlineData("  Field: Daily IMP 2026-12-24 -- 37 entrants at South, 36 with every board; scored cross-IMP")]
        [InlineData("  LIVE 12 - 5 over 9 of 16 boards, 1 void")]
        public void Other_lines_are_no_field_result(string line) => Assert.Null(MatchRunner.ParseField(line));

        [Fact]
        public void A_field_table_is_never_posted_on_Discord()
        {
            var job = new MatchJob { Home = "Brill", Away = "OpenBridge", EntrantSeat = "S", State = MatchState.Running, Stream = true, Requested = true };
            Assert.Null(DiscordPosts.Due(job, [], "http://live/", DateTime.UtcNow));
            job.EntrantSeat = null;
            Assert.Equal("start", DiscordPosts.Due(job, [], "http://live/", DateTime.UtcNow));
        }

        [Fact]
        public void The_mails_name_the_cards()
        {
            Assert.Equal("Brill GIB-BBO, BEN its default card", RequestMailer.CardsText("Brill", "GIB-BBO", "BEN", null, field: false));
            Assert.Equal("all four seats play GIB-BBO", RequestMailer.CardsText("Brill", "GIB-BBO", "OpenBridge", null, field: true));
            Assert.Equal("all four seats play Brill's default card", RequestMailer.CardsText("Brill", null, "OpenBridge", null, field: true));
        }

        [Fact]
        public void The_final_line_is_the_result_with_the_boards_played()
        {
            var r = new MatchRunner.ParsedResult();
            r.Read("  FIELD +3.10 IMPs against the field over 3 of 8 boards so far (board 3: +1.25 IMPs)");
            Assert.Null(r.Field);
            r.Read("  FIELD RESULT +5.00 IMPs against the field over 7 of 8 boards -- not finished: a table is placed only when it plays every board");
            Assert.StartsWith("+5.00 IMPs against the field over 7 of 8 boards", r.Field);
            Assert.Equal(7, r.FieldPlayed);
            Assert.Equal(8, r.FieldBoards);
            Assert.Null(r.HomeImps);
        }
    }
}
