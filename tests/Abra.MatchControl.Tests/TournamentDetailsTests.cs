namespace Abra.MatchControl.Tests
{
    /// <summary>What a match is told about the tournament it is part of.</summary>
    public class TournamentDetailsTests
    {
        private static (MatchJob Job, string? Error) Read(bool token, params (string Name, string Value)[] fields)
        {
            var job = new MatchJob { Home = "BEN", Away = "Lia" };
            return (job, TournamentDetails.Read(n => fields.FirstOrDefault(f => f.Name == n).Value, job, token));
        }

        [Fact]
        public void A_match_of_its_own_is_left_as_it_was()
        {
            var (job, error) = Read(false);
            Assert.Null(error);
            Assert.Null(TournamentDetails.Title(job));
            Assert.Empty(MatchRunner.TournamentArguments(job));
        }

        [Fact]
        public void Everything_reaches_the_match()
        {
            var (job, error) = Read(true, ("tournament", "Winter Cup"), ("round", "3"), ("stage", "Semi-final"), ("homeTeam", "Blue"),
                ("homeCarry", "12,5"), ("bridgerezEvent", "robots-my-cup"), ("lastMatch", "on"), ("tournamentUrl", "https://site.example/#t=1"));
            Assert.Null(error);
            Assert.Equal("https://site.example/#t=1", MatchRunner.TournamentLink(job, null)?.Url);
            Assert.Equal("Winter Cup, Semi-final, round 3: Blue v Lia", TournamentDetails.Title(job));
            Assert.Equal(new[] { "--tournament", "Winter Cup", "--round", "3", "--stage", "semifinal", "--carry-over", "12.5:0" }, MatchRunner.TournamentArguments(job));
            Assert.Equal(("robots-my-cup", true), (job.BridgerezEvent, job.LastMatch));
            (job.HomeImps, job.AwayImps) = (10, 4);
            Assert.Equal("22.5 - 4", TournamentDetails.Score(job));
        }

        [Theory]
        [InlineData("round", "0")]
        [InlineData("round", "x")]
        [InlineData("tournament", "A \"cup\"")]
        [InlineData("homeCarry", "-3")]
        [InlineData("tournamentUrl", "javascript:alert(1)")]
        [InlineData("homeTeam", "lia")]                  // the other team's name
        [InlineData("bridgerezEvent", "a/../b")]
        [InlineData("lastMatch", "on")]                  // of no event
        public void What_cannot_be_used_is_refused(string name, string value) => Assert.NotNull(Read(true, (name, value)).Error);

        [Fact]
        public void Nothing_goes_to_BridgeRez_without_a_token() => Assert.Contains("BRIDGEREZ_TOKEN", Read(false, ("bridgerezEvent", "robots-my-cup")).Error);

        [Theory]
        [InlineData("  RESULT  BEN 22.5 - 4 Lia   (BEN by 18.5)   over 8 of 8 boards, carry-over 12.5-0 included", 12.5, 10, 4)]
        [InlineData("  RESULT  BEN 10 - 4 Lia   (BEN by 6)   over 8 of 8 boards", 0, 10, 4)]
        public void The_result_is_the_boards_own(string line, double carry, int home, int away)
        {
            var r = new MatchRunner.ParsedResult((decimal)carry);
            r.Read(line);
            r.Read("  BridgeRez: 17 request(s) taken, 0 not, 8 complete board(s) on the page. Log: /data/x.log");
            Assert.Equal((home, away, 8), (r.HomeImps, r.AwayImps, r.Played));
            Assert.Equal("17 request(s) taken, 0 not, 8 complete board(s) on the page", r.Bridgerez);
        }
    }
}
