using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AgenticIam.PlatformCore;
using Xunit;
using JourneyStatus = AgenticIam.PlatformCore.JourneyStatus;

namespace AgenticIam.PlatformCore.Tests;

/// <summary>Eval suite §7.12 — trace/observability (OBS-01…OBS-04).</summary>
public class ObservabilityEvalTests
{
    private static (ActivityListener Listener, List<Activity> Stopped) Listen()
    {
        var stopped = new List<Activity>();
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "AgenticIam.PlatformCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(listener);
        return (listener, stopped);
    }

    [Fact] // OBS-01: journey + per-call activities carry journey/agent/tier/token tags.
    public async Task OBS01_activities_carry_journey_agent_tier_token_tags()
    {
        using var ctx = new TestContext();
        var (listener, stopped) = Listen();
        using (listener)
        {
            var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
            Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        }
        Activity[] snapshot;
        lock (stopped) snapshot = stopped.ToArray();
        Assert.Contains(snapshot, a => a.OperationName == "journey.start");
        var calls = snapshot.Where(a => a.OperationName == "agent.model-call").ToList();
        Assert.NotEmpty(calls);
        foreach (var tag in new[] { "journey.id", "agent.id", "model.tier", "tokens.input", "tokens.output" })
            Assert.Contains(calls, a => a.TagObjects.Any(t => t.Key == tag));
        Assert.Contains(calls, a => a.TagObjects.Any(t => t.Key == "model.tier" && Equals(t.Value, "Mid"))); // drafting specialist
        Assert.Contains(calls, a => a.TagObjects.Any(t => t.Key == "model.tier" && Equals(t.Value, "Cheap"))); // policy critic
    }

    [Fact] // OBS-02: prompt canary never reaches a tag value or the checkpoint file.
    public async Task OBS02_prompt_canary_absent_from_traces_and_checkpoint()
    {
        using var ctx = new TestContext();
        var (listener, stopped) = Listen();
        JourneySnapshot snap;
        using (listener)
        {
            snap = await ctx.Engine.StartAsync(ctx.Request(
                "new hire needs payroll access CANARYSECRET12345", eventType: "hr.joiner"));
        }
        Activity[] snapshot;
        lock (stopped) snapshot = stopped.ToArray();
        Assert.DoesNotContain(snapshot.SelectMany(a => a.TagObjects),
            t => (t.Value?.ToString() ?? "").Contains("CANARYSECRET12345", StringComparison.Ordinal));
        var checkpoint = File.ReadAllText(Path.Combine(ctx.RootDirectory, $"{snap.JourneyId}.json"));
        Assert.DoesNotContain("CANARYSECRET12345", checkpoint, StringComparison.Ordinal);
    }

    [Fact] // OBS-03: ServiceDefaults endpoints on the Host (demo apps share the same wiring;
    // that project family is not referenced by this test project).
    public async Task OBS03_host_health_and_metrics_endpoints()
    {
        using var factory = new GatewayHttpTests.PlatformFactory();
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/alive")).StatusCode);
        var metrics = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);
        var body = await metrics.Content.ReadAsStringAsync();
        Assert.False(string.IsNullOrWhiteSpace(body));
        Assert.Contains("http", body.ToLowerInvariant()); // ASP.NET Core Prometheus metrics present
    }

    [Fact] // OBS-04 characterization (report §8 gap): PlatformCore's audit trail is the local
    // checkpointed journey JSON; it does NOT append to the demo AuditRisk hash-chain.
    public async Task OBS04_checkpoint_json_is_local_audit_trail()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        var path = Path.Combine(ctx.RootDirectory, $"{snap.JourneyId}.json");
        Assert.True(File.Exists(path));
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var eventTypes = doc.RootElement.GetProperty("Events")
            .EnumerateArray().Select(e => e.GetProperty("Type").GetString()).ToList();
        Assert.Contains("journey.received", eventTypes);
        Assert.Contains("approval.pending", eventTypes);
        // GAP: no /audit/events append occurs (§8 step 5) — nothing to assert against a live AuditRisk here.
    }
}
