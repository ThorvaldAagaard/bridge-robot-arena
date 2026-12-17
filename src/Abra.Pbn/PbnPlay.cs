namespace Abra.Pbn
{
    public record PbnPlay
    {
        public PbnPlayer OpeningLeadPlayer { get; set; }
        public List<PbnTrick> Tricks { get; set; } = new List<PbnTrick>();
        public string? Comment { get; set; }
        public PbnPlay(PbnPlayer firstPlayerToLead) { OpeningLeadPlayer = firstPlayerToLead; }
        public void AddTrick(PbnTrick trick) { Tricks.Add(trick); }

        [System.Text.Json.Serialization.JsonConstructor] // Explicitly tell the serializer to use this
        public PbnPlay()
        {
            // This constructor can be empty. The serializer will create the object
            // and then set the properties from the JSON data.
        }
        // Inside public record PbnPlay { ... }

        /// <summary>
        /// Formats the play of the hand into a human-readable string with columns
        /// for each player, suitable for console output or logging.
        /// </summary>
        /// <returns>A formatted string representing the play trick-by-trick.</returns>
        public string ToSpacedString()
        {
            if (Tricks == null || !Tricks.Any())
            {
                return "No cards played.";
            }

            var sb = new System.Text.StringBuilder();

            // --- Create the Header ---
            sb.AppendLine("  N      E      S      W");
            sb.AppendLine("--------------------------");

            PbnPlayer playerToLead = this.OpeningLeadPlayer;

            // --- Append all the tricks ---
            for (int i = 0; i < Tricks.Count; i++)
            {
                var trick = Tricks[i];
                if (trick.PlayedCards == null || !trick.PlayedCards.Any()) continue;

                // Append the cards of the trick
                sb.Append(string.Join("  ", trick.PlayedCards.Select(c => c.ToString().PadRight(5))));
                sb.AppendLine();

            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Formats the play in standard PBN file format.
        /// Each line is one trick with 4 cards in fixed column order (opening leader first,
        /// then clockwise). Cards are formatted as uppercase suit + rank (e.g., "DK", "SA").
        /// </summary>
        /// <returns>A PBN-formatted string of the play record.</returns>
        public string ToPbnString()
        {
            if (Tricks == null || !Tricks.Any())
                return "";

            // Fixed column order: opening leader, then clockwise
            var columnPlayers = new PbnPlayer[4];
            var col0 = OpeningLeadPlayer;
            for (int c = 0; c < 4; c++)
            {
                columnPlayers[c] = col0;
                col0 = col0.GetNextPlayer();
            }

            var sb = new System.Text.StringBuilder();

            for (int i = 0; i < Tricks.Count; i++)
            {
                var trick = Tricks[i];
                if (trick.PlayedCards == null || !trick.PlayedCards.Any()) continue;

                if (i > 0) sb.AppendLine();

                // Build lookup: player -> card
                var byPlayer = new Dictionary<PbnPlayer, PbnPlayedCard>();
                foreach (var pc in trick.PlayedCards)
                    byPlayer[pc.Player] = pc;

                // Output in fixed column order
                for (int c = 0; c < 4; c++)
                {
                    if (c > 0) sb.Append(' ');
                    if (byPlayer.TryGetValue(columnPlayers[c], out var pc))
                        sb.Append(pc.Card?.ToPbnPlayString() ?? "-");
                    else
                        sb.Append('-');
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Formats a list of played cards with player info in standard PBN file format.
        /// Each line is one trick with 4 cards in fixed column order based on opening leader.
        /// Cards are formatted as uppercase suit + uppercase rank (e.g., "DK", "SA", "H7").
        /// </summary>
        /// <param name="cardsPlayed">List of (player, card) pairs in the order they were played.</param>
        /// <param name="openingLeader">The player who made the opening lead (determines column order).</param>
        /// <returns>A PBN-formatted string of the play record.</returns>
        public static string FormatCardsAsPbn(IReadOnlyList<(PbnPlayer Player, PbnCard Card)> cardsPlayed, PbnPlayer openingLeader)
        {
            if (cardsPlayed == null || cardsPlayed.Count == 0)
                return "";

            // Column order is: openingLeader, then clockwise (next, next, next)
            var columnOrder = new PbnPlayer[4];
            var current = openingLeader;
            for (int i = 0; i < 4; i++)
            {
                columnOrder[i] = current;
                current = current.GetNextPlayer();
            }

            var sb = new System.Text.StringBuilder();
            for (int trick = 0; trick < 13 && trick * 4 < cardsPlayed.Count; trick++)
            {
                if (trick > 0) sb.AppendLine();

                // Collect the 4 cards of this trick into a dictionary by player
                var trickCards = new Dictionary<PbnPlayer, PbnCard>();
                for (int i = 0; i < 4 && (trick * 4 + i) < cardsPlayed.Count; i++)
                {
                    var (player, card) = cardsPlayed[trick * 4 + i];
                    trickCards[player] = card;
                }

                // Output in fixed column order
                for (int col = 0; col < 4; col++)
                {
                    if (col > 0) sb.Append(' ');
                    if (trickCards.TryGetValue(columnOrder[col], out var card))
                        sb.Append(card.ToPbnPlayString());
                    else
                        sb.Append('-'); // Shouldn't happen in complete tricks
                }
            }
            return sb.ToString();
        }
    }

}
