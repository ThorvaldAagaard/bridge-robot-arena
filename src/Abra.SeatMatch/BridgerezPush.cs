using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Abra.SeatMatch;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// Sends each room to BridgeRez as soon as it is played (<c>--bridgerez &lt;push-url&gt;</c>), so the
    /// event's match page there updates live. BridgeRez's push API: <c>POST</c> the PBN text with
    /// <c>Authorization: Bearer &lt;token&gt;</c>; a room sent again replaces the earlier copy, so a resend, a
    /// replayed void board and the final whole-match send never count twice.
    ///
    /// <para><b>Never slows the match.</b> <see cref="RoomFinished"/> only queues the room's record; one
    /// background loop sends them in order (so <c>reset=1</c> is always the first request) and retries a
    /// 5xx or no answer after 2, 4 and 8 s. A request still failing then is given up and named: the final
    /// send of the whole match, which resends every room, catches it up. A wrong token (401) or the daily
    /// cap (429) stops the pushing for the rest of the match -- every later request would get the same.</para>
    ///
    /// <para><b>Every request and answer is logged</b> to <c>&lt;out&gt;.bridgerez.log</c> beside the PBN
    /// (never the token), which with the PBN itself is what BridgeRez asks to see after a test.</para>
    /// </summary>
    internal sealed class BridgerezPush : IMatchWatcher, IDisposable
    {
        /// <summary>Under BridgeRez's 1 MB body limit (413), with room for the multi-byte characters a note may hold.</summary>
        internal const int MaxBodyBytes = 900_000;

        private static readonly int[] RetryDelaysSeconds = { 2, 4, 8 };

        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
        private readonly Channel<Push> _queue = Channel.CreateUnbounded<Push>(new UnboundedChannelOptions { SingleReader = true });
        private readonly Dictionary<string, MatchBoard> _boardInRoom = new(StringComparer.Ordinal);
        private readonly object _gate = new();
        private readonly Func<MatchBoard, RoomResult, string> _record;
        private readonly string _baseQuery;
        private readonly string _token;
        private readonly string? _logPath;
        private readonly IReadOnlyDictionary<string, string>? _teamNames;
        private readonly Task _loop;
        private bool _resetPending;
        private readonly bool _markFinal;
        private volatile string? _stopped;
        private int _sent, _failed, _lastComplete = -1;

        /// <summary>The push URL without its query, e.g. <c>https://bridgerez.com/api/push/robots-wbridge5-lia</c>.</summary>
        public Uri Endpoint { get; }

        /// <param name="pushUrl">BridgeRez's push URL for the event; options already on it are sent on every request.</param>
        /// <param name="token">The event's push token (from an environment variable; never logged).</param>
        /// <param name="record">One room's PBN record, exactly as the match's PBN file holds it.</param>
        /// <param name="boards">The planned match length (<c>boards=</c>): VPs are computed on it.</param>
        /// <param name="label">The match title on the page (<c>label=</c>).</param>
        /// <param name="reset">Start the event over (<c>reset=1</c>) on the first request.</param>
        /// <param name="markFinal">Mark the event finished (<c>final=1</c>) on the last request of <see cref="SendFinal"/>;
        /// false when the event is a whole tournament that goes on after this match.</param>
        /// <param name="logPath">Where to log each request and answer; null = not logged.</param>
        /// <param name="teamNames">The team names to put in place of the match's own in every record sent (a
        /// tournament's, which BridgeRez knows the teams by; see <see cref="RenameTeams"/>); null = as written.</param>
        public BridgerezPush(string pushUrl, string token, Func<MatchBoard, RoomResult, string> record,
            int boards, string label, bool reset, string? logPath, bool markFinal = true,
            IReadOnlyDictionary<string, string>? teamNames = null)
        {
            _teamNames = teamNames is { Count: > 0 } ? teamNames : null;
            if (!Uri.TryCreate(pushUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp)
                throw new ArgumentException($"--bridgerez needs an https:// push URL, not '{pushUrl}'.");
            Endpoint = new Uri(url.GetLeftPart(UriPartial.Path));
            var query = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (!query.Any(q => q.StartsWith("boards=", StringComparison.OrdinalIgnoreCase)))
                query.Add("boards=" + boards.ToString(CultureInfo.InvariantCulture));
            if (!query.Any(q => q.StartsWith("label=", StringComparison.OrdinalIgnoreCase)))
                query.Add("label=" + Uri.EscapeDataString(label));
            _baseQuery = string.Join("&", query);
            _token = token;
            _record = record;
            _resetPending = reset;
            _markFinal = markFinal;
            _logPath = logPath;
            _loop = Task.Run(LoopAsync);
        }

        /// <summary>One line for the run's header: where the rooms go.</summary>
        public string Describe() => $"{Endpoint}?{_baseQuery}" + (_resetPending ? " (the event is reset on the first request)" : "");

        /// <summary>
        /// Rooms already played -- a resumed match's carried boards -- sent at once, so a reset event
        /// starts with the whole match so far and not only what this run plays.
        /// </summary>
        public void SendCarried(string records)
        {
            foreach (var body in Chunks(records)) Enqueue(new Push(body.Text, $"{body.Games} carried game(s)", Final: false));
        }

        /// <summary>
        /// The whole match again, with <c>final=1</c> on the last request: replaces every room with what the
        /// PBN file holds (catching up any push that was given up) and marks the event finished -- unless
        /// the event is a whole tournament (<c>markFinal: false</c>), which then only gets the resend.
        /// </summary>
        public void SendFinal(string records)
        {
            var chunks = Chunks(records).ToList();
            for (int i = 0; i < chunks.Count; i++)
                Enqueue(new Push(chunks[i].Text, $"whole match, {chunks[i].Games} game(s)", Final: _markFinal && i == chunks.Count - 1));
        }

        private void Enqueue(Push push)
        {
            if (push.Body.Length == 0) return;
            if (_teamNames != null) push = push with { Body = RenameTeams(push.Body, _teamNames) };
            _queue.Writer.TryWrite(push);
        }

        private static readonly System.Text.RegularExpressions.Regex TeamTag = new(
            @"^\[(HomeTeam|VisitTeam|North|East|South|West) ""([^""]*)""\]", System.Text.RegularExpressions.RegexOptions.Multiline);

        /// <summary>
        /// The records with each team's name replaced: a <c>[HomeTeam]</c>, <c>[VisitTeam]</c> or seat tag whose
        /// value is a key of <paramref name="names"/> gets its value. A robot entered on several cards is one name
        /// to SeatMatch ("MortyAI") but a different team on each card to the tournament ("MortyAI (MortyAI-Sayc)"),
        /// and BridgeRez refuses a team that plays two matches of a round (422).
        /// </summary>
        internal static string RenameTeams(string records, IReadOnlyDictionary<string, string> names)
            => TeamTag.Replace(records, m => names.TryGetValue(m.Groups[2].Value, out var name)
                ? $"[{m.Groups[1].Value} \"{name}\"]" : m.Value);

        // ------------------------------------------------------------------ IMatchWatcher

        public void RoomStarting(string room, MatchBoard board, IReadOnlyDictionary<PbnPlayer, string> playerNames)
        {
            lock (_gate) _boardInRoom[room] = board;
        }

        public void Decision(MatchDecision decision) { }

        public void Trick(string room, RobotTrick trick) { }

        public void RoomFinished(RoomResult result)
        {
            MatchBoard? board;
            lock (_gate) _boardInRoom.TryGetValue(result.Room, out board);
            if (board == null) return;
            string text;
            try { text = _record(board, result); }
            catch (Exception ex)
            {
                // Never fatal to the match: the final send of the whole PBN still carries the room.
                Console.WriteLine($"  BridgeRez: board {board.Number} {result.Room} could not be written ({ex.Message}); the final send carries it.");
                return;
            }
            Enqueue(new Push(text, $"board {result.Game.Board} {result.Room}", Final: false));
        }

        public void BoardFinished(BoardOutcome outcome) { }

        // ------------------------------------------------------------------ sending

        private async Task LoopAsync()
        {
            await foreach (var push in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (_stopped != null) continue;
                string query = _baseQuery;
                if (_resetPending) { query = "reset=1&" + query; _resetPending = false; }
                if (push.Final) query += "&final=1";
                await SendAsync(push, new Uri($"{Endpoint}?{query}")).ConfigureAwait(false);
            }
        }

        private async Task SendAsync(Push push, Uri url)
        {
            for (int attempt = 0; ; attempt++)
            {
                HttpStatusCode? status = null;
                string reply;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(push.Body, new UTF8Encoding(false), "text/plain"),
                    };
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                    request.Headers.UserAgent.ParseAdd("Abra.SeatMatch");
                    using var response = await _http.SendAsync(request).ConfigureAwait(false);
                    status = response.StatusCode;
                    reply = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    reply = ex.Message;
                }
                Log(push, url, status, reply);

                int code = status is { } s ? (int)s : 0;
                if (code == 200 || code is >= 200 and < 300)
                {
                    _sent++;
                    Report(push, reply);
                    return;
                }
                bool transient = code == 0 || code >= 500;
                if (transient && attempt < RetryDelaysSeconds.Length)
                {
                    await Task.Delay(TimeSpan.FromSeconds(RetryDelaysSeconds[attempt])).ConfigureAwait(false);
                    continue;
                }
                _failed++;
                string why = code == 0 ? $"no answer ({reply})" : $"HTTP {code}: {Short(reply)}";
                switch (code)
                {
                    case 401:
                        _stopped = "the token was refused (401) -- check BridgeRez's push token";
                        Console.WriteLine($"  BridgeRez: {push.What} -- {why}. Pushing stops for this match: {_stopped}.");
                        break;
                    case 429:
                        _stopped = "the daily limit is reached (429) -- pushing resumes on the next UTC day";
                        Console.WriteLine($"  BridgeRez: {push.What} -- {why}. Pushing stops for this match: {_stopped}.");
                        break;
                    default:
                        Console.WriteLine($"  BridgeRez: {push.What} was not taken -- {why}."
                            + (transient ? " Given up after 3 retries; the final send of the whole match carries it." : ""));
                        break;
                }
                return;
            }
        }

        /// <summary>A 200's <c>skipped</c> games, on the console: a game BridgeRez refused is a game missing from its page.</summary>
        private void Report(Push push, string reply)
        {
            try
            {
                using var doc = JsonDocument.Parse(reply);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (root.TryGetProperty("skipped", out var skipped)
                    && (skipped.ValueKind == JsonValueKind.Array ? skipped.GetArrayLength() > 0 : skipped.ValueKind is JsonValueKind.Object or JsonValueKind.String))
                    Console.WriteLine($"  BridgeRez: {push.What} -- skipped: {Short(skipped.GetRawText())}");
                if (root.TryGetProperty("complete_boards", out var complete) && complete.TryGetInt32(out int n))
                    Interlocked.Exchange(ref _lastComplete, n);
            }
            catch (JsonException) { }
        }

        private void Log(Push push, Uri url, HttpStatusCode? status, string reply)
        {
            if (_logPath == null) return;
            try
            {
                File.AppendAllText(_logPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} POST {url.PathAndQuery} ({push.What}, {Encoding.UTF8.GetByteCount(push.Body)} bytes)"
                    + $" -> {(status is { } s ? ((int)s).ToString(CultureInfo.InvariantCulture) : "no answer")} {reply.ReplaceLineEndings(" ")}"
                    + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        private static string Short(string text)
        {
            text = text.ReplaceLineEndings(" ").Trim();
            return text.Length <= 300 ? text : text[..300] + "...";
        }

        /// <summary>
        /// A PBN text cut into requests under <see cref="MaxBodyBytes"/>, never inside a game: a game starts
        /// at its <c>[Event</c> tag, as every record <see cref="Program"/> writes does.
        /// </summary>
        internal static IEnumerable<(string Text, int Games)> Chunks(string records)
        {
            var games = SplitGames(records);
            var chunk = new StringBuilder();
            int bytes = 0, count = 0;
            foreach (var game in games)
            {
                int size = Encoding.UTF8.GetByteCount(game);
                if (count > 0 && bytes + size > MaxBodyBytes)
                {
                    yield return (chunk.ToString(), count);
                    chunk.Clear(); bytes = 0; count = 0;
                }
                chunk.Append(game);
                bytes += size;
                count++;
            }
            if (count > 0) yield return (chunk.ToString(), count);
        }

        internal static List<string> SplitGames(string records)
        {
            var games = new List<string>();
            var lines = records.ReplaceLineEndings("\n").Split('\n');
            StringBuilder? game = null;
            foreach (var line in lines)
            {
                if (line.StartsWith("[Event ", StringComparison.Ordinal))
                {
                    if (game != null) games.Add(game.ToString());
                    game = new StringBuilder();
                }
                game?.Append(line).Append('\n');
            }
            if (game != null) games.Add(game.ToString());
            return games;
        }

        /// <summary>One line for the match's summary.</summary>
        public string Summary()
            => $"BridgeRez: {_sent} request(s) taken, {_failed} not"
               + (_lastComplete >= 0 ? $", {_lastComplete} complete board(s) on the page" : "")
               + (_stopped != null ? $" -- stopped: {_stopped}" : "")
               + (_logPath != null ? $". Log: {_logPath}" : "");

        /// <summary>Sends what is still queued (the final send, normally), waiting up to two minutes.</summary>
        public void Dispose()
        {
            _queue.Writer.TryComplete();
            if (!_loop.Wait(TimeSpan.FromMinutes(2)))
                Console.WriteLine("  BridgeRez: still sending after two minutes -- what is left is not sent.");
            _http.Dispose();
        }

        private sealed record Push(string Body, string What, bool Final);
    }

    /// <summary>Hands every <see cref="IMatchWatcher"/> call to several watchers (the live viewer and BridgeRez).</summary>
    internal sealed class MatchWatchers : IMatchWatcher
    {
        private readonly IMatchWatcher[] _all;

        private MatchWatchers(IMatchWatcher[] all) => _all = all;

        /// <summary>Null when there is nobody, the one watcher when there is one.</summary>
        public static IMatchWatcher? Of(params IMatchWatcher?[] watchers)
        {
            var all = watchers.Where(w => w != null).Cast<IMatchWatcher>().ToArray();
            return all.Length switch { 0 => null, 1 => all[0], _ => new MatchWatchers(all) };
        }

        public void RoomStarting(string room, MatchBoard board, IReadOnlyDictionary<PbnPlayer, string> playerNames)
        { foreach (var w in _all) w.RoomStarting(room, board, playerNames); }

        public void Decision(MatchDecision decision) { foreach (var w in _all) w.Decision(decision); }

        public void Trick(string room, RobotTrick trick) { foreach (var w in _all) w.Trick(room, trick); }

        public void RoomFinished(RoomResult result) { foreach (var w in _all) w.RoomFinished(result); }

        public void BoardFinished(BoardOutcome outcome) { foreach (var w in _all) w.BoardFinished(outcome); }
    }
}
