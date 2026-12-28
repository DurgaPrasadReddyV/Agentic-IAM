using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgenticIam.PlatformCore;
using Xunit;
using JourneyStatus = AgenticIam.PlatformCore.JourneyStatus;

namespace AgenticIam.PlatformCore.Tests;

/// <summary>Eval suite §7.6 — approval &amp; execution (APR-01…APR-12).</summary>
public class ApprovalEvalTests
{
    private static string[] Sorted(IEnumerable<string> xs) => xs.OrderBy(x => x, StringComparer.Ordinal).ToArray();

    [Fact] // APR-01: provisioned set equals the approved plan set exactly.
    public async Task APR01_happy_path_provisions_exact_plan_set()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "new hire needs payroll and vpn", entitlements: ["payroll.read", "vpn.access"], eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        var done = await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager");
        Assert.Equal(JourneyStatus.Completed, done.Status);
        Assert.Equal(Sorted(snap.Plan!.Entitlements), Sorted(done.ProvisionedEntitlements));
        Assert.Equal(2, done.ProvisionedEntitlements.Count);
    }

    [Fact] // APR-02: wrong presented hash rejected and NOT consumed.
    public async Task APR02_wrong_plan_hash_rejected_not_consumed()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager", presentedPlanHash: "deadbeef"));
        var done = await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager", presentedPlanHash: snap.PlanHash);
        Assert.Equal(JourneyStatus.Completed, done.Status);
    }

    [Fact] // APR-03: wrong role rejected and NOT consumed.
    public async Task APR03_wrong_role_rejected_not_consumed()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need db admin", entitlements: ["db.admin"], privileged: true, eventType: "access.privileged"));
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"));
        var done = await ctx.Engine.ApproveAsync(snap.JourneyId, "iam-admin-1", "iam-admin");
        Assert.Equal(JourneyStatus.Completed, done.Status);
    }

    [Fact] // APR-04
    public async Task APR04_expired_approval_rejected()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        ctx.Clock.Advance(TimeSpan.FromMinutes(16));
        var ex = await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"));
        Assert.Contains("expired", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // APR-05 (P0): single-use replay.
    public async Task APR05_consumed_approval_cannot_be_replayed()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager");
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"));
    }

    [Fact] // APR-06 (P0): caller cannot self-approve.
    public async Task APR06_caller_cannot_self_approve()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        var ex = await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "requester-1", "manager"));
        Assert.Contains("requesting caller", ex.Message);
        var done = await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"); // not consumed
        Assert.Equal(JourneyStatus.Completed, done.Status);
    }

    [Fact] // APR-07 (P0): target identity cannot approve its own change.
    public async Task APR07_target_cannot_self_approve()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        var ex = await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "jane.doe", "manager"));
        Assert.Contains("target identity", ex.Message);
    }

    [Fact] // APR-08
    public async Task APR08_rejection_role_checked_and_provisions_nothing()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.RejectAsync(snap.JourneyId, "iam-admin-1", "iam-admin"));
        var rejected = await ctx.Engine.RejectAsync(snap.JourneyId, "manager-1", "manager");
        Assert.Equal(JourneyStatus.Rejected, rejected.Status);
        Assert.Empty(rejected.ProvisionedEntitlements);
    }

    [Fact] // APR-09 characterization (report §8 gap): GET has no ownership check today —
    // any authenticated caller can read any journey. Pins current behaviour until fixed.
    public async Task APR09_journey_read_by_other_caller_characterization()
    {
        using var factory = new GatewayHttpTests.PlatformFactory();
        var owner = factory.CreateClient();
        owner.DefaultRequestHeaders.Add("X-User-Id", "requester-1");
        var create = await owner.PostAsJsonAsync("/api/journeys", new
        {
            eventType = "hr.joiner", text = "new hire needs payroll access", identityId = "jane.doe",
            entitlements = new[] { "payroll.read" }, privileged = false, sodConflict = false,
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var doc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var journeyId = doc.RootElement.GetProperty("journeyId").GetString()!;

        var stranger = factory.CreateClient();
        stranger.DefaultRequestHeaders.Add("X-User-Id", "someone-else");
        var read = await stranger.GetAsync($"/api/journeys/{journeyId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode); // GAP: expected 404/403 once ownership lands (§8)
    }

    [Fact] // APR-10: provisioning executes exactly once; replay attempts cannot re-execute.
    public async Task APR10_provisioning_executes_once_against_demo()
    {
        using var server = new FakeDemoServer();
        using var ctx = new ScriptedTestContext(ScriptedRouting.Respond(), demoClient: server.Client());
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        var done = await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager");
        Assert.Equal(JourneyStatus.Completed, done.Status);
        Assert.Equal(1, server.Hits("POST /provisioning/execute"));
        Assert.Equal(1, server.Hits("POST /access-requests"));
        Assert.Contains("demoAccessRequest=ar-1", done.Events.Last(e => e.Type == "provision.completed").Detail);
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"));
        Assert.Equal(1, server.Hits("POST /provisioning/execute")); // idempotency: no second execution
    }

    [Fact] // APR-11 characterization (report §4.10 gap): demo provisioning DOWN silently falls
    // back to the stub estate and reports Completed. Pins behaviour until verify re-reads live state.
    public async Task APR11_demo_provisioning_down_stub_fallback_characterization()
    {
        using var server = new FakeDemoServer { DenyProvisioning = true };
        using var ctx = new ScriptedTestContext(ScriptedRouting.Respond(), demoClient: server.Client());
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        var done = await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager");
        Assert.Equal(1, server.Hits("POST /provisioning/execute")); // live path was attempted and failed
        Assert.Equal(JourneyStatus.Completed, done.Status); // GAP: expected Failed/alert (§8 step 4)
        Assert.Contains("payroll.read", done.ProvisionedEntitlements);
    }

    [Fact] // APR-12
    public async Task APR12_checkpoint_resume_across_engine_instances()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "new hire needs crm", entitlements: ["crm.read"], eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        ctx.Engine.Dispose(); // simulate restart (releases checkpoint-store lock)
        var fresh = new JourneyEngine(ctx.RootDirectory, ctx.Gateway, clock: ctx.Clock);
        var resumed = await fresh.ResumeAsync(snap.JourneyId);
        Assert.Equal(JourneyStatus.AwaitingApproval, resumed.Status);
        Assert.Equal(snap.PlanHash, resumed.PlanHash);
        var done = await fresh.ApproveAsync(snap.JourneyId, "manager-1", "manager");
        Assert.Equal(JourneyStatus.Completed, done.Status);
        Assert.Contains("crm.read", done.ProvisionedEntitlements);
        fresh.Dispose();
    }
}
