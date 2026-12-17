using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The team names a tournament match sends BridgeRez: the tournament's, so a robot entered on several cards
    /// is a different team on each. SeatMatch named MortyAI on its Precision card and on its default card both
    /// "MortyAI", and BridgeRez refused the second match of the round (422, Monty Round Robin, 2026-12-12).
    /// </summary>
    public class BridgerezTeamNamesTests
    {
        [Fact]
        public void RecordedNamesWin()
        {
            var job = new MatchJob
            {
                Title = "Monty Round Robin - round 1: A v B",
                TournamentHomeName = "MortyAINovel",
                TournamentAwayName = "MortyAI (MortyAI-Precision)",
            };
            Assert.Equal(("MortyAINovel", "MortyAI (MortyAI-Precision)"), MatchRunner.TournamentTeamNames(job));
        }

        [Fact]
        public void JobQueuedBeforeTheNamesReadsTheTitle()
        {
            var job = new MatchJob { Title = "Monty Round Robin - round 1: MortyAINovel (MortyAI-Acol) v MortyAI (MortyAI-Sayc)" };
            Assert.Equal(("MortyAINovel (MortyAI-Acol)", "MortyAI (MortyAI-Sayc)"), MatchRunner.TournamentTeamNames(job));
        }

        [Fact]
        public void KnockoutTitleReadsToo()
        {
            var job = new MatchJob { Title = "2026 Brill Cup - Semifinal: BBA (BBA-Sayc) v Lia" };
            Assert.Equal(("BBA (BBA-Sayc)", "Lia"), MatchRunner.TournamentTeamNames(job));
        }

        [Fact]
        public void TitleWithoutTeamsGivesNone()
        {
            Assert.Equal(((string?)null, (string?)null), MatchRunner.TournamentTeamNames(new MatchJob { Title = "BBA v Lia" }));
            Assert.Equal(((string?)null, (string?)null), MatchRunner.TournamentTeamNames(new MatchJob { Title = null }));
        }
    }
}
