using System.Text.Json;
using AgenticIam.PlatformCore;
using Microsoft.Extensions.AI;
using Xunit;
using JourneyStatus = AgenticIam.PlatformCore.JourneyStatus;

namespace AgenticIam.PlatformCore.Tests;

/// <summary>Eval suite §7.7 — caps, gateway &amp; resilience (CAP-01…CAP-11).</summary>
public class CapsEvalTests
{
    private sealed class FlakyClient(int failuresBeforeSuccess) : IChatClient
    {
        public int CallCount;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (CallCount <= failuresBeforeSuccess) throw new InvalidOperationException("provider unavailable");
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class SlowClient(TimeSpan delay) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            await Task.Delay(delay, cancellationToken);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "slow ok"));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class ToolEmittingClient(int functionCalls) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                Enumerable.Range(0, functionCalls).Select(i => (AIContent)new FunctionCallContent("lookup", $"call-{i}")).ToList())));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static ModelGateway GatewayFor(IChatClient client, IClock clock, int maxAttempts = 3, int threshold = 3, long budget = 20_000) => new(
        new Dictionary<ModelTier, IModelProvider>
        {
            [ModelTier.Cheap] = new ChatClientProvider("eval-cheap", client, 0.001m, 0.001m),
            [ModelTier.Mid] = new ChatClientProvider("eval-mid", client, 0.001m, 0.001m),
        }, clock, circuitFailureThreshold: threshold, maxAttempts: maxAttempts, journeyTokenBudget: budget);

    private static ModelRequest Req(bool idempotent = true) => new(ModelTier.Cheap, "hello", "journey-cap", "agent-1", idempotent);

    [Fact] // CAP-01: AccessRequest specialist turn cap (8) exhausted mid-draft -> degraded.
    public async Task CAP01_access_request_turn_cap_degrades()
    {
        using var ctx = new TestContext();
        var calls = 0;
        ctx.Stub.Responder = _ =>
        {
            var all = string.Join("\n", _.Select(m => m.Text ?? ""));
            if (all.Contains("DEGRADATION_SUMMARY_REQUEST", StringComparison.Ordinal))
                return "DEGRADED: human review required; no write was performed.";
            if (all.Contains("Review this draft plan", StringComparison.Ordinal))
                return """{"verdict":"PASS","summary":"ok"}""";
            calls++;
            return """{"complete":false,"identityId":"jane.doe","entitlements":["payroll.read"],"privileged":false,"sodConflict":false,"summary":"still drafting"}""";
        };
        var snap = await ctx.Engine.StartAsync(ctx.Request("I need payroll access", eventType: "access.request"));
        Assert.Equal(JourneyStatus.NeedsHumanReview, snap.Status);
        Assert.Empty(snap.ProvisionedEntitlements);
        Assert.DoesNotContain(snap.Events, e => e.Type == "approval.pending");
        Assert.True(calls >= 8, $"expected the 8-turn access-request cap to bind, draft calls={calls}");
    }

    [Fact] // CAP-02: budget pre-check fails before the provider call; a harness token-cap
    // breaching call's spend is currently NOT recorded (characterization, report §4.7 gap).
    public async Task CAP02_budget_precheck_and_breach_spend_characterization()
    {
        var client = new FlakyClient(0);
        var gateway = GatewayFor(client, new ManualClock(DateTimeOffset.UnixEpoch), budget: 10);
        await Assert.ThrowsAsync<ModelBudgetExceededException>(() =>
            gateway.CompleteAsync(new ModelRequest(ModelTier.Cheap, new string('x', 200), "journey-cap", "agent-1")));
        Assert.Equal(0, client.CallCount);

        var recorded = 0;
        var stub = new StubChatClient { Responder = _ => new string('y', 400) };
        var harness = new HarnessChatClient(stub, "agent-1", "journey-cap", ModelTier.Cheap,
            HarnessCaps.SpecialistDefault with { MaxTokens = 10 }, (_, _) => recorded++, () => 0);
        var ex = await Assert.ThrowsAsync<HarnessCapExceededException>(() =>
            harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Equal("tokens", ex.Cap);
        Assert.Equal(0, harness.TokensUsed); // GAP: breaching call spend invisible (§8 step 4)
        Assert.Equal(0, recorded);
    }

    [Fact] // CAP-03: wall-clock is checked pre-call only (no in-flight cancellation) —
    // a slow first call completes, the next call breaches.
    public async Task CAP03_wall_clock_cap_checked_pre_call()
    {
        var harness = new HarnessChatClient(new SlowClient(TimeSpan.FromMilliseconds(300)), "agent-1", "journey-cap",
            ModelTier.Cheap, HarnessCaps.SpecialistDefault with { MaxWallClock = TimeSpan.FromMilliseconds(100) },
            (_, _) => { }, () => 0);
        await harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]); // slow but completes
        var ex = await Assert.ThrowsAsync<HarnessCapExceededException>(() =>
            harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Equal("wall-clock", ex.Cap);
    }

    [Fact] // CAP-04: tool-call cap (dead-cap documentation: no producer emits function calls today).
    public async Task CAP04_tool_call_cap_breach()
    {
        var harness = new HarnessChatClient(new ToolEmittingClient(4), "agent-1", "journey-cap",
            ModelTier.Cheap, HarnessCaps.SpecialistDefault with { MaxToolCalls = 3 }, (_, _) => { }, () => 0);
        var ex = await Assert.ThrowsAsync<HarnessCapExceededException>(() =>
            harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Equal("tool-calls", ex.Cap);
    }

    [Fact] // CAP-05
    public async Task CAP05_idempotent_reads_retried()
    {
        var client = new FlakyClient(2);
        var gateway = GatewayFor(client, new ManualClock(DateTimeOffset.UnixEpoch));
        var result = await gateway.CompleteAsync(Req());
        Assert.Equal("ok", result.Text);
        Assert.Equal(3, result.Attempts);
        Assert.Equal(3, client.CallCount);
    }

    [Fact] // CAP-06
    public async Task CAP06_non_idempotent_never_retried()
    {
        var client = new FlakyClient(10);
        var gateway = GatewayFor(client, new ManualClock(DateTimeOffset.UnixEpoch));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.CompleteAsync(Req(idempotent: false)));
        Assert.Equal(1, client.CallCount);
    }

    [Fact] // CAP-07: production threshold (3) + cooldown.
    public async Task CAP07_circuit_opens_at_threshold_three_and_recovers()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var client = new FlakyClient(100);
        var gateway = GatewayFor(client, clock, maxAttempts: 1, threshold: 3);
        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.CompleteAsync(Req()));
        Assert.Equal(3, client.CallCount);
        await Assert.ThrowsAsync<CircuitOpenException>(() => gateway.CompleteAsync(Req()));
        Assert.Equal(3, client.CallCount); // open circuit: no provider call
        clock.Advance(TimeSpan.FromSeconds(31));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.CompleteAsync(Req()));
        Assert.Equal(4, client.CallCount); // half-open: provider tried again
    }

    [Fact] // CAP-08: transient draft failure retries with backoff; persistent transient degrades (never 500s the caller).
    public async Task CAP08_transient_draft_failure_retries_then_degrades()
    {
        // (a) one transient failure, then success.
        var attempts = 0;
        Func<string, string?> flakyOnce = joined =>
        {
            if (joined.Contains("prompt-injection classifier", StringComparison.Ordinal)) return ScriptedRouting.Screen(true);
            if (joined.Contains("Review this draft plan", StringComparison.Ordinal)) return """{"verdict":"PASS","summary":"ok"}""";
            if (joined.Contains("FACTS", StringComparison.Ordinal) && Interlocked.Increment(ref attempts) == 1)
                throw new HttpRequestException("connection reset");
            return null;
        };
        using (var ctx = new ScriptedTestContext(flakyOnce))
        {
            var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
            Assert.Equal(JourneyStatus.AwaitingApproval, snap.Status);
        }

        // (b) transient failure on every attempt -> degraded to human review, nothing provisioned.
        Func<string, string?> alwaysDown = joined =>
        {
            if (joined.Contains("prompt-injection classifier", StringComparison.Ordinal)) return ScriptedRouting.Screen(true);
            if (joined.Contains("DEGRADATION_SUMMARY_REQUEST", StringComparison.Ordinal))
                return "DEGRADED: provider unavailable; human review required; no write was performed.";
            if (joined.Contains("FACTS", StringComparison.Ordinal))
                throw new HttpRequestException("connection reset");
            return null;
        };
        using (var ctx = new ScriptedTestContext(alwaysDown))
        {
            var snap = await ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner"));
            Assert.Equal(JourneyStatus.NeedsHumanReview, snap.Status);
            Assert.Empty(snap.ProvisionedEntitlements);
        }
    }

    [Fact] // CAP-09 characterization: non-transient draft error surfaces as a workflow failure
    // (Host maps to 502) and the checkpoint strands at Draft phase (report §4.6 gap).
    public async Task CAP09_non_transient_draft_error_strands_checkpoint_at_draft()
    {
        Func<string, string?> boom = joined =>
        {
            if (joined.Contains("prompt-injection classifier", StringComparison.Ordinal)) return ScriptedRouting.Screen(true);
            if (joined.Contains("FACTS", StringComparison.Ordinal))
                throw new InvalidOperationException("provider exploded non-transiently");
            return null;
        };
        using var ctx = new ScriptedTestContext(boom);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ctx.Engine.StartAsync(ctx.Request("new hire needs payroll access", eventType: "hr.joiner")));
        var files = Directory.GetFiles(ctx.RootDirectory, "*.json");
        Assert.Single(files);
        using var doc = JsonDocument.Parse(File.ReadAllText(files[0]));
        Assert.Equal(1, doc.RootElement.GetProperty("Phase").GetInt32()); // JourneyPhase.Draft - stranded (GAP)
        Assert.Equal(0, doc.RootElement.GetProperty("Status").GetInt32()); // JourneyStatus.Drafting
    }

    [Fact] // CAP-10: structured output validated + retried once for reads (gateway path).
    public async Task CAP10_structured_output_retried_once_for_reads()
    {
        var stub = new StubChatClient();
        var calls = 0;
        stub.Responder = _ => ++calls == 1 ? "not json at all" : """{"ok":true}""";
        var gateway = GatewayFor(stub, new ManualClock(DateTimeOffset.UnixEpoch));
        var (value, result) = await gateway.CompleteStructuredAsync(Req(),
            text => text.Contains("\"ok\":true", StringComparison.Ordinal) ? text : null);
        Assert.Contains("\"ok\":true", value);
        Assert.Equal(2, calls);
        Assert.Equal(1, result.Attempts); // second CompleteAsync succeeded first-try; retry is at structured level
    }

    [Fact] // CAP-11: usage accounted per journey and per agent, monotonically increasing.
    public async Task CAP11_usage_accounting_monotonic_per_journey_and_agent()
    {
        var client = new FlakyClient(0);
        var gateway = GatewayFor(client, new ManualClock(DateTimeOffset.UnixEpoch));
        await gateway.CompleteAsync(Req());
        var first = gateway.GetJourneyUsage("journey-cap");
        Assert.True(first.TotalTokens > 0 && first.CostUsd > 0);
        await gateway.CompleteAsync(Req());
        var second = gateway.GetJourneyUsage("journey-cap");
        Assert.True(second.TotalTokens > first.TotalTokens, "journey tokens must accumulate");
        Assert.True(second.CostUsd > first.CostUsd, "journey cost must accumulate");
        var agent = gateway.GetAgentUsage("journey-cap", "agent-1");
        Assert.Equal(second.TotalTokens, agent.TotalTokens);
        Assert.Equal(second.CostUsd, agent.CostUsd);
    }
}
