using System.Text.RegularExpressions;

namespace SeatApi
{
    /// <summary>
    /// What a Seat API engine's <c>explanation</c> becomes before it is passed on to the other seats (their
    /// <c>meanings</c>) and into the PBN. Kept apart from <c>SeatApiRobot</c> so the tests can link it alone.
    /// </summary>
    public static class SeatExplanationText
    {
        /// <summary>The longest explanation passed on, in characters.</summary>
        public const int MaxLength = 300;

        /// <summary>
        /// An explanation as it is passed on: its first line, without a leading Table Manager call
        /// announcement (<see cref="TmAnnouncementPrefix"/>), at most <see cref="MaxLength"/> characters.
        /// Every explanation of the auction rides on each later request's URL, so one engine's long text can
        /// void a board for the other team: RoboBridge 1.1.2 appends its rule formula after a newline ("At
        /// most 12 points.\n(!(ps0911*pa0012*...", ~2 KB a call) whenever it reads a non-Brill card, and by
        /// West's first call the URL to WBridge5 was 17 KB -- HTTP 414 on board 1 of RoboBridge v WBridge5,
        /// 2026-11-25. The full text stays in the decision log.
        /// </summary>
        public static string? Tidy(string? explanation)
        {
            if (string.IsNullOrEmpty(explanation)) return explanation;
            int newline = explanation.IndexOfAny(new[] { '\r', '\n' });
            string first = (newline >= 0 ? explanation[..newline] : explanation).Trim();
            first = TmAnnouncementPrefix.Replace(first, "", 1).Trim();
            return first.Length <= MaxLength ? first : first[..(MaxLength - 3)].TrimEnd() + "...";
        }

        /// <summary>
        /// The Table Manager line an engine sends with its call, when it reuses that text as the Seat API
        /// <c>explanation</c>: "South bids 2D (Alert). S=0-4, H=5+, ... :: Transfer: 5+ hearts" (RoboBridge,
        /// 2026-12-02), also "South bids 2D Alert." / "Infos." and passes/doubles/redoubles. At a TM table
        /// the call and its alert marker are the protocol; over the Seat API the call is <c>bid</c> and the
        /// alert is <c>alert</c>, so only the text after it is the explanation.
        /// </summary>
        private static readonly Regex TmAnnouncementPrefix = new(
            @"^(north|east|south|west)\s+(bids\s+\S+?|passes|doubles|redoubles)\s*(\(?\s*(alert|infos)\s*\)?\s*[.:]?\s*)*(?=$|\s|[.:])\.?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
