using System.Text;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// The PBN auction of a played Robot Table board, shared by the Robot Table page and
    /// Abra.SeatMatch so the two write the same file a parser reads back.
    ///
    /// <para>Every explained call carries a <c>=n=</c> annotation and a trailing
    /// <c>[Note "n:text"]</c> tag -- the shape <c>PbnFormatter</c> writes and
    /// <c>SimplePbnParser</c> links back onto the bid -- and an alerted call gets the BEN
    /// <c>*</c> note prefix, so the artificial flag survives too. Without the notes a foreign
    /// seat's announced meanings are lost when the board is handed on as text, and its
    /// conventional calls are re-inferred as natural.</para>
    ///
    /// <para>No MAUI dependency: SeatMatch links this file as source.</para>
    /// </summary>
    public static class RobotTablePbn
    {
        /// <summary>
        /// Appends the auction rows (four calls a line) and, when <paramref name="includeNotes"/>,
        /// the <c>=n=</c> annotations and their <c>[Note]</c> tags. The <c>[Auction]</c> tag itself
        /// is the caller's.
        /// </summary>
        public static void AppendAuctionWithNotes(StringBuilder sb, RobotTableResult result, bool includeNotes = true)
        {
            var bids = result.Auction.Bids;
            var notes = new List<string>();

            for (int i = 0; i < result.Calls.Count; i++)
            {
                string call = result.Calls[i];
                var bid = i < bids.Count ? bids[i] : null;
                string note = includeNotes && bid != null ? NoteText(bid) : "";
                if (note.Length > 0)
                {
                    notes.Add(note);
                    call += $" ={notes.Count}=";
                }

                sb.Append(call);
                if (i == result.Calls.Count - 1) sb.AppendLine();
                else if ((i + 1) % 4 == 0) sb.AppendLine();
                else sb.Append(' ');
            }

            for (int n = 0; n < notes.Count; n++)
                sb.AppendLine($"[Note \"{n + 1}:{notes[n]}\"]");
        }

        /// <summary>
        /// A note's text: the explanation with the artificial marker prefixed when the call was
        /// alerted. A double quote would terminate the tag value and a line break would split the
        /// tag across two lines -- both corrupt every tag after it -- so neither survives.
        /// </summary>
        public static string NoteText(PbnBid bid)
        {
            // Authoring provenance ("Board: 457585, Hand: KQ98642.AT762..2") names a hand from an
            // unrelated deal, so in a file someone reviews it reads as a claim about the cards at
            // THIS table. A call whose explanation was nothing but provenance gets no note at all.
            string text = ExplanationProvenance.StripForSending(bid.Explanation)
                .Replace('"', '\'')
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Trim();
            if (bid.IsAlerted && !text.StartsWith(PbnBid.ArtificialNoteMarker, StringComparison.Ordinal))
                text = (PbnBid.ArtificialNoteMarker + " " + text).Trim();
            return text;
        }
    }
}
