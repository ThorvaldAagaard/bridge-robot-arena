using System.Text;
using Abra.Shared;
using Cadabra;

// Cadabra: calculate, analyse, diagnose -- for ABRA. Stateless: a match comes in as a PBN, a report goes out as JSON.
//   POST /api/analyse   the PBN text of a teams match (two records a board, told apart by [Room]) -> the report (Report.cs)
//   POST /api/analyse-tournament   its matches as JSON (Tournament.cs) -> a report for each robot
//   GET  /              what this is, and its version
const int MaxBytes = 32 * 1024 * 1024, MaxBoards = 3000, MaxTournamentBytes = 512 * 1024 * 1024;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = MaxBytes);
builder.Services.AddSingleton<IDoubleDummy, Dds>();
var app = builder.Build();
app.Logger.LogInformation("Cadabra {Version}: calculate, analyse, diagnose - for ABRA, {Name}", AbraInfo.Version, AbraInfo.FullName);

// A solver that is missing or broken must stop the program here, not spoil a report later.
if (app.Services.GetRequiredService<IDoubleDummy>().Table("N:AKQJT98765432... .AKQJT98765432.. ..AKQJT98765432. ...AKQJT98765432")
    is not { } check || check[(Abra.Pbn.PbnPlayer.N, Abra.Pbn.PbnSuit.Spades)] != 13)
    throw new InvalidOperationException("The double-dummy solver gives wrong answers.");

var oneAtATime = new SemaphoreSlim(1, 1);   // a match keeps every processor busy
app.MapGet("/health", () => "ok");
app.MapGet("/", () => new { name = "Cadabra", about = "Calculate, analyse, diagnose: bridge match analysis for ABRA, " + AbraInfo.FullName, version = AbraInfo.Version, report = Analyst.ReportVersion });
app.MapPost("/api/analyse", async (HttpRequest request, IDoubleDummy solver, CancellationToken ct) =>
{
    using var reader = new StreamReader(request.Body, Encoding.UTF8);
    var match = Match.Read(await reader.ReadToEndAsync(ct));
    if (match.Boards.Count == 0) return Results.Text("No board in this file was played at both tables ([Room \"Open\"] and [Room \"Closed\"]).", statusCode: 422);
    if (match.Boards.Count > MaxBoards) return Results.Text($"At most {MaxBoards} boards at a time; this file has {match.Boards.Count}.", statusCode: 413);
    await oneAtATime.WaitAsync(ct);
    try { return Results.Json(await Task.Run(() => Analyst.Analyse(match, solver, DateTime.UtcNow, ct), ct)); }
    finally { oneAtATime.Release(); }
});
app.MapPost("/api/analyse-tournament", async (TournamentRequest asked, CancellationToken ct) =>
{
    if (asked.Matches is not { Count: > 0 }) return Results.Text("There is no match in it.", statusCode: 422);
    await oneAtATime.WaitAsync(ct);
    try { return Results.Json(await Task.Run(() => TournamentAnalyst.Analyse(asked, DateTime.UtcNow, ct), ct)); }
    finally { oneAtATime.Release(); }
}).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxTournamentBytes));
app.Run();
