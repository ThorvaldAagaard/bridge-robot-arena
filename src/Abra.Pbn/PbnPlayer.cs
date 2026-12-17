namespace Abra.Pbn
{
    public enum PbnPlayer { N, E, S, W, Unknown }

    public static class PbnPlayerExtensions
    {
        public static IEnumerable<PbnPlayer> AllPlayers => new[] { PbnPlayer.N, PbnPlayer.E, PbnPlayer.S, PbnPlayer.W };
        public static PbnPlayer GetNextPlayer(this PbnPlayer currentPlayer)
        {
            return currentPlayer switch
            {
                PbnPlayer.N => PbnPlayer.E,
                PbnPlayer.E => PbnPlayer.S,
                PbnPlayer.S => PbnPlayer.W,
                PbnPlayer.W => PbnPlayer.N,
                _ => PbnPlayer.Unknown
            };
        }
        public static PbnPlayer GetPartner(this PbnPlayer player)
        {
            return player switch
            {
                PbnPlayer.N => PbnPlayer.S,
                PbnPlayer.S => PbnPlayer.N,
                PbnPlayer.E => PbnPlayer.W,
                PbnPlayer.W => PbnPlayer.E,
                _ => PbnPlayer.Unknown
            };
        }
        public static bool IsNorthSouth(this PbnPlayer player)
        {
            return player == PbnPlayer.N || player == PbnPlayer.S;
        }
        public static bool IsEastWest(this PbnPlayer player)
        {
            return player == PbnPlayer.E || player == PbnPlayer.W;
        }
        public static PbnPlayer GetLHO(this PbnPlayer player) => GetNextPlayer(player);
        public static PbnPlayer GetRHO(this PbnPlayer player) => GetPartner(player).GetNextPlayer();
        public static char ToChar(this PbnPlayer player)
        {
            return player switch
            {
                PbnPlayer.N => 'N',
                PbnPlayer.E => 'E',
                PbnPlayer.S => 'S',
                PbnPlayer.W => 'W',
                _ => '?'
            };
        }
        /// <summary>
        /// Attempts to parse a string representation of a player into a PbnPlayer enum.
        /// This method is case-insensitive.
        /// </summary>
        /// <param name="playerString">The string to parse (e.g., "N", "s", "West").</param>
        /// <param name="player">When this method returns, contains the parsed PbnPlayer enum value if the conversion succeeded, or PbnPlayer.Unknown if it failed.</param>
        /// <returns>true if the conversion succeeded; otherwise, false.</returns>
        public static bool TryParse(string? playerString, out PbnPlayer player)
        {
            if (string.IsNullOrWhiteSpace(playerString))
            {
                player = PbnPlayer.Unknown;
                return false;
            }

            switch (playerString.Trim().ToUpperInvariant())
            {
                case "N":
                case "NORTH":
                    player = PbnPlayer.N;
                    return true;
                case "E":
                case "EAST":
                    player = PbnPlayer.E;
                    return true;
                case "S":
                case "SOUTH":
                    player = PbnPlayer.S;
                    return true;
                case "W":
                case "WEST":
                    player = PbnPlayer.W;
                    return true;
                default:
                    player = PbnPlayer.Unknown;
                    return false;
            }
        }
    }
    public static class PbnPlayerSeatExtensions // Helper for seat index
    {
        public static int GetSeatIndex(this PbnPlayer player)
        {
            return player switch
            {
                PbnPlayer.N => 0,
                PbnPlayer.E => 1,
                PbnPlayer.S => 2,
                PbnPlayer.W => 3,
                _ => -1 // Unknown
            };
        }
    }


}
