using Xunit;

namespace Abra.LiveHost.Tests
{
    /// <summary>
    /// A request for one table against a field: the uploaded PBN is the field, read line by line (the host never parses
    /// a deal), refused when there is nothing to score against or it was played from a given auction, and taken with a
    /// warning when it lacks the tags files from before 2026-12-25 lack.
    /// </summary>
    public sealed class FieldRequestTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-field").FullName;

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        private static string Record(string board, string deal, string south, string? contract, string? result, string extra = "") =>
            $"[Event \"Daily IMP\"]\n[Board \"{board}\"]\n[South \"{south}\"]\n[Deal \"{deal}\"]\n{extra}"
            + (contract != null ? $"[Contract \"{contract}\"]\n" : "") + (result != null ? $"[Result \"{result}\"]\n" : "") + "\n";

        private const string D1 = "N:JT7.753.K952.AQT AQ2.KQ6.A87.9532 K643.J842.43.J86 985.AT9.QJT6.K74";
        // Board 2 given from two seats, as one board's records in a daily's field file are.
        private const string D2e = "E:K5432.Q982.KQ9.8 QT98.J4.83.AJT97 7.763.7652.KQ642 AJ6.AKT5.AJT4.53";
        private const string D2n = "N:AJ6.AKT5.AJT4.53 K5432.Q982.KQ9.8 QT98.J4.83.AJT97 7.763.7652.KQ642";

        private static string Field(string extra = "") =>
            Record("1", D1, "A", "3NT", "8", extra) + Record("1", D1, "B", "Pass", null, extra)
          + Record("2", D2e, "A", "4S", "10", extra) + Record("2", D2n, "B", "4S", "9", extra) + Record("2", D2e, "C", null, null, extra);

        [Fact]
        public void The_same_deal_from_two_seats_is_one_board()
        {
            Assert.Equal(MatchRequests.DealFromNorth(D2n), MatchRequests.DealFromNorth(D2e));
            var s = MatchRequests.SummarizeField(Field());
            Assert.Equal(2, s.Boards);
            Assert.Equal(3, s.Entrants);
            Assert.Equal(2, s.Complete);
            Assert.Equal("cross-IMP", s.Method);
            Assert.Null(s.Error);
        }

        [Fact]
        public void Old_files_are_taken_with_warnings()
        {
            var s = MatchRequests.SummarizeField(Field());
            Assert.Equal(2, s.Warnings.Count);   // no [Scoring], no [PlayMode]
            var tagged = MatchRequests.SummarizeField(Field("[Scoring \"MP\"]\n[PlayMode \"full\"]\n[BiddingSystem \"BBOGib\"]\n"));
            Assert.Empty(tagged.Warnings);
            Assert.Equal("matchpoints", tagged.Method);
            Assert.Equal("BBOGib", tagged.BiddingSystem);
        }

        [Theory]
        [InlineData("declare_only")]
        [InlineData("defend_only")]
        public void A_field_from_a_given_auction_is_refused(string mode)
        {
            Assert.Contains("given auction", MatchRequests.SummarizeField(Field($"[PlayMode \"{mode}\"]\n")).Error);
        }

        [Fact]
        public void Boards_without_results_are_no_field()
        {
            string bare = $"[Board \"1\"]\n[Deal \"{D1}\"]\n\n";
            Assert.NotNull(MatchRequests.SummarizeField(bare).Error);
        }

        [Fact]
        public void A_field_request_plays_every_board_and_says_so_on_the_list()
        {
            var requests = new MatchRequests(_dir, _ => { });
            Assert.True(requests.SetEngines("[{\"name\":\"Brill\"},{\"name\":\"Robot\"}]"));
            var (r, error, status) = requests.Submit(new MatchRequests.Submission
            {
                Field = true, Home = "Brill", Away = "Robot", Boards = 1, Name = "Tester", Pbn = Field(), PbnName = "daily.pbn",
            }, "127.0.0.1");
            Assert.Null(error);
            Assert.Equal(200, status);
            Assert.True(r!.Field);
            Assert.Equal(2, r.Boards);              // the whole field, whatever was asked
            Assert.Equal("Daily IMP", r.FieldEvent);
            Assert.Null(r.FieldSystem);                 // the file has no [BiddingSystem]
            Assert.Contains("\"field\": true", requests.PublicJson(_ => false));
        }

        [Fact]
        public void South_plays_the_card_of_the_robots_around_it()
        {
            var requests = new MatchRequests(_dir, _ => { });
            requests.SetEngines("[{\"name\":\"Brill\",\"cards\":[\"Brill-21GF\",\"GIB-BBO\"],\"defaultCard\":\"Brill-21GF\"},"
                              + "{\"name\":\"Open\",\"cards\":[\"GIB-BBO\"],\"defaultCard\":\"GIB-BBO\"},"
                              + "{\"name\":\"Own\",\"cards\":[\"Own-21GF\"],\"defaultCard\":\"Own-21GF\"}]");
            MatchRequests.Submission Ask(string away) => new()
            {
                Field = true, Home = "Brill", HomeCard = "GIB-BBO", Away = away, Name = "Tester " + away, Pbn = Field(), PbnName = "daily.pbn",
            };
            var (_, refused, status) = requests.Submit(Ask("Own"), "10.0.0.1");
            Assert.Equal(400, status);
            Assert.Contains("does not play GIB-BBO", refused);
            var (r, error, _) = requests.Submit(Ask("Open"), "10.0.0.2");
            Assert.Null(error);
            Assert.Null(r!.AwayCard);              // GIB-BBO is Open's default
            Assert.Equal("GIB-BBO", r.HomeCard);
        }

        [Fact]
        public void A_field_request_without_a_file_is_refused()
        {
            var requests = new MatchRequests(_dir, _ => { });
            requests.SetEngines("[{\"name\":\"Brill\"},{\"name\":\"Robot\"}]");
            var (_, error, status) = requests.Submit(new MatchRequests.Submission { Field = true, Home = "Brill", Away = "Robot", Name = "Tester" }, "127.0.0.1");
            Assert.Equal(400, status);
            Assert.Contains("field's PBN", error);
        }
    }
}
