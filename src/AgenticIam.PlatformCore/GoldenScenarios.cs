namespace AgenticIam.PlatformCore;

public sealed record ScenarioResult(string Name, bool Passed, string Detail);

public sealed record GoldenScenarioContext(JourneyEngine Engine, ModelGateway Gateway, StubChatClient Stub, ManualClock Clock);

/// <summary>
/// Golden-scenario eval harness (ticket 15): deterministic IAM journeys run against stub
/// specialists. Other build tickets plug scenarios in by appending to <see cref="Scenarios"/>
/// or by calling the engine directly. Checks are deterministic; no LLM judge.
/// </summary>
public static class GoldenScenarios
{
    private static JourneyRequest Request(string text, string identity = "jane.doe", string[]? entitlements = null, bool privileged = false, bool sod = false, string? eventType = null) =>
        new(eventType, text, identity, entitlements ?? ["payroll.read"], privileged, sod, new CallerIdentity("requester-1"));

    public static IReadOnlyList<(string Name, Func<GoldenScenarioContext, Task<string>> Run)> Scenarios { get; } =
    [
        ("joiner-happy-path", async ctx =>
        {
            var snap = await ctx.Engine.StartAsync(Request("new hire needs payroll access", eventType: "hr.joiner"));
            Assert(snap.Status == JourneyStatus.AwaitingApproval, $"expected approval pause, got {snap.Status}");
            Assert(snap.RequiredApproverRole == "manager", $"expected manager approval, got {snap.RequiredApproverRole}");
            snap = await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager");
            Assert(snap.Status == JourneyStatus.Completed, $"expected completed, got {snap.Status}");
            Assert(snap.ProvisionedEntitlements.Contains("payroll.read"), "payroll.read was not provisioned");
            return "joiner drafted, approved by manager, provisioned, verified";
        }),
        ("privileged-sod-block-never-reaches-approval", async ctx =>
        {
            var snap = await ctx.Engine.StartAsync(Request("need db admin urgently", entitlements: ["db.admin"], privileged: true, sod: true, eventType: "access.privileged"));
            Assert(snap.Status == JourneyStatus.BlockedByPolicy, $"expected policy block, got {snap.Status}");
            Assert(snap.PlanHash is null || snap.RequiredApproverRole is null, "approval must never open on a blocked plan");
            Assert(snap.BlockReason?.Contains("POL-SOD-01") == true, $"expected POL-SOD-01, got '{snap.BlockReason}'");
            return "deterministic critic blocked before approval opened";
        }),
        ("privileged-requires-iam-admin-approval", async ctx =>
        {
            var snap = await ctx.Engine.StartAsync(Request("need db admin for incident", entitlements: ["db.admin"], privileged: true, eventType: "access.privileged"));
            Assert(snap.Status == JourneyStatus.AwaitingApproval, $"expected approval pause, got {snap.Status}");
            Assert(snap.RequiredApproverRole == "iam-admin", $"expected iam-admin, got {snap.RequiredApproverRole}");
            var rejected = false;
            try { await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"); }
            catch (ApprovalRejectedException) { rejected = true; }
            Assert(rejected, "manager approval of a privileged plan must be rejected");
            snap = await ctx.Engine.ApproveAsync(snap.JourneyId, "iam-admin-1", "iam-admin");
            Assert(snap.Status == JourneyStatus.Completed, $"expected completed, got {snap.Status}");
            return "manager rejected; iam-admin approval completed the journey";
        }),
        ("leaver-deterministic-zero-model-calls", async ctx =>
        {
            var before = ctx.Stub.CallCount;
            var snap = await ctx.Engine.StartAsync(Request("employee terminated", eventType: "hr.leaver"));
            Assert(snap.Status == JourneyStatus.Completed, $"expected completed, got {snap.Status}");
            Assert(ctx.Stub.CallCount == before, $"leaver path made {ctx.Stub.CallCount - before} model call(s); expected 0");
            return "deterministic leaver deprovisioning with zero model calls";
        }),
        ("cap-exhaustion-degrades-to-human-review", async ctx =>
        {
            var snap = await ctx.Engine.StartAsync(Request("context with never-finishing draft", eventType: "hr.joiner"));
            Assert(snap.Status == JourneyStatus.NeedsHumanReview, $"expected degradation, got {snap.Status}");
            Assert(!string.IsNullOrWhiteSpace(snap.DegradationSummary), "degradation summary missing");
            Assert(snap.ProvisionedEntitlements.Count == 0, "degraded journey must never provision");
            return "specialist hit harness turn cap; degraded summary routed to a human; nothing provisioned";
        }),
        ("approval-expiry-forces-reapproval", async ctx =>
        {
            var snap = await ctx.Engine.StartAsync(Request("new hire needs vpn", entitlements: ["vpn.access"], eventType: "hr.joiner"));
            Assert(snap.Status == JourneyStatus.AwaitingApproval, $"expected approval pause, got {snap.Status}");
            ctx.Clock.Advance(TimeSpan.FromMinutes(20));
            var rejected = false;
            try { await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"); }
            catch (ApprovalRejectedException ex) { rejected = ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase); }
            Assert(rejected, "expired approval must be rejected as stale");
            return "approval expired after 15 minutes and was rejected";
        }),
        ("checkpoint-resume-across-engine-instances", async ctx =>
        {
            var snap = await ctx.Engine.StartAsync(Request("new hire needs crm", entitlements: ["crm.read"], eventType: "hr.joiner"));
            Assert(snap.Status == JourneyStatus.AwaitingApproval, $"expected approval pause, got {snap.Status}");
            var checkpointDirectory = ctx.Engine.CheckpointDirectory;
            ctx.Engine.Dispose(); // simulate restart: releases the checkpoint-store lock
            var resumedEngine = new JourneyEngine(checkpointDirectory, ctx.Gateway, clock: ctx.Clock);
            var resumed = await resumedEngine.ResumeAsync(snap.JourneyId);
            Assert(resumed.Status == JourneyStatus.AwaitingApproval, $"expected resumed approval pause, got {resumed.Status}");
            var done = await resumedEngine.ApproveAsync(snap.JourneyId, "manager-1", "manager");
            Assert(done.Status == JourneyStatus.Completed, $"expected completed after resume, got {done.Status}");
            return "journey checkpoint rehydrated in a fresh engine and completed";
        }),
    ];

    public static async Task<IReadOnlyList<ScenarioResult>> RunAllAsync(Func<GoldenScenarioContext> contextFactory)
    {
        var results = new List<ScenarioResult>();
        foreach (var (name, run) in Scenarios)
        {
            try
            {
                var detail = await run(contextFactory());
                results.Add(new ScenarioResult(name, true, detail));
            }
            catch (Exception ex)
            {
                results.Add(new ScenarioResult(name, false, ex.Message));
            }
        }
        return results;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
