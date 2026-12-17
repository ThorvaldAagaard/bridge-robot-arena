using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Abra.MatchControl
{
    /// <summary>
    /// Boards dealt by BigDeal (Hans van Staveren's dealer, github.com/hansvanstaveren/BigDeal) from a SEED,
    /// called exactly as his SquareDeal (<c>squaredeal.pl</c>, <c>makesessionfromphase</c>) calls it.
    /// </summary>
    public static class BigDeal
    {
        /// <summary>A new key's length: SquareDeal's (60 letters and digits, about 357 bits).</summary>
        public const int KeyLength = 60;
        /// <summary>The longest seed accepted (bigdealx reads its arguments into 100-byte buffers in places).</summary>
        public const int MaxSeedLength = 60;
        private const string KeyChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

        /// <summary>A new random key (the OS's secure generator), as SquareDeal's <c>make_secret</c>.</summary>
        public static string NewKey() => RandomNumberGenerator.GetString(KeyChars, KeyLength);

        /// <summary>
        /// Null when <paramref name="seed"/> can be dealt from, else why not (as the requester reads it).
        /// Letters, digits, '-' and '_', 2-60 characters: a short seed is fine for a match (anyone may
        /// re-deal its boards on purpose), never for a tournament, whose keys are always <see cref="NewKey"/>.
        /// </summary>
        public static string? CheckSeed(string seed)
        {
            if (seed.Length < 2 || seed.Length > MaxSeedLength) return $"A seed is 2-{MaxSeedLength} characters.";
            if (!seed.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_'))
                return "A seed holds only letters, digits, '-' and '_'.";
            return null;
        }

        /// <summary>
        /// The bigdealx arguments that deal boards <paramref name="boardRange"/> (<c>1-16</c>) from <paramref name="key"/>.
        /// <paramref name="delayedValue"/>: SquareDeal's DV, exactly as written on the .sqd line (base64 with no
        /// newline -- a trailing newline or a canonicalised value deals other boards); null for a match.
        /// <paramref name="session"/>: SquareDeal's <c>ses&lt;n&gt;</c>, which an unlimited phase appends -- here it
        /// gives each round of a round robin with new boards its own set from one seed.
        /// </summary>
        public static IReadOnlyList<string> Arguments(string key, string boardRange, string prefix,
            string? delayedValue = null, bool reserve = false, int? session = null)
        {
            int half = key.Length / 2;   // Perl: int(length/2)
            var e = new StringBuilder(key[half..]);
            if (!string.IsNullOrEmpty(delayedValue)) e.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(delayedValue)));
            e.Append(reserve ? "reserve" : "original");
            if (session != null) e.Append("ses").Append(session.Value);
            return new[] { "-W", key[..half], "-e", e.ToString(), "-p", prefix, "-n", boardRange, "-f", "pbn" };
        }

        /// <summary>
        /// Deals boards 1..<paramref name="boards"/> from <paramref name="key"/> with <paramref name="exe"/> (bigdealx)
        /// and returns the PBN, headed by comment lines naming the seed and the call, so a match file says
        /// how to deal its boards again. Runs in a fresh folder under <paramref name="workRoot"/> with its own
        /// bigdeal.ini: without one bigdealx asks its first-run questions and loops on the closed input.
        /// </summary>
        public static async Task<string> DealAsync(string exe, string workRoot, string key, int boards,
            int? session = null, string? delayedValue = null, CancellationToken ct = default, bool header = true)
        {
            if (CheckSeed(key) is { } bad) throw new ArgumentException(bad, nameof(key));
            if (boards < 1) throw new ArgumentOutOfRangeException(nameof(boards));
            string dir = Path.Combine(workRoot, "bigdeal-" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(dir);
            try
            {
                // The owner is replaced by -W, so it does not change the deals. Windows builds read bigdeal.ini,
                // Unix builds .bigdealrc (unix.c), both from the working folder. LF only: the Unix reader strips
                // just the \n, so a CRLF file would leave "pbn\r" as the format.
                const string init = "[BigDeal]\nformats=pbn\naskformats=no\nowner=Brill Match Control\n";
                await File.WriteAllTextAsync(Path.Combine(dir, "bigdeal.ini"), init, ct).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(dir, ".bigdealrc"), init, ct).ConfigureAwait(false);
                var args = Arguments(key, $"1-{boards}", "deals", delayedValue, session: session);
                var psi = new ProcessStartInfo(exe)
                {
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{exe} did not start.");
                p.StandardInput.Close();   // a question it should not ask gets EOF, not a hang
                var stdout = p.StandardOutput.ReadToEndAsync(ct);
                var stderr = p.StandardError.ReadToEndAsync(ct);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    try { await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                        if (ct.IsCancellationRequested) throw;
                        throw new InvalidOperationException($"{exe} did not finish in 30 s.");
                    }
                }
                string output = (await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false)).Trim();
                string file = Path.Combine(dir, "deals.pbn");
                if (p.ExitCode != 0 || !File.Exists(file))
                    throw new InvalidOperationException($"bigdealx failed (exit {p.ExitCode}): {output}");
                string pbn = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
                // No header for a SECRET key (a tournament's): the file goes to the site and the engines.
                return header ? Header(key, args) + pbn : pbn;
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>The comment lines a dealt file starts with: the seed, and the call that deals it again.</summary>
        public static string Header(string key, IReadOnlyList<string> args) =>
            $"% BigDeal seed {key}\r\n% Dealt by: bigdealx {string.Join(' ', args)}\r\n";

        /// <summary>The seed a dealt file names in its header (<see cref="Header"/>), or null.</summary>
        public static string? SeedOf(string pbn)
        {
            foreach (var line in pbn.Split('\n').Take(10))
                if (line.StartsWith("% BigDeal seed ", StringComparison.Ordinal)) return line["% BigDeal seed ".Length..].Trim();
            return null;
        }
    }
}
