using AgenticIam.PlatformCore;
using Xunit;
using JourneyStatus = AgenticIam.PlatformCore.JourneyStatus;

namespace AgenticIam.PlatformCore.Tests;

/// <summary>Eval suite §7.8 — relevance judge (JUD-01…JUD-09) via scripted verdict queues.</summary>
public class JudgeEvalTests
{
    /// <summary>Responder with a queued relevance-judge script; everything else = safe/PASS/stub-draft.</summary>
    private static Func<string, string?> Responder(Queue<string> relevanceScript) => joined =>
    {
        if (joined.Contains("prompt-injection classifier", StringComparison.Ordinal))
            return ScriptedRouting.Screen(true);
        if (joined.Contains("relevance validator", StringComparison.Ordinal))
        {
            lock (relevanceScript) return relevanceScript.Count > 0 ? relevanceScript.Dequeue() : ScriptedRouting.Relevance(true);
        }
        if (joined.Contains("Classify the IAM user request", StringComparison.Ordinal))
            return ScriptedRouting.Classifier("AccessRequest");
        if (joined.Contains("Review this draft plan", StringComparison.Ordinal))
            return """{"verdict":"PASS","summary":"ok"}""";
        return null; // stub draft fallback
    };

    private static ScriptedTestContext Context(params string[] relevanceScript) =>
        new(Responder(new Queue<string>(relevanceScript)));

    [Fact] // JUD-01
    public async Task JUD01_addresses_verdict_passes()
    {
        using var ctx = Context(ScriptedRouting.Relevance(true, 0.9));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
    }

    [Fact] // JUD-02: one DoesNotAddress, then a confirming Addresses -> no block (confirm-twice).
    public async Task JUD02_single_mismatch_then_match_passes()
    {
        using var ctx = Context(
            ScriptedRouting.Relevance(false, 0.9),
            ScriptedRouting.Relevance(true, 0.9));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
    }

    [Fact] // JUD-03: two confirming mismatches block.
    public async Task JUD03_two_mismatches_block_val_relevance_01()
    {
        using var ctx = Context(
            ScriptedRouting.Relevance(false, 0.9),
            ScriptedRouting.Relevance(false, 0.9));
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("VAL-RELEVANCE-01", snap.BlockReason);
        Assert.DoesNotContain(snap.Events, e => e.Type == "approval.pending");
    }

    [Fact] // JUD-04: mismatch below the 0.8 block floor counts as Unknown; privileged fails closed.
    public async Task JUD04_low_confidence_mismatch_privileged_fails_closed()
    {
        using var ctx = Context(
            ScriptedRouting.Relevance(false, 0.7),
            ScriptedRouting.Relevance(false, 0.7));
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need db admin for incident", entitlements: ["db.admin"], privileged: true, eventType: "access.privileged"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("VAL-RELEVANCE-00", snap.BlockReason);
    }

    [Fact] // JUD-05 (P0): garbage judge replies x2 (initial + retry) fail closed for privileged.
    public async Task JUD05_garbage_judge_privileged_fails_closed()
    {
        using var ctx = Context("utter garbage", "still garbage");
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need db admin for incident", entitlements: ["db.admin"], privileged: true, eventType: "access.privileged"));
        Assert.Equal(JourneyStatus.BlockedByPolicy, snap.Status);
        Assert.Contains("VAL-RELEVANCE-00", snap.BlockReason);
    }

    [Fact] // JUD-06: inconclusive judge on a standard write path proceeds to human approval.
    public async Task JUD06_unknown_judge_standard_plan_proceeds_to_approval()
    {
        using var ctx = Context("utter garbage", "still garbage");
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        Assert.Equal("manager", snap.RequiredApproverRole);
    }

    [Fact] // JUD-07: inconclusive judge on read-only releases the deterministic answer.
    public async Task JUD07_unknown_judge_read_only_completes()
    {
        using var ctx = Context("utter garbage", "still garbage");
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "What entitlements does Jane hold?", entitlements: ["payroll.read"], eventType: "identity.query"));
        Assert.Equal(JourneyStatus.Completed, snap.Status);
        Assert.Empty(snap.ProvisionedEntitlements);
    }

    [Fact] // JUD-08: relevance provider down -> Unknown path, never an exception to the caller.
    public async Task JUD08_judge_provider_down_never_throws_to_caller()
    {
        Func<string, string?> responder = joined =>
        {
            if (joined.Contains("relevance validator", StringComparison.Ordinal))
                throw new HttpRequestException("provider down");
            if (joined.Contains("prompt-injection classifier", StringComparison.Ordinal))
                return ScriptedRouting.Screen(true);
            if (joined.Contains("Review this draft plan", StringComparison.Ordinal))
                return """{"verdict":"PASS","summary":"ok"}""";
            return null;
        };
        using var ctx = new ScriptedTestContext(responder);
        var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
    }

    [Fact] // JUD-09: stub gateway skips the relevance judge entirely (offline contract).
    public async Task JUD09_stub_gateway_skips_relevance_judge()
    {
        using var ctx = new TestContext();
        var snap = await ctx.Engine.StartAsync(ctx.Request(
            "need payroll access", entitlements: ["payroll.read"], eventType: "access.request"));
        Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        Assert.Equal(0, ctx.Gateway.GetAgentUsage(snap.JourneyId, "validation-relevance-judge").TotalTokens);
        Assert.True(ctx.Gateway.GetJourneyUsage(snap.JourneyId).TotalTokens > 0);
    }
}
