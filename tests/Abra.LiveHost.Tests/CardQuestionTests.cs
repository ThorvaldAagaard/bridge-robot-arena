using Abra.LiveHost;
using Xunit;

namespace Abra.LiveHost.Tests
{
    /// <summary>A visitor whose robot does not know the other's card chooses what it is told, and the operator gets the choice.</summary>
    public sealed class CardQuestionTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-ask-").FullName;
        public void Dispose() => Directory.Delete(_dir, true);

        private const string Engines = "[{\"name\":\"Knows\",\"cards\":[\"GIB-BBO\"],\"defaultCard\":\"GIB-BBO\",\"readsSystems\":[\"GIB-BBO\",\"New\"],"
            + "\"reads\":{\"New\":{\"New\":{\"quality\":\"exact\",\"told\":\"New\",\"asks\":false}}}},"
            + "{\"name\":\"New\",\"cards\":[\"New\"],\"defaultCard\":\"New\",\"readsSystems\":[\"SAYC\",\"21GF\"],"
            + "\"reads\":{\"Knows\":{\"GIB-BBO\":{\"quality\":\"none\",\"asks\":true,\"suggest\":\"21GF\"}}}}]";

        private (MatchRequest? Request, string? Error, int Status) Ask(string? homeReads, string? awayReads)
        {
            var requests = new MatchRequests(_dir, _ => { });
            Assert.True(requests.SetEngines(Engines));
            return requests.Submit(new MatchRequests.Submission { Home = "Knows", Away = "New", Boards = 8, Name = "Tester", HomeReads = homeReads, AwayReads = awayReads }, "127.0.0.1");
        }

        [Theory]
        [InlineData("21gf", "21GF")]
        [InlineData("-", "-")]
        public void The_choice_is_kept_where_it_was_asked_for(string typed, string kept)
        {
            var (r, error, _) = Ask("SAYC", typed);
            Assert.Null(error);
            Assert.Equal((null, kept), (r!.HomeReads, r.AwayReads));   // the home robot knows the card, so nothing is asked about it
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("GIB-BBO")]   // not on its list: its server would refuse it
        public void A_request_without_a_usable_choice_is_refused_and_says_why(string? typed)
        {
            var (_, error, status) = Ask(null, typed);
            Assert.Equal(400, status);
            Assert.Contains("New", error);
        }
    }
}
