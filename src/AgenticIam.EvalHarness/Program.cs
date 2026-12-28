using AgenticIam.PlatformCore;

// Golden-scenario eval harness (ticket 20): runs every scenario in GoldenScenarios against a
// fresh engine + stub model gateway and exits non-zero on any failure. Other build tickets
// plug in by adding scenarios to GoldenScenarios.Scenarios.
// Real-model product evals: pass --real (config via OPENROUTER_* env / appsettings.json,
// mirroring the Demo AppHost — see ProductEval.ResolveSettings), optionally --runs N and
// --case PE-xx. Usage:
//   dotnet run --project src\AgenticIam.EvalHarness -- --real [--runs 3] [--case PE-01] [checkpointRoot]
if (args.Contains("--real"))
{
    string? realRoot = null;
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i] is "--runs" or "--case") { i++; continue; } // skip flag + its value
        if (args[i].StartsWith("--", StringComparison.Ordinal)) continue;
        realRoot ??= args[i];
    }
    realRoot ??= Path.Combine(Path.GetTempPath(), "agentic-iam-product-eval-" + Guid.NewGuid().ToString("N")[..8]);
    var runs = 1;
    var runsIndex = Array.IndexOf(args, "--runs");
    if (runsIndex >= 0 && runsIndex + 1 < args.Length && int.TryParse(args[runsIndex + 1], out var parsedRuns))
        runs = Math.Max(1, parsedRuns);
    string? onlyCase = null;
    var caseIndex = Array.IndexOf(args, "--case");
    if (caseIndex >= 0 && caseIndex + 1 < args.Length) onlyCase = args[caseIndex + 1];
    return await AgenticIam.EvalHarness.ProductEval.RunAllAsync(realRoot, runs, onlyCase);
}

var root = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal)
    ? args[0]
    : Path.Combine(Path.GetTempPath(), "agentic-iam-eval-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(root);

var counter = 0;
GoldenScenarioContext Factory()
{
    var dir = Path.Combine(root, $"scenario-{++counter}");
    var clock = new ManualClock(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
    var stub = new StubChatClient();
    var gateway = ModelGateway.WithStubProviders(stub, clock);
    var engine = new JourneyEngine(dir, gateway, clock: clock);
    return new GoldenScenarioContext(engine, gateway, stub, clock);
}

var results = await GoldenScenarios.RunAllAsync(Factory);
var failures = 0;
foreach (var result in results)
{
    Console.WriteLine($"{(result.Passed ? "PASS" : "FAIL")} {result.Name} — {result.Detail}");
    if (!result.Passed) failures++;
}
Console.WriteLine($"golden scenarios: {results.Count - failures}/{results.Count} passed (checkpoints in {root})");
return failures == 0 ? 0 : 1;
