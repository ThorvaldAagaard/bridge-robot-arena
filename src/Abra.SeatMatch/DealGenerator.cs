using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// Deals a board from its number: the same number always gives the same 52 cards. The order of the deck,
    /// the shuffle and the dealing are fixed, because changing any of them changes every numbered board.
    /// </summary>
    public static class DealGenerator
    {
        private static readonly PbnSuit[] Suits = { PbnSuit.Spades, PbnSuit.Hearts, PbnSuit.Diamonds, PbnSuit.Clubs };

        public static Dictionary<PbnPlayer, PbnHand> GenerateHands(int seed)
        {
            var rng = new Random(seed);
            var deck = new List<PbnCard>(52);
            foreach (var suit in Suits)
                foreach (var rank in Enum.GetValues<PbnRank>())
                    if (rank != PbnRank.Unknown) deck.Add(new PbnCard(suit, rank));

            for (int n = deck.Count - 1; n > 0; n--)
            {
                int k = rng.Next(n + 1);
                (deck[k], deck[n]) = (deck[n], deck[k]);
            }

            return new[] { PbnPlayer.N, PbnPlayer.E, PbnPlayer.S, PbnPlayer.W }.ToDictionary(
                player => player, player => new PbnHand(deck.Where((_, i) => i % 4 == (int)player).ToList()));
        }
    }
}
