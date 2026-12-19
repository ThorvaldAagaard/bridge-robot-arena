using Abra.Cli;

namespace Abra.LiveHost
{
    /// <summary>
    /// <c>Abra.LiveHost</c>: the public live page for robot matches. Runs all the time on the match PC;
    /// <c>Abra.SeatMatch --publish http://localhost:PORT/</c> feeds it.
    /// </summary>
    internal static class Program
    {
        private static readonly string[] KnownFlags =
        {
            "--port", "--data", "--finished-hours", "--interrupted-after", "--max-viewers", "--event-hours", "--publish-port", "--local-only", "--help", "-h",
        };
        private static readonly string[] FlagsTakingValue =
        {
            "--port", "--data", "--finished-hours", "--interrupted-after", "--max-viewers", "--event-hours", "--publish-port",
        };

        private static int Main(string[] args)
        {
            CliArgs.UsagePrinter = PrintUsage;
            CliArgs.Validate(args, KnownFlags, FlagsTakingValue, maxPositionals: 0);
            if (args.Contains("--help") || args.Contains("-h"))
            {
                PrintUsage();
                return 0;
            }

            int port = 8099, publishPort = 0, interrupted = 60, maxViewers = 1000;
            double finishedHours = 12, eventHours = 48;
            string data = Path.Combine(AppContext.BaseDirectory, "data");
            bool localOnly = false;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--port": port = CliArgs.RequireInt(args, ref i, 1, 65535); break;
                    case "--data": data = Path.GetFullPath(CliArgs.RequireValue(args, ref i)); break;
                    case "--finished-hours":
                        finishedHours = CliArgs.ParseDouble("--finished-hours", CliArgs.RequireValue(args, ref i), 0.01, 24 * 365);
                        break;
                    case "--interrupted-after": interrupted = CliArgs.RequireInt(args, ref i, 15, 24 * 3600); break;
                    case "--max-viewers": maxViewers = CliArgs.RequireInt(args, ref i, 1, 100000); break;
                    case "--event-hours":
                        eventHours = CliArgs.ParseDouble("--event-hours", CliArgs.RequireValue(args, ref i), 0.01, 24 * 365);
                        break;
                    case "--publish-port": publishPort = CliArgs.RequireInt(args, ref i, 1, 65535); break;
                    case "--local-only": localOnly = true; break;
                }
            }

            if (publishPort == port)
            {
                Console.Error.WriteLine("--publish-port must differ from --port.");
                return 2;
            }

            LiveHost host;
            try
            {
                host = new LiveHost(new LiveHostOptions
                {
                    Port = port,
                    DataDir = data,
                    FinishedHours = finishedHours,
                    InterruptedSeconds = interrupted,
                    MaxViewers = maxViewers,
                    EventHours = eventHours,
                    LocalOnly = localOnly,
                    PublishPort = publishPort,
                    CollectMatches = Environment.GetEnvironmentVariable("SHARED_MATCHES")?.Trim().ToLowerInvariant() is "yes" or "true" or "1" or "on",
                    CollectNot = Environment.GetEnvironmentVariable("SHARED_MATCHES_NOT"),
                });
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            Console.WriteLine(Abra.Shared.AbraInfo.Title);
            Console.WriteLine($"Abra.LiveHost serving {host.Url}" + (host.ListensOnNetwork ? $" (and http://{Environment.MachineName}:{port}/)" : " (this machine only)"));
            Console.WriteLine($"  SeatMatch feeds it with:  --publish {(publishPort > 0 ? $"http://localhost:{publishPort}/" : host.Url)}");
            Console.WriteLine($"  Data: {data}   (next.txt there is the organiser's message on the finished card and idle page)");
            Console.WriteLine("  Ctrl+C stops it.");

            using var done = new ManualResetEventSlim();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.Set(); };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => done.Set();
            done.Wait();
            host.Dispose();
            return 0;
        }

        private static void PrintUsage()
        {
            Console.WriteLine(@"Abra.LiveHost -- the public live page for robot matches

Serves the live viewer to the world and keeps serving it between matches: the final
card after a match, 'interrupted' when a match stops posting, and an idle page when
nothing is on. Abra.SeatMatch feeds it with --publish http://localhost:PORT/ (only
this machine may publish).

Usage: Abra.LiveHost [options]

  --port N               serve on port N (default 8099), all interfaces. Needs a URL
                         reservation, once, elevated:
                           netsh http add urlacl url=http://+:N/ sddl=D:(A;;GX;;;WD)
  --local-only           this machine only (no reservation needed; for testing)
  --publish-port N       also listen on port N, and accept publishes from anyone who
                         reaches it. For the Docker image, where every request comes
                         from Docker's gateway and none counts as this machine: map
                         N to the host's 127.0.0.1 only (docker-compose.yml)
  --data DIR             where the last match is kept across restarts, and where
                         next.txt (the organiser's message on the finished card and
                         the idle page; Match Control's 'Live page message') is read.
                         Default: data\ beside the exe
  --finished-hours H     how long a finished or interrupted match stays on the page
                         before it goes idle (default 12)
  --interrupted-after S  seconds without a post before a match is called interrupted
                         (default 60; SeatMatch posts at least every 10)
  --max-viewers N        refuse viewers beyond N (default 1000)
  --event-hours H        how long an event's standings (a round robin)
                         stay on the page after its last update (default 48)

Endpoints: /  the page   /events  the live stream   /state  one state   /match.pbn
           /hv/BOARD/ROOM  the handviewer   /health
           /publish, /publish-event  (POST, localhost or --publish-port only: a match,
           an event's standings)
           /publish-message (POST, body = the message, empty clears it: next.txt)
           /publish-idle    (POST: Match Control has nothing left; a finished or
           interrupted card gives way to the idle page now)
           /request  the form for asking for a match; the requests are kept in --data
           and decided from Abra.MatchControl over the publish port
           /api/shared-matches (POST: a finished match from another arena, only with
           SHARED_MATCHES=yes in the environment; kept in --data, in shared)");
        }
    }
}
