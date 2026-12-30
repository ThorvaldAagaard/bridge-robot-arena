namespace Abra.MatchControl
{
    /// <summary>
    /// The live page's "Streaming next: BEN v Lia around 14:30" (its footer). Every pass of the lane loop works
    /// out the match the streamed lane will start next and when, and tells the live host (<c>POST
    /// /publish-next</c>) when that changes, and every few minutes anyway.
    /// </summary>
    public sealed partial class MatchRunner
    {
        /// <summary>A board count below which a running match's own speed is too noisy to go by.</summary>
        private const int OwnRateMinBoards = 4;

        /// <summary>Re-sent this often even when nothing changed (the host forgets it after 15 minutes).</summary>
        private static readonly TimeSpan NextRefresh = TimeSpan.FromMinutes(5);

        private string? _nextSentTitle;
        private DateTime? _nextSentAt;
        private DateTime _nextSentUtc = DateTime.MinValue;

        /// <summary>
        /// The match the streamed lane starts next and when it is expected to: the first queued, unpooled,
        /// streamed match that may start (<paramref name="blocked"/> false -- the lane passes over one whose engine
        /// is closed or down, so the announcement does too). The time is when the streamed match now running
        /// should end (<see cref="MinutesLeft"/>); null when it is unknown: nothing streamed is running (the next
        /// one waits for a busy engine), or the running or the next match is paused. Null when nothing is queued.
        /// </summary>
        internal static (MatchJob Job, DateTime? AtUtc)? NextOnStream(IReadOnlyList<MatchJob> jobs, Func<MatchJob, bool> onStream,
            Func<MatchJob, bool> blocked, IReadOnlyDictionary<string, double> rates, DateTime utc)
        {
            var next = jobs.FirstOrDefault(j => j.State == MatchState.Queued && !j.Parallel && onStream(j) && !blocked(j));
            if (next == null) return null;
            var running = jobs.FirstOrDefault(j => j.State == MatchState.Running && onStream(j));
            if (running == null || running.Paused || next.Paused) return (next, null);
            return (next, utc.AddMinutes(MinutesLeft(running, rates, utc)));
        }

        /// <summary>
        /// The minutes a running match still needs: its boards left at its own speed so far (it includes its
        /// pace and both engines as they are today), or, before <see cref="OwnRateMinBoards"/> boards or on a
        /// continued match (whose start is the first run's), the slower engine's rate from finished matches.
        /// </summary>
        internal static double MinutesLeft(MatchJob job, IReadOnlyDictionary<string, double> rates, DateTime utc)
        {
            int played = job.Live?.Played ?? 0;
            int total = job.Live?.Total ?? Math.Max(1, job.Boards - Math.Max(0, job.Start - 1));
            int left = Math.Max(0, total - played);
            double rate;
            if (job.Continued == 0 && played >= OwnRateMinBoards && job.StartedUtc is DateTime started && utc > started)
                rate = (utc - started).TotalMinutes / played;
            else
            {
                double Rate(string name) => rates.TryGetValue(name, out double r) ? r : DefaultMinutesPerBoard;
                rate = Math.Max(Rate(job.Home), Rate(job.Away));
            }
            return left * rate;
        }

        /// <summary>A send still on its way: the lane loop never waits for the host, nor sends a second one.</summary>
        private Task? _nextSending;

        /// <summary>
        /// Tells the live host what streams next, when the title changes, the expected start moves by two minutes
        /// or more, or <see cref="NextRefresh"/> has passed. Called by the lane loop every pass; the post itself
        /// is not awaited there. Never fatal: a host that is down shows no line, and one that failed is tried
        /// again a minute later.
        /// </summary>
        private void PublishNext(IReadOnlyList<EngineDef> engines, DateTime utc, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl) || _nextSending is { IsCompleted: false }) return;
            string? title;
            DateTime? at;
            lock (_gate)
            {
                bool NotNext(MatchJob j) => _pickedUp.Contains(j.Id) || Blocked(j, engines, utc) != null;   // picked up: it is starting now, not next
                var first = _jobs.Where(j => j.State == MatchState.Running).Concat(TournamentWaiting(engines, utc)).ToList();
                // One held for a tournament's match is passed over by the lane, so it is next only when no other is.
                var rates = EngineRates(_jobs);
                var next = NextOnStream(_jobs, OnStream, j => NotNext(j) || HeldBy(j, first) != null, rates, utc)
                           ?? NextOnStream(_jobs, OnStream, NotNext, rates, utc);
                title = next is { } n ? (string.IsNullOrWhiteSpace(n.Job.Title) ? $"{n.Job.Home} v {n.Job.Away}" : n.Job.Title) : null;
                at = next?.AtUtc;
            }
            bool moved = at.HasValue != _nextSentAt.HasValue
                         || (at is DateTime a && _nextSentAt is DateTime b && Math.Abs((a - b).TotalMinutes) >= 2);
            bool changed = title != _nextSentTitle || moved;
            if (!changed && utc - _nextSentUtc < NextRefresh) return;
            if (utc - _nextAttemptUtc < TimeSpan.FromMinutes(1) && _nextSentUtc < _nextAttemptUtc) return;   // the last one failed
            _nextAttemptUtc = utc;

            string root = _options.PublishUrl.EndsWith('/') ? _options.PublishUrl : _options.PublishUrl + "/";
            string query = "title=" + Uri.EscapeDataString(title ?? "")
                         + (at is DateTime t ? "&at=" + new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeMilliseconds() : "");
            _nextSending = SendNextAsync($"{root}publish-next?{query}", title, at, utc, token);
        }

        private DateTime _nextAttemptUtc = DateTime.MinValue;

        private async Task SendNextAsync(string url, string? title, DateTime? at, DateTime utc, CancellationToken token)
        {
            try
            {
                using var r = await LiveHost.PostAsync(url, null, token).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode)   // e.g. a host from before /publish-next
                {
                    _log.LogDebug("Live host: next match not sent: HTTP {Status}", (int)r.StatusCode);
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (!token.IsCancellationRequested) _log.LogDebug("Live host: next match not sent: {Message}", ex.Message);
                return;
            }
            _nextSentTitle = title;
            _nextSentAt = at;
            _nextSentUtc = utc;
        }
    }
}
