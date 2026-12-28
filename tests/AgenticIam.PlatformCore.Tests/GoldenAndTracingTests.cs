using System.Diagnostics;
using AgenticIam.PlatformCore;
using Xunit;

namespace AgenticIam.PlatformCore.Tests;

public class GoldenAndTracingTests
{
    [Fact]
    public async Task All_golden_scenarios_pass()
    {
        var root = Path.Combine(Path.GetTempPath(), "agentic-iam-golden-" + Guid.NewGuid().ToString("N")[..8]);
        var counter = 0;
        GoldenScenarioContext Factory()
        {
            var clock = new ManualClock(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
            var stub = new StubChatClient();
            var gateway = ModelGateway.WithStubProviders(stub, clock);
            var engine = new JourneyEngine(Path.Combine(root, $"s{++counter}"), gateway, clock: clock);
            return new GoldenScenarioContext(engine, gateway, stub, clock);
        }

        var results = await GoldenScenarios.RunAllAsync(Factory);
        Assert.All(results, r => Assert.True(r.Passed, $"{r.Name}: {r.Detail}"));
    }

    [Fact]
    public async Task Traces_carry_journey_and_agent_tags_but_never_prompt_content()
    {
        using var ctx = new TestContext();
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "AgenticIam.PlatformCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(listener);

        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager");

        Assert.NotEmpty(stopped);
        Activity[] snapshot;
        lock (stopped) snapshot = stopped.ToArray(); // parallel eval tests feed this source too
        var tags = snapshot.SelectMany(a => a.TagObjects).ToList();
        Assert.Contains(tags, t => t.Key == "journey.id");
        Assert.Contains(tags, t => t.Key == "agent.id");
        Assert.DoesNotContain(tags, t => (t.Value?.ToString() ?? "").Contains("jane.doe", StringComparison.Ordinal));
        Assert.DoesNotContain(tags, t => (t.Value?.ToString() ?? "").Contains("FACTS", StringComparison.Ordinal));
        Assert.DoesNotContain(tags, t => (t.Value?.ToString() ?? "").Contains("payroll access", StringComparison.Ordinal));
    }
}
