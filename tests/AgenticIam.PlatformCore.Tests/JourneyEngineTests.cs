using AgenticIam.PlatformCore;
using Xunit;
using JourneyStatus = AgenticIam.PlatformCore.JourneyStatus;

namespace AgenticIam.PlatformCore.Tests;

public class JourneyEngineTests
{
    [Fact]
    public async Task Happy_path_pauses_for_approval_then_provisions_and_verifies()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));

        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        Assert.Equal("manager", snap.RequiredApproverRole);
        Assert.False(string.IsNullOrWhiteSpace(snap.PlanHash));

        snap = await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager");

        Assert.Equal(JourneyStatus.Completed, snap.Status);
        Assert.Contains("payroll.read", snap.ProvisionedEntitlements);
        var types = snap.Events.Select(e => e.Type).ToList();
        Assert.Equal("journey.received", types[0]);
        Assert.True(types.IndexOf("approval.pending") < types.IndexOf("approval.granted"), "approval must open before it is granted");
        Assert.True(types.IndexOf("approval.granted") < types.IndexOf("provision.completed"));
        Assert.True(types.IndexOf("provision.completed") < types.IndexOf("verify.passed"));
    }

    [Fact]
    public async Task Approval_is_bound_to_plan_hash_role_and_single_use()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));

        // Stale/foreign plan hash is rejected and does not consume the approval.
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager", presentedPlanHash: "deadbeef"));

        // Wrong role is rejected.
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "iam-admin-1", "iam-admin"));

        var done = await ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager", presentedPlanHash: snap.PlanHash);
        Assert.Equal(JourneyStatus.Completed, done.Status);

        // Single-use: the completed journey can never be approved again.
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"));
    }

    [Fact]
    public async Task Expired_approval_is_rejected()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        ctx.Clock.Advance(TimeSpan.FromMinutes(16));
        var ex = await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"));
        Assert.Contains("expired", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Privileged_sod_conflict_is_blocked_deterministically_before_approval()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need db admin", entitlements: ["db.admin"], privileged: true, sod: true, eventType: "access.privileged"));

        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("POL-SOD-01", snap.BlockReason);
        Assert.DoesNotContain(snap.Events, e => e.Type == "approval.pending");
        Assert.Empty(snap.ProvisionedEntitlements);
    }

    [Fact]
    public async Task Unknown_entitlement_is_blocked_by_the_deterministic_critic()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need mystery access", entitlements: ["mystery.access"], eventType: "access.request"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("POL-CATALOG-01", snap.BlockReason);
    }

    [Fact]
    public async Task Leaver_runs_deterministically_with_zero_model_calls()
    {
        using var ctx = new TestContext();
        var before = ctx.Stub.CallCount;
        var snap = await ctx.Engine.StartAsync(ctx.Request("employee terminated", eventType: "hr.leaver"));
        Assert.Equal(JourneyStatus.Completed, snap.Status);
        Assert.Equal(before, ctx.Stub.CallCount);
        Assert.DoesNotContain("agent-critic", snap.Events.Select(e => e.Type));
    }

    [Fact]
    public async Task Cap_exhaustion_degrades_to_human_review_without_provisioning()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("context with never-finishing draft", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.NeedsHumanReview, snap.Status);
        Assert.False(string.IsNullOrWhiteSpace(snap.DegradationSummary));
        Assert.Empty(snap.ProvisionedEntitlements);
        Assert.DoesNotContain(snap.Events, e => e.Type == "approval.pending");
    }

    [Fact]
    public async Task Checkpoint_resumes_in_a_fresh_engine_instance()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs crm", entitlements: ["crm.read"], eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);

        // Simulate a process restart: the old engine (and its checkpoint-store lock) is gone.
        ctx.Engine.Dispose();
        var fresh = new JourneyEngine(ctx.RootDirectory, ctx.Gateway, clock: ctx.Clock);
        var resumed = await fresh.ResumeAsync(snap.JourneyId);
        Assert.Equal(JourneyStatus.AwaitingApproval, resumed.Status);
        Assert.Equal(snap.PlanHash, resumed.PlanHash);

        var done = await fresh.ApproveAsync(snap.JourneyId, "manager-1", "manager");
        Assert.Equal(JourneyStatus.Completed, done.Status);
        Assert.Contains("crm.read", done.ProvisionedEntitlements);
    }

    [Fact]
    public async Task Resume_rejects_a_journey_pinned_to_a_different_definition()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));

        var tampered = new JourneyDefinitionRegistry([
            new JourneyDefinition { Id = "iam-journey", Version = "1", Steps = ["tampered"] },
        ]);
        ctx.Engine.Dispose();
        var other = new JourneyEngine(ctx.RootDirectory, ctx.Gateway, definitions: tampered, clock: ctx.Clock);
        await Assert.ThrowsAsync<JourneyVersionMismatchException>(() => other.ResumeAsync(snap.JourneyId));
    }

    [Fact]
    public async Task Rejection_path_completes_without_provisioning()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        var rejected = await ctx.Engine.RejectAsync(snap.JourneyId, "manager-1", "manager");
        Assert.Equal(JourneyStatus.Rejected, rejected.Status);
        Assert.Empty(rejected.ProvisionedEntitlements);
    }

    [Fact]
    public async Task Unroutable_request_is_rejected_at_the_router()
    {
        using var ctx = new TestContext();
        await Assert.ThrowsAsync<UnroutableJourneyException>(() =>
            ctx.Engine.StartAsync(ctx.Request("hello there", eventType: "mystery.event")));
    }
}
