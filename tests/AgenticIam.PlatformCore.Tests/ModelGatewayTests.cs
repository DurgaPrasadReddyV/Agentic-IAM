using AgenticIam.PlatformCore;
using Microsoft.Extensions.AI;
using Xunit;

namespace AgenticIam.PlatformCore.Tests;

public class ModelGatewayTests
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

    private static ModelGateway GatewayFor(IChatClient client, IClock clock, int maxAttempts = 3, int threshold = 3, long budget = 20_000) => new(
        new Dictionary<ModelTier, IModelProvider>
        {
            [ModelTier.Cheap] = new ChatClientProvider("flaky-cheap", client, 0.001m, 0.001m),
            [ModelTier.Mid] = new ChatClientProvider("flaky-mid", client, 0.001m, 0.001m),
        }, clock, circuitFailureThreshold: threshold, maxAttempts: maxAttempts, journeyTokenBudget: budget);

    private static ModelRequest Req(bool idempotent = true) => new(ModelTier.Cheap, "hello", "journey-1", "agent-1", idempotent);

    [Fact]
    public async Task Idempotent_reads_are_retried()
    {
        var client = new FlakyClient(2);
        var gateway = GatewayFor(client, new ManualClock(DateTimeOffset.UnixEpoch));
        var result = await gateway.CompleteAsync(Req());
        Assert.Equal("ok", result.Text);
        Assert.Equal(3, client.CallCount);
        Assert.Equal(3, result.Attempts);
    }

    [Fact]
    public async Task Non_idempotent_calls_are_never_retried()
    {
        var client = new FlakyClient(10);
        var gateway = GatewayFor(client, new ManualClock(DateTimeOffset.UnixEpoch));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.CompleteAsync(Req(idempotent: false)));
        Assert.Equal(1, client.CallCount);
    }

    [Fact]
    public async Task Circuit_opens_after_threshold_and_recovers_after_cooldown()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var client = new FlakyClient(100);
        var gateway = GatewayFor(client, clock, maxAttempts: 1, threshold: 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.CompleteAsync(Req()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.CompleteAsync(Req()));
        Assert.Equal(2, client.CallCount);

        await Assert.ThrowsAsync<CircuitOpenException>(() => gateway.CompleteAsync(Req()));
        Assert.Equal(2, client.CallCount);

        clock.Advance(TimeSpan.FromSeconds(31));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.CompleteAsync(Req()));
        Assert.Equal(3, client.CallCount);
    }

    [Fact]
    public async Task Per_journey_token_budget_fails_fast_before_the_provider_call()
    {
        var client = new FlakyClient(0);
        var gateway = GatewayFor(client, new ManualClock(DateTimeOffset.UnixEpoch), budget: 10);
        await Assert.ThrowsAsync<ModelBudgetExceededException>(() =>
            gateway.CompleteAsync(new ModelRequest(ModelTier.Cheap, new string('x', 200), "journey-1", "agent-1")));
        Assert.Equal(0, client.CallCount);
    }

    [Fact]
    public async Task Structured_output_is_validated_and_retried_once_for_reads()
    {
        var stub = new StubChatClient();
        var calls = 0;
        stub.Responder = _ => ++calls == 1 ? "not json at all" : """{"ok":true}""";
        var gateway = GatewayFor(stub, new ManualClock(DateTimeOffset.UnixEpoch));

        var (value, _) = await gateway.CompleteStructuredAsync(Req(),
            text => text.Contains("\"ok\":true", StringComparison.Ordinal) ? text : null);
        Assert.Contains("\"ok\":true", value);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Usage_is_accounted_per_journey_and_agent()
    {
        var client = new FlakyClient(0);
        var gateway = GatewayFor(client, new ManualClock(DateTimeOffset.UnixEpoch));
        await gateway.CompleteAsync(Req());
        Assert.True(gateway.GetJourneyUsage("journey-1").TotalTokens > 0);
        Assert.True(gateway.GetAgentUsage("journey-1", "agent-1").CostUsd > 0);
    }

    private static HarnessChatClient Harness(IChatClient inner, HarnessCaps caps) =>
        new(inner, "agent-1", "journey-1", ModelTier.Cheap, caps, (_, _) => { }, () => 0);

    [Fact]
    public async Task Harness_enforces_turn_cap_in_code()
    {
        var harness = Harness(new FlakyClient(0), HarnessCaps.SpecialistDefault with { MaxTurns = 2 });
        await harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);
        await harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);
        var ex = await Assert.ThrowsAsync<HarnessCapExceededException>(() =>
            harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Equal("turns", ex.Cap);
    }

    [Fact]
    public async Task Harness_enforces_token_cap_in_code()
    {
        var stub = new StubChatClient { Responder = _ => new string('y', 400) };
        var harness = Harness(stub, HarnessCaps.SpecialistDefault with { MaxTokens = 10 });
        var ex = await Assert.ThrowsAsync<HarnessCapExceededException>(() =>
            harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Equal("tokens", ex.Cap);
    }

    [Fact]
    public async Task Harness_enforces_tool_call_cap_in_code()
    {
        var stub = new StubChatClient
        {
            Responder = _ => "tool calls",
        };
        // Wrap with a client that emits function-call content instead of text.
        var toolClient = new ToolEmittingClient();
        var harness = Harness(toolClient, HarnessCaps.SpecialistDefault with { MaxToolCalls = 1 });
        var ex = await Assert.ThrowsAsync<HarnessCapExceededException>(() =>
            harness.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Equal("tool-calls", ex.Cap);
        _ = stub;
    }

    private sealed class ToolEmittingClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("lookup", "call-1"), new FunctionCallContent("lookup", "call-2")])));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
