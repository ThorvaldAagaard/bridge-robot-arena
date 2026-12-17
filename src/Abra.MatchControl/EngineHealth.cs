using System.Net;

namespace Abra.MatchControl
{
    /// <summary>
    /// Whether each engine's server is up, checked before a match is started with it: a <c>GET</c> of every
    /// URL it is reached on (<see cref="EngineDef.Url"/>, which may be <c>first,second</c>, and
    /// <see cref="EngineDef.ClosedUrl"/>). SeatMatch sends the same <c>GET /</c> at the start of every match, so
    /// the check asks nothing a server is not already asked.
    ///
    /// <para><b>Down</b> means no answer (connection refused, DNS, TLS, no reply in <see cref="Timeout"/>) or a
    /// 502 / 503 / 504 -- what a proxy or host says when the program behind it is not running. Any other answer,
    /// a 404 or a 500 from a server with no page at its root included, is up: the check only catches a server
    /// that is plainly not there. Without it a down server voided every board of its match one after another
    /// (BBAZBridge v Meadowlark, 2026-11-30: HTTP 502 on all 8 boards).</para>
    ///
    /// <para>Results are kept for <see cref="Fresh"/>, so a waiting match costs one request a minute per engine.
    /// Pure apart from the HTTP; the scheduler decides what a result means (MatchRunner).</para>
    /// </summary>
    public sealed class EngineHealth
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(60);

        private static readonly HttpClient Http = new() { Timeout = Timeout };

        private readonly object _gate = new();
        private readonly Dictionary<string, (DateTime At, string? Problem)> _results = new(StringComparer.OrdinalIgnoreCase);
        private readonly Func<string, CancellationToken, Task<HttpStatusCode>> _get;

        public EngineHealth() : this(GetStatusAsync) { }

        /// <summary>For tests: <paramref name="get"/> answers a URL with its status, or throws as HttpClient does.</summary>
        public EngineHealth(Func<string, CancellationToken, Task<HttpStatusCode>> get) => _get = get;

        /// <summary>
        /// Checks every engine of <paramref name="engines"/> whose last result is older than <see cref="Fresh"/>,
        /// in parallel. Returns the engines whose state changed (up to down or back), for the log.
        /// </summary>
        public async Task<List<(string Engine, string? Problem)>> RefreshAsync(IEnumerable<EngineDef> engines, DateTime utc, CancellationToken token)
        {
            List<EngineDef> due;
            lock (_gate)
                due = engines.Where(e => e.HealthCheck && !e.Closed)
                             .Where(e => !_results.TryGetValue(e.Name, out var r) || utc - r.At >= Fresh)
                             .DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                             .ToList();
            if (due.Count == 0) return new();

            var checks = await Task.WhenAll(due.Select(async e => (e.Name, Problem: await ProbeAsync(e, token).ConfigureAwait(false)))).ConfigureAwait(false);
            var changed = new List<(string, string?)>();
            lock (_gate)
            {
                foreach (var (name, problem) in checks)
                {
                    bool had = _results.TryGetValue(name, out var before);
                    if ((had && before.Problem != problem && (before.Problem == null || problem == null)) || (!had && problem != null))
                        changed.Add((name, problem));
                    _results[name] = (utc, problem);
                }
            }
            return changed;
        }

        /// <summary>Why <paramref name="engine"/> is down at its last check ("HTTP 502 from https://..."); null when up or never checked.</summary>
        public string? Problem(string engine)
        {
            lock (_gate) return _results.TryGetValue(engine, out var r) ? r.Problem : null;
        }

        /// <summary>The URLs an engine is reached on: its url (one, or <c>first,second</c>) and its closedUrl. Not its backupUrl.</summary>
        public static IEnumerable<string> UrlsOf(EngineDef engine) =>
            $"{engine.Url},{engine.ClosedUrl}".Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                .Distinct(StringComparer.OrdinalIgnoreCase);

        /// <summary>The first problem among the engine's URLs; null when every one answers.</summary>
        public async Task<string?> ProbeAsync(EngineDef engine, CancellationToken token)
        {
            foreach (string url in UrlsOf(engine))
            {
                try
                {
                    var status = await _get(url, token).ConfigureAwait(false);
                    if (IsDown(status)) return $"HTTP {(int)status} from {url}";
                }
                catch (HttpRequestException ex)
                {
                    return $"no answer from {url} ({ex.Message})";
                }
                catch (TaskCanceledException) when (!token.IsCancellationRequested)
                {
                    return $"no answer from {url} in {Timeout.TotalSeconds:0} s";
                }
            }
            return null;
        }

        /// <summary>502 Bad Gateway, 503 Service Unavailable, 504 Gateway Timeout: the server is not there.</summary>
        public static bool IsDown(HttpStatusCode status) =>
            status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

        private static async Task<HttpStatusCode> GetStatusAsync(string url, CancellationToken token)
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            return response.StatusCode;
        }
    }
}
