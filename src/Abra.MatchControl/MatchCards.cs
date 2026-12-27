using System.Diagnostics;
using System.Text.Json;
using Abra.Shared;

namespace Abra.MatchControl
{
    /// <summary>What SeatMatch <c>--show-cards</c> says about one team (Abra.SeatMatch/ShowCards.cs).</summary>
    public sealed record SentCards(string Name, string? Plays, string? Carding, string? TheirSystem, string? TheirCarding,
        IReadOnlyList<string> Sent, IReadOnlyList<string> Notes, string? Session, bool Lists, bool ByName, bool Prefers, string? Error, string? KnownAs = null, string? Assumes = null, bool CannotBeTold = false);

    /// <summary>
    /// Whether a team's idea of its opponents fits what they play. <c>Quality</c>: <c>exact</c>, <c>nearest</c>, <c>generic</c>,
    /// <c>different</c> (told a card that is not theirs nor near it), <c>check</c> (by name, but they play another card than they
    /// are known by), <c>name</c> (goes by the opponents' name, with settings of
    /// its own), <c>unconfirmed</c> (sent, but its server does not say that it reads the name), <c>none</c> (told nothing),
    /// <c>silent</c> (its server did not answer).
    /// </summary>
    public sealed record CardVerdict(string Quality, string Text);

    public sealed record TeamCards(SentCards Sent, CardVerdict System, CardVerdict Carding);

    /// <summary>The overview of a match's cards: what is really sent, from SeatMatch, and whether it fits.</summary>
    public static class MatchCards
    {
        // Each asks two robots; a page of a whole round must not start them all at once.
        private static readonly SemaphoreSlim Room = new(4);

        public static async Task<TeamCards[]> AskAsync(string seatMatch, EngineDef home, EngineDef away, string? homeCard, string? awayCard, EngineCards cards, CancellationToken ct)
        {
            // What they read decides what they are told: asked now, or a robot not asked yet looks like one that reads nothing.
            await Task.WhenAll(new[] { home, away }.Where(e => !string.IsNullOrWhiteSpace(e.Url)).Select(e => cards.AskNowAsync(e, ct))).ConfigureAwait(false);
            if ((cards.CardError(home, homeCard) ?? cards.CardError(away, awayCard)) is { } bad) throw new InvalidOperationException(bad);
            var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { seatMatch, "--show-cards" }
                         .Concat(TeamArguments.For("home", home, away, homeCard, awayCard, cards.ReadsOf(home)))
                         .Concat(TeamArguments.For("away", away, home, awayCard, homeCard, cards.ReadsOf(away))))
                psi.ArgumentList.Add(a);
            await Room.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(120));
                using var process = Process.Start(psi) ?? throw new InvalidOperationException("SeatMatch could not be started.");
                try
                {
                    var error = process.StandardError.ReadToEndAsync(timeout.Token);
                    string text = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    await error.ConfigureAwait(false);
                    return Read(text, home.KnownAs ?? home.Name, away.KnownAs ?? away.Name) ?? throw new InvalidOperationException($"SeatMatch did not say what {home.Name} and {away.Name} are sent.");
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    if (ct.IsCancellationRequested) throw;
                    throw new InvalidOperationException($"{home.Name} and {away.Name} did not answer in time.");
                }
            }
            finally { Room.Release(); }
        }

        /// <summary>These servers cannot be told what the opponents play: they take everyone to play GIB's 2/1 as on BBO.</summary>
        private static readonly HashSet<string> TakeEveryoneForGib = new(StringComparer.OrdinalIgnoreCase) { "BBOBen", "BridgeBaron", "OpenBridge" };

        internal static TeamCards[]? Read(string output, string home = "", string away = "")
        {
            const string prefix = "CARDS ";
            string? line = output.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
            if (line == null || JsonSerializer.Deserialize<SentCards[]>(line[prefix.Length..], JsonSerializerOptions.Web) is not { Length: 2 } sides) return null;
            for (int i = 0; i < 2; i++)
                if (!sides[i].Lists && TakeEveryoneForGib.Contains(i == 0 ? home : away)) sides[i] = sides[i] with { Assumes = "GIB-BBO", CannotBeTold = true };
            return new[] { Judge(sides[0], sides[1]), Judge(sides[1], sides[0]) };
        }

        /// <summary>Pidgin's own system under the name its server gives it.</summary>
        private static string? Card(string? name) => string.Equals(name, "PIDGIN:VIENNA", StringComparison.OrdinalIgnoreCase) ? "Pidgin" : name;

        internal static TeamCards Judge(SentCards team, SentCards opponents) => new(team,
            Fit(team, opponents.Name, team.TheirSystem, Card(opponents.Plays), Card(opponents.KnownAs), "reads them as", opponents.Name),
            Fit(team, opponents.Name, team.TheirCarding, Card(opponents.Carding), null, "reads their leads and signals as"));

        private static CardVerdict Fit(SentCards team, string opponents, string? told, string? plays, string? knownAs, string reads, string? robot = null)
        {
            if (team.Error != null) return new("silent", team.Error);
            // A robot that goes by names uses the card it asked for; one it did not ask for may not be what it uses.
            if (team.ByName && !team.Prefers)
            {
                // Its settings are for the card they are known by; entered on another card, they may not fit.
                if (robot == null || knownAs == null || plays == null || SeatApiCardNames.Same(knownAs, plays) || told != null && SeatApiCardNames.Same(told, plays))
                    return new("name", $"knows them by name ({opponents}) and uses its own settings for them");
                return new("check", $"knows them by name ({opponents}) and uses its own settings for them, but they are known by {knownAs} and play {plays}");
            }
            if (team.CannotBeTold && team.Assumes is { } always)
                return Compare(always, plays, knownAs, "cannot be told; takes every opponent to play");
            if (told == null)
                return team.Notes.Any(n => n.Contains("per seat", StringComparison.Ordinal))
                    ? new("name", "is told in its own names, per seat: see what is sent")
                    : new("none", $"is told nothing{(team.Assumes is { } own ? $" and reads them as {own}, its default" : "")}: they play {plays ?? "an unnamed card"}");
            if (!team.Lists) return new("unconfirmed", $"is sent {told}, but its server does not say that it reads it");
            return robot != null && told.Equals(robot, StringComparison.OrdinalIgnoreCase)
                ? new("exact", $"{reads} {told}, by their own name") : Compare(told, plays, knownAs, reads);
        }

        /// <summary><paramref name="told"/> against the card the opponents play, or the one everybody is told they play.</summary>
        private static CardVerdict Compare(string told, string? plays, string? knownAs, string reads)
        {
            if (plays == null) return new("different", $"{reads} {told}; what they play is not known");
            // A generic name is exact only for a robot that plays it: SAYC is also Robo-Sayc's old name.
            bool generic = SeatApiCardNames.GenericSystems.Contains(told);
            if (generic ? told.Equals(plays, StringComparison.OrdinalIgnoreCase) : SeatApiCardNames.Same(told, plays)) return new("exact", $"{reads} {told}, which is what they play");
            if (!generic && knownAs != null && SeatApiCardNames.Same(told, knownAs)) return new("exact", $"{reads} {told}, the card they are known by");
            bool near = CardAlignment.PathOf(plays).Concat(knownAs == null ? new List<string>() : CardAlignment.PathOf(knownAs)).Any(c => SeatApiCardNames.Same(c, told));
            return !near ? new("different", $"{reads} {told}; they play {plays}")
                : new(generic ? "generic" : "nearest", $"{reads} {told}, the nearest it knows to {plays}");
        }
    }
}
