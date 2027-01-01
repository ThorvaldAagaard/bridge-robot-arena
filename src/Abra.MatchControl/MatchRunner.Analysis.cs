using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Abra.MatchControl
{
    /// <summary>
    /// The analysis that follows every finished match: its PBN goes to Cadabra (CADABRA_URL, <c>POST /api/analyse</c>),
    /// and the report is kept beside it as &lt;pbn&gt;_analysis.json. Its figures are also written in the PBN's header
    /// (<see cref="PbnAnalysis"/>). Without a CADABRA_URL there is none.
    ///
    /// <para>The result is on the page the moment the match ends; the review follows. The live host is told
    /// at once that one is coming (<c>/publish-analysis?state=pending</c>: the finished card says
    /// "analysing"), then gets the report, for the match on screen and in the past matches alike. It runs beside
    /// whatever plays next, one at a time (each solves every board double dummy).</para>
    ///
    /// <para>Never a reason for a match to fail: the match's result and boards are final before this starts. A
    /// review that fails is recorded on the job (<see cref="MatchJob.AnalysisError"/>), the live host is told,
    /// and the mails go out with the PBN as SeatMatch wrote it.</para>
    /// </summary>
    public sealed partial class MatchRunner
    {
        /// <summary>A review that takes longer than this is stopped: 64 boards take seconds, a 200-board match a few minutes.</summary>
        private static readonly TimeSpan AnalysisTimeout = TimeSpan.FromMinutes(30);

        /// <summary>No limit of its own: <see cref="AnalysisTimeout"/> decides.</summary>
        private static readonly HttpClient Cadabra = new() { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>One review at a time: each one is a double-dummy solve of every board.</summary>
        private readonly SemaphoreSlim _analysisSlot = new(1, 1);

        /// <summary>Reviews that were running when the controller stopped are run again.</summary>
        private void ResumeAnalyses(CancellationToken stoppingToken)
        {
            List<string> ids;
            lock (_gate) ids = _jobs.Where(j => j.Analysis == AnalysisState.Running).Select(j => j.Id).ToList();
            foreach (string id in ids) StartAnalysis(id, stoppingToken);
        }

        /// <summary>Marks the job's review as running and starts it in the background.</summary>
        private void StartAnalysis(string jobId, CancellationToken stoppingToken)
        {
            if (string.IsNullOrEmpty(_options.CadabraUrl))
            {
                lock (_gate)
                {
                    var j = _jobs.FirstOrDefault(x => x.Id == jobId);
                    if (j?.Analysis == AnalysisState.Running) { j.Analysis = null; Save(); }
                }
                return;
            }
            int run;
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == jobId);
                if (job == null || job.State != MatchState.Finished) return;
                job.Analysis = AnalysisState.Running;
                job.AnalysisFile = null;
                job.AnalysisError = null;
                run = job.Continued;
                Save();
            }
            _ = Task.Run(() => AnalyseGuardedAsync(jobId, run, stoppingToken), CancellationToken.None);
        }

        private async Task AnalyseGuardedAsync(string jobId, int run, CancellationToken stoppingToken)
        {
            try { await AnalyseAsync(jobId, run, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }   // run again at the next start
            catch (Exception ex)
            {
                _log.LogError(ex, "Review of match {Id} failed.", jobId);
                Finish(jobId, run, null, ex.Message);
            }
        }

        private async Task AnalyseAsync(string jobId, int run, CancellationToken stoppingToken)
        {
            MatchJob? job = Find(jobId);
            string? pbn = job == null ? null : MatchPbnPath(job);
            if (job == null || pbn == null || !File.Exists(pbn))
            {
                Finish(jobId, run, null, "the match PBN is missing");
                return;
            }
            await PublishAnalysisAsync(job, "pending", null, stoppingToken).ConfigureAwait(false);

            await _analysisSlot.WaitAsync(stoppingToken).ConfigureAwait(false);
            try
            {
                string folder = FolderOf(job);
                string name = Path.GetFileNameWithoutExtension(pbn) + "_analysis.json";
                string summary = Path.Combine(folder, name);

                var watch = Stopwatch.StartNew();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(AnalysisTimeout);
                string played = await File.ReadAllTextAsync(pbn, stoppingToken).ConfigureAwait(false), report;
                try
                {
                    using var content = new StringContent(played, Encoding.UTF8, "text/plain");
                    using var answer = await Cadabra.PostAsync(_options.CadabraUrl!.TrimEnd('/') + "/api/analyse", content, timeout.Token).ConfigureAwait(false);
                    report = await answer.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                    if (!answer.IsSuccessStatusCode)
                    {
                        Finish(jobId, run, null, $"Cadabra answered {(int)answer.StatusCode}: {(report.Length > 300 ? report[..300] : report)}");
                        return;
                    }
                }
                catch (HttpRequestException ex) { Finish(jobId, run, null, $"Cadabra does not answer at {_options.CadabraUrl}: {ex.Message}"); return; }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    Finish(jobId, run, null, $"stopped after {AnalysisTimeout.TotalMinutes:0} minutes");
                    return;
                }
                var doc = JsonNode.Parse(report);
                await File.WriteAllTextAsync(summary, report, stoppingToken).ConfigureAwait(false);
                _log.LogInformation("Match {Id} reviewed in {Seconds:0}s.", jobId, watch.Elapsed.TotalSeconds);
                // Before the review is done: the mail and the report file wait for that, and take the PBN as it is then.
                played = WriteFigures(jobId, run, pbn, played, doc);
                if (!Finish(jobId, run, name, null)) return;   // continued meanwhile: this review is of a run that is gone

                await PublishAnalysisAsync(job, "done", new JsonObject
                {
                    ["analysis"] = ForLivePage(doc),
                    ["pbnText"] = played,
                }, stoppingToken).ConfigureAwait(false);
            }
            finally
            {
                _analysisSlot.Release();
            }
        }

        /// <summary>
        /// Puts the review's figures in the PBN's header, and returns the PBN. Unchanged when the match has been continued
        /// meanwhile, was shown from somebody's own file, or the file cannot be written.
        /// </summary>
        private string WriteFigures(string jobId, int run, string path, string played, JsonNode? report)
        {
            string partial = path + ".partial";
            try
            {
                string with = PbnAnalysis.Add(played, report);
                lock (_gate)   // a match is continued under the same lock, and may then write this file itself
                {
                    var job = _jobs.FirstOrDefault(j => j.Id == jobId);
                    if (job == null || job.Recorded || job.Continued != run || job.State != MatchState.Finished) return played;
                    File.WriteAllText(partial, with, new UTF8Encoding(false));
                    File.Move(partial, path, overwrite: true);
                }
                return with;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("The figures of match {Id} could not be written in its PBN: {Message}", jobId, ex.Message);
                return played;
            }
        }

        /// <summary>
        /// Records the review's end on the job, unless the job has been continued since it started (that run's
        /// review is the one that counts). False when it was not recorded. A failure also tells the live host,
        /// so the finished card stops saying "analysing".
        /// </summary>
        private bool Finish(string jobId, int run, string? file, string? error)
        {
            MatchJob? copy;
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == jobId);
                if (job == null || job.Continued != run || job.State != MatchState.Finished) return false;
                job.Analysis = error == null ? AnalysisState.Done : AnalysisState.Failed;
                job.AnalysisFile = file;
                job.AnalysisError = error;
                Save();
                copy = Clone(job);
            }
            if (error != null)
            {
                _log.LogWarning("Review of match {Id} failed: {Error}", jobId, error);
                _ = PublishAnalysisAsync(copy, "failed", null, CancellationToken.None);
            }
            return true;
        }

        /// <summary>
        /// The report without what it says about a robot's explanations and alerts: whether the explanation or the bid is wrong
        /// cannot be known, so that is for Match Control and the robot's author. The live page's data is as public as the page.
        /// </summary>
        internal static JsonNode? ForLivePage(JsonNode? report)
        {
            if (report?.DeepClone() is not JsonObject open) return report;
            foreach (string name in new[] { "mismatches", "alerts", "unalertedBids" }) open.Remove(name);
            if (open["insights"] is JsonArray insights)
                foreach (var told in insights.Where(i => ((string?)i?["headline"])?.Contains("is often not what its explanation says", StringComparison.Ordinal) == true).ToList())
                    insights.Remove(told);
            return open;
        }

        /// <summary>
        /// Tells the live host about the review: <c>pending</c>, <c>failed</c>, or <c>done</c> with the summary and
        /// the audited PBN. Never fatal: a host that is down leaves the card without figures, nothing else.
        /// </summary>
        private async Task PublishAnalysisAsync(MatchJob job, string state, JsonObject? body, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return;
            string root = _options.PublishUrl.EndsWith('/') ? _options.PublishUrl : _options.PublishUrl + "/";
            try
            {
                using var content = new StringContent(body?.ToJsonString() ?? "{}", Encoding.UTF8, "application/json");
                using var r = await LiveHost.PostAsync($"{root}publish-analysis?matchId={Uri.EscapeDataString(job.Id)}&state={state}", content, token).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode)
                    _log.LogWarning("Live host refused the review of match {Id} ({State}): {Status}", job.Id, state, (int)r.StatusCode);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _log.LogWarning("Live host not told of the review of match {Id} ({State}): {Message}", job.Id, state, ex.Message);
            }
        }
    }
}
