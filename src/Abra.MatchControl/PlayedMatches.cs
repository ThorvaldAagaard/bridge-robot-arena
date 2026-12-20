using System.Net;
using System.Text.RegularExpressions;
using Abra.Pbn;

namespace Abra.MatchControl
{
    /// <summary>
    /// Matches that have been played already, put on the live page from a file (POST /api/played-matches): a PBN, or a match
    /// from BBO Vugraph. SeatMatch shows them (<c>--replay</c>); the teams are not robots on the list.
    /// </summary>
    public static class PlayedMatches
    {
        internal const int MaxBytes = 16 * 1024 * 1024;
        private const string Bbo = "https://www.bridgebase.com/tools/vugraph_linfetch.php?id=";

        /// <summary>
        /// The address of a BBO Vugraph file, from its number, its download link or its viewer link (both stand in BBO's
        /// Vugraph archive); null when it is something else. Nothing but that one address is ever fetched.
        /// </summary>
        internal static string? BboFile(string? link)
        {
            string s = (link ?? "").Trim();
            if (Regex.IsMatch(s, @"^\d{1,9}$")) return Bbo + s;
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || !Regex.IsMatch(u.Host, @"^(www\.)?bridgebase\.com$", RegexOptions.IgnoreCase)) return null;
            var id = Regex.Match(WebUtility.UrlDecode(u.PathAndQuery), @"vugraph_linfetch\.php\?id=(\d{1,9})(?:\D|$)", RegexOptions.IgnoreCase);
            return id.Success ? Bbo + id.Groups[1].Value : null;
        }

        /// <summary>The waits before BBO is asked again: a short failure on the network is usually over in seconds.</summary>
        private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

        /// <summary>
        /// Downloads a BBO Vugraph file. BBO is asked again when it cannot be reached or has trouble itself (5xx), but not after
        /// a timeout or another answer: the operator is waiting, and those seldom get better.
        /// </summary>
        /// <exception cref="FormatException">It cannot be had; the message says why.</exception>
        internal static async Task<byte[]> FetchAsync(HttpClient http, string address, ILogger log, CancellationToken ct, TimeSpan[]? waits = null)
        {
            waits ??= Waits;
            for (int attempt = 0; ; attempt++)
            {
                string why, message;
                try
                {
                    using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) return await ReadAsync(response, ct).ConfigureAwait(false);
                    why = $"HTTP {(int)response.StatusCode}";
                    message = $"BBO answered {why}.";
                    if ((int)response.StatusCode < 500) throw new FormatException(message);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException)
                {
                    why = ex.Message;
                    message = "ABRA cannot reach BBO. Is it connected to the internet? Try again in a minute.";
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new FormatException("BBO does not answer. Try again in a minute."); }
                bool last = attempt >= waits.Length;
                log.LogWarning("BBO Vugraph: {Why}; {Next}.", why, last ? "given up" : $"asked again in {waits[attempt].TotalSeconds:0} s");
                if (last) throw new FormatException(message);
                await Task.Delay(waits[attempt], ct).ConfigureAwait(false);
            }
        }

        private static async Task<byte[]> ReadAsync(HttpResponseMessage response, CancellationToken ct)
        {
            await using var from = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var to = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
            {
                to.Write(buffer, 0, n);
                if (to.Length > MaxBytes) throw new FormatException("The file is too large.");
            }
            return to.ToArray();
        }

        /// <summary>The match to queue. It always goes to the live page: there is nothing else to do with it.</summary>
        internal static MatchJob JobOf(PlayedMatch match, string fileName, string? title, int pace, bool independent)
        {
            var job = new MatchJob
            {
                Recorded = true,
                Home = match.Home,
                Away = match.Away,
                Boards = match.Boards.Count,
                PbnName = fileName,
                Title = string.IsNullOrWhiteSpace(title) ? match.Title ?? $"{match.Home} v {match.Away}" : title.Trim(),
                Pace = pace,
                ParallelRooms = true,
                IndependentRooms = independent,
                TimePerBoard = 0,
                Stream = true,
                CarryHome = match.CarryHome,
                CarryAway = match.CarryAway,
            };
            if (match.LeftOut.Count > 0)
                job.Warnings.Add($"{match.LeftOut.Count} board{(match.LeftOut.Count == 1 ? " is" : "s are")} left out. " + string.Join(" ", match.LeftOut.Take(5)) + (match.LeftOut.Count > 5 ? " ..." : ""));
            return job;
        }
    }
}
