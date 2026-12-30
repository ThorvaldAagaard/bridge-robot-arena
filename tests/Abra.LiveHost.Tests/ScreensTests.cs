using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Xunit;

namespace Abra.LiveHost.Tests
{
    /// <summary>Several matches live at once on one address (LiveHost.Screens.cs): each viewer watches the one it chose.</summary>
    public sealed class ScreensTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-live").FullName;
        private readonly int _port = FreePort();
        private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
        private LiveHost _host;

        public ScreensTests() => _host = Start();
        private LiveHost Start() => new(new LiveHostOptions { Port = _port, DataDir = _dir, LocalOnly = true });

        public void Dispose()
        {
            _host.Dispose();
            _http.Dispose();
            Directory.Delete(_dir, recursive: true);
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static string Match(string id, int homeImps, bool finished = false) => $$"""
            { "matchId": "{{id}}", "home": "{{id}}-home", "away": "{{id}}-away", "duplicate": true, "boardsTotal": 8, "homeImps": {{homeImps}}, "awayImps": 2,
              "finished": {{(finished ? "true" : "false")}}, "rooms": {}, "resultFile": {{(finished ? $$"""{ "name": "{{id}}.pbn", "text": "[Event \"{{id}}\"]" }""" : "null")}},
              "rows": [ { "board": "1", "open": { "handviewer": "https://example.org/{{id}}" } } ] }
            """;

        private string At(string path) => $"http://localhost:{_port}/{path}";
        private async Task<JsonObject> State(string? match = null)
            => (JsonObject)JsonNode.Parse(await _http.GetStringAsync(At("state" + (match == null ? "" : "?match=" + match))))!;
        private static string Shown(JsonObject state) => $"{state["matchId"]} {state["homeImps"]}";
        private static string Tabs(JsonObject state) => state["host"]!["screens"] is JsonArray a ? string.Join(" ", a.Select(s => $"{s!["id"]}:{s["mode"]}")) : "";
        private async Task<string?> Location(string path)
        {
            using var r = await _http.GetAsync(At(path));
            return r.Headers.Location?.OriginalString;
        }

        [Fact]
        public async Task Without_word_from_Match_Control_the_newest_match_has_the_page()
        {
            _host.Publish(Match("one", 1));
            _host.Publish(Match("two", 5));
            var state = await State();
            Assert.Equal(("two 5", ""), (Shown(state), Tabs(state)));
        }

        [Fact]
        public async Task A_match_taken_off_the_page_leaves_it_idle_until_the_next()
        {
            _host.Publish(Match("one", 1));
            using var other = await _http.PostAsync(At("publish-idle?left=two"), null);   // not the page's
            Assert.Equal("live", (await State())["host"]!["mode"]!.ToString());
            using var left = await _http.PostAsync(At("publish-idle?left=one"), null);
            _host.Publish(Match("one", 3));                                               // was still on its way
            Assert.Equal("idle", (await State())["host"]!["mode"]!.ToString());
            _host.Publish(Match("two", 5));
            var state = await State();
            Assert.Equal(("two 5", "live"), (Shown(state), state["host"]!["mode"]!.ToString()));
        }

        [Fact]
        public async Task Each_viewer_gets_the_match_it_chose_with_its_own_links()
        {
            _host.Publish(Match("one", 1));
            using var told = await _http.PostAsync(At("publish-screens?main=one&beside=two"), null);
            Assert.Equal(HttpStatusCode.NoContent, told.StatusCode);
            _host.Publish(Match("two", 5));
            _host.Publish(Match("one", 3));

            Assert.Equal("one 3", Shown(await State()));
            var two = await State("two");
            Assert.Equal(("two 5", "one:live two:live"), (Shown(two), Tabs(two)));
            Assert.Equal("https://example.org/two", await Location(two["rows"]![0]!["open"]!["handviewer"]!.ToString()));
            Assert.Equal("https://example.org/one", await Location("hv/1/Open"));
            Assert.Equal("../../?match=two", await Location("past/two/"));
            Assert.Equal("one 3", Shown(await State("unknown")));
        }

        [Fact]
        public async Task A_match_beside_that_ends_keeps_its_tab_and_is_filed()
        {
            _host.Publish(Match("one", 1));
            _host.SetScreens("one", new[] { "two" });
            _host.Publish(Match("two", 5));
            _host.Publish(Match("two", 9, finished: true));
            _host.SetScreens("one", Array.Empty<string>());
            _host.Publish(Match("two", 9, finished: true));   // the last state, sent again
            Assert.Equal("one:live two:finished", Tabs(await State()));
            Assert.Equal("two 9", Shown(await State("two")));
            Assert.Contains("two", await _http.GetStringAsync(At("match.pbn?match=two")));
            Assert.Contains("\"id\":\"two\"", await _http.GetStringAsync(At("past/index.json")));

            // Once it has left the page its address leads to the past match.
            _host.Dispose();
            _host = Start();
            Assert.Equal("past/two/", await Location("?match=two"));
            Assert.Equal("past/two/match.pbn", await Location("match.pbn?match=two"));
            Assert.Equal("../../past/two/hv/1/Open", await Location("hv/1/Open?match=two"));
        }

        [Fact]
        public async Task When_the_pages_own_match_ends_the_next_takes_the_page_and_both_can_be_seen()
        {
            _host.Publish(Match("one", 1));
            _host.SetScreens("one", new[] { "two" });
            _host.Publish(Match("two", 5));
            _host.Publish(Match("one", 7, finished: true));
            _host.SetScreens("two", Array.Empty<string>());
            _host.Publish(Match("two", 6));
            var state = await State();
            Assert.Equal(("two 6", "two:live one:finished"), (Shown(state), Tabs(state)));
            Assert.Equal("one 7", Shown(await State("one")));
        }

        [Fact]
        public async Task A_streamed_match_that_starts_puts_the_one_on_the_page_beside_it()
        {
            _host.Publish(Match("one", 1));
            _host.SetScreens("three", new[] { "one" });
            _host.Publish(Match("three", 0));
            Assert.Equal("one 1", Shown(await State("one")));
            var state = await State();
            Assert.Equal(("three 0", "three:live one:live"), (Shown(state), Tabs(state)));
        }

        [Fact]
        public async Task A_match_taken_off_does_not_take_the_page_with_a_late_state()
        {
            _host.Publish(Match("one", 1));
            _host.SetScreens("one", new[] { "two" });
            _host.Publish(Match("two", 5));
            _host.SetScreens("one", Array.Empty<string>());
            _host.Publish(Match("two", 6));
            var state = await State("two");
            Assert.Equal(("one 1", ""), (Shown(state), Tabs(state)));
        }

        [Fact]
        public async Task After_a_restart_the_match_beside_does_not_take_the_page()
        {
            _host.Publish(Match("one", 1));
            _host.SetScreens("one", new[] { "two" });
            _host.Publish(Match("two", 5));
            _host.Dispose();
            _host = Start();
            _host.Publish(Match("two", 6));
            Assert.Equal("one 1", Shown(await State()));
            Assert.Equal("two 6", Shown(await State("two")));
        }

        [Fact]
        public async Task A_stream_carries_only_the_chosen_match()
        {
            _host.Publish(Match("one", 1));
            _host.SetScreens("one", new[] { "two" });
            _host.Publish(Match("two", 5));
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var reader = new StreamReader(await _http.GetStreamAsync(At("events?tab=x&match=two"), stop.Token));
            async Task<JsonObject> Next()
            {
                while (true)
                    if (await reader.ReadLineAsync(stop.Token) is { } line && line.StartsWith("data: {", StringComparison.Ordinal)) return (JsonObject)JsonNode.Parse(line[6..])!;
            }
            var first = await Next();
            Assert.Equal(("two 5", true), (Shown(first), first["full"]?.GetValue<bool>()));
            _host.Publish(Match("one", 4));
            _host.Publish(Match("two", 8));
            Assert.Equal("two 8", Shown(await Next()));
        }
    }
}
