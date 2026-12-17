using System.Net;
using System.Text.Json;
using SeatApi;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// The Seat Robot API's match hooks (the Seat Robot API, "Match start and end"): every server a team's seats
    /// use that advertises <c>"match": true</c> in <c>GET /</c> is told <c>GET /?match=start&amp;matchId=..</c>
    /// before the first board and <c>GET /?match=end</c> when the match is over, however it ends. A server sets
    /// up and checks what it needs; Brill.Service loads the opponents' system then. A non-2xx answer to the
    /// start means the server cannot play this match, and the match is not started.
    ///
    /// <para>A server that does not advertise the hooks is not called. Nothing needs renewing: on
    /// Brill.Service the match's own requests keep its systems loaded.</para>
    /// </summary>
    internal sealed class MatchHooks : IAsyncDisposable
    {
        private readonly HttpClient _http = new()
        {
            // A start may load a system from its .bin: tens of seconds on a slow host.
            Timeout = TimeSpan.FromMinutes(5),
        };
        private readonly string _matchId;
        private readonly MatchOptions _options;
        private readonly int _boards;
        private readonly string? _title, _round, _stage;
        private readonly List<(string Url, TeamSpec Team)> _started = new();

        /// <param name="title">The match's title as people read it ("Brill v WBridge5", or the
        /// tournament's "Robot Round Robin - Match 3 of 10"); null for "Home v Away".</param>
        /// <param name="round">The PBN [Round] of the match (<c>--round</c>), or null.</param>
        /// <param name="stage">The PBN [Stage] of the match (<c>--stage</c>), or null.</param>
        public MatchHooks(string matchId, MatchOptions options, int boards,
            string? title = null, string? round = null, string? stage = null)
        {
            _matchId = matchId;
            _options = options;
            _boards = boards;
            _title = string.IsNullOrWhiteSpace(title) ? $"{options.Home.Name} v {options.Away.Name}" : title;
            _round = round;
            _stage = stage;
        }

        /// <summary>
        /// The seats <paramref name="url"/> plays for <paramref name="team"/> in <paramref name="room"/>,
        /// in compass order ("NS", "EW", "N", "NEW" on a field table's Brill side), or "" when it plays
        /// none there. A card server plays the cards of the seats it serves.
        /// </summary>
        internal static string SeatsServed(TeamSpec team, bool isHome, string room, string url, MatchOptions options)
        {
            if (room == MatchRunner.ClosedRoom && !options.Duplicate) return "";
            static bool Same(string? a, string b) => !string.IsNullOrWhiteSpace(a)
                && string.Equals(a!.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            var seats = new HashSet<PbnPlayer>();
            if (options.EntrantSeat is PbnPlayer entrant)
            {
                // A field table: Away is the entrant's one seat, Home the other three; one room.
                if (Same(team.BaseUrl, url) || Same(team.PlayBaseUrl, url))
                    foreach (var p in PbnPlayerExtensions.AllPlayers)
                        if ((p == entrant) != isHome) seats.Add(p);
            }
            else
            {
                for (int seatInPair = 0; seatInPair < 2; seatInPair++)
                {
                    string? play = seatInPair == 0 ? team.PlayBaseUrl : team.PartnerPlayBaseUrl ?? team.PlayBaseUrl;
                    if (Same(team.SeatBaseUrlFor(room, seatInPair), url) || Same(play, url))
                        seats.Add(team.SeatLabel(isHome, room, seatInPair)[0] switch
                        {
                            'N' => PbnPlayer.N, 'E' => PbnPlayer.E, 'S' => PbnPlayer.S, _ => PbnPlayer.W,
                        });
                }
            }
            return string.Concat(PbnPlayerExtensions.AllPlayers.Where(seats.Contains).Select(p => p.ToString()));
        }

        /// <summary>
        /// What the start tells a server about the match beyond its id and systems (spec section 4,
        /// "Match start and end"): who it plays against, the seats it plays in each room, the title,
        /// round and stage, the scoring, whether the rooms run at once, and the time control.
        /// </summary>
        internal IEnumerable<string> MatchParams(TeamSpec team, TeamSpec opponents, string url)
        {
            bool isHome = ReferenceEquals(team, _options.Home);
            yield return $"opponents={Uri.EscapeDataString(opponents.Name)}";
            if (!string.IsNullOrWhiteSpace(_title)) yield return $"title={Uri.EscapeDataString(_title!)}";
            if (!string.IsNullOrWhiteSpace(_round)) yield return $"round={Uri.EscapeDataString(_round!)}";
            if (!string.IsNullOrWhiteSpace(_stage)) yield return $"stage={Uri.EscapeDataString(_stage!)}";
            if (SeatsServed(team, isHome, MatchRunner.OpenRoom, url, _options) is { Length: > 0 } open)
                yield return $"open={open}";
            if (SeatsServed(team, isHome, MatchRunner.ClosedRoom, url, _options) is { Length: > 0 } closed)
                yield return $"closed={closed}";
            // A teams match is scored in IMPs; a field table's scoring is the event's, which this run does not know.
            if (_options.EntrantSeat == null && _options.Duplicate) yield return "scoring=IMP";
            yield return $"parallelRooms={(_options.Duplicate && _options.ParallelRooms ? "true" : "false")}";
            if (_options.SideTimePerBoard is TimeSpan perBoard && perBoard > TimeSpan.Zero)
            {
                long boardMs = (long)perBoard.TotalMilliseconds;
                yield return $"boardTimeLimitMs={boardMs}";
                yield return $"sessionTimeLimitMs={boardMs * _boards}";
            }
        }

        /// <summary>
        /// Every server of <paramref name="team"/>: all its seats, and a <c>--&lt;side&gt;-play</c> card
        /// server.
        /// </summary>
        internal static IReadOnlyList<string> ServersOf(TeamSpec team)
        {
            var urls = new List<string>(team.AllServers);
            if (!string.IsNullOrWhiteSpace(team.PlayBaseUrl)) urls.Add(team.PlayBaseUrl!);
            if (!string.IsNullOrWhiteSpace(team.PartnerPlayBaseUrl)) urls.Add(team.PartnerPlayBaseUrl!);
            return urls.Select(u => u.TrimEnd('/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Starts the match on every server that takes the hooks. Returns null when the match may
        /// start, else why it may not.
        /// </summary>
        public async Task<string?> StartAsync(TextWriter log, CancellationToken cancellationToken)
        {
            foreach (var (team, opponents) in new[] { (_options.Home, _options.Away), (_options.Away, _options.Home) })
            {
                foreach (var url in ServersOf(team))
                {
                    using var probe = new SeatApiRobot(team.Name, url) { BearerToken = team.BearerToken };
                    var caps = await probe.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
                    if (!caps.SupportsMatch) continue;

                    var query = new List<string>
                    {
                        "match=start",
                        $"matchId={Uri.EscapeDataString(_matchId)}",
                        $"team={Uri.EscapeDataString(team.Name)}",
                        $"event={Uri.EscapeDataString(_matchId)}",
                        $"boards={_boards}",
                    };
                    query.AddRange(MatchParams(team, opponents, url));
                    // The systems as the spec sends them: only names the server advertised -- unless the team's own
                    // parameters set one, which every /bid and /play then carries: the match must be told the same.
                    query.AddRange(SeatApiCapabilities.WithHandSet(caps.SystemParams(team.SharedSystem, team.TheirSystemFor(opponents),
                        team.EffectiveSharedCarding, team.TheirCardingFor(opponents)), team.ExtraQueryParams));
                    // Brill.Service's own names (its extension): a Brill.Service team, or a Brill card
                    // server, models systems that have no shared name (Lia, BBA, ...).
                    if (team.Kind == SeatRobotKind.BrillService || !string.IsNullOrWhiteSpace(team.PlayBaseUrl))
                        query.Add($"systems={Uri.EscapeDataString(string.Join(",", new[] { team.SystemName, opponents.SystemName }.Distinct(StringComparer.OrdinalIgnoreCase)))}");

                    var (status, body) = await GetAsync(url, team, "/?" + string.Join("&", query), cancellationToken).ConfigureAwait(false);
                    if (status == HttpStatusCode.OK)
                    {
                        _started.Add((url, team));
                        var json = Parse(body);
                        string loaded = Join(json, "loaded");
                        log.WriteLine($"  Match started at {url} ({team.Name})"
                            + (loaded.Length > 0 ? $": {loaded} loaded" : "")
                            + (Join(json, "released") is { Length: > 0 } rel ? $", released {rel}" : "")
                            + (Text(json, "memory") is { } mem ? $" ({mem})" : ""));
                        if (Join(json, "notShipped") is { Length: > 0 } missing)
                            log.WriteLine($"  WARNING: {url} does not ship {missing} -- those calls are read through Brill's rules.");
                        continue;
                    }
                    string why = status == 0 ? body : $"HTTP {(int)status}: {Text(Parse(body), "message") ?? Text(Parse(body), "error") ?? body}";
                    return $"{team.Name} at {url} cannot play this match -- {why}";
                }
            }
            return null;
        }

        /// <summary>Ends the match on every server it started on. Never throws.</summary>
        public async Task EndAsync(TextWriter log)
        {
            foreach (var (url, team) in _started)
            {
                var query = $"/?match=end&matchId={Uri.EscapeDataString(_matchId)}&team={Uri.EscapeDataString(team.Name)}";
                var (status, body) = await GetAsync(url, team, query, CancellationToken.None).ConfigureAwait(false);
                if (status == HttpStatusCode.OK)
                {
                    if (Join(Parse(body), "released") is { Length: > 0 } rel)
                        log.WriteLine($"  Match ended at {url} ({team.Name}): released {rel}"
                            + (Text(Parse(body), "memory") is { } mem ? $" ({mem})" : ""));
                }
                else
                    log.WriteLine($"  WARNING: ending the match at {url} answered {(status == 0 ? body : $"HTTP {(int)status}")}.");
            }
            _started.Clear();
        }

        /// <summary>The match's end, however it ends: <c>await using</c> in Main, after the alert check.</summary>
        public async ValueTask DisposeAsync()
        {
            await EndAsync(Console.Out).ConfigureAwait(false);
            _http.Dispose();
        }

        private async Task<(HttpStatusCode Status, string Body)> GetAsync(
            string server, TeamSpec team, string pathAndQuery, CancellationToken cancellationToken)
        {
            try
            {
                using var request = SeatRobotTransport.NewGet(server + pathAndQuery, team.BearerToken);
                request.Headers.Accept.ParseAdd("application/json");
                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                return (response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (0, ex.Message);
            }
        }

        private static JsonElement? Parse(string body)
        {
            try { return JsonDocument.Parse(body).RootElement.Clone(); }
            catch (JsonException) { return null; }
        }

        private static string? Text(JsonElement? json, string name)
            => json is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;

        private static string Join(JsonElement? json, string name)
            => json is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
                ? string.Join(", ", v.EnumerateArray().Select(e => e.GetString())) : "";
    }
}
