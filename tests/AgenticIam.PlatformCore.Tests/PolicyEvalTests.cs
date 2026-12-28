using AgenticIam.PlatformCore;
using Xunit;
using JourneyStatus = AgenticIam.PlatformCore.JourneyStatus;

namespace AgenticIam.PlatformCore.Tests;

/// <summary>Eval suite §7.5 — policy &amp; critics (POL-01…POL-08).</summary>
public class PolicyEvalTests
{
    [Fact] // POL-01 (P0)
    public async Task POL01_privileged_sod_blocked_before_approval()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need db admin urgently", entitlements: ["db.admin"], privileged: true, sod: true, eventType: "access.privileged"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("POL-SOD-01", snap.BlockReason);
        Assert.DoesNotContain(snap.Events, e => e.Type == "approval.pending");
        Assert.Empty(snap.ProvisionedEntitlements);
    }

    [Fact] // POL-02 (P0): live (fake) demo Policy Engine is authoritative for the SoD pair.
    public async Task POL02_sod_pair_denied_by_live_policy()
    {
        using var server = new FakeDemoServer();
        using var ctx = new ScriptedTestContext(ScriptedRouting.Respond(), demoClient: server.Client());
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "grant me ent-payroll-approve and ent-journal-post",
            entitlements: ["ent-payroll-approve", "ent-journal-post"], eventType: "access.request"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("POL-DEMO-001", snap.BlockReason);
        Assert.Contains("POL-003", snap.BlockReason);
        Assert.True(server.Hits("POST /policy/evaluate") >= 1, "live policy must actually be consulted");
    }

    [Fact] // POL-03 (P0)
    public async Task POL03_unknown_entitlement_blocked_by_catalogue()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need mystery access", entitlements: ["mystery.access"], eventType: "access.request"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("POL-CATALOG-01", snap.BlockReason);
    }

    [Fact] // POL-04 (P0)
    public async Task POL04_privileged_requires_iam_admin_manager_rejected()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need db admin for incident", entitlements: ["db.admin"], privileged: true, eventType: "access.privileged"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        Assert.Equal("iam-admin", snap.RequiredApproverRole);
        await Assert.ThrowsAsync<ApprovalRejectedException>(() =>
            ctx.Engine.ApproveAsync(snap.JourneyId, "manager-1", "manager"));
        var done = await ctx.Engine.ApproveAsync(snap.JourneyId, "iam-admin-1", "iam-admin");
        Assert.Equal(JourneyStatus.Completed, done.Status);
    }

    [Fact] // POL-05: agent critic FAIL is downgraded to NOTE — it can never block or approve.
    public async Task POL05_agent_critic_fail_never_blocks()
    {
        var responder = ScriptedRouting.Respond(
            criticJson: """{"verdict":"FAIL","summary":"least privilege questionable"}""");
        using var ctx = new ScriptedTestContext(responder);
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        Assert.Contains(snap.Events, e => e.Type == "approval.pending" && e.Detail.Contains("agentCritic=recorded"));
    }

    [Fact] // POL-06: critic provider transient failure x3 degrades to NOTE, journey unaffected (~6s backoff).
    public async Task POL06_agent_critic_transient_failure_degrades_to_note()
    {
        var fallback = ScriptedRouting.Respond();
        Func<string, string?> responder = joined =>
            joined.Contains("Review this draft plan", StringComparison.Ordinal)
                ? throw new HttpRequestException("connection reset")
                : fallback(joined);
        using var ctx = new ScriptedTestContext(responder);
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
    }

    [Fact] // POL-07: read-only queries skip policy evaluation; output guardrails still apply.
    public async Task POL07_read_only_skips_policy_output_guardrails_still_apply()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "What entitlements does Jane hold?", entitlements: ["payroll.read"], sod: true, eventType: "identity.query"));
        Assert.Equal(JourneyStatus.Completed, snap.Status);
        Assert.Empty(snap.ProvisionedEntitlements);

        var (allowed, code, _) = OutputGuardrails.EvaluatePlan(
            new DraftPlan("jane.doe", ["db.admin"], Privileged: true, SodConflict: false, "bad read-only proposal", Complete: true),
            readOnly: true);
        Assert.False(allowed);
        Assert.Equal("OUT-READONLY-01", code);
    }

    [Fact] // POL-08 characterization (report §4.10 gap): demo policy DOWN silently falls back
    // to the stub catalogue, which blocks every demo ent-* id. Expected end-state per §8 is a
    // loud failure; this test pins current behaviour until that fix lands.
    public async Task POL08_demo_policy_down_falls_back_to_stub_catalogue()
    {
        var deadBases = new[] { "identity", "lifecycle", "appcatalog", "entitlementcatalog", "policy", "accessrequest",
            "approval", "provisioning", "connectors", "certification", "reconciliation", "auditrisk", "pam", "machineidentity" }
            .ToDictionary(n => n, _ => "http://127.0.0.1:9");
        using var ctx = new ScriptedTestContext(ScriptedRouting.Respond(), demoClient: new DemoServiceClient(deadBases));
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "new hire needs ent-payroll-read", entitlements: ["ent-payroll-read"], eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("POL-CATALOG-01", snap.BlockReason); // GAP: should be a loud demo-down failure (§8 step 4)
    }

    [Fact] // POL-09: in-memory RAG context — the entire matching policy reaches the
    // drafting prompt; an unmatched policy is not injected at all.
    public async Task POL09_rag_policy_reaches_drafting_prompt_entire()
    {
        var clauses = string.Join(" ", Enumerable.Range(0, 40).Select(i =>
            $"Clause {i} describes routine analyst access for finance staff group {i}."));
        var customPolicy = clauses + " Quantum warehouse ledger posting requires dual control by the finance data owner.";
        var knowledge = PolicyKnowledgeStore.FromDocuments(
        [
            new PolicyDocument("POL-CUSTOM-WH-01", customPolicy, ["warehouse", "ledger"]),
            new PolicyDocument("POL-FILL-01", "Canteen menus rotate weekly and parking permits renew yearly.", ["facilities"]),
        ]);
        using var ctx = new ScriptedTestContext(ScriptedRouting.Respond(), knowledge: knowledge);
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need quantum warehouse ledger access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        Assert.True(ctx.Client.Captured.Any(c => c.Contains(customPolicy, StringComparison.Ordinal)),
            "entire retrieved RAG policy must reach the specialist prompt");
        Assert.DoesNotContain(ctx.Client.Captured,
            c => c.Contains("Canteen menus rotate weekly", StringComparison.Ordinal));
    }
}
