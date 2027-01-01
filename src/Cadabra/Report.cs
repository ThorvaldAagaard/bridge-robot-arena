namespace Cadabra
{
    // What POST /api/analyse answers, as JSON. ABRA's pages draw it, so a name here is a promise: add, do not rename.
    // Every IMP figure is team 1's: positive is good for team 1.

    public sealed record Report(
        int Version, string GeneratedBy, DateTime GeneratedUtc, string Team1, string Team2, int Boards,
        Confidence? Confidence, Split Split, Contracts Contracts, IReadOnlyList<TeamFigures> Teams, IReadOnlyList<Insight> Insights,
        IReadOnlyList<Blunders> Blunders, IReadOnlyList<Leads> Leads, IReadOnlyList<Swing> Swings, IReadOnlyList<Finding> Findings,
        IReadOnlyList<DescribedCalls> DescribedCalls, IReadOnlyList<Mismatch> Mismatches,
        IReadOnlyList<TeamAlerts>? Alerts = null, IReadOnlyList<UnalertedBid>? UnalertedBids = null);

    /// <summary>How sure the result is: IMPs a board, give or take <paramref name="Margin95"/> (95%).</summary>
    public sealed record Confidence(double ImpsPerBoard, double Margin95, bool Decided, int? BoardsNeeded);

    /// <summary>
    /// The match result in two parts: what the contracts were worth double dummy, and what the play did to them.
    /// <paramref name="Unsolved"/> boards are left out of both.
    /// </summary>
    public sealed record Split(int AsPlayed, int Bidding, int Cardplay, int Boards, int Unsolved);

    public sealed record Contracts(Share Same, Share Different);
    public sealed record Share(int Boards, int Imps);

    /// <summary>One team's contracts and tricks. "Available" = makeable double dummy by that side.</summary>
    public sealed record TeamFigures(
        string Name, int Declared, int Made, int MakeableDd, int Partscores, int Games, int GamesMade, int Slams, int SlamsMade,
        int GameAvailable, int GameBid, int SlamAvailable, int SlamBid, int Doubled, int DoubledDown, int DeclarerVsDd, int DefenceVsDd);

    public sealed record Insight(string Headline, string Detail);

    /// <summary>Tricks given away double dummy as declarer or in defence (opening leads apart).</summary>
    public sealed record Blunders(string Team, string Role, string Strain, int Tricks, int Contracts);

    /// <summary>Opening leads: <paramref name="Ddolar"/> = the share that cost nothing double dummy, in percent.</summary>
    public sealed record Leads(string Team, string Strain, int Count, double Ddolar, double? Addolar, int Bad, int TricksLost)
    {
        // The page's name for Count.
        [System.Text.Json.Serialization.JsonPropertyName("leads")] public int Count { get; init; } = Count;
    }

    public sealed record Swing(string Board, int Imps, TableResult Open, TableResult Closed, IReadOnlyList<Finding> Findings);
    public sealed record TableResult(string Contract, string Declarer, string Result);

    /// <summary>One decision (or the two auctions, <paramref name="Room"/> "Both") that differed from the best possible double dummy; a fact about all four hands, not a verdict.</summary>
    public sealed record Finding(string Board, string Room, string Team, string Kind, string Severity, string Message, int Tricks, int Imps);

    /// <summary>
    /// One team's calls against their own explanations. <paramref name="Checked"/> = the explanation states points or suit lengths
    /// that can be read; of those, <paramref name="Near"/> were up to 2 points or 1 card outside, <paramref name="Far"/> more.
    /// </summary>
    public sealed record DescribedCalls(string Team, int Calls, int Explained, int Checked, int Within, int Near, int Far);

    /// <summary>
    /// A call whose hand was far from its explanation <paramref name="Far"/> of the <paramref name="Uses"/> hands it was made with.
    /// <paramref name="Pattern"/>: too often to be chance, so the explanation or the bidding is probably wrong.
    /// </summary>
    public sealed record Mismatch(
        string Team, string Situation, string Call, string Explanation, string Limits, int Far, int Uses, bool Pattern, IReadOnlyList<MismatchExample> Examples);
    public sealed record MismatchExample(string Board, string Room, string Player, string Auction, string Hand, string Difference, string? Match = null);

    /// <summary>One team's bids (not its passes and doubles), and how many of them it alerted.</summary>
    public sealed record TeamAlerts(string Team, int Bids, int Alerted);

    /// <summary>
    /// An artificial bid without an alert: <paramref name="Call"/> after <paramref name="After"/> (the passes before the opening
    /// left out), artificial with <paramref name="Times"/> of the <paramref name="Uses"/> hands it was made with unalerted.
    /// <paramref name="Evidence"/>: "explanation" (the robot says so) or "hand". <paramref name="AlsoAlerted"/>: how often the robot did alert it.
    /// </summary>
    public sealed record UnalertedBid(
        string Team, string Call, string After, string Evidence, string Explanation, int Times, int Uses, int AlsoAlerted, IReadOnlyList<MismatchExample> Examples);
}
