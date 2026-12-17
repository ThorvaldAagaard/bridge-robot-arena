using System.Text;
using Abra.Pbn;

namespace SeatApi
{
    /// <summary>
    /// The wire encodings every seat robot reached over HTTP shares -- BEN's, and the ones <c>the Seat Robot
    /// API</c> hands to an external engine's developer. Kept in one place so a Brill.Service seat and a foreign
    /// seat cannot drift apart on what "--" or "Db" means: the same auction string is sent to both, and either
    /// may answer in either dialect.
    /// </summary>
    internal static class SeatRobotEncoding
    {
        /// <summary>
        /// The auction as concatenated two-character tokens, dealer first: "--" pass, "Db"
        /// double, "Rd" redouble, notrump "N" (never "NT"). Empty when nobody has called.
        /// </summary>
        public static string ToContext(IReadOnlyList<string> auction)
        {
            var sb = new StringBuilder();
            foreach (var bid in auction)
            {
                switch (bid)
                {
                    case "Pass" or "P": sb.Append("--"); break;
                    case "X": sb.Append("Db"); break;
                    case "XX": sb.Append("Rd"); break;
                    default: sb.Append(bid); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// What <paramref name="seat"/> may be told about the calls so far, as the <c>meanings</c>
        /// query value: a JSON array of strings index-aligned with the <c>ctx</c> tokens.
        ///
        /// By default only the OPPONENTS' explanations are sent. The entries for the seat's own
        /// calls and its PARTNER's are <c>""</c>: partner's explanation is unauthorised
        /// information -- a player may not use it, behind screens never hears it, and a robot
        /// could not help using it. Brill's own engine withholds it the same way
        /// (<c>usePartnerExplanations</c>, off by default). <paramref name="includePartner"/> is
        /// the setting for a table whose conditions of contest permit the exchange; then partner's
        /// entries are sent too (the seat's own stay blank -- it knows what it meant).
        ///
        /// Entries are blanked, never dropped: entry i must keep describing token i. Returns null
        /// when no entry the seat may see carries text, so the parameter is left off the request
        /// rather than sent as a row of blanks. Only the SIDE matters, so a card request may pass
        /// either the seat the card comes from or the one deciding it -- declarer and dummy are
        /// partners.
        /// </summary>
        public static string? ToMeanings(IReadOnlyList<string> auction, IReadOnlyList<string?> explanations,
            PbnPlayer dealer, PbnPlayer seat, bool includePartner = false)
        {
            var entries = new string[auction.Count];
            bool anyText = false;
            for (int i = 0; i < entries.Length; i++)
            {
                // Clockwise from the dealer: i % 4 == 0 is the dealer, 2 the dealer's partner.
                var bidder = dealer;
                for (int step = 0; step < i % 4; step++) bidder = bidder.GetNextPlayer();

                bool visible = bidder != seat && (includePartner || bidder != seat.GetPartner());
                // Authoring provenance ("Board: 529881, Hand: ...") is never sent to another engine.
                string text = visible && i < explanations.Count ? ExplanationProvenance.StripForSending(explanations[i]) : "";
                entries[i] = text;
                anyText |= text.Length > 0;
            }

            return anyText ? System.Text.Json.JsonSerializer.Serialize(entries) : null;
        }

        /// <summary>True when some entry of a <c>meanings</c> array is ALERTED (opens with the artificial marker <c>*</c>).</summary>
        public static bool HasAlert(string meaningsJson)
            => (System.Text.Json.JsonSerializer.Deserialize<string?[]>(meaningsJson) ?? Array.Empty<string?>())
                .Any(e => e != null && e.TrimStart().StartsWith(Abra.Pbn.PbnBid.ArtificialNoteMarker, StringComparison.Ordinal));

        /// <summary>
        /// A <c>meanings</c> array with the alerts taken off and the explanations kept: <c>"* Strong,
        /// artificial"</c> becomes <c>"Strong, artificial"</c>, and a bare <c>"*"</c> becomes <c>""</c>.
        /// For a server whose engine stops for a human on an alert (<c>"manualAlerts": true</c>).
        /// Null when no entry has text left.
        /// </summary>
        public static string? WithoutAlerts(string meaningsJson)
        {
            var entries = System.Text.Json.JsonSerializer.Deserialize<string?[]>(meaningsJson) ?? Array.Empty<string?>();
            string marker = Abra.Pbn.PbnBid.ArtificialNoteMarker;
            var stripped = entries.Select(e =>
            {
                string text = (e ?? "").Trim();
                return text.StartsWith(marker, StringComparison.Ordinal) ? text[marker.Length..].Trim() : text;
            }).ToArray();
            return stripped.Any(t => t.Length > 0) ? System.Text.Json.JsonSerializer.Serialize(stripped) : null;
        }

        /// <summary>Every card so far, in play order across the whole deal: "SAS2S5SK".</summary>
        public static string ToPlayed(IEnumerable<PbnCard> cardsPlayed)
            => string.Concat(cardsPlayed.Select(c => $"{c.Suit.ToChar()}{c.Rank.ToChar()}"));

        /// <summary>
        /// "None" / "NS" / "EW" / "All". <see cref="PbnVulnerability.Unknown"/> becomes "None"
        /// rather than the PBN "-", which a spec-conformant server rejects as unreadable.
        /// </summary>
        public static string ToVulnerability(PbnVulnerability vulnerability)
            => vulnerability == PbnVulnerability.Unknown ? "None" : vulnerability.ToPbnString();

        /// <summary>
        /// Accepts a call in either dialect and returns the PBN token. Brill.Service answers "Pass"/"X"/"XX"; a
        /// BEN-compatible engine answers "--"/"Db"/"Rd" -- the same encoding it expects in `ctx` -- so a seat
        /// robot must read both. See the Seat Robot API.
        /// </summary>
        public static string NormaliseBid(string bid)
        {
            bid = bid.Trim();
            if (bid == "--" || bid.Equals("Pass", StringComparison.OrdinalIgnoreCase) || bid.Equals("P", StringComparison.OrdinalIgnoreCase))
                return "Pass";
            if (bid.Equals("Db", StringComparison.OrdinalIgnoreCase) || bid.Equals("X", StringComparison.OrdinalIgnoreCase)
                || bid.Equals("Dbl", StringComparison.OrdinalIgnoreCase) || bid.Equals("Double", StringComparison.OrdinalIgnoreCase))
                return "X";
            if (bid.Equals("Rd", StringComparison.OrdinalIgnoreCase) || bid.Equals("XX", StringComparison.OrdinalIgnoreCase)
                || bid.Equals("Rdbl", StringComparison.OrdinalIgnoreCase) || bid.Equals("Redouble", StringComparison.OrdinalIgnoreCase))
                return "XX";
            // "1NT" is the other common spelling of a notrump call; PbnBid wants "1N".
            bid = bid.ToUpperInvariant();
            return bid.Length == 3 && bid.EndsWith("NT", StringComparison.Ordinal) ? bid.Substring(0, 2) : bid;
        }

        /// <summary>
        /// Reads a two-character card ("SA", "HK", "DT", "C2") into a <see cref="PbnCard"/>,
        /// naming the seat when the text is unreadable. A foreign engine's typo must fail here
        /// with the string it actually sent, not as a bare KeyNotFoundException from the parser.
        /// </summary>
        public static PbnCard ParseCard(string? card, PbnPlayer seat)
        {
            string text = (card ?? "").Trim().ToUpperInvariant();
            if (text.Length != 2)
                throw new InvalidOperationException($"Unreadable card \"{card}\" for {seat}.");
            try
            {
                return new PbnCard(text);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Unreadable card \"{card}\" for {seat}: {ex.Message}", ex);
            }
        }
    }
}
