using System.Text;
using System.Text.Json;
using SeatApi;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// The identity a Robot Table SESSION files its boards under, so they appear in the
    /// service's archive (<c>/pbn</c>) the way a challenge's boards do: one heading, the
    /// session's boards listed beneath it in board order, one combined PBN to download.
    ///
    /// <para><see cref="Session"/> is the filename stem shared by every board of the session and
    /// <see cref="EventName"/> the [Event] each carries. The service groups the archive by
    /// filename with the trailing "_b&lt;N&gt;" stripped, so the session name must be the whole
    /// of the stem and the board number must be the whole of the suffix -- that is what
    /// <see cref="LabelFor"/> guarantees.</para>
    /// </summary>
    public sealed record RobotTableArchive(string Session, string EventName)
    {
        public const string DefaultEventName = "Robot Table";

        /// <summary>
        /// One archive group per run of the page. A stamp rather than a bare "RobotTable" so
        /// today's session does not overwrite last week's board 5, and minute-resolution rather
        /// than second so the boards of one sitting stay together.
        /// </summary>
        public static RobotTableArchive ForSession(DateTime startedAt, string? eventName = null)
            => new($"RobotTable_{startedAt:yyyyMMdd-HHmm}", eventName ?? DefaultEventName);

        /// <summary>
        /// The filename for one board of the session. The board tag is reduced to its leading
        /// digits ("5 (Closed)" is board 5) because the service's grouping strips exactly
        /// "_b&lt;digits&gt;"; a tag with no leading digit keeps its sanitised self, which costs
        /// that board its own group but never leaves it unnamed.
        /// </summary>
        public string LabelFor(string boardNumber)
        {
            string board = boardNumber ?? "";
            string digits = new string(board.TakeWhile(char.IsDigit).ToArray());
            string suffix = digits.Length > 0
                ? digits
                : new string(board.Where(char.IsLetterOrDigit).ToArray());
            return suffix.Length > 0 ? $"{Session}_b{suffix}" : Session;
        }
    }

    /// <summary>
    /// Files a finished Robot Table board with Brill.Service, over the same filename the seats'
    /// own <c>/play</c> requests have been writing to.
    ///
    /// <para>It exists because the service's end-of-board save only fires if the LAST card was
    /// asked of IT. At a mixed table -- Lia in one seat, Brill in the other three -- a foreign
    /// engine often decides the thirteenth trick, and then nobody writes the board at all; and a
    /// save that fires one card early sees only two of the four hands, so it stores a deal with
    /// two twelve-card holdings and a trick count short of the real one. One finalize with the
    /// whole deal settles both: complete hands, the true result, the seat names, and the
    /// session's [Event].</para>
    ///
    /// <para>Best effort. The board has already been played and shown; a service that refuses
    /// the snapshot costs an archived PBN and nothing else, so every failure comes back as text
    /// for the status line rather than as an exception.</para>
    /// </summary>
    public static class RobotTableArchiver
    {
        // Accepts the ASP.NET Core dev certificate, exactly as BrillServiceSeatRobot does: a
        // table pointed at https://localhost otherwise fails validation on this one request
        // after playing the whole board successfully.
        private static readonly HttpClient Http = new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        })
        { Timeout = TimeSpan.FromSeconds(30) };

        /// <summary>
        /// The base URL to file with: the first seat played by a Brill.Service robot. A table
        /// with no such seat (all in-process, or all foreign) has no service holding the board's
        /// logs either, so there is nothing to file and nowhere to file it.
        /// </summary>
        public static string? ServiceBaseUrl(IEnumerable<ISeatRobot> robots)
            => robots.OfType<BrillServiceSeatRobot>()
                     .Select(r => r.BaseUrl)
                     .FirstOrDefault(url => !string.IsNullOrWhiteSpace(url));

        /// <summary>
        /// Sends the finished board to <c>POST /pbn/finalize</c>. Returns a one-line status for
        /// the page, or null when the board is not one to archive (passed out, or no service
        /// seat at the table).
        /// </summary>
        public static async Task<string?> FileAsync(
            RobotTableArchive archive,
            PbnGame game,
            RobotTableResult result,
            IReadOnlyDictionary<PbnPlayer, ISeatRobot> robots,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(archive);
            ArgumentNullException.ThrowIfNull(game);
            ArgumentNullException.ThrowIfNull(result);

            string? baseUrl = ServiceBaseUrl(robots.Values);
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;

            // A passed-out board has no contract, and /pbn/finalize derives the contract from
            // the auction -- it answers 400 rather than filing one. Nothing is lost: there is no
            // play to record.
            if (result.IsPassedOut || game.Deal == null) return null;

            string board = string.IsNullOrWhiteSpace(game.Board) ? "1" : game.Board;
            string label = archive.LabelFor(board);
            var playedCards = result.PlayedTricks.SelectMany(t => t.Cards).ToList();

            var body = new Dictionary<string, string>
            {
                ["board"] = board,
                ["dealer"] = game.Dealer.ToChar().ToString(),
                ["vul"] = SeatRobotEncoding.ToVulnerability(game.Vulnerable),
                // The calls are held as "Pass"/"X"/"XX", which the service's auction parser does
                // not read ("Invalid bid 'PASS'"); send the same "--"/"Db"/"Rd" form /bid gets.
                ["ctx"] = SeatRobotEncoding.ToContext(result.Calls),
                ["played"] = SeatRobotEncoding.ToPlayed(playedCards),
                // The full deal, so the saved board carries four thirteen-card hands however
                // many cards the service itself was asked for.
                ["deal"] = game.Deal.ToPbnDealString(),
                ["pbn_label"] = label,
                ["event"] = archive.EventName,
                ["north"] = SeatName(robots, PbnPlayer.N),
                ["east"] = SeatName(robots, PbnPlayer.E),
                ["south"] = SeatName(robots, PbnPlayer.S),
                ["west"] = SeatName(robots, PbnPlayer.W),
            };

            try
            {
                using var content = new StringContent(
                    JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using var response = await Http.PostAsync(
                    $"{baseUrl.TrimEnd('/')}/pbn/finalize", content, cancellationToken);

                if (response.IsSuccessStatusCode)
                    return $"Filed as {label}.pbn under \"{archive.EventName}\".";

                string detail = await response.Content.ReadAsStringAsync(cancellationToken);
                if (detail.Length > 200) detail = detail.Substring(0, 200) + "...";
                return $"Not archived: HTTP {(int)response.StatusCode} from {baseUrl} -- {detail}";
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                return $"Not archived: {ex.GetType().Name}: {ex.Message}";
            }
        }

        private static string SeatName(IReadOnlyDictionary<PbnPlayer, ISeatRobot> robots, PbnPlayer seat)
            => robots.TryGetValue(seat, out var robot) ? robot.Name : seat.ToString();
    }
}
