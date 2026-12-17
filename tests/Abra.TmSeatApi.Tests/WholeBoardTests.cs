using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Abra.Pbn;

namespace Abra.TmSeatApi.Tests
{
    /// <summary>
    /// The helper as a user runs it: the program is started, it starts a robot for each seat (tests/tm-test-robot, in
    /// Python), and whole boards are played over HTTP.
    /// </summary>
    public class WholeBoardTests
    {
        private static readonly string? Python = new[] { "python3", "python" }.FirstOrDefault(Runs);

        // North has 15 points and opens 1NT; nobody else bids.
        private static readonly Dictionary<PbnPlayer, string> OneNotrump = new()
        {
            [PbnPlayer.N] = "AKQ2.K54.K32.432",
            [PbnPlayer.E] = "JT98.AQ3.A54.J65",
            [PbnPlayer.S] = "765.JT9.QJT.AKQ7",
            [PbnPlayer.W] = "43.8762.9876.T98",
        };

        // Nobody has 15 points.
        private static readonly Dictionary<PbnPlayer, string> PassedOut = new(OneNotrump)
        {
            [PbnPlayer.N] = "AQ42.K54.K32.432",
            [PbnPlayer.W] = "K3.8762.9876.T98",
        };

        [PythonFact]
        public async Task Three_boards_in_a_row_one_of_them_passed_out()
        {
            int port = FakeEngine.FreePort();
            var start = new ProcessStartInfo("dotnet", $"\"{typeof(TableManagerSeatRobot).Assembly.Location}\"") { UseShellExecute = false };
            start.Environment["TM_COMMAND"] = $"{Python} \"{TestRobot()}\" {{port}} {{seatindex}}";
            start.Environment["TM_NAME"] = "Test robot";
            start.Environment["TM_VERSION"] = "1.0";
            start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
            using var program = Process.Start(start)!;
            try
            {
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(60) };
                Assert.Equal("Test robot 1.0", (await WaitForAsync(http)).GetProperty("default_model").GetString());

                Assert.Equal("1N------", await PlayAsync(http, "1", PbnPlayer.N, "None", OneNotrump));
                Assert.Equal("--------", await PlayAsync(http, "2", PbnPlayer.E, "NS", PassedOut));
                Assert.Equal("----1N------", await PlayAsync(http, "3", PbnPlayer.S, "EW", OneNotrump));
            }
            finally
            {
                program.Kill(entireProcessTree: true);
                await program.WaitForExitAsync();
            }
        }

        /// <summary>Plays the board to its end, checking that every card is legal, and returns the auction.</summary>
        private static async Task<string> PlayAsync(HttpClient http, string board, PbnPlayer dealer, string vul, Dictionary<PbnPlayer, string> deal)
        {
            async Task<JsonElement> Ask(string what, PbnPlayer seat, string more)
            {
                using var r = await http.GetAsync($"{what}?seat={seat}&dealer={dealer}&vul={vul}&board={board}&hand={deal[seat]}{more}");
                string text = await r.Content.ReadAsStringAsync();
                Assert.True(r.IsSuccessStatusCode, text);
                return JsonDocument.Parse(text).RootElement;
            }

            string ctx = "";
            while (ctx.Length < 8 || !ctx.EndsWith("------"))
            {
                string bid = (await Ask("/bid", dealer.Advance(ctx.Length / 2), $"&ctx={ctx}")).GetProperty("bid").GetString()!;
                ctx += bid == "Pass" ? "--" : bid;
            }

            if (Play.ContractOf(Play.ParseContext(ctx), PbnVulnerability.None, dealer) is not { } contract)
            {
                Assert.True((await Ask("/play", dealer, $"&ctx={ctx}&played=")).GetProperty("boardOver").GetBoolean());
                return ctx;
            }

            var dummy = contract.Declarer.GetPartner();
            string played = "";
            while (played.Length < 104)
            {
                var cards = Play.ParsePlayed(played);
                var next = Play.NextToPlay(cards, Play.SeatsOf(cards, contract), contract);
                string more = $"&ctx={ctx}" + (played.Length == 0 ? "" : $"&played={played}&dummy={deal[dummy]}");
                string card = (await Ask(played.Length == 0 ? "/lead" : "/play", next == dummy ? contract.Declarer : next, more))
                    .GetProperty("card").GetString()!;

                var held = new PbnHand(deal[next]).AllCards().Select(c => c.ToString()).Except(cards.Select(c => c.ToString())).ToList();
                Assert.Contains(card, held);
                if (cards.Count % 4 != 0 && cards[cards.Count / 4 * 4].ToString()[0] is var led && held.Any(c => c[0] == led))
                    Assert.True(card[0] == led, $"{next} did not follow suit with {card}");
                played += card;
            }
            Assert.True((await Ask("/play", contract.Declarer, $"&ctx={ctx}&played={played}&dummy={deal[dummy]}")).GetProperty("boardOver").GetBoolean());
            return ctx;
        }

        private static async Task<JsonElement> WaitForAsync(HttpClient http)
        {
            for (int tries = 1; ; tries++)
            {
                try { return await http.GetFromJsonAsync<JsonElement>("/"); }
                catch (HttpRequestException) when (tries < 100) { await Task.Delay(200); }
            }
        }

        private static string TestRobot()
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Abra.slnx"))) folder = folder.Parent;
            return Path.Combine(folder?.FullName ?? throw new InvalidOperationException("Abra.slnx was not found above the tests."),
                "tests", "tm-test-robot", "tm_robot.py");
        }

        private static bool Runs(string python)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(python, "--version") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
                return p.WaitForExit(10000) && p.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        private sealed class PythonFactAttribute : FactAttribute
        {
            public PythonFactAttribute() { if (Python == null) Skip = "Needs Python 3, for the test robot."; }
        }
    }
}
