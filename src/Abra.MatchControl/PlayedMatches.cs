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

        /// <summary>Downloads a BBO Vugraph file.</summary>
        /// <exception cref="FormatException">It cannot be had; the message says why.</exception>
        internal static async Task<byte[]> FetchAsync(HttpClient http, string address, CancellationToken ct)
        {
            try
            {
                using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new FormatException($"BBO answered HTTP {(int)response.StatusCode}.");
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
            catch (HttpRequestException ex) { throw new FormatException($"BBO does not answer: {ex.Message}"); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new FormatException("BBO does not answer."); }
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
