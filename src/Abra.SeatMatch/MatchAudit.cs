using System.Diagnostics;

namespace Abra.SeatMatch
{
    /// <summary>
    /// The audit that follows a finished match: <c>Brill.Auditor &lt;pbn&gt; --team &lt;name&gt;</c>
    /// once per team, so each side's bidding and play findings land in their own files beside the
    /// PBN (<c>&lt;out&gt;_&lt;team&gt;_Bidding_Audited.pbn/.txt</c>, <c>..._Play_Audited...</c>).
    ///
    /// <para>A separate PROCESS rather than a library call: the Auditor loads the bidding system
    /// from its own <c>biddingSystem\</c> folder and carries the native DDS it solves with, neither
    /// of which this program ships. Its output is relayed line by line through
    /// <see cref="Console"/> so the match's console log (<see cref="MatchPackage"/>) holds it too.</para>
    ///
    /// <para>Never a reason for the match to fail: the match was played and its PBN is written before
    /// this runs. An Auditor that cannot be found, or that fails, is REPORTED -- with what to do about
    /// it -- and the exit code stays the match's.</para>
    /// </summary>
    internal static class MatchAudit
    {
        private const string ExeName = "Brill.Auditor.exe";

        /// <summary>
        /// Where the Auditor is. <paramref name="explicitPath"/> (<c>--auditor</c>) wins; otherwise a
        /// sibling of this program's folder (the deployed <c>cli\</c> layout), else the repo's own
        /// build output -- the same configuration as this program first, then the newest other.
        /// </summary>
        internal static string? Find(string? explicitPath)
        {
            if (explicitPath != null)
                return File.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;

            string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            // Deployed: cli\Abra.SeatMatch\ beside cli\Brill.Auditor\.
            string sibling = Path.Combine(baseDir, "..", "Brill.Auditor", ExeName);
            if (File.Exists(sibling)) return Path.GetFullPath(sibling);

            // Dev tree: <repo>\Abra.SeatMatch\bin\<Config>\net10.0\ -> <repo>\Brill.Auditor\bin\<Config>\net10.0\.
            string tfm = Path.GetFileName(baseDir);
            string? config = Path.GetFileName(Path.GetDirectoryName(baseDir));
            for (var dir = new DirectoryInfo(baseDir); dir != null; dir = dir.Parent)
            {
                string bin = Path.Combine(dir.FullName, "Brill.Auditor", "bin");
                if (!Directory.Exists(bin)) continue;

                if (config != null)
                {
                    string same = Path.Combine(bin, config, tfm, ExeName);
                    if (File.Exists(same)) return same;
                }
                return Directory.EnumerateFiles(bin, ExeName, SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }
            return null;
        }

        /// <summary>
        /// Audits the match once per team. A field table (<c>--entrant-seat</c>) and a match whose
        /// two teams carry the same name get ONE unfiltered audit instead: the Auditor charges a
        /// finding to the team named in a record's N/S or E/W tags, and there neither name picks out
        /// one partnership. Returns the files the audits wrote, for the package.
        /// </summary>
        internal static async Task<IReadOnlyList<string>> RunAsync(
            string auditorExe, string pbnPath, string homeName, string awayName, bool fieldTable, CancellationToken cancellationToken)
        {
            string pbn = Path.GetFullPath(pbnPath);
            var teams = fieldTable || string.Equals(homeName.Trim(), awayName.Trim(), StringComparison.OrdinalIgnoreCase)
                ? new string?[] { null }
                : new string?[] { homeName, awayName };

            Console.WriteLine();
            Console.WriteLine($"Auditing the match with {auditorExe}");
            if (teams.Length == 1)
                Console.WriteLine(fieldTable
                    ? "  A field table has no one partnership per team, so the audit covers every seat."
                    : "  Both teams carry the same name, so the audit covers every seat.");

            var before = SnapshotAuditFiles(pbn);
            foreach (var team in teams)
            {
                Console.WriteLine();
                Console.WriteLine(team == null ? "  --- Audit: all seats ---" : $"  --- Audit: {team} ---");
                // A match audit is a REVIEW, so it judges games with the both-hands trick estimate
                // as well as the 25-HCP gate -- without it the audit misses the fit-and-shape games
                // that most missed games are. --estimate-judgment is the double-dummy-free part of
                // the match-review judgment (see ContractAuditor.EstimateGameJudgment).
                var args = new List<string> { pbn, "--estimate-judgment" };
                if (team != null) { args.Add("--team"); args.Add(team); }

                int exit;
                try
                {
                    exit = await RunProcessAsync(auditorExe, args, cancellationToken);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
                {
                    Console.Error.WriteLine($"  Audit not run: could not start {auditorExe}: {ex.Message}");
                    return Array.Empty<string>();
                }
                if (exit != 0)
                    Console.Error.WriteLine($"  Audit{(team == null ? "" : $" of {team}")} ended with exit code {exit} -- its findings above may be incomplete.");
            }

            // Only what these runs wrote or rewrote: an earlier audit of an older PBN of the same
            // name is not this match's.
            return SnapshotAuditFiles(pbn)
                .Where(kv => !before.TryGetValue(kv.Key, out var t) || t != kv.Value)
                .Select(kv => kv.Key)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static Dictionary<string, DateTime> SnapshotAuditFiles(string pbn)
        {
            string dir = Path.GetDirectoryName(pbn) ?? ".";
            string stem = Path.GetFileNameWithoutExtension(pbn);
            return Directory.EnumerateFiles(dir, stem + "*_Audited.*")
                .Concat(Directory.EnumerateFiles(dir, stem + "*_sds.csv"))
                .ToDictionary(p => p, File.GetLastWriteTimeUtc, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Runs the Auditor from ITS OWN folder -- it loads <c>./biddingSystem/</c> relative to the
        /// working directory -- and relays both streams line by line, indented under the heading.
        /// </summary>
        private static async Task<int> RunProcessAsync(string exe, IEnumerable<string> args, CancellationToken cancellationToken)
        {
            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var process = new Process { StartInfo = psi };
            var gate = new object();
            process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (gate) Console.WriteLine("    " + e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (gate) Console.Error.WriteLine("    " + e.Data); };
            process.Start();
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw;
            }
            // WaitForExitAsync returns before the redirected streams are drained; this waits for EOF.
            process.WaitForExit();
            return process.ExitCode;
        }
    }
}
