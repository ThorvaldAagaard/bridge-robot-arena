using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>Which mail a requester is owed (RequestMailer.Due), with the start and result on Discord and without.</summary>
    public class RequestMailDueTests
    {
        private static string? Due(MatchState state, bool onDiscord, params string[] sent)
            => RequestMailer.Due(new MatchJob { State = state }, sent, onDiscord);

        [Fact]
        public void On_Discord_the_start_and_the_result_are_not_mailed()
        {
            Assert.Null(Due(MatchState.Running, true));
            Assert.Null(Due(MatchState.Finished, true));
            Assert.Null(Due(MatchState.Finished, true, "stopped"));
        }

        [Fact]
        public void A_stopped_match_is_still_mailed_once()
        {
            Assert.Equal("stopped", Due(MatchState.Failed, true));
            Assert.Null(Due(MatchState.Failed, true, "stopped"));
        }

        [Fact]
        public void A_requester_who_was_mailed_the_start_gets_the_result_by_mail()
        {
            Assert.Equal("finished", Due(MatchState.Finished, true, "started"));
            Assert.Null(Due(MatchState.Finished, true, "started", "finished"));
        }

        [Fact]
        public void Without_Discord_both_are_mailed()
        {
            Assert.Equal("started", Due(MatchState.Running, false));
            Assert.Equal("finished", Due(MatchState.Finished, false));
        }
    }
}
