namespace Cadabra
{
    /// <summary>What POST /api/analyse-tournament is asked: every match, with its own report when there is one.</summary>
    public sealed record TournamentRequest(string Title, IReadOnlyList<TournamentMatch> Matches);

    /// <summary>
    /// One match. <paramref name="Home"/> and <paramref name="Away"/> are the teams as the tournament names them: a robot that is
    /// entered on two cards is two teams, and its PBN files may not say which. Home is North/South in the Open room.
    /// </summary>
    public sealed record TournamentMatch(string Title, string Home, string Away, string Pbn, Report? Report = null);

    /// <summary>A whole tournament, robot by robot. A name here is a promise, as in <see cref="Report"/>.</summary>
    public sealed record TournamentReport(int Version, string GeneratedBy, DateTime GeneratedUtc, string Title, int Matches, IReadOnlyList<RobotReport> Robots);

    /// <summary>
    /// One robot in all its matches. Every IMP figure is the robot's own: positive is good for it. <paramref name="Figures"/> is the
    /// sum over the matches that had a report (<paramref name="Analysed"/>), null when none had.
    /// </summary>
    public sealed record RobotReport(
        string Name, int Boards, int Imps, int Analysed, RobotFigures? Figures, DescribedCalls DescribedCalls, IReadOnlyList<Mismatch> Mismatches,
        IReadOnlyList<RobotMatch> Matches, TeamAlerts Alerts, IReadOnlyList<UnalertedBid> UnalertedBids);

    public sealed record RobotFigures(
        int Boards, int Bidding, int Cardplay, int Declared, int Made, int DeclarerVsDd, int DefenceVsDd, int GameAvailable, int GameBid,
        int SlamAvailable, int SlamBid, int OpeningLeads, int LeadsThatCost);

    public sealed record RobotMatch(string Title, string Opponent, int Boards, int Imps, int? Bidding, int? Cardplay);

    /// <summary>From the matches of a tournament to a report for each robot. Nothing is solved here: what needs double dummy comes from the matches' own reports.</summary>
    public static class TournamentAnalyst
    {
        public const int ReportVersion = 1;

        public static TournamentReport Analyse(TournamentRequest request, DateTime utc, CancellationToken ct = default)
        {
            var played = new List<(TournamentMatch Asked, Match Match)>();
            foreach (var asked in request.Matches)
            {
                ct.ThrowIfCancellationRequested();
                var match = Match.Read(asked.Pbn) with { Team1 = asked.Home, Team2 = asked.Away };
                // A robot against itself says nothing about either.
                if (match.Boards.Count > 0 && asked.Home != asked.Away) played.Add((asked, match));
            }
            var (described, mismatches) = Descriptions.Check(played.Select(p => (p.Match, (string?)p.Asked.Title)));
            var (alerts, unalerted) = Alerts.Check(played.Select(p => (p.Match, (string?)p.Asked.Title)));
            var robots = described.Select(d => Robot(d, mismatches.Where(m => m.Team == d.Team).ToList(),
                played.Where(p => p.Asked.Home == d.Team || p.Asked.Away == d.Team).ToList())
                with { Alerts = alerts.First(a => a.Team == d.Team), UnalertedBids = unalerted.Where(b => b.Team == d.Team).ToList() });
            return new TournamentReport(ReportVersion, "Cadabra " + Abra.Shared.AbraInfo.Version, utc, request.Title, played.Count,
                robots.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList());
        }

        private static RobotReport Robot(DescribedCalls described, IReadOnlyList<Mismatch> mismatches, List<(TournamentMatch Asked, Match Match)> played)
        {
            var matches = new List<RobotMatch>();
            var figures = new RobotFigures(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            int analysed = 0;
            foreach (var (asked, match) in played)
            {
                bool home = asked.Home == described.Team;
                int sign = home ? 1 : -1;
                var report = asked.Report is { Split: not null, Teams.Count: 2 } r ? r : null;
                matches.Add(new RobotMatch(asked.Title, home ? asked.Away : asked.Home, match.Boards.Count, sign * match.Boards.Sum(b => b.Imps),
                    sign * report?.Split.Bidding, sign * report?.Split.Cardplay));
                if (report == null) continue;
                analysed++;
                // Team 1 of a report is home, whatever its PBN calls it.
                var t = report.Teams[home ? 0 : 1];
                var leads = report.Leads?.FirstOrDefault(l => l.Team == t.Name && l.Strain == "all");
                figures = new RobotFigures(figures.Boards + report.Split.Boards, figures.Bidding + sign * report.Split.Bidding, figures.Cardplay + sign * report.Split.Cardplay,
                    figures.Declared + t.Declared, figures.Made + t.Made, figures.DeclarerVsDd + t.DeclarerVsDd, figures.DefenceVsDd + t.DefenceVsDd,
                    figures.GameAvailable + t.GameAvailable, figures.GameBid + t.GameBid, figures.SlamAvailable + t.SlamAvailable, figures.SlamBid + t.SlamBid,
                    figures.OpeningLeads + (leads?.Count ?? 0), figures.LeadsThatCost + (leads?.Bad ?? 0));
            }
            return new RobotReport(described.Team, matches.Sum(m => m.Boards), matches.Sum(m => m.Imps), analysed, analysed == 0 ? null : figures, described, mismatches, matches,
                new TeamAlerts(described.Team, 0, 0), Array.Empty<UnalertedBid>());
        }
    }
}
