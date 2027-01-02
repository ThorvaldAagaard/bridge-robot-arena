using Abra.MatchControl;
using Abra.Shared;

// Configuration (environment):
//   DATA_DIR                  jobs.json, matches/, an engines.json that replaces the shipped one (default /data)
//   SEATMATCH_DLL             Abra.SeatMatch.dll to run (default /app/seatmatch/Abra.SeatMatch.dll)
//   CADABRA_URL               optional: where Cadabra analyses a finished match, e.g. http://cadabra:8095/
//   LIVEHOST_PUBLISH_URL      where SeatMatch posts the live view (default http://livehost:8098/; empty = no stream)
//   LIVEHOST_PUBLIC_URL       the page's link to the stream (default http://localhost:8099/)
//   SITE_URL                  optional: the site a streamed tournament match links to
//   BRILL_ADMIN_TOKEN         optional: lets SeatMatch copy a Brill.Service's decision logs into the package
//   DISCORD_LIVE_WEBHOOK      optional: the Discord channel told when a match goes on the live page, and its result (DiscordPosts.cs)
//   CONTROL_PASSWORD          the operator's password, 12 characters or more (Access.cs). Empty = no sign-in, and no answer through a proxy
//   DOCKER_VIEW_URL           optional: the helper that looks at Docker on this computer (docker-compose.docker.yml, DockerView.cs)
//   SITE_UPDATE_URL           optional: the tournament site told of its matches and the robots, with SITE_UPDATE_TOKEN (SiteUpdates.cs)
//   SHARE_MATCHES_URL         optional: an arena that collects matches; with SHARE_MATCHES_AUTO=yes every finished one is sent (MatchSharing.cs)
//   MAX_PARALLEL_MATCHES      how many 'parallel' tournament matches run at once (default 8)
//   MAX_PARALLEL_LOAD         how many cores of the match PC they may use together (default 20; engines.json "load")
//

// The helper of docker-compose.docker.yml: another program in the same image, which is not Match Control at all.
if (args.Contains("--docker-view")) return await DockerView.RunAsync();

var builder = WebApplication.CreateBuilder(args);

string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { } v ? v : fallback;
var options = new MatchRunnerOptions
{
    DataDir = Path.GetFullPath(Env("DATA_DIR", "/data")),
    SeatMatch = Env("SEATMATCH_DLL", "/app/seatmatch/Abra.SeatMatch.dll"),
    BigDeal = Env("BIGDEAL_EXE", "/usr/local/bin/bigdealx"),
    CadabraUrl = Env("CADABRA_URL", ""),
    PublishUrl = Env("LIVEHOST_PUBLISH_URL", "http://livehost:8098/"),
    PublicUrl = Env("LIVEHOST_PUBLIC_URL", "http://localhost:8099/"),
    SiteUrl = Env("SITE_URL", ""),
    // BridgeRez's push address; a tournament's event key goes after it.
    BridgerezPushUrl = Env("BRIDGEREZ_PUSH_URL", "https://bridgerez.com/api/push/"),
    // Where the tournament's schedule is POSTed before its first board ({event} = the event key): the push
    // address with tournament=1, which BridgeRez reads as the schedule.
    BridgerezScheduleUrl = Env("BRIDGEREZ_SCHEDULE_URL", "https://bridgerez.com/api/push/{event}?tournament=1"),
    // Brill's own token: opens any robots-brill-<name> event without a token of its own (BridgeRez, 2026-12-11).
    BridgerezToken = Env("BRIDGEREZ_TOKEN", ""),
    // A teams tournament's 'parallel' matches: how many run at once (the two lanes come on top).
    MaxParallel = int.TryParse(Env("MAX_PARALLEL_MATCHES", "8"), out int maxParallel) && maxParallel > 0 ? maxParallel : 8,
    // ... and how much of the match PC they may use together, in cores (engines.json "load").
    MaxLoad = double.TryParse(Env("MAX_PARALLEL_LOAD", "20"), System.Globalization.NumberStyles.Float,
                              System.Globalization.CultureInfo.InvariantCulture, out double maxLoad) && maxLoad > 0 ? maxLoad : 20,
};
Directory.CreateDirectory(options.DataDir);
// The first start puts the sample robot list in the data folder, which is where the operator edits it.
string ownEngines = Path.Combine(options.DataDir, "engines.json"), sampleEngines = Path.Combine(AppContext.BaseDirectory, "engines.json");
if (!File.Exists(ownEngines) && File.Exists(sampleEngines)) File.Copy(sampleEngines, ownEngines);

builder.Services.AddSingleton(options);
// IHttpClientFactory logs four Information lines per request; the tournament and request syncs poll
// every 30 s, which buried everything else in the container log. Failures still log (Warning+), and
// the syncs log their own errors.
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
builder.Services.AddSingleton<MatchRunner>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatchRunner>());
// A Windows robot may take a minute to start when it is asked for the first time.
// A robot may take long to start, but a computer that is there takes a connection at once: a wrong port is told in seconds.
builder.Services.AddHttpClient("inquiry", c => c.Timeout = TimeSpan.FromSeconds(120))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { ConnectTimeout = RobotInquiry.ConnectTimeout });
builder.Services.AddHttpClient("probe", c => c.Timeout = TimeSpan.FromSeconds(5));
// Match requests from the public live page, read and decided over the live host's publish port.
// Short-lived pooled connections: the live host (HttpListener) drops an idle keep-alive connection on its
// own schedule, and a request sent on one it has just closed fails with "An error occurred while sending
// the request" -- the one-off 502 the Requests box showed on 2026-11-23. LiveHostRequests also retries a GET once.
builder.Services.AddHttpClient("livehost", c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(5) });
builder.Services.AddSingleton<LiveHostRequests>();
// The requester's mails (RequestMail.cs): Resend, RESEND_API_KEY / REQUEST_MAIL_REPLY_TO / REQUEST_MAIL_BCC.
builder.Services.AddHttpClient("resend", c => c.Timeout = TimeSpan.FromSeconds(60));
// The Linux robots' own container logs for the owner mails, over the Docker socket (DockerLogs.cs).
builder.Services.AddSingleton<DockerLogs>();
// One engine's own logs from a match (EngineLogs.cs): for the owner mails and the match reports.
builder.Services.AddSingleton<EngineLogs>();
builder.Services.AddSingleton<RequestMailer>();
// A match going on the live page and its result, posted to a Discord channel (DiscordPosts.cs): DISCORD_LIVE_WEBHOOK.
builder.Services.AddHttpClient("discord", c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHostedService<DiscordPosts>();
// Vugraph files from BBO (PlayedMatches.cs).
builder.Services.AddHttpClient("bbo", c => { c.Timeout = TimeSpan.FromSeconds(30); c.DefaultRequestHeaders.UserAgent.ParseAdd("ABRA"); })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<SiteUpdates>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SiteUpdates>());
// Every finished match filed as a BrillTM_ report zip with both teams' logs (MatchReports.cs): MATCH_REPORTS_DIR.
builder.Services.AddSingleton<MatchReports>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatchReports>());
// Finished matches given to others: as a file, or sent to SHARE_MATCHES_URL (MatchSharing.cs).
builder.Services.AddSingleton<MatchSharing>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatchSharing>());
// A report for each robot over a whole tournament (TournamentReports.cs).
builder.Services.AddSingleton<TournamentReports>();
// The cards each engine can be entered with, learned from its GET /.
builder.Services.AddSingleton(new EngineCards { DataDir = options.DataDir });
// The robots in Docker on this computer.
builder.Services.AddSingleton<LocalDocker>();
builder.Services.AddSingleton<RequestSync>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RequestSync>());
// An uploaded PBN of a few thousand boards is a few MB.
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = 64L * 1024 * 1024);

var app = builder.Build();
// What each engine's GET / says of its own cards: the one it plays when none is chosen, and those near to it.
var engineCards = app.Services.GetRequiredService<EngineCards>();
TeamArguments.AdvertisedDefault = engineCards.LearnedDefault;
TeamArguments.StatedNearest = engineCards.NearestOf;
Access access;
try { access = new Access(Env("CONTROL_PASSWORD", ""), Access.LoadSecret(options.DataDir)); }
catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); return 2; }
app.Logger.LogInformation("{Title}: Match Control. {Access}", AbraInfo.Title,
    access.Required ? "Sign-in is on." : "No CONTROL_PASSWORD: whoever can open the page can use it.");
app.Use(next => ctx => access.HandleAsync(ctx, next));
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => "ok");

app.MapGet("/api/config", () => new
{
    title = AbraInfo.Title,
    signIn = access.Required,
    discord = DiscordPosts.Configured,
    bridgerez = !string.IsNullOrEmpty(options.BridgerezPushUrl) && !string.IsNullOrEmpty(options.BridgerezToken),
    stream = !string.IsNullOrEmpty(options.PublishUrl),
    publicUrl = options.PublicUrl,
    mail = app.Services.GetRequiredService<RequestMailer>().Enabled,
    engines = EngineCatalog.PathFor(options.DataDir),
});

// A report for each robot over a whole tournament: the tournaments there are, one report as JSON, one robot's page, all pages.
app.MapGet("/api/tournaments", (TournamentReports reports) => reports.Enabled
    ? reports.Groups().Select(g => new { g.Key, g.Title, finished = g.Finished.Count, g.Waiting, g.LastUtc }) : Enumerable.Empty<object>());
app.MapGet("/api/tournaments/report", async (string key, TournamentReports reports, CancellationToken ct) =>
{
    var (report, error) = await reports.GetAsync(key, ct);
    return report == null ? Results.Text(error, statusCode: 422) : Results.Ok(report);
});
app.MapGet("/api/tournaments/robot", async (string key, string robot, TournamentReports reports, CancellationToken ct) =>
{
    var (report, error) = await reports.GetAsync(key, ct);
    return report == null ? Results.Text(error, statusCode: 422) : TournamentReports.Page(report, robot) is { } page ? Results.Content(page, "text/html; charset=utf-8") : Results.NotFound("That robot has no finished match in it.");
});
app.MapGet("/api/tournaments/robots.zip", async (string key, TournamentReports reports, CancellationToken ct) =>
{
    var (report, error) = await reports.GetAsync(key, ct);
    return report == null ? Results.Text(error, statusCode: 422) : Results.File(TournamentReports.Zip(report), "application/zip", "robot-reports.zip");
});

// The organiser's message on the live page (finished card and idle page): MatchRunner.Idle.cs.
app.MapGet("/api/live-message", async (MatchRunner runner, CancellationToken ct) =>
{
    var (ok, message, error) = await runner.GetLiveMessageAsync(ct);
    return ok ? Results.Ok(new { message }) : Results.Problem(error, statusCode: 502);
});
app.MapPost("/api/live-message", async (HttpRequest request, MatchRunner runner, CancellationToken ct) =>
{
    var form = request.HasFormContentType ? await request.ReadFormAsync(ct) : null;
    string? error = await runner.SetLiveMessageAsync(form?["text"].ToString(), ct);
    return error == null ? Results.NoContent() : Results.Problem(error, statusCode: 502);
});

app.MapGet("/api/engines", (EngineCards cards) =>
{
    try
    {
        var now = DateTime.UtcNow;
        var edits = EngineEdits.Load(options.DataDir);
        return Results.Ok(EngineCatalog.Load(options.DataDir).Select(e => new
        {
            e.Name, e.Kind, e.System, e.Url, e.ClosedUrl, e.BackupUrl, e.Note, e.Hours, e.Owner,
            // Whether the owner is mailed (not the address: the page is the operator's, but it need not show it).
            OwnerMailed = !string.IsNullOrWhiteSpace(e.OwnerEmail),
            HoursNow = e.OpeningHours?.Describe(now),
            // Set on the Engines page (engines.edits.json), and what engines.json says underneath.
            e.HoursEdited, e.FileHours,
            // Added on the page: deleting it is for good, where one from engines.json can be restored.
            Added = edits.IsAdded(e.Name),
            // How many matches may use it at once; 0 = any number.
            MatchesAtOnce = e.MatchLimit,
            // The cards it can be entered with, the default first, and where the list came from (EngineCards.cs).
            Cards = cards.For(e),
            // Set on the Robots page or in engines.json: what it plays, what its opponents are told, and extra parameters.
            e.Plays, e.ToldAs, Params = e.Params == null ? null : string.Join(" ", e.Params.Select(p => $"{p.Key}={p.Value}")),
        }));
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// The Engines page's edits (EngineEdits.cs, <data>/engines.edits.json): delete a test entry, bring it back, set
// opening hours. engines.json is never rewritten.
EngineDef? FileEngine(string name) =>
    EngineCatalog.Load(options.DataDir, withEdits: false).FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

// Inside Docker "localhost" is the container, not the computer the operator sits at (RobotInquiry.Address).
bool inContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
// A robot's token by the name it has in .env. ABRA's own secrets are not for sending to a robot.
static string RobotToken(string name)
    => name.StartsWith("CONTROL_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("DISCORD_", StringComparison.OrdinalIgnoreCase)
       || name.StartsWith("RESEND_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("BRIDGEREZ_", StringComparison.OrdinalIgnoreCase)
       || name.StartsWith("SITE_", StringComparison.OrdinalIgnoreCase)
        ? throw new ArgumentException($"{name} is one of ABRA's own settings, not a robot's token.")
        : Environment.GetEnvironmentVariable(name) is { Length: > 0 } token ? token
        : throw new ArgumentException($"There is no {name} in .env. Add it there and start ABRA again (docker compose up -d).");

app.MapGet("/api/engines/removed", () => Results.Ok(EngineEdits.Load(options.DataDir).Removed));

// "Add a robot": who is at this address, and does it bid and lead? (RobotInquiry.cs)
app.MapPost("/api/engines/ask", async (HttpRequest request, IHttpClientFactory factory, CancellationToken ct) =>
{
    var form = await request.ReadFormAsync(ct);
    try
    {
        string url = RobotInquiry.Address(form["url"].ToString(), inContainer);
        string tokenEnv = form["tokenEnv"].ToString().Trim();
        string? token = tokenEnv.Length == 0 ? null : RobotToken(tokenEnv);
        return Results.Ok(await RobotInquiry.AskAsync(factory.CreateClient("inquiry"), url, token, ct));
    }
    catch (ArgumentException ex) { return Results.BadRequest(ex.Message.Split(" (Parameter")[0]); }
});

app.MapPost("/api/engines", async (HttpRequest request, EngineCards cards, CancellationToken ct) =>
{
    var form = await request.ReadFormAsync(ct);
    string Field(string key) => form[key].ToString().Trim();
    string name = Field("name"), system = Field("system"), tokenEnv = Field("tokenEnv");
    if (name.Length is 0 or > 40 || name.Any(c => char.IsControl(c) || c is '"' or '\\' or '/' or '<' or '>'))
        return Results.BadRequest("Give the robot a name of at most 40 characters, without quotes or slashes.");
    if (system.Length is 0 or > 40) return Results.BadRequest("Say which system the robot plays, for example SAYC or 21GF.");
    try
    {
        if (tokenEnv.Length > 0) RobotToken(tokenEnv);
        var robot = new AddedRobot(name, system, RobotInquiry.Address(Field("url"), inContainer),
            Field("closedUrl") is { Length: > 0 } closed ? RobotInquiry.Address(closed, inContainer) : null, tokenEnv.Length > 0 ? tokenEnv : null,
            Says: Field("says") is { Length: > 0 and <= 100 } says ? says : null);
        if (FileEngine(name) != null)
            return Results.Conflict(EngineEdits.Load(options.DataDir).IsRemoved(name) ? $"{name} was deleted from the list: restore it at the bottom of this page." : $"There is already a robot named {name}.");
        EngineEdits.Update(options.DataDir, e => e.Added.Add(robot));
        app.Logger.LogInformation("Robot {Engine} added at {Url}", name, robot.Url);
        // Its systems at once, so that the match form offers them all now and not at the next round (EngineCards.RefreshEvery).
        await cards.AskNowAsync(robot.ToEngine(), ct);
        return Results.Ok();
    }
    catch (ArgumentException ex) { return Results.BadRequest(ex.Message.Split(" (Parameter")[0]); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// Update: the robot is asked again which systems it plays, when its author has changed the server. One added on the page
// also takes over the system its server now names as its own: what was typed when it was added may be out of date.
app.MapPost("/api/engines/{name}/update", async (string name, EngineCards cards, CancellationToken ct) =>
{
    try
    {
        EngineDef? Find() => EngineCatalog.Load(options.DataDir).FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (Find() is not { } engine) return Results.NotFound($"{name} is not on the list.");
        var before = cards.For(engine).Cards;
        if (await cards.AskNowAsync(engine, ct) is not { } answer)
            return Results.Problem($"{engine.Name} did not answer, or not in a form ABRA understands. Nothing was changed.", statusCode: 502);
        if ((answer.Default ?? answer.Stated) is { Length: <= 40 } own)
            EngineEdits.Update(options.DataDir, e => e.Added = e.Added.Select(a => a.Name.Equals(engine.Name, StringComparison.OrdinalIgnoreCase) ? a with { System = own } : a).ToList());
        var after = cards.For(Find() ?? engine).Cards;
        app.Logger.LogInformation("Robot {Engine} asked again: plays {Cards} (before: {Before})", engine.Name, string.Join(", ", after), string.Join(", ", before));
        return Results.Ok(new { before, after, says = answer.Cards != null || answer.Stated != null });
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// How many matches may use a robot at once: max = 1, 2, ...; 0 = any number. A robot that keeps a game going sits at one table.
app.MapPost("/api/engines/{name}/matches-at-once", async (string name, HttpRequest request, EngineCards cards, CancellationToken ct) =>
{
    var form = await request.ReadFormAsync(ct);
    if (!int.TryParse(form["max"].ToString().Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int max) || max > 100)
        return Results.BadRequest("Write a number from 1 to 100, or 0 for any number.");
    try
    {
        var engine = FileEngine(name);
        if (engine == null) return Results.NotFound($"{name} is not on the list.");
        var answer = max == 1 ? null : await cards.AskNowAsync(engine, ct);
        // With an address for each room it may be one that sits at one table: not without its own word for it.
        if (max != 1 && answer == null && !string.IsNullOrEmpty(engine.ClosedUrl))
            return Results.BadRequest($"{engine.Name} does not answer now, so ABRA cannot tell whether it can play more than one match at a time. Nothing was changed.");
        if (answer?.KeepsAGame == true)
            return Results.BadRequest($"{engine.Name} keeps one game going and sits at one table, so it can only play one match at a time.");
        EngineEdits.Update(options.DataDir, e => e.MatchesAtOnce[engine.Name] = max);
        app.Logger.LogInformation("Engine {Engine}: matches at once {Max} (0 = any number)", engine.Name, max);
        return Results.Ok();
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// Cards: the card the robot plays when none is chosen, what its opponents are told it plays, and extra parameters for it. Empty
// fields = as its server says.
app.MapPost("/api/engines/{name}/cards", async (string name, HttpRequest request, EngineCards cards) =>
{
    var form = await request.ReadFormAsync();
    string plays = form["plays"].ToString().Trim(), toldAs = form["toldAs"].ToString().Trim();
    try
    {
        if (EngineCatalog.Load(options.DataDir).FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } engine) return Results.NotFound($"{name} is not on the list.");
        if (plays.Length > 0 && cards.CardError(engine, plays) is { } notPlayed) return Results.BadRequest(notPlayed);
        if (toldAs.Length > 0 && !IsCardName(toldAs)) return Results.BadRequest("Write the name of a card, such as GIB-BBO or SAYC.");
        var set = new RobotCards(plays.Length > 0 ? plays : null, toldAs.Length > 0 ? toldAs : null, RobotCards.ReadParams(form["params"].ToString()));
        EngineEdits.Update(options.DataDir, e => e.Cards[engine.Name] = set);
        app.Logger.LogInformation("Robot {Engine}: plays {Plays}, opponents are told {Told}, {Count} extra parameters", engine.Name, set.Plays ?? "its default", set.ToldAs ?? "what it plays", set.Params?.Count ?? 0);
        return Results.Ok();
    }
    catch (ArgumentException ex) { return Results.BadRequest(ex.Message); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// Who runs the robot and where to mail them (docs/Mail.md). The address is shown to the operator alone, and only when asked for.
app.MapGet("/api/engines/{name}/owner", (string name) =>
    EngineCatalog.Load(options.DataDir).FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } engine
        ? Results.Ok(new { owner = new RobotOwner(engine.Owner ?? "", engine.OwnerEmail ?? "").ToString() })
        : Results.NotFound($"{name} is not on the list."));
app.MapPost("/api/engines/{name}/owner", async (string name, HttpRequest request) =>
{
    var form = await request.ReadFormAsync();
    try
    {
        var engine = FileEngine(name);
        if (engine == null) return Results.NotFound($"{name} is not on the list.");
        var owner = RobotOwner.Parse(form["owner"].ToString());
        EngineEdits.Update(options.DataDir, e => e.Owners[engine.Name] = owner);
        // Never the address itself: the log is shown to others when something is wrong.
        app.Logger.LogInformation("Robot {Engine}: owner {Owner}", engine.Name, owner.Email.Length > 0 ? "with an e-mail address" : owner.Name.Length > 0 ? "without an e-mail address" : "removed");
        return Results.Ok();
    }
    catch (ArgumentException ex) { return Results.BadRequest(ex.Message); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// Backup: another server of the same robot, which a match uses when "Use backup servers" is ticked. Asked to bid and lead
// before it is kept, like a new robot; empty = no backup.
app.MapPost("/api/engines/{name}/backup", async (string name, HttpRequest request, IHttpClientFactory factory, CancellationToken ct) =>
{
    var form = await request.ReadFormAsync(ct);
    try
    {
        var robot = EngineEdits.Load(options.DataDir).Added.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (robot == null) return Results.NotFound($"{name} was not added on this page. Write its \"backupUrl\" in engines.json.");
        if (robot.ClosedUrl != null) return Results.BadRequest($"{name} has an address for each room, and a match can move only one of them to a backup.");
        string? url = null;
        if (form["url"].ToString().Trim() is { Length: > 0 } typed)
        {
            url = RobotInquiry.Address(typed, inContainer);
            if (url.Equals(robot.Url, StringComparison.OrdinalIgnoreCase)) return Results.BadRequest("That is the robot's own address. The backup is another server.");
            var asked = await RobotInquiry.AskAsync(factory.CreateClient("inquiry"), url, robot.TokenEnv is { Length: > 0 } t ? RobotToken(t) : null, ct);
            if (!asked.Ok) return Results.BadRequest($"The backup is not ready to play, so it was not kept. {asked.Steps[^1].What}: {asked.Steps[^1].Detail}");
        }
        EngineEdits.Update(options.DataDir, e => e.Added = e.Added.Select(a => a.Name.Equals(robot.Name, StringComparison.OrdinalIgnoreCase) ? a with { BackupUrl = url } : a).ToList());
        app.Logger.LogInformation("Robot {Engine}: backup {Url}", robot.Name, url ?? "removed");
        return Results.Ok();
    }
    catch (ArgumentException ex) { return Results.BadRequest(ex.Message.Split(" (Parameter")[0]); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

app.MapDelete("/api/engines/{name}", (string name, MatchRunner runner) =>
{
    try
    {
        var engine = FileEngine(name);
        if (engine == null) return Results.NotFound($"{name} is not on the list of robots.");
        // A queued or playing match would lose its engine: finish or cancel it first.
        var busy = runner.Snapshot().Where(m => m.State is MatchState.Queued or MatchState.Running
            && m.Robots.Contains(engine.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (busy.Count > 0)
            return Results.Conflict($"{engine.Name} is in {string.Join(", ", busy.Select(m => $"{m.Home} v {m.Away} ({m.State.ToString().ToLowerInvariant()})"))}: finish or cancel that first.");
        EngineEdits.Update(options.DataDir, e =>
        {
            if (e.IsAdded(engine.Name)) e.RemoveAdded(engine.Name);
            else if (!e.IsRemoved(engine.Name)) e.Removed.Add(engine.Name);
        });
        app.Logger.LogInformation("Engine {Engine} deleted on the Engines page", engine.Name);
        return Results.Ok();
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

app.MapPost("/api/engines/{name}/restore", (string name) =>
{
    EngineEdits.Update(options.DataDir, e => e.Removed.RemoveAll(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)));
    app.Logger.LogInformation("Engine {Engine} restored on the Engines page", name);
    return Results.Ok();
});

// hours = the new opening hours ("06:00-12:00", "06:00-08:00, 22:00-02:00", "closed"; empty = always open);
// reset=on = back to engines.json's.
app.MapPost("/api/engines/{name}/hours", async (string name, HttpRequest request) =>
{
    var form = await request.ReadFormAsync();
    bool reset = form["reset"].ToString() is "on" or "true";
    string hours = form["hours"].ToString().Trim();
    try
    {
        var engine = FileEngine(name);
        if (engine == null) return Results.NotFound($"{name} is not on the list of robots.");
        if (!reset)
        {
            try { EngineHours.Parse(hours.Length == 0 ? null : hours); }
            catch (FormatException ex) { return Results.BadRequest($"{ex.Message}. Write e.g. 06:00-12:00, 06:00-08:00, 22:00-02:00, closed, or nothing for always open."); }
        }
        EngineEdits.Update(options.DataDir, e => { if (reset) e.Hours.Remove(engine.Name); else e.Hours[engine.Name] = hours; });
        app.Logger.LogInformation("Engine {Engine} hours {Hours} on the Engines page", engine.Name, reset ? "reset to engines.json" : hours.Length == 0 ? "always" : hours);
        return Results.Ok();
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// Is each engine answering? GET / on every server (both rooms of a pair), in parallel.
app.MapGet("/api/engines/status", async (IHttpClientFactory factory) =>
{
    List<EngineDef> engines;
    try { engines = EngineCatalog.Load(options.DataDir); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
    var http = factory.CreateClient("probe");
    // The state of one server, and the build its GET / reports (EngineVersions.Read; null when it says none).
    async Task<(string? State, string? Version)> Probe(EngineDef e, string? url)
    {
        // A closed robot plays nothing: it is not asked, which could wake (and cost) a server that sleeps.
        if (string.IsNullOrEmpty(url) || e.Closed) return (null, null);
        // A name that really does not resolve fails the second time too.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var request = EngineVersions.InfoRequest(e, url);
                using var r = await http.SendAsync(request);
                if (!r.IsSuccessStatusCode) return ($"HTTP {(int)r.StatusCode}", null);
                return ("ok", EngineVersions.Read(await r.Content.ReadAsStringAsync()));
            }
            catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.NameResolutionError && attempt == 1)
            {
                await Task.Delay(500);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return (ex is TaskCanceledException ? "no answer in 5 s" : ex.Message, null); }
        }
    }
    var rows = await Task.WhenAll(engines.Select(async e =>
    {
        var (open, closed, backup) = (Probe(e, e.Url), Probe(e, e.ClosedUrl), Probe(e, e.BackupUrl));
        var (o, c, b) = (await open, await closed, await backup);
        // The closed room's build too when it differs: a pair half-way through an update.
        string? version = o.Version ?? c.Version;
        if (o.Version != null && c.Version != null && o.Version != c.Version) version = $"{o.Version} / closed {c.Version}";
        return new { e.Name, open = o.State, closed = c.State, backup = b.State, version };
    }));
    return Results.Ok(rows);
});

// The Robots page's response times over the last week's finished matches (EngineStats.cs).
app.MapGet("/api/engines/stats", (MatchRunner runner) =>
{
    try
    {
        var engines = EngineCatalog.Load(options.DataDir);
        var times = EngineStats.ResponseTimes(engines, runner.Snapshot(), runner.FolderOf, DateTime.UtcNow);
        return Results.Ok(new
        {
            days = EngineStats.Days,
            engines = engines.Select(e => new EngineStats.EngineRow(e.Name, times.TryGetValue(e.Name, out var t) ? t : null)),
        });
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// The robots that run in Docker on this computer: robots = their containers by the robot's name. enabled = false: not turned on.
app.MapGet("/api/engines/docker", async (LocalDocker docker, CancellationToken ct) =>
{
    var (seen, error) = await docker.SeeAsync(ct);
    if (seen == null) return Results.Ok(new { enabled = docker.Enabled, error });
    try
    {
        var robots = EngineCatalog.Load(options.DataDir).Select(e => (e.Name, Containers: docker.Of(e, seen))).Where(r => r.Containers.Count > 0);
        return Results.Ok(new { enabled = true, machine = seen.Machine, robots = robots.ToDictionary(r => r.Name, r => r.Containers) });
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// An engine's own GET / (systems it plays and reads, carding, ...), fetched FROM HERE: the compose
// stack's engines (brill-service, ben, pidgin, ...) have names a browser outside the stack cannot
// resolve, so the page links here rather than to the server. Only URLs in engines.json are fetched.
// The engine's own container log for the last ?minutes= (default 10, at most 1440), health checks left out as in
// what its owner is mailed after a match (DockerLogs.cs); ?raw=1 = all of it. Only for an entry with a "container".
app.MapGet("/api/engines/{name}/container-log", async (string name, int? minutes, int? raw, DockerLogs docker, CancellationToken ct) =>
{
    List<EngineDef> catalog;
    try { catalog = EngineCatalog.Load(options.DataDir); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
    var engine = catalog.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    if (engine?.Container is not { Length: > 0 } container) return Results.NotFound($"{name} has no container in engines.json.");
    var to = DateTime.UtcNow;
    var (text, why) = await docker.ReadAsync(container, to.AddMinutes(-Math.Clamp(minutes ?? 10, 1, 1440)), to, ct);
    if (text == null) return Results.Problem(why, statusCode: 502);
    if (raw == 1) return Results.Text(text, "text/plain; charset=utf-8");
    var (kept, dropped) = DockerLogs.WithoutHealthChecks(text);
    return Results.Text($"# {dropped} health-check line(s) left out (?raw=1 for all)\n{kept}", "text/plain; charset=utf-8");
});

app.MapGet("/api/engines/{name}/info", async (string name, string? room, IHttpClientFactory factory) =>
{
    List<EngineDef> engines;
    try { engines = EngineCatalog.Load(options.DataDir); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
    var engine = engines.FirstOrDefault(e => e.Name == name);
    if (engine == null) return Results.NotFound($"There is no robot named {name}.");
    var url = room == "closed" ? engine.ClosedUrl : room == "backup" ? engine.BackupUrl : engine.Url;
    if (string.IsNullOrEmpty(url)) return Results.NotFound($"{name} has no {room ?? "open"} room server");
    try
    {
        // With the engine's bearer token (Tenace, DownTwo answer 401 without it); the token never reaches the browser.
        using var request = EngineVersions.InfoRequest(engine, url);
        using var r = await factory.CreateClient("probe").SendAsync(request);
        var body = await r.Content.ReadAsStringAsync();
        var type = r.Content.Headers.ContentType?.ToString() ?? "text/plain; charset=utf-8";
        // Pass an error page through as text: GET / answering 404 says the server is up but has no
        // info page, which is worth seeing rather than a blank tab.
        if (!r.IsSuccessStatusCode) return Results.Text($"{url}/ answered HTTP {(int)r.StatusCode}\n\n{body}", "text/plain; charset=utf-8");
        return Results.Text(body, type);
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        return Results.Text($"{url}/ did not answer: {(ex is TaskCanceledException ? "no answer in 5 s" : ex.Message)}", "text/plain; charset=utf-8", statusCode: 502);
    }
});

// How each team of a planned match will read the other, before it is queued.
app.MapGet("/api/check", (string home, string away, string? homeCard, string? awayCard, EngineCards cards) =>
{
    var engines = EngineCatalog.Load(options.DataDir);
    var h = engines.FirstOrDefault(e => e.Name == home);
    var a = engines.FirstOrDefault(e => e.Name == away);
    if (h == null || a == null) return Results.BadRequest("There is no such robot.");
    if ((CardError(cards, h, homeCard) ?? CardError(cards, a, awayCard)) is { } bad) return Results.BadRequest(bad);
    return Results.Ok(new[] { TeamArguments.Describe(h, homeCard), TeamArguments.Describe(a, awayCard) }
        .Concat(Readings(cards, h, a, homeCard, awayCard).Select(r => (r.Asks ? "NOT SETTLED: " : "") + r)));
});

// How each side of a match reads the other's card, the home side's reading first.
static CardReading[] Readings(EngineCards cards, EngineDef h, EngineDef a, string? homeCard, string? awayCard)
    => new[] { CardAlignment.For(h, a, awayCard, cards.ReadsOf(h)), CardAlignment.For(a, h, homeCard, cards.ReadsOf(a)) };

static bool IsCardName(string name) => name.Length is > 0 and <= 60 && !name.Any(c => char.IsControl(c) || c is '<' or '>' or '"' or '\\' or '&' or '?' or '#');

// A reading as the pages get it. One that is not settled comes with the names the reader lists, to choose from.
static object Shown(EngineCards cards, EngineDef reader, CardReading r)
    => new { r.Reader, r.Opponent, r.Card, r.Chosen, r.Told, r.Quality, r.How, r.Asks, r.Suggest, Options = r.Asks ? cards.ReadsOf(reader).ReadsSystems : null };

// Every pairing of a round robin or tournament field (?engines=a,b=Card,c; an entry without a card plays its
// default): the readings that are not settled, which the round-robin form asks about before it is queued.
app.MapGet("/api/alignment/field", (string engines, EngineCards cards) =>
{
    var catalog = EngineCatalog.Load(options.DataDir);
    var field = new List<(EngineDef Engine, string? Card)>();
    foreach (var entry in engines.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var (name, card) = RoundRobinPlan.Entry(entry);
        if (catalog.FirstOrDefault(e => e.Name == name) is not { } engine) return Results.BadRequest($"There is no robot named {name}.");
        if (CardError(cards, engine, card) is { } bad) return Results.BadRequest(bad);
        field.Add((engine, JobCard(engine, card)));
    }
    var open = new List<object>();
    var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    // Every other entry, the same robot on another card included.
    for (int i = 0; i < field.Count; i++)
        for (int j = 0; j < field.Count; j++)
            if (i != j && CardAlignment.For(field[i].Engine, field[j].Engine, field[j].Card, cards.ReadsOf(field[i].Engine)) is { Asks: true } r
                && asked.Add(r.Reader + "\n" + r.Card))
                open.Add(Shown(cards, field[i].Engine, r));
    return Results.Ok(open);
});

// The readings as data: the Cards box of the form, and what is asked before a match is queued.
app.MapGet("/api/alignment", (string home, string away, string? homeCard, string? awayCard, EngineCards cards) =>
{
    var engines = EngineCatalog.Load(options.DataDir);
    var h = engines.FirstOrDefault(e => e.Name == home);
    var a = engines.FirstOrDefault(e => e.Name == away);
    if (h == null || a == null) return Results.BadRequest("There is no such robot.");
    if ((CardError(cards, h, homeCard) ?? CardError(cards, a, awayCard)) is { } bad) return Results.BadRequest(bad);
    var readings = Readings(cards, h, a, homeCard, awayCard);
    return Results.Ok(new[] { Shown(cards, h, readings[0]), Shown(cards, a, readings[1]) });
});

// Card matches: what a robot is told about a card it does not know, as somebody answered (CardMatches.cs). "open": what the matches
// on the queue still wait to have answered; they are played with what is known if nobody does.
app.MapGet("/api/card-matches", (MatchRunner runner, EngineCards cards) =>
{
    try
    {
        var engines = EngineCatalog.Load(options.DataDir);
        EngineDef? Find(string name) => engines.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var open = new List<object>();
        var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in runner.Snapshot().Where(j => j.State == MatchState.Queued))
            if (Find(job.Home) is { } h && Find(job.Away) is { } a)
                foreach (var (reader, r) in new[] { h, a }.Zip(Readings(cards, h, a, job.HomeCard, job.AwayCard)))
                    if (r.Asks && asked.Add(r.Reader + "\n" + r.Card)) open.Add(Shown(cards, reader, r));
        return Results.Ok(new
        {
            open,
            saved = CardMatches.Load(options.DataDir).All.Select(m =>
            {
                var reader = Find(m.Reader);
                var list = reader == null ? null : cards.ReadsOf(reader).ReadsSystems;
                // Refused now: the robot no longer lists the name, so the question is asked again.
                return new { m.Card, m.Reader, m.Told, Options = list, OnList = reader != null, Gone = list != null && m.Told.Length > 0 && CardAlignment.Listed(m.Told, list) == null };
            }),
        });
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});
app.MapPost("/api/card-matches", async (HttpRequest request, EngineCards cards) =>
{
    var form = await request.ReadFormAsync();
    try { return SaveMatch(cards, form["reader"].ToString().Trim(), form["card"].ToString().Trim(), form["told"].ToString().Trim()) is { } why ? Results.BadRequest(why) : Results.Ok(); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
}).DisableAntiforgery();
app.MapDelete("/api/card-matches", (string reader, string card) =>
{
    try { CardMatches.Save(options.DataDir, reader, card, null); return Results.Ok(); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message); }
});

// Keeps an answer; told "-" = tell it nothing. Null when it is kept, else why not.
string? SaveMatch(EngineCards cards, string reader, string card, string told)
{
    if (EngineCatalog.Load(options.DataDir).FirstOrDefault(e => e.Name.Equals(reader, StringComparison.OrdinalIgnoreCase)) is not { } engine) return $"There is no robot named {reader}.";
    if (!IsCardName(card)) return "Write the name of the card the opponent plays.";
    if (told.Length == 0) return $"Choose what {engine.Name} is to be told about {card}.";
    if (told == CardMatches.Nothing) told = "";
    else if (cards.ReadsOf(engine).ReadsSystems is { } list)
    {
        if (CardAlignment.Listed(told, list) is not { } listed) return $"{engine.Name} does not read {told}. It reads {string.Join(", ", list)}.";
        told = listed;
    }
    else if (!IsCardName(told)) return "Write a name the robot knows.";
    CardMatches.Save(options.DataDir, engine.Name, card, told);
    app.Logger.LogInformation("Card match: {Engine} is told {Told} about {Card}", engine.Name, told.Length == 0 ? "nothing" : told, card);
    return null;
}

// What each team of a match plays and what its server is sent, as SeatMatch works it out before the first board
// (MatchCards.cs): the overview page, cards.html.
app.MapGet("/api/cards", async (string home, string away, string? homeCard, string? awayCard, EngineCards cards, CancellationToken ct) =>
{
    var engines = EngineCatalog.Load(options.DataDir);
    var h = engines.FirstOrDefault(e => e.Name.Equals(home, StringComparison.OrdinalIgnoreCase));
    var a = engines.FirstOrDefault(e => e.Name.Equals(away, StringComparison.OrdinalIgnoreCase));
    if (h == null || a == null) return Results.BadRequest($"There is no robot named {(h == null ? home : away)}.");
    try { return Results.Ok(await MatchCards.AskAsync(options.SeatMatch, h, a, homeCard, awayCard, cards, ct)); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 502); }
});

// A card the engine is not entered with is refused: it would be sent as ourSystem and answered 400, or played as
// its default with the match saying otherwise. Null = no card asked (its default).
static string? CardError(EngineCards cards, EngineDef engine, string? card) => cards.CardError(engine, card);

// The card as the job keeps it: null for none or the engine's default.
static string? JobCard(EngineDef engine, string? card) => TeamArguments.Chosen(engine, card);

app.MapGet("/api/matches", (string? reference, MatchRunner runner) =>
    runner.Snapshot().Where(j => string.IsNullOrEmpty(reference) || j.Reference == reference).OrderByDescending(j => j.CreatedUtc));
app.MapGet("/api/matches/{id}", (string id, MatchRunner runner) => runner.Find(id) is { } job ? Results.Ok(job) : Results.NotFound("There is no such match."));

// Whether the tournament site gets its updates (SiteUpdates.cs).
app.MapGet("/api/site", (SiteUpdates site) => new { site.Enabled, site.Error, site.LastSentUtc });

app.MapPost("/api/matches", async (HttpRequest request, MatchRunner runner, EngineCards cards) =>
{
    var form = await request.ReadFormAsync();
    string home = form["home"].ToString(), away = form["away"].ToString();
    var engines = EngineCatalog.Load(options.DataDir);
    var h = engines.FirstOrDefault(e => e.Name == home);
    var a = engines.FirstOrDefault(e => e.Name == away);
    if (h == null || a == null) return Results.BadRequest("Pick two robots from the list.");
    // "Ignore engine hours": the operator forces a match with a closed engine, or one outside its hours.
    bool ignoreHours = form["ignoreHours"] == "on" || form["ignoreHours"] == "true";
    if (!ignoreHours && ClosedError(h, a) is { } closed)
        return Results.BadRequest(closed + " To play this match anyway, tick \"Play also outside the robots' opening hours\"; "
            + "to open the robot, press Hours on its card.");
    if (new[] { h, a }.FirstOrDefault(e => string.IsNullOrWhiteSpace(e.Url)) is { } noUrl)
        return Results.BadRequest($"{noUrl.Name} has no address, so it cannot play even when forced.");
    if ((CardError(cards, h, form["homeCard"]) ?? CardError(cards, a, form["awayCard"])) is { } badCard) return Results.BadRequest(badCard);

    static int? Int(string? s) => int.TryParse(s, out int v) ? v : null;
    int boards = Int(form["boards"]) ?? 0;
    if (boards < 1 || boards > 2000) return Results.BadRequest("Boards must be 1-2000.");
    var pbn = form.Files.GetFile("pbn");
    bool upload = pbn is { Length: > 0 };
    var (seed, seedError) = upload ? (null, null) : ReadSeed(form["seed"]);
    if (seedError != null) return Results.BadRequest(seedError);
    var job = new MatchJob
    {
        Home = h.Name,
        Away = a.Name,
        HomeCard = JobCard(h, form["homeCard"]),
        AwayCard = JobCard(a, form["awayCard"]),
        Boards = boards,
        Seed = seed,
        Start = upload ? Math.Max(1, Int(form["start"]) ?? 1) : 1,
        PbnName = upload ? Path.GetFileName(pbn!.FileName) : null,
        Title = string.IsNullOrWhiteSpace(form["title"]) ? $"{h.Name} v {a.Name}" : form["title"].ToString().Trim(),
        Pace = Math.Clamp(Int(form["pace"]) ?? 200, 0, 10000),
        ParallelRooms = ParallelRoomsOf(form),
        IndependentRooms = OwnPace(form),
        TimePerBoard = Math.Clamp(Int(form["timePerBoard"]) ?? 120, 0, 3600),
        Stream = form["stream"] == "on" || form["stream"] == "true",
        MailOwners = form["mailOwners"] == "on" || form["mailOwners"] == "true",
        LiveDd = form["liveDd"] == "on" || form["liveDd"] == "true",
        IgnoreHours = ignoreHours,
        // "Use backup servers": each engine with a backupUrl plays there (BBAZBridge on zbridge.club).
        UseBackup = form["useBackup"] == "on" || form["useBackup"] == "true",
    };
    if (TournamentDetails.Read(name => form[name].ToString(), job, !string.IsNullOrEmpty(options.BridgerezToken)) is { } notThis) return Results.BadRequest(notThis);
    if (string.IsNullOrWhiteSpace(form["title"]) && TournamentDetails.Title(job) is { } title) job.Title = title;
    // parallel=true: the parallel pool, unstreamed, as a teams tournament's parallel match (API only, for
    // measuring how many matches the match PC carries at once).
    if (form["parallel"] == "on" || form["parallel"] == "true")
    {
        job.Parallel = true;
        job.Stream = false;
        // On the live page whenever no streamed match is there.
        job.StreamFallback = form["liveWhenIdle"] == "on" || form["liveWhenIdle"] == "true";
    }
    await using var file = job.PbnName != null ? pbn!.OpenReadStream() : null;
    return await Dealt(() => runner.EnqueueOnceAsync(job, file));
}).DisableAntiforgery();

// A match that has been played already goes to the live page from its file, or from BBO's Vugraph archive (PlayedMatches.cs).
app.MapPost("/api/played-matches", async (HttpRequest request, MatchRunner runner, IHttpClientFactory factory, CancellationToken ct) =>
{
    if (string.IsNullOrEmpty(options.PublishUrl)) return Results.BadRequest("There is no live page to show the match on (LIVEHOST_PUBLISH_URL).");
    var form = await request.ReadFormAsync(ct);
    var upload = form.Files.GetFile("file");
    string link = form["link"].ToString().Trim(), name;
    byte[] bytes;
    try
    {
        if (upload is { Length: > 0 })
        {
            if (upload.Length > PlayedMatches.MaxBytes) return Results.BadRequest("The file is too large.");
            using var ms = new MemoryStream();
            await upload.CopyToAsync(ms, ct);
            (bytes, name) = (ms.ToArray(), Path.GetFileName(upload.FileName));
        }
        else if (link.Length == 0) return Results.BadRequest("Choose a file, or paste a link from BBO's Vugraph archive.");
        else if (PlayedMatches.BboFile(link) is { } address)
            (bytes, name) = (await PlayedMatches.FetchAsync(factory.CreateClient("bbo"), address, app.Logger, ct), $"BBO Vugraph {address[(address.LastIndexOf('=') + 1)..]}");
        else return Results.BadRequest("That is not a link to a match in BBO's Vugraph archive.");
        var match = Abra.Pbn.PlayedMatch.Read(Abra.Pbn.PlayedMatch.Decode(bytes));
        int pace = int.TryParse(form["pace"], out int p) ? Math.Clamp(p, 0, 10000) : 2000;
        var job = PlayedMatches.JobOf(match, name, form["title"], pace, form["independentRooms"] == "on" || form["independentRooms"] == "true");
        return Results.Ok(await runner.EnqueueAsync(job, new MemoryStream(bytes)));
    }
    catch (FormatException ex) { return Results.BadRequest(ex.Message); }
}).DisableAntiforgery();

// The seed a match or round robin is dealt from: blank = a new random one (BigDeal.NewKey), else the
// operator's or requester's own, which deals the same boards as every other match with that seed.
static (string? Seed, string? Error) ReadSeed(string? text)
{
    string s = (text ?? "").Trim();
    if (s.Length == 0) return (BigDeal.NewKey(), null);
    return BigDeal.CheckSeed(s) is { } bad ? (null, bad) : (s, null);
}

// Queues something that deals its boards first: a dealer failure is the operator's to read, not a 500.
static async Task<IResult> Dealt<T>(Func<Task<T>> enqueue)
{
    try { return Results.Ok(await enqueue()); }
    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
    {
        return Results.Problem($"The boards could not be dealt: {ex.Message}", statusCode: 500);
    }
}

app.MapPost("/api/matches/{id}/cancel", (string id, MatchRunner runner) => runner.Cancel(id) ? Results.Ok() : Results.NotFound());
// Where a match that has not begun is to play: to = live (on the live page), parallel (beside the others) or offline (not here:
// off the queue for good). Answers what came of it: Moved, Withdrawn, Unchanged, or TooLate when it has begun.
app.MapPost("/api/matches/{id}/move", async (string id, HttpRequest request, MatchRunner runner) =>
{
    string to = (await request.ReadFormAsync())["to"].ToString();
    if (to is not ("live" or "parallel" or "offline")) return Results.BadRequest("\"to\" is live, parallel or offline.");
    return runner.Find(id) == null ? Results.NotFound("There is no such match.") : Results.Ok(new { change = runner.ApplyPlayMode(id, to).ToString() });
}).DisableAntiforgery();
// A queued match to the front of its lane (queue order only; it still waits for busy or closed engines).
app.MapPost("/api/matches/{id}/play-next", (string id, MatchRunner runner) =>
    runner.PlayNext(id) is { } why ? Results.Text(why, statusCode: 409) : Results.Ok());
// A queued match put off until the operator puts it back (on=0): the others go before it.
app.MapPost("/api/matches/{id}/postpone", (string id, HttpRequest req, MatchRunner runner) =>
    runner.SetPostponed(id, req.Query["on"] != "0") is { } why ? Results.Text(why, statusCode: 409) : Results.Ok());
// A match held by engine hours started anyway: it ignores them from now on (MatchRunner.StartNow).
app.MapPost("/api/matches/{id}/start-now", (string id, MatchRunner runner) =>
    runner.StartNow(id) is { } why ? Results.Text(why, statusCode: 409) : Results.Ok());
app.MapPost("/api/matches/{id}/pause", (string id, MatchRunner runner) => runner.SetPaused(id, true) ? Results.Ok() : Results.NotFound());
app.MapPost("/api/matches/{id}/resume", (string id, MatchRunner runner) => runner.SetPaused(id, false) ? Results.Ok() : Results.NotFound());
// Off the live page for good: the match plays the rest offline and the next one takes the page (MatchRunner.TakeOffAir).
app.MapPost("/api/matches/{id}/off-air", (string id, MatchRunner runner) => runner.TakeOffAir(id) ? Results.Ok() : Results.NotFound());
// Void failed boards from now on (an engine nobody maintains, failing on one position): stops and carries on a running match, offline.
app.MapPost("/api/matches/{id}/void-failures", (string id, HttpRequest req, MatchRunner runner) =>
    runner.VoidFailures(id, req.Query["team"].FirstOrDefault()) is { } why ? Results.Text(why, statusCode: 409) : Results.Ok());
// Double dummy on the live page's tables for this match (?on=1 / ?on=0); sent to the live host at once while it streams.
app.MapPost("/api/matches/{id}/dd", (string id, HttpRequest req, MatchRunner runner) =>
    runner.SetLiveDd(id, req.Query["on"] == "1") ? Results.Ok() : Results.NotFound());
// The pace (?ms=0-10000) of a running or queued match; a running one plays its next decision at it.
app.MapPost("/api/matches/{id}/pace", (string id, HttpRequest req, MatchRunner runner) =>
    !int.TryParse(req.Query["ms"], out int ms) || ms < 0 || ms > 10000 ? Results.BadRequest("Pace: 0-10000 ms.")
    : runner.SetPace(id, ms) ? Results.Ok() : Results.NotFound());
// A stopped / interrupted / failed match back on the queue, carrying on from its PBN (SeatMatch --resume).
// ?stream=0 carries it on OFF the live page, so it plays beside the streamed match instead of waiting.
app.MapPost("/api/matches/{id}/continue", (string id, HttpRequest req, MatchRunner runner) =>
    runner.Continue(id, offStream: req.Query["stream"] == "0") is { } why ? Results.Text(why, statusCode: 409) : Results.Ok());
// An ended match played again as a new match: same engines, boards and settings (MatchRunner.ReplayAsync).
// ?stream=1 / ?stream=0 overrides the original's choice.
app.MapPost("/api/matches/{id}/replay", async (string id, HttpRequest req, MatchRunner runner) =>
{
    bool? stream = req.Query["stream"].ToString() switch { "1" => true, "0" => false, _ => null };
    // ?onAir=1: off the stream, on the live page whenever it is idle (MatchJob.StreamFallback).
    bool onAir = req.Query["onAir"].ToString() is "1" or "true";
    var (job, why) = await runner.ReplayAsync(id, stream, onAir);
    return job != null ? Results.Ok(job) : Results.Text(why, statusCode: why == "No such match." ? 404 : 409);
});
// A stopped match closed for good: Continue refuses it from then on (no reopen).
app.MapPost("/api/matches/{id}/close", (string id, MatchRunner runner) =>
    runner.Close(id) is { } why ? Results.Text(why, statusCode: 409) : Results.Ok());
// The live page's past matches, and taking one off it. Here and not on the live page: that page is public and has no sign-in.
app.MapGet("/api/past", async (MatchRunner runner, CancellationToken ct) =>
{
    var (json, error) = await runner.GetPastAsync(ct);
    return json != null ? Results.Text(json, "application/json") : Results.Problem(error, statusCode: 502);
});
app.MapDelete("/api/past/{id}", async (string id, MatchRunner runner, CancellationToken ct) =>
    await runner.DeletePastAsync(id, ct) is { } why ? Results.Problem(why, statusCode: 502) : Results.Ok());
// Archive: off the main list, display only (files and results untouched). Undone by unarchive.
app.MapPost("/api/matches/{id}/archive", (string id, MatchRunner runner) =>
    runner.SetArchived(id, true) is { } why ? Results.Text(why, statusCode: 409) : Results.Ok());
app.MapPost("/api/matches/{id}/unarchive", (string id, MatchRunner runner) =>
    runner.SetArchived(id, false) is { } why ? Results.Text(why, statusCode: 409) : Results.Ok());
// Every finished / closed match older than ?days= (default 7, 0 = all of them); answers how many.
app.MapPost("/api/matches/archive-old", (HttpRequest req, MatchRunner runner) =>
    Results.Ok(new { archived = runner.ArchiveOlderThan(int.TryParse(req.Query["days"], out int d) && d >= 0 ? d : 7) }));

// ---------------------------------------------------------------------- Requests from the live page
app.MapGet("/api/requests", async (LiveHostRequests requests) =>
{
    if (!requests.Enabled) return Results.Ok(new { enabled = false, requests = Array.Empty<MatchRequestView>() });
    try { return Results.Ok(new { enabled = true, requests = await requests.ListAsync() }); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
    {
        return Results.Problem($"The live host did not answer: {ex.Message}", statusCode: 502);
    }
});

// Accept: the match goes on the queue now, always streamed, and the request says so on the public list.
// The form carries the deal number for generated boards and the running settings from the page's form.
app.MapPost("/api/requests/{id}/accept", async (string id, HttpRequest request, LiveHostRequests requests, MatchRunner runner, EngineCards cards) =>
{
    if (!requests.Enabled) return Results.BadRequest("No live host is configured (LIVEHOST_PUBLISH_URL).");
    var form = await request.ReadFormAsync();
    static int? Int(string? s) => int.TryParse(s, out int v) ? v : null;
    try
    {
        var r = (await requests.ListAsync()).FirstOrDefault(x => x.Id == id);
        if (r == null) return Results.NotFound("No such request.");
        if (r.Status != "pending") return Results.Conflict($"This request is already {r.Status}.");
        var engines = EngineCatalog.Load(options.DataDir);
        var h = engines.FirstOrDefault(e => e.Name == r.Home);
        var a = engines.FirstOrDefault(e => e.Name == r.Away);
        if (h == null || a == null) return Results.BadRequest($"{(h == null ? r.Home : r.Away)} is no longer on the list of robots.");
        if (ClosedError(h, a) is { } closed) return Results.BadRequest(closed);
        // The cards: the Accept dialog's (prefilled with the requester's), else the requester's own.
        string? homeCard = form.ContainsKey("homeCard") ? form["homeCard"].ToString() : r.HomeCard;
        string? awayCard = form.ContainsKey("awayCard") ? form["awayCard"].ToString() : r.AwayCard;
        if (r.Field == true)
        {
            // A table against a field: all four seats play the card of the robots in North, East and West, the
            // robot in South too -- it partners one of them, who reads its calls with that card.
            string fieldCard = !string.IsNullOrWhiteSpace(homeCard) ? homeCard.Trim() : cards.For(h).Default;
            if (CardError(cards, a, fieldCard) is { } notPlayed)
                return Results.BadRequest($"At a table against a field all four seats play {fieldCard}, {h.Name}'s card in North, East and West. {notPlayed}");
            awayCard = fieldCard;
        }
        if ((CardError(cards, h, homeCard) ?? CardError(cards, a, awayCard)) is { } badCard) return Results.BadRequest(badCard);
        // What the requester answered about a card the other robot does not know, where nobody has answered since.
        if (r.Field != true)
            foreach (var (reading, answer) in Readings(cards, h, a, homeCard, awayCard).Zip(new[] { r.HomeReads, r.AwayReads }))
                if (reading.Asks && !string.IsNullOrEmpty(answer) && SaveMatch(cards, reading.Reader, reading.Card, answer) is { } notKept)
                    app.Logger.LogWarning("Request {Id}: {Why}", id, notKept);
        // The operator may change the board count on accepting -- the public form stops at 64, and a
        // requester who wants more says so in the comment. Same 1-2000 as a match started here.
        int boards = Int(form["boards"]) ?? r.Boards;
        if (boards < 1 || boards > 2000) return Results.BadRequest("Boards must be 1-2000.");
        await using var pbn = r.PbnName != null ? await requests.PbnAsync(id) : null;
        bool fieldTable = r.Field == true;
        if (fieldTable)
        {
            // A table against a field plays every board of the field, whatever the form says: one that skips a
            // board has no place in it. The file is read as SeatMatch will read it, so a bad one is refused here.
            if (pbn == null) return Results.BadRequest("This request has no field file.");
            string text;
            using (var reader = new StreamReader(pbn, leaveOpen: true)) text = await reader.ReadToEndAsync();
            pbn.Position = 0;
            var field = Abra.Pbn.FieldScoring.Read(text);
            if (!field.FullPlay) return Results.BadRequest($"The field was played {field.PlayMode!.Replace('_', ' ')}: SeatMatch cannot preset an auction yet.");
            if (field.Complete.Count == 0) return Results.BadRequest("Nobody in the field file has a result on every board: there is nothing to score against.");
            boards = field.Boards.Count;
        }
        else if (pbn != null && boards != r.Boards)
        {
            // An uploaded file plays its first N boards, so N cannot be more than it holds.
            int inFile = CountPbnBoards(pbn);
            pbn.Position = 0;
            if (boards > inFile) return Results.BadRequest($"{r.PbnName} holds {inFile} boards; {boards} asked for.");
        }
        // Generated boards: the seed the operator confirmed (the requester's own, or blank = a new one).
        var (seed, seedError) = r.PbnName != null ? (null, null) : ReadSeed(form["seed"]);
        if (seedError != null) return Results.BadRequest(seedError);
        // On the live page or off it: the Accept dialog's checkbox (prefilled with the requester's choice), else theirs.
        bool streamed = form.ContainsKey("stream") ? form["stream"] != "false" : r.Stream;
        var job = new MatchJob
        {
            Home = h.Name,
            Away = a.Name,
            HomeCard = JobCard(h, homeCard),
            AwayCard = JobCard(a, awayCard),
            Boards = boards,
            Seed = seed,
            Start = 1,
            PbnName = r.PbnName,
            EntrantSeat = fieldTable ? "S" : null,
            Title = fieldTable ? $"{a.Name} against the field{(r.FieldEvent != null ? " of " + r.FieldEvent : "")} (requested by {r.Name})"
                : r.ReplayOf != null ? $"{h.Name} v {a.Name} (rerun requested by {r.Name})" : $"{h.Name} v {a.Name} (requested by {r.Name})",
            Pace = Math.Clamp(Int(form["pace"]) ?? 200, 0, 10000),
            ParallelRooms = !fieldTable && form["parallelRooms"] != "false",
            IndependentRooms = OwnPace(form),
            TimePerBoard = Math.Clamp(Int(form["timePerBoard"]) ?? 120, 0, 3600),
            // Streamed unless the requester (or the Accept dialog) said otherwise. Off the stream it plays in the
            // parallel pool, so it does not wait for the one live page, and it may still go on air while the page
            // is idle (StreamFallback, PutOnAir).
            Stream = streamed,
            Parallel = !streamed,
            StreamFallback = !streamed,
            // The Accept dialog asks (only when an engine has an owner address).
            MailOwners = form["mailOwners"] == "true",
            Requested = true,
        };
        MatchJob queued;
        try { queued = await runner.EnqueueAsync(job, pbn); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Results.Problem($"The boards could not be dealt: {ex.Message}", statusCode: 500);
        }
        // A changed count goes on the public list too, with what was asked for, so the requester sees why.
        // The stream choice goes back too, so the public list does not link a match off the stream to the live page.
        if (boards != r.Boards)
            await requests.UpdateAsync(id, new { status = "accepted", jobId = queued.Id, matchState = queued.State.ToString(),
                                                 boards, stream = streamed, note = $"Played as {boards} boards ({r.Boards} asked for)." });
        else
            await requests.UpdateAsync(id, new { status = "accepted", jobId = queued.Id, matchState = queued.State.ToString(), stream = streamed });
        return Results.Ok(queued);
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
    {
        return Results.Problem($"The live host did not answer: {ex.Message}", statusCode: 502);
    }
}).DisableAntiforgery();

// Decline, with an optional reason the public list shows.
app.MapPost("/api/requests/{id}/reject", async (string id, HttpRequest request, LiveHostRequests requests) =>
{
    if (!requests.Enabled) return Results.BadRequest("No live host is configured (LIVEHOST_PUBLISH_URL).");
    var form = await request.ReadFormAsync();
    try
    {
        await requests.UpdateAsync(id, new { status = "rejected", note = form["note"].ToString() });
        return Results.Ok();
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        return Results.Problem($"The live host did not answer: {ex.Message}", statusCode: 502);
    }
}).DisableAntiforgery();

// An engine with "hours": "closed" is listed but never plays: refuse the match rather than queue it for ever.
static string? ClosedError(params EngineDef[] engines)
    => engines.FirstOrDefault(e => e.Closed) is { } c
        ? $"{c.Name} is closed, so it is not played automatically."
        : null;

// ---------------------------------------------------------------------- Round robins
// The plan for a field (pairings by round and each match's boards), for the page before it is queued. Each entry
// is "Engine" or "Engine=Card": the card must be one the engine is entered with; its default is kept as no card,
// so the field holds "Engine" or "Engine=Card". The same robot may be entered on two cards -- two entrants,
// which meet each other too -- but not twice on one card.
(List<string> Engines, string? Error) ReadField(string? csv, EngineCards cards)
{
    var catalog = EngineCatalog.Load(options.DataDir);
    var entries = (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var field = new List<string>();
    foreach (var entry in entries)
    {
        var (n, card) = RoundRobinPlan.Entry(entry);
        var e = catalog.FirstOrDefault(x => x.Name == n);
        if (e == null) return (field, $"'{n}' is not on the list of robots.");
        if (ClosedError(e) is { } closed) return (field, closed);
        if (CardError(cards, e, card) is { } bad) return (field, bad);
        string? c = JobCard(e, card);
        string key = c == null ? e.Name : $"{e.Name}={c}";
        if (field.Any(f => string.Equals(f, key, StringComparison.OrdinalIgnoreCase)))
            return (field, $"{e.Name} is entered twice on {(c ?? "its default card")}: enter it on another card, or once.");
        field.Add(key);
    }
    return field.Count < 2 ? (field, "Pick at least two robots.") : (field, null);
}

// Dealt boards are numbered 1..N in every match; with new boards each round, round r is set r of the seed.
object PlanView(List<PlannedMatch> plan, int boards, bool fromFile, bool newBoards) => plan.Select(p => new
{
    p.Round,
    home = Label(p.Home),
    away = Label(p.Away),
    boards = fromFile ? $"{p.Start}-{p.Start + boards - 1}" : newBoards ? $"1-{boards}, set {p.Round}" : $"1-{boards}",
});

// An entry as people read it: "BBA (BBA-Sayc)" on a card of its choice.
static string Label(string entry)
{
    var (engine, card) = RoundRobinPlan.Entry(entry);
    return card == null ? engine : $"{engine} ({card})";
}

app.MapGet("/api/events/plan", (string? engines, int? boards, int? first, int? start, bool? newBoards, bool? fromFile, EngineCards cards) =>
{
    var (field, error) = ReadField(engines, cards);
    if (error != null) return Results.BadRequest(error);
    int b = Math.Max(1, boards ?? 1);
    var plan = RoundRobinPlan.Plan(field, b, Math.Max(1, first ?? 1), Math.Max(1, start ?? 1), newBoards == true);
    return Results.Ok(new
    {
        rounds = RoundRobinPlan.Rounds(field.Count),
        matches = plan.Count,
        boardsInAll = plan.Count * b,
        distinctBoards = newBoards == true ? RoundRobinPlan.Rounds(field.Count) * b : b,
        plan = PlanView(plan, b, fromFile == true, newBoards == true),
    });
});

app.MapPost("/api/events", async (HttpRequest request, MatchRunner runner, EngineCards cards) =>
{
    var form = await request.ReadFormAsync();
    var (field, error) = ReadField(form["engines"], cards);
    if (error != null) return Results.BadRequest(error);
    static int? Int(string? s) => int.TryParse(s, out int v) ? v : null;
    static bool On(string? s) => s == "on" || s == "true";
    int boards = Int(form["boards"]) ?? 0;
    if (boards < 1 || boards > 2000) return Results.BadRequest("Boards per match must be 1-2000.");
    bool newBoards = On(form["newBoards"]);
    var pbn = form.Files.GetFile("pbn");
    bool upload = pbn is { Length: > 0 };
    var (seed, seedError) = upload ? (null, null) : ReadSeed(form["seed"]);
    if (seedError != null) return Results.BadRequest(seedError);
    var evt = new RoundRobinEvent
    {
        Title = string.IsNullOrWhiteSpace(form["title"]) ? $"Robot Round Robin {DateTime.Now:yyyy-MM-dd}" : form["title"].ToString().Trim(),
        Engines = field,
        Boards = boards,
        Seed = seed,
        Start = upload ? Math.Max(1, Int(form["start"]) ?? 1) : 1,
        PbnName = upload ? Path.GetFileName(pbn!.FileName) : null,
        NewBoardsEachRound = newBoards,
        Pace = Math.Clamp(Int(form["pace"]) ?? 200, 0, 10000),
        TimePerBoard = Math.Clamp(Int(form["timePerBoard"]) ?? 120, 0, 3600),
        ParallelRooms = ParallelRoomsOf(form),
        IndependentRooms = OwnPace(form),
        Stream = On(form["stream"]),
        // The matches at once in the parallel pool; streamed, one of them at a time is on the live page.
        Parallel = On(form["parallel"]),
        BreakSeconds = Math.Clamp(Int(form["breakSeconds"]) ?? 0, 0, 3600),
    };
    if (TournamentDetails.BridgerezEvent(form["bridgerezEvent"], !string.IsNullOrEmpty(options.BridgerezToken), out string? bridgerezEvent) is { } notSent) return Results.BadRequest(notSent);
    evt.BridgerezEvent = bridgerezEvent;
    // An uploaded file must hold every board the plan reaches, or a later round would fail half-way.
    if (evt.PbnName != null)
    {
        int count = 0;
        var seen = new HashSet<string>();
        using (var reader = new StreamReader(pbn!.OpenReadStream()))
            for (string? line; (line = await reader.ReadLineAsync()) != null;)
                if (line.StartsWith("[Board ", StringComparison.Ordinal) && seen.Add(line.Trim())) count++;
        int needed = evt.Start - 1 + (newBoards ? RoundRobinPlan.Rounds(field.Count) : 1) * boards;
        if (needed > count)
            return Results.BadRequest($"The file holds {count} boards; this plan needs boards up to number {needed} of it"
                                      + (newBoards ? $" ({RoundRobinPlan.Rounds(field.Count)} rounds x {boards})." : "."));
    }
    var plan = RoundRobinPlan.Plan(field, boards, evt.First, evt.Start, newBoards);
    await using var file = evt.PbnName != null ? pbn!.OpenReadStream() : null;
    return await Dealt(() => runner.EnqueueEventAsync(evt, plan, file));
}).DisableAntiforgery();

app.MapGet("/api/events", (MatchRunner runner) => runner.Events().OrderByDescending(e => e.CreatedUtc).Select(e => EventView(e, runner)));
app.MapGet("/api/events/{id}", (string id, MatchRunner runner) =>
    runner.FindEvent(id) is { } e ? Results.Ok(EventView(e, runner)) : Results.NotFound("There is no such round robin."));

static object EventView(RoundRobinEvent e, MatchRunner runner)
{
    var matches = runner.MatchesOf(e.Id);
    int done = matches.Count(RoundRobinPlan.Scored);
    string state = e.Cancelled ? "Stopped"
        : done == matches.Count ? "Finished"
        : matches.Any(m => m.State == MatchState.Running) ? "Running"
        : matches.Any(m => m.State == MatchState.Queued) ? "Waiting"
        : "Incomplete";   // nothing queued, some without a result: Continue them
    return new
    {
        // Entrants by their labels ("BBA (BBA-Sayc)"), unique even with one robot on two cards.
        e.Id, e.Title, Engines = e.Engines.Select(e.Label), e.Boards, e.First, e.Seed, e.Start, e.PbnName, e.NewBoardsEachRound, e.CreatedUtc, e.Parallel, e.Stream, e.BridgerezEvent,
        state, done, total = matches.Count,
        standings = RoundRobinPlan.Standings(e, matches).Select(s => s with { Engine = e.Label(s.Engine) }),
        matches = matches.Select(m => new { m.Id, m.Round, m.MatchNo, Home = e.Label(e.HomeOf(m)), Away = e.Label(e.AwayOf(m)), m.First, m.Start, m.State, m.HomeImps, m.AwayImps, m.Played, m.Void, m.Paused,
            m.Live, m.Pbn, m.Error, m.Waiting, m.Closed, m.BridgerezResult, m.Total, m.PastDeleted, Started = m.StartedUtc != null,
            OnAir = m.Watchable,
            Technical = m.Technical is { } t ? new { t.Board, t.Reason } : null }),
    };
}

app.MapPost("/api/events/{id}/cancel", (string id, MatchRunner runner) => runner.CancelEvent(id) ? Results.Ok() : Results.NotFound());

// A round robin queued to play one match after another: its queued matches join the parallel pool (the one playing carries on).
app.MapPost("/api/events/{id}/parallel", (string id, MatchRunner runner) => runner.MakeEventParallel(id) ? Results.Ok() : Results.NotFound());

app.MapGet("/api/events/{id}/files/{name}", (string id, string name, MatchRunner runner) =>
{
    var evt = runner.FindEvent(id);
    if (evt == null || name is not ("standings.txt" or "boards.pbn")) return Results.NotFound();
    string path = Path.Combine(runner.FolderOf(evt), name);
    if (!File.Exists(path)) return Results.NotFound();
    return Results.File(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
                        name.EndsWith(".txt") ? "text/plain; charset=utf-8" : "application/octet-stream", name);
});

// The run's console from line `from` on, for the page to follow.
app.MapGet("/api/matches/{id}/log", async (string id, int? from, MatchRunner runner) =>
{
    var job = runner.Find(id);
    if (job == null) return Results.NotFound();
    string path = runner.LogOf(job);
    if (!File.Exists(path)) return Results.Ok(new { lines = Array.Empty<string>(), next = 0 });
    string[] all;
    await using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
    using (var reader = new StreamReader(fs))
        all = (await reader.ReadToEndAsync()).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
    if (all.Length > 0 && all[^1].Length == 0) all = all[..^1];
    int start = Math.Clamp(from ?? 0, 0, all.Length);
    return Results.Ok(new { lines = all[start..], next = all.Length });
});

// The match reports (MatchReports.cs): the list, one zip, and filing one match now (a match that ended before
// reports were switched on, or again after a fix).
app.MapGet("/api/reports", (MatchReports reports) =>
    Results.Ok(reports.List().Select(f => new { name = f.Name, size = f.Length, savedUtc = f.LastWriteTimeUtc })));

app.MapGet("/api/reports/{name}", (string name, MatchReports reports) =>
{
    if (name != Path.GetFileName(name) || !name.StartsWith("BrillTM_", StringComparison.Ordinal) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        return Results.NotFound();
    string path = Path.Combine(reports.Dir, name);
    return File.Exists(path)
        ? Results.File(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), "application/zip", name)
        : Results.NotFound();
});

app.MapPost("/api/matches/{id}/report", async (string id, MatchRunner runner, MatchReports reports, CancellationToken ct) =>
{
    var job = runner.Find(id);
    if (job == null) return Results.NotFound();
    var (name, why) = await reports.FileAsync(job, ct);
    return name != null ? Results.Ok(new { name }) : Results.BadRequest(new { error = why });
});

// The match as it may be given to others, without addresses and logs: GET is the file, POST sends it to SHARE_MATCHES_URL.
app.MapGet("/api/matches/{id}/share", (string id, string? check, MatchRunner runner, MatchSharing sharing) =>
{
    var job = runner.Find(id);
    if (job == null) return Results.NotFound();
    var (zip, name, why) = sharing.Zip(job);
    // The page asks first whether there is a file, so it can tell why not.
    if (zip != null && check != null) return Results.Ok();
    return zip != null ? Results.File(zip, "application/zip", name) : Results.BadRequest(why);
});
app.MapPost("/api/matches/{id}/share", async (string id, MatchRunner runner, MatchSharing sharing, CancellationToken ct) =>
{
    var job = runner.Find(id);
    if (job == null) return Results.NotFound();
    var (why, _) = await sharing.SendAsync(job, ct);
    return why == null ? Results.Ok() : Results.BadRequest(why);
});
app.MapGet("/api/shared", (MatchSharing sharing) => new { to = sharing.To?.Host, auto = sharing.Auto, error = sharing.Error, matches = sharing.Done() });

app.MapGet("/api/matches/{id}/files", (string id, MatchRunner runner) =>
{
    var job = runner.Find(id);
    if (job == null) return Results.NotFound();
    var dir = new DirectoryInfo(runner.FolderOf(job));
    if (!dir.Exists) return Results.Ok(Array.Empty<object>());
    return Results.Ok(dir.GetFiles().OrderBy(f => f.Name).Select(f => new { name = f.Name, size = f.Length }));
});

app.MapGet("/api/matches/{id}/files/{name}", (string id, string name, MatchRunner runner) =>
{
    var job = runner.Find(id);
    if (job == null || name != Path.GetFileName(name) || name.StartsWith('.')) return Results.NotFound();
    string path = Path.Combine(runner.FolderOf(job), name);
    if (!File.Exists(path)) return Results.NotFound();
    string type = Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".zip" => "application/zip",
        ".json" => "application/json",
        ".log" or ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };
    return Results.File(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), type, name);
});

app.Run();
return 0;

// "Each table at its own pace" (SeatMatch --independent-rooms). When the form does not say, it follows
// the pace: an unpaced match is followed by clicking results, so a table need not wait for the other;
// a paced (streamed) one keeps the two tables on the same board.
// Both rooms at once unless the caller says otherwise ("false"/"off"): an API caller that leaves parallelRooms out
// gets the fast match the page's ticked box gives (the page always sends it, since an unticked box is absent).
static bool ParallelRoomsOf(IFormCollection form)
{
    string? v = form["parallelRooms"];
    return string.IsNullOrEmpty(v) || v == "on" || v == "true";
}

static bool OwnPace(IFormCollection form)
{
    string? v = form["independentRooms"];
    if (!string.IsNullOrEmpty(v)) return v == "on" || v == "true";
    return int.TryParse(form["pace"], out int pace) && pace == 0;
}

// Boards in a PBN file, counted the way the request form counts them (request.html countBoards): the
// distinct [Board tags, but no more than there are [Deal tags.
static int CountPbnBoards(Stream pbn)
{
    var boards = new HashSet<string>();
    int deals = 0;
    using var reader = new StreamReader(pbn, leaveOpen: true);
    for (string? line; (line = reader.ReadLine()) != null;)
    {
        line = line.Trim();
        if (line.StartsWith("[Board ", StringComparison.Ordinal)) boards.Add(line);
        else if (line.StartsWith("[Deal ", StringComparison.Ordinal)) deals++;
    }
    return Math.Min(boards.Count, deals);
}
