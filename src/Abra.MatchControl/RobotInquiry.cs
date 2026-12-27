using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Abra.MatchControl
{
    /// <summary>What a robot's server says and does when asked, for the Engines page's "Add a robot".</summary>
    /// <param name="Url">The address ABRA reaches it at, which may not be the one typed (<see cref="RobotInquiry.Address"/>).</param>
    /// <param name="NeedsClosedUrl">It keeps a game going between requests (a Table Manager robot behind Abra.TmSeatApi), so each room needs a server of its own.</param>
    /// <param name="Steps">What was tried, in order; the first that failed is the last.</param>
    public sealed record InquiryResult(string Url, bool Ok, string? Name, string? Version, string? System, IReadOnlyList<string> Cards,
                                       bool NeedsClosedUrl, IReadOnlyList<InquiryStep> Steps);
    public sealed record InquiryStep(string What, bool Ok, string Detail);

    /// <summary>
    /// Asks a server who it is (<c>GET /</c>), then for one call and one card, as a match would. Nothing is kept: the
    /// page shows the answer, and the operator decides.
    /// </summary>
    public static class RobotInquiry
    {
        public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
        private const string Hand = "AKQ82.AJ4.KT9.76", LeadHand = "J9.KQ98.876.J432";

        /// <summary>
        /// The address as ABRA must use it: <c>http://</c> when none is given, and inside Docker, where
        /// "localhost" is the container itself, the computer Docker runs on.
        /// </summary>
        public static string Address(string typed, bool inContainer)
        {
            string text = typed.Trim().TrimEnd('/');
            if (text.Length == 0) throw new ArgumentException("Write the robot's address, for example http://localhost:9101.");
            if (!text.Contains("://")) text = "http://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new ArgumentException($"\"{typed}\" is not a web address. Write for example http://localhost:9101.");
            if (Regex.IsMatch(uri.AbsolutePath, "/api/engines/[^/]+/info/?$", RegexOptions.IgnoreCase))
                throw new ArgumentException("This is a link to ABRA's own page about a robot, not to the robot. Use the address that is shown on ABRA's list of robots.");
            if (inContainer && uri.IsLoopback) uri = new UriBuilder(uri) { Host = "host.docker.internal" }.Uri;
            SeatRobotTransport.RequireSecureTransport(uri.AbsoluteUri, "The robot");
            return uri.AbsoluteUri.TrimEnd('/');
        }

        /// <summary>
        /// The address of one of the robot's answers (<c>""</c> for <c>GET /</c>, else <c>bid?...</c>), made as a match makes it
        /// (SeatApiRobot): the robot's own parameters (<c>?model_id=BRL</c>) go on every request, and a trailing <c>/bid</c> is dropped.
        /// </summary>
        public static string Endpoint(string url, string ask)
        {
            string path = url.Trim(), own = "";
            int q = path.IndexOf('?');
            if (q >= 0) (path, own) = (path[..q], path[(q + 1)..].Trim('&'));
            path = path.TrimEnd('/');
            if (path.EndsWith("/bid", StringComparison.OrdinalIgnoreCase)) path = path[..^"/bid".Length];
            return $"{path}/{ask}{(own.Length == 0 ? "" : (ask.Contains('?') ? "&" : "?") + own)}";
        }

        public static async Task<InquiryResult> AskAsync(HttpClient http, string url, string? token, CancellationToken ct)
        {
            var steps = new List<InquiryStep>();
            string? name = null, version = null, system = null;
            IReadOnlyList<string> cards = Array.Empty<string>();
            bool keepsState = false;
            InquiryResult Done(bool ok) => new(url, ok, name, version, system, cards, keepsState, steps);

            // Who are you?
            var (body, why) = await GetAsync(http, Endpoint(url, ""), token, ct).ConfigureAwait(false);
            if (body == null) { steps.Add(new("Answers", false, why!)); return Done(false); }
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    string? Text(string key) => doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim() is { Length: > 0 } t ? t : null;
                    name = Text("engine") ?? Text("name") ?? Text("default_model");
                    version = Text("version") ?? Text("build");
                    keepsState = doc.RootElement.TryGetProperty("stateless", out var s) && s.ValueKind == JsonValueKind.False;
                }
            }
            catch (JsonException) { }   // any answer will do: a robot need not describe itself
            if (EngineCards.ReadAnswer(body) is { } answer) { cards = answer.Cards ?? cards; system = answer.Default; }
            system ??= EngineCards.StatedDefault(body);   // it names its system, but does not list playsSystems yet
            steps.Add(new("Answers", true, name == null ? "It does not say its name." : version == null ? name : $"{name}, version {version}"));

            // A board number of its own each time: a robot that keeps a game going is still inside the last one it was asked.
            int board = Random.Shared.Next(10_000, 1_000_000);
            // What do you bid? Any legal opening call will do.
            string ask = Endpoint(url, $"bid?seat=N&dealer=N&vul=None&ctx=&hand={Hand}&matchtype=IMP&board={board}");
            (body, why) = await GetAsync(http, ask, token, ct).ConfigureAwait(false);
            // Once more, as a match does: a Windows robot may have ended its last game, and is started again by this.
            if (body == null) (body, why) = await GetAsync(http, ask, token, ct).ConfigureAwait(false);
            // A refusal says little to the operator: find out whether it is one of ABRA's parameters it does not accept.
            if (body == null && !keepsState && (why!.StartsWith("HTTP 400", StringComparison.Ordinal) || why.StartsWith("HTTP 422", StringComparison.Ordinal))
                && await RefusedParametersAsync(http, url, token, board, ct).ConfigureAwait(false) is { Count: > 0 } refused)
                why = $"The robot can bid, but it refuses a request with {string.Join(", ", refused)}. ABRA sends {(refused.Count == 1 ? "this" : "these")} in a match, "
                    + "and a robot must ignore a parameter it does not know. This must be changed in the robot, by whoever makes it: "
                    + $"see \"The parameters\" in docs/SeatRobotApi.md. Its own words: {why}";
            string? bid = body == null ? null : Field(body, "bid");
            string call = bid == null ? "" : SeatRobotEncoding.NormaliseBid(bid);
            bool legal = call == "Pass" || (call.Length == 2 && call[0] is >= '1' and <= '7' && "CDHSN".Contains(call[1]));
            steps.Add(new("Bids", legal, body == null ? why! : bid == null ? $"No \"bid\" in its answer: {Short(body)}" : legal ? $"{call} with {Hand}" : $"\"{bid}\" is not an opening call."));
            if (!legal) return Done(false);

            // What do you lead? Not asked of a robot that keeps a game going: it never saw this auction.
            if (!keepsState)
            {
                (body, why) = await GetAsync(http, Endpoint(url, $"lead?seat=E&dealer=N&vul=None&ctx=1N--3N------&hand={LeadHand}&matchtype=IMP&board={board}"), token, ct).ConfigureAwait(false);
                string? card = body == null ? null : Field(body, "card")?.Trim().ToUpperInvariant().Replace("10", "T");
                bool held = card is { Length: 2 } && "SHDC".IndexOf(card[0]) is >= 0 and var suit && LeadHand.Split('.')[suit].Contains(card[1]);
                steps.Add(new("Leads", held, body == null ? why! : card == null ? $"No \"card\" in its answer: {Short(body)}" : held ? $"{card} from {LeadHand}" : $"{card} is not in the hand {LeadHand}."));
                if (!held) return Done(false);
            }
            return Done(true);
        }

        /// <summary>
        /// Which of the parameters a match sends make the robot refuse a request it otherwise answers.
        /// Empty when it also refuses the plain question, so that the fault is something else.
        /// </summary>
        private static async Task<List<string>> RefusedParametersAsync(HttpClient http, string url, string? token, int board, CancellationToken ct)
        {
            var refused = new List<string>();
            string plain = $"bid?seat=N&dealer=N&vul=None&ctx=&hand={Hand}";
            async Task<string?> Why(string more) => (await GetAsync(http, Endpoint(url, plain + more), token, ct).ConfigureAwait(false)).Why;
            if (await Why("").ConfigureAwait(false) != null) return refused;
            foreach (string more in new[] { "matchtype=IMP", $"board={board}", "meanings=%5B%5D", "boardTimeLimitMs=600000", "boardTimeUsedMs=0",
                                            "sessionTimeLimitMs=600000", "sessionTimeUsedMs=0", "sessionBoardsLeft=1" })
                // Only a refusal counts: a robot that is busy or gone says nothing about the parameter.
                if (await Why("&" + more).ConfigureAwait(false) is { } why && (why.StartsWith("HTTP 400", StringComparison.Ordinal) || why.StartsWith("HTTP 422", StringComparison.Ordinal)))
                    refused.Add(more[..more.IndexOf('=')]);
            return refused;
        }

        private static string? Field(string body, string key)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            }
            catch (JsonException) { return null; }
        }

        private static string Short(string text) => text.Length <= 200 ? text : text[..200] + "...";

        private static async Task<(string? Body, string? Why)> GetAsync(HttpClient http, string url, string? token, CancellationToken ct)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrEmpty(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return (body, null);
                return (null, (int)response.StatusCode is 401 or 403
                    ? "It wants a token. Put the token in .env under a name of your own, and write that name under \"Token\"."
                    : $"HTTP {(int)response.StatusCode}: {Short(Field(body, "error") ?? body)}");
            }
            catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.NameResolutionError)
            {
                string host = new Uri(url).Host;
                return (null, $"ABRA cannot find a computer named \"{host}\"." + (host.Contains('.') ? " Is the address spelled right?"
                    : " Is it the name of a Docker container? That name only works inside Docker on the robot's own computer. Use that computer's address and the port Docker opens there, for example http://192.168.1.20:8085."));
            }
            catch (HttpRequestException ex) { return (null, $"No answer: {ex.Message} Is the robot started, and may other programs reach it (firewall)?"); }
            // HttpClient's own time limit says so in its message; any other is the connection's.
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested && !ex.Message.Contains("HttpClient.Timeout", StringComparison.Ordinal))
            { return (null, $"Nothing answers at {new Uri(url).Authority}. Is the port right, is the robot started, and may other programs reach it (firewall)?"); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return (null, $"No answer within {http.Timeout.TotalSeconds:0} seconds."); }
        }
    }
}
