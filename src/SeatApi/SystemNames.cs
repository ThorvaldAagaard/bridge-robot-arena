namespace SeatApi
{
    /// <summary>
    /// Names a bidding system has been known by. A system is named after its folder under
    /// <c>BiddingSystem/Systems</c> and its packaged <c>&lt;name&gt;.system.bin</c>; when a folder is renamed,
    /// the old name lives on in places the repo does not control -- PBN files recorded with
    /// <c>[BidSystemNS "GIB"]</c>, a deployed client or script that still sends it, a match folder
    /// generated before the rename. Every point that turns an EXTERNAL name into a system passes it
    /// through <see cref="Canonical"/>, so the old name keeps working instead of silently falling back
    /// to Brill's system.
    /// </summary>
    public static class SystemNames
    {
        private static readonly Dictionary<string, string> Renamed = new(StringComparer.OrdinalIgnoreCase)
        {
            // 2026-10-16: GIB as played on BBO (also read for BBOBen, BridgeBaron and Rusty) --
            // "GIB" alone was easy to confuse with GIB620, the local GIB 6.20 robot's exact card.
            ["GIB"] = "BBOGib",
            // 2026-10-16: named after the card BEN plays (ben/BBA/CC/BEN-21GF.bbsa), since BEN ships others.
            ["BEN"] = "BEN-21GF",
        };

        /// <summary>The current name for <paramref name="name"/>: itself unless it is a retired name.</summary>
        public static string Canonical(string name)
            => name != null && Renamed.TryGetValue(name.Trim(), out var current) ? current : name!;
    }
}
