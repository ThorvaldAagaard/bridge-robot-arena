using System.Text.Json.Nodes;

namespace Abra.MatchControl
{
    public sealed partial class MatchRunner
    {
        /// <summary>
        /// The site's robot teams tournaments in progress. A tournament between rounds has no job queued, and
        /// still has something left to play.
        /// </summary>
        public int? TournamentsInProgress { get; set; }

        /// <summary>
        /// Nothing left to play: no match running or queued (paused and closed-hours waits count as queued), and no
        /// tournament in progress.
        /// </summary>
        internal static bool NothingLeft(IEnumerable<MatchJob> jobs, int? tournamentsInProgress)
            => (tournamentsInProgress ?? 0) == 0 && !jobs.Any(j => j.State is MatchState.Running or MatchState.Queued);

        /// <summary>Null until the first pass: a restart with nothing to play does not idle a page someone else filled.</summary>
        private bool? _hadNothingLeft;
        private Task? _idleSending;

        /// <summary>
        /// Called by the lane loop every pass: when the last pending work has just finished, tells the live host
        /// (<c>POST /publish-idle</c>), which swaps the last match's finished card for the idle page with the
        /// organiser's message. Only on that change, so a match published to the host some other way is left alone.
        /// Never fatal.
        /// </summary>
        private void PublishIdle(CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return;
            bool nothing;
            lock (_gate) nothing = NothingLeft(_jobs, TournamentsInProgress);
            bool was = _hadNothingLeft ?? nothing;
            _hadNothingLeft = nothing;
            if (!nothing || was || _idleSending is { IsCompleted: false }) return;
            _log.LogInformation("Nothing left to play: the live page goes idle.");
            _idleSending = PostLiveHostAsync("publish-idle", null, token);
        }

        /// <summary>The organiser's message on the live page, as the live host has it (its state's <c>host.next</c>).</summary>
        public async Task<(bool Ok, string? Message, string? Error)> GetLiveMessageAsync(CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return (false, null, "No live page is configured (LIVEHOST_PUBLISH_URL).");
            try
            {
                using var r = await LiveHost.GetAsync(LiveRoot + "state", token).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) return (false, null, $"The live host answered {(int)r.StatusCode}.");
                var state = JsonNode.Parse(await r.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                return (true, (string?)state?["host"]?["next"], null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                return (false, null, $"The live host did not answer: {ex.Message}");
            }
        }

        /// <summary>Sets (or, empty, clears) the organiser's message on the live page. Null when it was taken, else why not.</summary>
        public async Task<string?> SetLiveMessageAsync(string? text, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return "No live page is configured (LIVEHOST_PUBLISH_URL).";
            string? error = await PostLiveHostAsync("publish-message", text?.Trim() ?? "", token).ConfigureAwait(false);
            if (error == null) _log.LogInformation("Live page message {What}.", string.IsNullOrWhiteSpace(text) ? "cleared" : $"set: {text!.Trim()}");
            return error;
        }

        /// <summary>The live page's past matches (its <c>past/index.json</c>), or why they could not be read.</summary>
        public async Task<(string? Json, string? Error)> GetPastAsync(CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return (null, "No live page is configured (LIVEHOST_PUBLISH_URL).");
            try { return (await LiveHost.GetStringAsync(LiveRoot + "past/index.json", token).ConfigureAwait(false), null); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return (null, $"The live page did not answer: {ex.Message}"); }
        }

        /// <summary>Deletes a match from the live page's past matches; the match itself, with its PBN, stays here. Null when done, else why not.</summary>
        public async Task<string?> DeletePastAsync(string id, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return "No live page is configured (LIVEHOST_PUBLISH_URL).";
            try
            {
                using var r = await LiveHost.PostAsync(LiveRoot + "delete-past?id=" + Uri.EscapeDataString(id), null, token).ConfigureAwait(false);
                // 404: already gone, which is what was asked for.
                if (!r.IsSuccessStatusCode && r.StatusCode != System.Net.HttpStatusCode.NotFound) return $"The live page answered {(int)r.StatusCode}.";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return $"The live page did not answer: {ex.Message}"; }
            lock (_gate)
                if (_jobs.FirstOrDefault(j => j.Id == id) is { } job) { job.PastDeleted = true; Save(); }
            _log.LogInformation("Match {Id} deleted from the past matches.", id);
            return null;
        }

        private string LiveRoot => _options.PublishUrl!.EndsWith('/') ? _options.PublishUrl : _options.PublishUrl + "/";

        /// <summary>A POST to the live host's publish port; null when it was taken, else why not (logged).</summary>
        private async Task<string?> PostLiveHostAsync(string route, string? body, CancellationToken token)
        {
            try
            {
                using var content = body == null ? null : new StringContent(body, System.Text.Encoding.UTF8, "text/plain");
                using var r = await LiveHost.PostAsync(LiveRoot + route, content, token).ConfigureAwait(false);
                if (r.IsSuccessStatusCode) return null;
                string error = $"The live host answered {(int)r.StatusCode} to /{route}" + ((int)r.StatusCode == 404 ? " (a host from before this route)." : ".");
                _log.LogWarning("{Error}", error);
                return error;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (token.IsCancellationRequested) return "Cancelled.";
                _log.LogWarning("Live host: /{Route} not sent: {Message}", route, ex.Message);
                return $"The live host did not answer: {ex.Message}";
            }
        }
    }
}
