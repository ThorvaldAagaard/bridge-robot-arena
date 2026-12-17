namespace Abra.Pbn
{
    public record PbnHand
    {
        private int? _hcp = null;
        public IReadOnlyList<PbnCard> Spades { get; init; }
        public IReadOnlyList<PbnCard> Hearts { get; init; }
        public IReadOnlyList<PbnCard> Diamonds { get; init; }
        public IReadOnlyList<PbnCard> Clubs { get; init; }
        public int TotalCards => Spades.Count + Hearts.Count + Diamonds.Count + Clubs.Count;
        public IEnumerable<PbnCard> AllCards() => Spades.Concat(Hearts).Concat(Diamonds).Concat(Clubs);
        public int CountAces() => AllCards().Count(card => card.Rank == PbnRank.Ace);
        public int CountKings() => AllCards().Count(card => card.Rank == PbnRank.King);
        // Default constructor for creating an empty hand
        // You will need to add an Hcp property (or change the existing method to a property)
        public int Hcp
        {
            get
            {
                // If the value has already been calculated, return it immediately.
                if (_hcp.HasValue)
                {
                    return _hcp.Value;
                }

                // --- First-time calculation ---
                int calculatedHcp = 0;
                foreach (var card in GetAllCards())
                {
                    switch (card.Rank)
                    {
                        case PbnRank.Ace: calculatedHcp += 4; break;
                        case PbnRank.King: calculatedHcp += 3; break;
                        case PbnRank.Queen: calculatedHcp += 2; break;
                        case PbnRank.Jack: calculatedHcp += 1; break;
                    }
                }

                // Store the result in our private backing field for next time.
                _hcp = calculatedHcp;

                return _hcp.Value;
            }
        }
        public PbnHand()
        {
            Spades = new List<PbnCard>();
            Hearts = new List<PbnCard>();
            Diamonds = new List<PbnCard>();
            Clubs = new List<PbnCard>();
        }

        // 3. The main constructor now does all the work of sorting cards into suits.
        public PbnHand(IEnumerable<PbnCard> allCards)
        {
            // Group the cards by suit and create new, sorted lists for each property.
            var cardsBySuit = allCards.GroupBy(c => c.Suit).ToDictionary(g => g.Key, g => g.ToList());

            // Use GetValueOrDefault to safely handle empty suits.
            Spades = cardsBySuit.GetValueOrDefault(PbnSuit.Spades, new List<PbnCard>());
            Hearts = cardsBySuit.GetValueOrDefault(PbnSuit.Hearts, new List<PbnCard>());
            Diamonds = cardsBySuit.GetValueOrDefault(PbnSuit.Diamonds, new List<PbnCard>());
            Clubs = cardsBySuit.GetValueOrDefault(PbnSuit.Clubs, new List<PbnCard>());
        }

        // 4. The string parsing constructor now delegates to the main constructor.
        public PbnHand(string pbnHandString) : this(ParsePbnHandString(pbnHandString))
        {
        }
        // 5. Create a static private helper for parsing to keep constructors clean.
        private static IEnumerable<PbnCard> ParsePbnHandString(string pbnHandString)
        {
            if (string.IsNullOrEmpty(pbnHandString))
            {
                yield break; // Return an empty collection
            }

            var suitStrings = pbnHandString.Split('.');
            var pbnSuitsInOrder = new[] { PbnSuit.Spades, PbnSuit.Hearts, PbnSuit.Diamonds, PbnSuit.Clubs };

            for (int i = 0; i < suitStrings.Length && i < 4; i++)
            {
                PbnSuit currentSuit = pbnSuitsInOrder[i];
                string rankString = suitStrings[i];
                char suitChar = currentSuit.ToChar();

                foreach (char rankChar in rankString)
                {
                    // A void written out instead of left empty: '-' or a dash (Q-Plus writes
                    // U+2014). It holds no card; without this the rank lookup threw.
                    if (rankChar is '-' or '–' or '—') continue;
                    yield return new PbnCard($"{suitChar}{rankChar}");
                }
            }
        }

        /// <summary>
        /// Returns a single collection containing all 13 cards in the hand.
        /// This is useful for validation, counting, and creating sub-decks.
        /// </summary>
        /// <returns>An IEnumerable of all PbnCard objects in the hand.</returns>
        public IEnumerable<PbnCard> GetAllCards()
        {
            // Using yield return is highly efficient for iterating.
            foreach (var card in Spades) yield return card;
            foreach (var card in Hearts) yield return card;
            foreach (var card in Diamonds) yield return card;
            foreach (var card in Clubs) yield return card;
        }
        public string FormatSuit(PbnSuit suit)
        {
            switch (suit)
            {
                case PbnSuit.Spades:
                    return FormatCardList(this.Spades);
                case PbnSuit.Hearts:
                    return FormatCardList(this.Hearts);
                case PbnSuit.Diamonds:
                    return FormatCardList(this.Diamonds);
                case PbnSuit.Clubs:
                    return FormatCardList(this.Clubs);
                default:
                    return ""; // Should not happen
            }
        }

        private string FormatCardList(IReadOnlyList<PbnCard> suitCards) => suitCards == null || !suitCards.Any() ? "" : string.Join("", suitCards.OrderByDescending(c => c.Rank).Select(c => c.Rank.ToChar()));
        public string ToPbnHandString() => $"{FormatCardList(Spades)}.{FormatCardList(Hearts)}.{FormatCardList(Diamonds)}.{FormatCardList(Clubs)}";
        public override string ToString() => ToPbnHandString();
        public IReadOnlyList<PbnCard> GetCardsInSuit(PbnSuit suit) => suit switch
        {
            PbnSuit.Spades => Spades,
            PbnSuit.Hearts => Hearts,
            PbnSuit.Diamonds => Diamonds,
            PbnSuit.Clubs => Clubs,
            _ => new List<PbnCard>()
        };
        /// <summary>
        /// Calculates the total HCP of all cards in the hand that are NOT keycards
        /// with respect to a given trump suit.
        /// </summary>
        public int HcpOfNonKeycards(PbnSuit trumpSuit)
        {
            int nonKeycardHcp = 0;
            // Build the trump-king card only for real suits. For NoTrump (5NT keycard
            // ask, NT slams) there is no trump suit -- all four kings are non-keycards.
            PbnCard? trumpKing = (trumpSuit == PbnSuit.Spades || trumpSuit == PbnSuit.Hearts
                || trumpSuit == PbnSuit.Diamonds || trumpSuit == PbnSuit.Clubs)
                ? new PbnCard(trumpSuit, PbnRank.King)
                : null;

            foreach (var card in GetAllCards())
            {
                // An Ace is always a keycard, so we skip it.
                if (card.Rank == PbnRank.Ace) continue;

                // The trump King is a keycard, so we skip it.
                if (trumpKing != null && card.Equals(trumpKing)) continue;

                // If we're here, the card is not a keycard. Add its HCP value.
                switch (card.Rank)
                {
                    // Note: King case only triggers for non-trump Kings (or all Kings in NT).
                    case PbnRank.King: nonKeycardHcp += 3; break;
                    case PbnRank.Queen: nonKeycardHcp += 2; break;
                    case PbnRank.Jack: nonKeycardHcp += 1; break;
                }
            }
            return nonKeycardHcp;
        }
        // Inside your PbnHand record

        // The WithAddedCards method is now much simpler.
        public PbnHand WithAddedCards(IEnumerable<PbnCard> cardsToAdd)
        {
            var combinedList = this.GetAllCards().Concat(cardsToAdd);
            return new PbnHand(combinedList);
        }
    }
}
