using System.Text;
using Abra.SeatMatch;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// A BBO handviewer link for one room's play of one board: the deal, the players, the auction with
    /// each announced meaning as an alert, and every card in PLAY order -- all inside the URL, so it
    /// opens with nothing running on our side. The live viewer's scoresheet links each result to it.
    ///
    /// <para>The same LIN the site's <c>PbnManager.boardToLin</c> and <c>Brill.DailyReview</c>'s
    /// <c>Handviewer</c> write. It is built from the table's own record rather than a PBN, so the
    /// play order needs no reconstruction: <see cref="RobotDecision"/>s are already in the order the
    /// cards were played.</para>
    /// </summary>
    internal static class HandviewerLink
    {
        private const string Base = "https://www.bridgebase.com/tools/handviewer.html?lin=";

        /// <summary>The link, or null when the room has no deal to show.</summary>
        public static string? Url(RoomResult result, IReadOnlyDictionary<string, string> names, string boardNumber)
        {
            var game = result.Game;
            if (game.Deal == null) return null;

            // LIN numbers the dealer 1=S, 2=W, 3=N, 4=E, and lists the hands S, W, N (the viewer
            // works out East).
            int dealer = game.Dealer switch { PbnPlayer.S => 1, PbnPlayer.W => 2, PbnPlayer.N => 3, _ => 4 };
            string vul = game.Vulnerable switch
            {
                PbnVulnerability.NS => "n",
                PbnVulnerability.EW => "e",
                PbnVulnerability.All => "b",
                _ => "o",
            };

            var sb = new StringBuilder();
            sb.Append("pn|").Append(string.Join(",", new[] { "S", "W", "N", "E" }.Select(s => Text(names.GetValueOrDefault(s, s))))).Append('|');
            sb.Append("md|").Append(dealer)
              .Append(string.Join(",", new[] { PbnPlayer.S, PbnPlayer.W, PbnPlayer.N }.Select(p => Hand(game.GetHandForPlayer(p)))))
              .Append('|');
            sb.Append("rh||");
            sb.Append("ah|Board ").Append(Text(boardNumber)).Append('|');
            sb.Append("sv|").Append(vul).Append('|');

            var bids = result.Table.Auction.Bids;
            for (int i = 0; i < result.Table.Calls.Count; i++)
            {
                string call = result.Table.Calls[i].Trim().ToUpperInvariant() switch
                {
                    "P" or "PASS" => "p",
                    "X" or "D" or "DBL" => "d",
                    "XX" or "R" or "RDBL" => "r",
                    var other => other.Replace("NT", "N", StringComparison.Ordinal),
                };
                sb.Append("mb|").Append(call).Append('|');
                string? explanation = i < bids.Count ? bids[i].Explanation : null;
                // Brill writes "meaning :: rule"; the handviewer shows one line, so the two are joined.
                // Never the authoring provenance ("Board: N, Hand: ..."): a hand from another deal,
                // read by anyone with the link as the bidder's cards.
                string alert = Text(ExplanationProvenance.StripForSending(explanation).Replace(" :: ", " - ", StringComparison.Ordinal));
                if (alert.Length > 0) sb.Append("an|").Append(alert).Append('|');
            }

            foreach (var decision in result.Table.Decisions)
                if (decision.Phase == RobotDecisionPhase.Play && decision.Card is PbnCard card)
                    sb.Append("pc|").Append(card.ToString()).Append('|');

            // A claim: the viewer needs declarer's tricks.
            if (!result.Table.IsPassedOut && result.Table.Decisions.Count(d => d.Phase == RobotDecisionPhase.Play) < 52)
                sb.Append("mc|").Append(result.Table.Tricks).Append('|');

            return Base + Uri.EscapeDataString(sb.ToString());
        }

        private static string Hand(PbnHand? hand)
        {
            if (hand == null) return "";
            string[] suits = hand.ToPbnHandString().Split('.');
            return suits.Length == 4 ? $"S{suits[0]}H{suits[1]}D{suits[2]}C{suits[3]}" : "";
        }

        /// <summary>
        /// Text the handviewer can print: ASCII only (an <c>an|</c> alert is not UTF-8), and no
        /// <c>|</c>, which would close the tag. The same rule as the site's <c>_sanitizeLinText</c>.
        /// </summary>
        private static string Text(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var sb = new StringBuilder();
            foreach (char c in text.Replace('|', '/').Normalize(NormalizationForm.FormD))
            {
                if (c is '\r' or '\n') sb.Append(" / ");
                else if (c >= 0x20 && c <= 0x7E) sb.Append(c);
            }
            return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }
    }
}
