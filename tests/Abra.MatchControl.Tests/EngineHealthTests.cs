using System.Net;
using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// EngineHealth and MatchRunner.DownEngines: a queued match waits while one of its engines' servers is down,
    /// instead of voiding every board (BBAZBridge v Meadowlark, 2026-11-30: HTTP 502 on all 8 boards).
    /// </summary>
    public class EngineHealthTests
    {
        private static readonly DateTime T0 = new(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);

        private static EngineDef Engine(string name, string url, string? closedUrl = null, bool check = true)
            => new() { Name = name, Url = url, ClosedUrl = closedUrl, HealthCheck = check };

        /// <summary>A server whose answers are a table: URL -> status, or an exception to throw.</summary>
        private static EngineHealth With(Dictionary<string, object> answers, List<string>? asked = null)
            => new((url, _) =>
            {
                asked?.Add(url);
                return answers[url] switch
                {
                    HttpStatusCode code => Task.FromResult(code),
                    Exception ex => Task.FromException<HttpStatusCode>(ex),
                    _ => throw new InvalidOperationException(url),
                };
            });

        [Theory]
        [InlineData(HttpStatusCode.BadGateway, true)]
        [InlineData(HttpStatusCode.ServiceUnavailable, true)]
        [InlineData(HttpStatusCode.GatewayTimeout, true)]
        [InlineData(HttpStatusCode.OK, false)]
        [InlineData(HttpStatusCode.NotFound, false)]              // no page at its root: still there
        [InlineData(HttpStatusCode.InternalServerError, false)]   // likewise; only the gateway codes mean "not running"
        [InlineData(HttpStatusCode.Unauthorized, false)]          // a token server (Tenace) answers GET / with 401
        public void Only_gateway_codes_mean_down(HttpStatusCode status, bool down)
            => Assert.Equal(down, EngineHealth.IsDown(status));

        [Fact]
        public void Every_url_of_an_engine_is_checked()
        {
            var urls = EngineHealth.UrlsOf(Engine("X", "https://a.example/seat, https://b.example/seat", "http://192.168.1.20:18662")).ToList();
            Assert.Equal(new[] { "https://a.example/seat", "https://b.example/seat", "http://192.168.1.20:18662" }, urls);
            Assert.Empty(EngineHealth.UrlsOf(Engine("Jack", "")));
        }

        [Fact]
        public async Task A_502_is_down_and_named()
        {
            var health = With(new() { ["https://brill.meadowlarkbridge.com"] = HttpStatusCode.BadGateway });
            var changed = await health.RefreshAsync(new[] { Engine("Meadowlark", "https://brill.meadowlarkbridge.com") }, T0, default);
            Assert.Equal("HTTP 502 from https://brill.meadowlarkbridge.com", health.Problem("Meadowlark"));
            Assert.Equal("Meadowlark", Assert.Single(changed).Engine);
        }

        [Fact]
        public async Task No_answer_is_down()
        {
            var health = With(new() { ["https://x.example"] = new HttpRequestException("Connection refused") });
            await health.RefreshAsync(new[] { Engine("X", "https://x.example") }, T0, default);
            Assert.Equal("no answer from https://x.example (Connection refused)", health.Problem("X"));
        }

        [Fact]
        public async Task A_result_is_kept_for_a_minute_and_coming_back_is_reported()
        {
            var answers = new Dictionary<string, object> { ["https://x.example"] = HttpStatusCode.BadGateway };
            var asked = new List<string>();
            var health = With(answers, asked);
            var x = new[] { Engine("X", "https://x.example") };

            await health.RefreshAsync(x, T0, default);
            answers["https://x.example"] = HttpStatusCode.OK;
            Assert.Empty(await health.RefreshAsync(x, T0.AddSeconds(30), default));   // cached: not asked again
            Assert.Single(asked);
            Assert.NotNull(health.Problem("X"));

            var back = await health.RefreshAsync(x, T0.AddSeconds(60), default);
            Assert.Null(Assert.Single(back).Problem);
            Assert.Null(health.Problem("X"));
            Assert.Empty(await health.RefreshAsync(x, T0.AddSeconds(120), default));  // up and still up: nothing to log
        }

        [Fact]
        public async Task An_engine_that_opts_out_is_never_asked()
        {
            var asked = new List<string>();
            var health = With(new(), asked);
            await health.RefreshAsync(new[] { Engine("X", "https://x.example", check: false) }, T0, default);
            Assert.Empty(asked);
            Assert.Null(health.Problem("X"));
        }

        [Fact]
        public void A_match_waits_for_its_down_engine_only()
        {
            var job = new MatchJob { Home = "BBAZBridge", Away = "Meadowlark" };
            string? Problem(string n) => n == "Meadowlark" ? "HTTP 502 from https://brill.meadowlarkbridge.com" : null;

            string? why = MatchRunner.DownEngines(job, Problem);
            Assert.NotNull(why);
            Assert.StartsWith("Meadowlark is down: HTTP 502", why);
            Assert.DoesNotContain("BBAZBridge", why);

            Assert.Null(MatchRunner.DownEngines(new MatchJob { Home = "BBA", Away = "WBridge5" }, Problem));
        }
    }
}
