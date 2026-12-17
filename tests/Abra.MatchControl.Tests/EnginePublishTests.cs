using System.Net;
using Abra.MatchControl;
using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The engine list goes to the live host at start-up and then only when it changed (2026-12-14).
    /// </summary>
    public class EnginePublishTests
    {
        private static readonly List<EngineDef> Two =
        [
            new EngineDef { Name = "Rusty", Kind = "seatapi", System = "Rusty", Url = "https://rusty.example/" },
            new EngineDef { Name = "CardBot", Kind = "seatapi", System = "BEN-21GF", Url = "http://cardbot:8085" },
        ];

        [Fact]
        public async Task An_unchanged_list_is_posted_once()
        {
            var handler = new CountingHandler(HttpStatusCode.NoContent);
            var requests = new LiveHostRequests(new Factory(handler), new MatchRunnerOptions { PublishUrl = "http://livehost:8098" });
            var cards = new EngineCards();

            await requests.PublishEnginesAsync(Two, cards);
            await requests.PublishEnginesAsync(Two, cards);
            await requests.PublishEnginesAsync(Two.ToList(), cards);
            Assert.Equal(1, handler.Calls);

            await requests.PublishEnginesAsync(Two.Take(1), cards);   // an engine removed: sent
            Assert.Equal(2, handler.Calls);
        }

        [Fact]
        public async Task A_failed_post_is_sent_again_next_time()
        {
            var handler = new CountingHandler(HttpStatusCode.BadGateway);
            var requests = new LiveHostRequests(new Factory(handler), new MatchRunnerOptions { PublishUrl = "http://livehost:8098" });
            var cards = new EngineCards();

            await Assert.ThrowsAsync<HttpRequestException>(() => requests.PublishEnginesAsync(Two, cards));
            handler.Status = HttpStatusCode.NoContent;
            await requests.PublishEnginesAsync(Two, cards);
            await requests.PublishEnginesAsync(Two, cards);
            Assert.Equal(2, handler.Calls);
        }

        private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
        }

        private sealed class CountingHandler(HttpStatusCode status) : HttpMessageHandler
        {
            public HttpStatusCode Status = status;
            public int Calls;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult(new HttpResponseMessage(Status));
            }
        }
    }
}
