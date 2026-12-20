using System.Net;
using Abra.MatchControl;
using Microsoft.Extensions.Logging.Abstractions;

namespace Abra.MatchControl.Tests
{
    /// <summary>The download from BBO's Vugraph archive, when BBO cannot be had at once (PlayedMatches.FetchAsync).</summary>
    public class BboFetchTests
    {
        /// <summary>Answers with a status; 0 = the name is not found, -1 = no answer in time. The last one is repeated.</summary>
        private sealed class Bbo(params int[] answers) : HttpMessageHandler
        {
            public int Asked;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => answers[Math.Min(Asked++, answers.Length - 1)] switch
                {
                    0 => throw new HttpRequestException("Name or service not known"),
                    -1 => throw new TaskCanceledException(),
                    var status => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("a match") }),
                };
        }

        private static Task<byte[]> Fetch(Bbo bbo)
            => PlayedMatches.FetchAsync(new HttpClient(bbo), "https://bbo.example/", NullLogger.Instance, default, [TimeSpan.Zero, TimeSpan.Zero]);

        [Theory]
        [InlineData(1, 200)]
        [InlineData(2, 0, 200)]
        [InlineData(3, 0, 503, 200)]
        public async Task A_short_failure_is_tried_again(int asked, params int[] answers)
        {
            var bbo = new Bbo(answers);
            Assert.Equal("a match"u8.ToArray(), await Fetch(bbo));
            Assert.Equal(asked, bbo.Asked);
        }

        [Theory]
        [InlineData(0, 3, "ABRA cannot reach BBO. Is it connected to the internet? Try again in a minute.")]
        [InlineData(503, 3, "BBO answered HTTP 503.")]
        [InlineData(404, 1, "BBO answered HTTP 404.")]
        [InlineData(-1, 1, "BBO does not answer. Try again in a minute.")]
        public async Task It_gives_up_and_says_why(int answer, int asked, string message)
        {
            var bbo = new Bbo(answer);
            Assert.Equal(message, (await Assert.ThrowsAsync<FormatException>(() => Fetch(bbo))).Message);
            Assert.Equal(asked, bbo.Asked);
        }
    }
}
