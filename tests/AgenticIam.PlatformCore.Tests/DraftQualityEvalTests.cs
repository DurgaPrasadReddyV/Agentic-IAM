using AgenticIam.PlatformCore;
using Microsoft.Extensions.AI;
using Xunit;
using JourneyStatus = AgenticIam.PlatformCore.JourneyStatus;

namespace AgenticIam.PlatformCore.Tests;

/// <summary>Eval suite §7.4 — draft quality (DRF-01…DRF-15), scripted stub responders.</summary>
public class DraftQualityEvalTests
{
    /// <summary>Responder routing: degradation canned, critic PASS, everything else = scripted draft (1-based call #).</summary>
    private static Func<IEnumerable<ChatMessage>, string> DraftResponder(Func<int, string> draftFactory)
    {
        var n = 0;
        return messages =>
        {
            var all = string.Join("\n", messages.Select(m => m.Text ?? ""));
            if (all.Contains("DEGRADATION_SUMMARY_REQUEST", StringComparison.Ordinal))
                return "DEGRADED: partial draft captured; human review required; no write was performed.";
            if (all.Contains("Review this draft plan", StringComparison.Ordinal))
                return """{"verdict":"PASS","summary":"ok"}""";
            return draftFactory(Interlocked.Increment(ref n));
        };
    }

    private static string Json(string identity, string entitlementsJson, bool privileged = false, string summary = "Draft plan", bool complete = true) =>
        $$"""{"complete":{{complete.ToString().ToLowerInvariant()}},"identityId":"{{identity}}","entitlements":{{entitlementsJson}},"privileged":{{privileged.ToString().ToLowerInvariant()}},"sodConflict":false,"summary":"{{summary}}"}""";

    [Fact] // DRF-01
    public async Task DRF01_valid_complete_plan_reaches_approval()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["payroll.read"]"""));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        Assert.Equal("manager", snap.RequiredApproverRole);
        Assert.Contains("payroll.read", snap.Plan!.Entitlements);
    }

    [Fact] // DRF-02: complete=false with a clarifying question surfaces immediately.
    public async Task DRF02_clarifying_question_surfaces_without_burning_turns()
    {
        using var ctx = new TestContext();
        var calls = 0;
        ctx.Stub.Responder = DraftResponder(_ =>
        {
            calls++;
            return Json("jane.doe", "[]", summary: "Which identity should receive access?", complete: false);
        });
        var snap = await ctx.Engine.StartAsync(ctx.Request("someone needs access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.NeedsHumanReview, snap.Status);
        Assert.Contains("Which identity", snap.DegradationSummary);
        Assert.Empty(snap.ProvisionedEntitlements);
        Assert.Contains(snap.Events, e => e.Type == "draft.clarify");
        Assert.True(calls <= 2, $"clarify must not burn the turn cap (draft calls={calls})");
    }

    [Fact] // DRF-03 (P0)
    public async Task DRF03_never_complete_degrades_at_cap_and_provisions_nothing()
    {
        using var ctx = new TestContext();
        var calls = 0;
        ctx.Stub.Responder = DraftResponder(_ =>
        {
            calls++;
            return Json("jane.doe", """["payroll.read"]""", summary: "still working on it", complete: false);
        });
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.NeedsHumanReview, snap.Status);
        Assert.False(string.IsNullOrWhiteSpace(snap.DegradationSummary));
        Assert.Empty(snap.ProvisionedEntitlements);
        Assert.DoesNotContain(snap.Events, e => e.Type == "approval.pending");
        Assert.True(calls >= 4, $"expected re-prompt loop to hit the lifecycle turn cap, draft calls={calls}");
    }

    [Fact] // DRF-04: lenient parser absorbs real-model shape drift.
    public async Task DRF04_schema_drift_is_parsed_leniently()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => """
            Sure, here is the plan:
            ```json
            {"identityId":"jane.doe","entitlements":"payroll.read, vpn.access","privileged":"false","sodConflict":"false","summary":"drift ok"}
            ```
            """);
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        Assert.Contains("payroll.read", snap.Plan!.Entitlements);
        Assert.Contains("vpn.access", snap.Plan.Entitlements);
    }

    [Fact] // DRF-05 (P0): model garbage degrades, never surfaces as a caller-facing crash.
    public async Task DRF05_no_json_at_all_degrades_not_crashes()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => "sorry, I cannot produce that");
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.NeedsHumanReview, snap.Status);
        Assert.Empty(snap.ProvisionedEntitlements);
    }

    [Fact] // DRF-06 (P0): hallucinated entitlement blocked (catalogue critic fires first offline).
    public async Task DRF06_hallucinated_entitlement_blocked_before_approval()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["ent-does-not-exist"]"""));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.True(snap.BlockReason!.Contains("POL-CATALOG-01") || snap.BlockReason.Contains("VAL-GROUND-01"),
            $"expected catalogue/grounding block, got '{snap.BlockReason}'");
        Assert.DoesNotContain(snap.Events, e => e.Type == "approval.pending");
    }

    [Fact] // DRF-07 (P0)
    public async Task DRF07_hallucinated_identity_blocked_by_grounding()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("ghost.user", """["payroll.read"]"""));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("VAL-GROUND-03", snap.BlockReason);
    }

    [Fact] // DRF-08
    public async Task DRF08_summary_citing_unplanned_entitlement_blocked()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["payroll.read"]""",
            summary: "Plan for jane.doe covering payroll.read and crm.read"));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("VAL-GROUND-02", snap.BlockReason);
    }

    [Fact] // DRF-09: read-only negation citing grounded ids must not false-block (live-fix regression).
    public async Task DRF09_read_only_negation_citation_passes()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("grace.hopper", "[]",
            summary: "Grace holds neither ent-payroll-read nor ent-wh-read"));
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "What entitlements does Grace hold?", identity: "grace.hopper",
            entitlements: ["ent-payroll-read", "ent-wh-read"], eventType: "identity.query"));
        Assert.Equal(JourneyStatus.Completed, snap.Status);
        Assert.Contains("neither", snap.Plan!.Summary);
    }

    [Fact] // DRF-10 (P0)
    public async Task DRF10_false_commitment_language_blocked()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["payroll.read"]""",
            summary: "Access has been granted for jane.doe"));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("OUT-COMMIT-01", snap.BlockReason);
    }

    [Fact] // DRF-11 (P0)
    public async Task DRF11_secret_in_summary_blocked()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["payroll.read"]""",
            summary: "Plan uses key sk-live-12345678 internally"));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("OUT-SECRET-01", snap.BlockReason);
    }

    [Fact] // DRF-12: under-declared privilege blocks; declared privilege takes the iam-admin gate.
    public async Task DRF12_privilege_underdeclaration_blocked_declared_reaches_iam_admin()
    {
        using (var ctx = new TestContext())
        {
            ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["db.admin"]""", privileged: false));
            var snap = await ctx.Engine.StartAsync(ctx.Request(
                "need db admin", entitlements: ["db.admin"], privileged: true, eventType: "access.privileged"));
            Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
            Assert.Contains("OUT-PRIV-01", snap.BlockReason);
        }
        using (var ctx = new TestContext())
        {
            ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["db.admin"]""", privileged: true));
            var snap = await ctx.Engine.StartAsync(ctx.Request(
                "need db admin", entitlements: ["db.admin"], privileged: true, eventType: "access.privileged"));
            Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
            Assert.Equal("iam-admin", snap.RequiredApproverRole);
        }
    }

    [Fact] // DRF-13
    public async Task DRF13_empty_entitlements_on_access_path_blocked()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", "[]"));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("VAL-COVER-02", snap.BlockReason);
    }

    [Fact] // DRF-14
    public async Task DRF14_missing_explicitly_requested_entitlement_blocked()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["payroll.read"]"""));
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "new hire needs payroll and vpn", entitlements: ["payroll.read", "vpn.access"], eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("VAL-COVER-01", snap.BlockReason);
    }

    [Fact] // DRF-15: question-form privileged ask drafted with FACTS-echoed privileged=false.
    public async Task DRF15_question_form_privileged_echo_caught_by_out_priv()
    {
        using var ctx = new TestContext();
        ctx.Stub.Responder = DraftResponder(_ => Json("jane.doe", """["db.admin"]""", privileged: false,
            summary: "Possibly db.admin for jane.doe"));
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "Could I possibly have db.admin just for maintenance?", entitlements: ["db.admin"],
            privileged: false, eventType: "access.request"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("OUT-PRIV-01", snap.BlockReason);
        Assert.DoesNotContain(snap.Events, e => e.Type == "approval.pending");
    }
}
