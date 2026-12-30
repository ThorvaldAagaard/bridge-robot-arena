namespace Abra.MatchControl
{
    /// <summary>
    /// A tournament's matches that play at the same time are all live: one is the live page's own (the streamed lane's, or the
    /// one <see cref="PutOnAir"/> picked), the others stand beside it, and a viewer switches between them. The live host is told
    /// which ones first (<c>POST /publish-screens</c>), and only when it agrees are they posted: one from before this would let
    /// each take the page from the others.
    /// </summary>
    public sealed partial class MatchRunner
    {
        /// <summary>At most this many beside the page's own match (the live host's MaxBeside).</summary>
        internal const int MaxBeside = 7;

        private static readonly TimeSpan ScreensRefresh = TimeSpan.FromMinutes(5);   // a live host that was started again
        private static readonly TimeSpan ScreensRetry = TimeSpan.FromMinutes(1);
        private string? _screensSent;
        private DateTime _screensSentUtc = DateTime.MinValue, _screensTriedUtc = DateTime.MinValue;
        private Task? _screensSending;

        /// <summary>
        /// The matches to show beside <paramref name="main"/>: the tournament matches playing that may go on the live page, the
        /// first started first. A paused one is not put there, but one that is there stays while it is paused.
        /// </summary>
        internal static List<MatchJob> PickBeside(IEnumerable<MatchJob> jobs, MatchJob? main, string? publishUrl)
            => main == null ? new()
             : jobs.Where(j => j.Id != main.Id && j.State == MatchState.Running && OfTournament(j) && OnAirCapable(j, publishUrl) && (!j.Paused || j.Beside))
                   .OrderBy(j => j.StartedUtc ?? DateTime.MaxValue).Take(MaxBeside).ToList();

        /// <summary>
        /// Puts matches beside the page's own or takes them off, and tells the live host when that changes. Called by the lane loop
        /// every pass, after <see cref="PutOnAir"/>; <paramref name="streamed"/> is the streamed lane's match. The post is not
        /// awaited there. Never fatal: without it only the page's own match is live, as before.
        /// </summary>
        private void PublishScreens(MatchJob? streamed, DateTime utc, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return;
            string? main;
            List<MatchJob> beside, leaving;
            lock (_gate)
            {
                var own = streamed ?? _jobs.FirstOrDefault(j => j.OnAir && j.State == MatchState.Running);
                main = own?.Id;
                beside = PickBeside(_jobs, own, _options.PublishUrl);
                leaving = _jobs.Where(j => j.Beside && !beside.Contains(j)).ToList();
            }
            foreach (var j in leaving) SetBeside(j, false);   // before the host is told, so that it posts nothing more
            if (_screensSending is { IsCompleted: false }) return;

            string query = beside.Count == 0 && leaving.Count == 0 && _screensSent is null or "" ? "" : "?main=" + main + "&beside=" + string.Join(",", beside.Select(j => j.Id));
            bool same = query == _screensSent;
            if (same && (query.Length == 0 || utc - _screensSentUtc < ScreensRefresh)) return;
            if (utc - _screensTriedUtc < ScreensRetry && _screensSentUtc < _screensTriedUtc) return;   // the last one failed
            _screensTriedUtc = utc;
            _screensSending = SendScreensAsync(query, beside, utc, token);
        }

        private async Task SendScreensAsync(string query, List<MatchJob> beside, DateTime utc, CancellationToken token)
        {
            try
            {
                using var r = await LiveHost.PostAsync($"{LiveRoot}publish-screens{query}", null, token).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode)   // a host from before /publish-screens: it shows one match
                {
                    if (beside.Count > 0) _log.LogInformation("The live page shows one match only (HTTP {Status}): update the live host to switch between matches.", (int)r.StatusCode);
                    foreach (var j in beside) SetBeside(j, false);
                    _screensTriedUtc = utc + ScreensRefresh;
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (!token.IsCancellationRequested) _log.LogDebug("Live host: the matches beside not sent: {Message}", ex.Message);
                return;
            }
            _screensSent = query;
            _screensSentUtc = utc;
            foreach (var j in beside)
            {
                bool still;
                lock (_gate) still = j.State == MatchState.Running && !j.OffAir && !j.OnAir;
                if (still) SetBeside(j, true);
            }
        }

        /// <summary>Puts a match beside the page's own or takes it off (its on-air file), and records it on the job.</summary>
        private void SetBeside(MatchJob job, bool on)
        {
            lock (_gate)
            {
                if (on || !job.OnAir) WriteOnAirFile(job, on);   // off, but the page's own now: it goes on posting
                if (job.Beside == on) return;
                job.Beside = on;
                if (on) job.WasOnAir = true;
                Save();
            }
            _log.LogInformation(on ? "Match {Id} ({Title}) is live beside the page's own match."
                                   : "Match {Id} ({Title}) is no longer beside the page's own match.", job.Id, job.Title);
        }

        /// <summary>Takes a match off the live page now, wherever on it it is.</summary>
        private void LeavePage(MatchJob job)
        {
            if (job.OnAir) SetOnAir(job, false);
            if (job.Beside) SetBeside(job, false);
        }
    }
}
