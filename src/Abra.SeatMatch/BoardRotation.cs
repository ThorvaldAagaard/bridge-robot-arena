using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>Dealer and vulnerability of a board number (1-indexed), by the standard 16-board rotation.</summary>
    public static class BoardRotation
    {
        private static readonly PbnPlayer[] Dealers = { PbnPlayer.N, PbnPlayer.E, PbnPlayer.S, PbnPlayer.W };

        private static readonly PbnVulnerability[] Vulnerabilities =
        {
            PbnVulnerability.None, PbnVulnerability.NS,   PbnVulnerability.EW,   PbnVulnerability.All,
            PbnVulnerability.NS,   PbnVulnerability.EW,   PbnVulnerability.All,  PbnVulnerability.None,
            PbnVulnerability.EW,   PbnVulnerability.All,  PbnVulnerability.None, PbnVulnerability.NS,
            PbnVulnerability.All,  PbnVulnerability.None, PbnVulnerability.NS,   PbnVulnerability.EW,
        };

        public static PbnPlayer GetDealerForBoard(int board) => Dealers[(board - 1) % 4];

        public static PbnVulnerability GetVulnerabilityForBoard(int board) => Vulnerabilities[(board - 1) % 16];
    }
}
