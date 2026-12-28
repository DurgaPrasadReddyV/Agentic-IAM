using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace AgenticIam.PlatformCore;

public static class PlatformTracing
{
    public static readonly ActivitySource Source = new("AgenticIam.PlatformCore");
}

public sealed record ModelRequest(ModelTier Tier, string Prompt, string JourneyId, string AgentId, bool Idempotent = true);

public sealed record ModelResult(string Text, int InputTokens, int OutputTokens, decimal CostUsd, int Attempts, string ProviderName);

public sealed record UsageTotals(long InputTokens, long OutputTokens, decimal CostUsd)
{
    public long TotalTokens => InputTokens + OutputTokens;
    public static readonly UsageTotals Zero = new(0, 0, 0m);
}

public interface IModelProvider
{
    string Name { get; }
    IChatClient Client { get; }
    decimal PricePer1kInputUsd { get; }
    decimal PricePer1kOutputUsd { get; }
}

public sealed class ChatClientProvider(string name, IChatClient client, decimal pricePer1kInputUsd, decimal pricePer1kOutputUsd) : IModelProvider
{
    public string Name { get; } = name;
    public IChatClient Client { get; } = client;
    public decimal PricePer1kInputUsd { get; } = pricePer1kInputUsd;
    public decimal PricePer1kOutputUsd { get; } = pricePer1kOutputUsd;
}

/// <summary>
/// Deterministic stub model used until a real provider is configured. Responses are driven by
/// markers in the prompt (facts block written by the engine, specialist instructions), never by
/// hidden state, so golden scenarios are reproducible.
/// </summary>
public sealed class StubChatClient : IChatClient
{
    private int _callCount;
    public int CallCount => Volatile.Read(ref _callCount);
    public Func<IEnumerable<ChatMessage>, string>? Responder { get; set; }

    public static string DefaultResponder(IEnumerable<ChatMessage> messages)
    {
        var all = string.Join("\n---\n", messages.Select(m => m.Text ?? ""));
        if (all.Contains("DEGRADATION_SUMMARY_REQUEST", StringComparison.Ordinal))
            return "DEGRADED: partial draft captured; human review required; no write was performed.";

        if (all.Contains("policy critic", StringComparison.OrdinalIgnoreCase))
            return """{"verdict":"PASS","summary":"Rubric review: plan is coherent and evidence-backed."}""";

        var identity = Extract(all, "identity=") ?? "unknown.identity";
        var entitlements = (Extract(all, "entitlements=") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var privileged = Extract(all, "privileged=")?.StartsWith("true", StringComparison.OrdinalIgnoreCase) == true;
        var sod = Extract(all, "sodConflict=")?.StartsWith("true", StringComparison.OrdinalIgnoreCase) == true;
        var complete = !all.Contains("never-finishing", StringComparison.Ordinal);

        var entJson = string.Join(",", entitlements.Select(e => $"\"{e}\""));
        return $$"""{"complete":{{complete.ToString().ToLowerInvariant()}},"identityId":"{{identity}}","entitlements":[{{entJson}}],"privileged":{{privileged.ToString().ToLowerInvariant()}},"sodConflict":{{sod.ToString().ToLowerInvariant()}},"summary":"Draft plan for {{identity}}"}""";
    }

    private static string? Extract(string text, string marker)
    {
        var i = text.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return null;
        var start = i + marker.Length;
        var end = text.IndexOfAny([';', '\n', ' '], start);
        return end < 0 ? text[start..].Trim() : text[start..end].Trim().Trim('"');
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _callCount);
        var text = Responder?.Invoke(messages) ?? DefaultResponder(messages);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { ModelId = "stub" });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text) { ModelId = "stub" };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

/// <summary>
/// Single provider abstraction (ticket 15): per-role tiers, structured-output enforcement,
/// retries only for idempotent reads, circuit breakers, and per-journey/agent cost accounting
/// that enforces the per-journey token budget alongside the edge quota.
/// </summary>
public sealed class ModelGateway
{
    private readonly IReadOnlyDictionary<ModelTier, IModelProvider> _providers;
    private readonly IClock _clock;
    private readonly int _circuitFailureThreshold;
    private readonly TimeSpan _circuitCooldown;
    private readonly int _maxAttempts;
    private readonly ConcurrentDictionary<string, UsageTotals> _journeyUsage = new();
    private readonly ConcurrentDictionary<string, UsageTotals> _agentUsage = new(StringComparer.Ordinal);
    private readonly Dictionary<ModelTier, (int Failures, DateTimeOffset? OpenedAtUtc)> _circuits = new();
    private readonly Lock _circuitLock = new();

    public ModelGateway(
        IReadOnlyDictionary<ModelTier, IModelProvider> providers,
        IClock? clock = null,
        int circuitFailureThreshold = 3,
        TimeSpan? circuitCooldown = null,
        int maxAttempts = 3,
        long journeyTokenBudget = 20_000)
    {
        _providers = providers;
        _clock = clock ?? SystemClock.Instance;
        _circuitFailureThreshold = circuitFailureThreshold;
        _circuitCooldown = circuitCooldown ?? TimeSpan.FromSeconds(30);
        _maxAttempts = maxAttempts;
        JourneyTokenBudget = journeyTokenBudget;
    }

    public long JourneyTokenBudget { get; }

    public static ModelGateway WithStubProviders(StubChatClient stub, IClock? clock = null) => new(
        new Dictionary<ModelTier, IModelProvider>
        {
            [ModelTier.Cheap] = new ChatClientProvider("stub-cheap", stub, 0.0002m, 0.0004m),
            [ModelTier.Mid] = new ChatClientProvider("stub-mid", stub, 0.002m, 0.004m),
        },
        clock);

    /// <summary>OpenRouter-backed providers: Mid tier uses <paramref name="model"/>, Cheap reuses it
    /// unless a cheaper <paramref name="cheapModel"/> is supplied. Prices are accounting placeholders.</summary>
    public static ModelGateway WithOpenRouterProviders(string apiKey, string model, string baseUrl = "https://openrouter.ai/api/v1", string? cheapModel = null, IClock? clock = null)
    {
        var mid = new OpenRouterChatClient(apiKey, model, baseUrl);
        var cheap = string.IsNullOrWhiteSpace(cheapModel) || cheapModel == model
            ? mid
            : new OpenRouterChatClient(apiKey, cheapModel, baseUrl);
        return new ModelGateway(
            new Dictionary<ModelTier, IModelProvider>
            {
                [ModelTier.Cheap] = new ChatClientProvider("openrouter-cheap", cheap, 0.0002m, 0.0004m),
                [ModelTier.Mid] = new ChatClientProvider("openrouter-mid", mid, 0.002m, 0.004m),
            },
            clock);
    }

    public IChatClient GetProviderClient(ModelTier tier) => _providers[tier].Client;

    /// <summary>True when every configured provider is the deterministic stub (no real model is
    /// reachable) — callers use this to stay in deterministic-only mode instead of failing closed
    /// on a stub's non-verdict replies (offline demo/tests).</summary>
    public bool UsesStubProviders =>
        _providers.Values.All(p => p.Name.StartsWith("stub", StringComparison.OrdinalIgnoreCase));

    public UsageTotals GetJourneyUsage(string journeyId) =>
        _journeyUsage.TryGetValue(journeyId, out var u) ? u : UsageTotals.Zero;

    public UsageTotals GetAgentUsage(string journeyId, string agentId) =>
        _agentUsage.TryGetValue($"{journeyId}|{agentId}", out var u) ? u : UsageTotals.Zero;

    public void RecordUsage(string journeyId, string agentId, int inputTokens, int outputTokens, ModelTier tier)
    {
        var provider = _providers[tier];
        var cost = inputTokens / 1000m * provider.PricePer1kInputUsd + outputTokens / 1000m * provider.PricePer1kOutputUsd;
        Add(_journeyUsage, journeyId, inputTokens, outputTokens, cost);
        Add(_agentUsage, $"{journeyId}|{agentId}", inputTokens, outputTokens, cost);
    }

    private static void Add(ConcurrentDictionary<string, UsageTotals> map, string key, int input, int output, decimal cost) =>
        map.AddOrUpdate(key, new UsageTotals(input, output, cost),
            (_, u) => new UsageTotals(u.InputTokens + input, u.OutputTokens + output, u.CostUsd + cost));

    public async Task<ModelResult> CompleteAsync(ModelRequest request, CancellationToken cancellationToken = default)
    {
        var provider = _providers[request.Tier];
        ThrowIfCircuitOpen(request.Tier, provider.Name);

        var inputTokens = TokenEstimator.Estimate(request.Prompt);
        var used = GetJourneyUsage(request.JourneyId).TotalTokens;
        if (used + inputTokens > JourneyTokenBudget)
            throw new ModelBudgetExceededException(
                $"Per-journey token budget {JourneyTokenBudget} would be exceeded for journey '{request.JourneyId}' (used {used}, next call ~{inputTokens}).");

        var attemptsAllowed = request.Idempotent ? _maxAttempts : 1;
        Exception? lastError = null;
        for (var attempt = 1; attempt <= attemptsAllowed; attempt++)
        {
            try
            {
                var response = await provider.Client
                    .GetResponseAsync([new ChatMessage(ChatRole.User, request.Prompt)], null, cancellationToken)
                    .ConfigureAwait(false);
                var text = response.Text ?? "";
                var outputTokens = TokenEstimator.Estimate(text);
                RecordFailure(request.Tier, success: true);
                RecordUsage(request.JourneyId, request.AgentId, inputTokens, outputTokens, request.Tier);
                var totals = GetAgentUsage(request.JourneyId, request.AgentId);
                var cost = inputTokens / 1000m * provider.PricePer1kInputUsd + outputTokens / 1000m * provider.PricePer1kOutputUsd;
                _ = totals;
                return new ModelResult(text, inputTokens, outputTokens, cost, attempt, provider.Name);
            }
            catch (Exception ex) when (ex is not ModelBudgetExceededException)
            {
                lastError = ex;
                RecordFailure(request.Tier, success: false);
                if (attempt < attemptsAllowed && !IsCircuitOpen(request.Tier)) continue;
                break;
            }
        }
        throw new InvalidOperationException($"Model provider '{provider.Name}' failed after {attemptsAllowed} attempt(s).", lastError);
    }

    public async Task<(T Value, ModelResult Result)> CompleteStructuredAsync<T>(
        ModelRequest request, Func<string, T?> validate, CancellationToken cancellationToken = default)
    {
        var retries = request.Idempotent ? 1 : 0;
        for (var i = 0; ; i++)
        {
            var result = await CompleteAsync(request with { }, cancellationToken).ConfigureAwait(false);
            var value = validate(result.Text);
            if (value is not null) return (value, result);
            if (i >= retries)
                throw new StructuredOutputException($"Provider '{result.ProviderName}' returned output failing schema validation for agent '{request.AgentId}'.");
        }
    }

    private void ThrowIfCircuitOpen(ModelTier tier, string providerName)
    {
        lock (_circuitLock)
        {
            if (_circuits.TryGetValue(tier, out var state) && state.OpenedAtUtc is { } openedAt)
            {
                if (_clock.UtcNow - openedAt < _circuitCooldown)
                    throw new CircuitOpenException(providerName);
                _circuits[tier] = (0, null);
            }
        }
    }

    private bool IsCircuitOpen(ModelTier tier)
    {
        lock (_circuitLock)
            return _circuits.TryGetValue(tier, out var s) && s.OpenedAtUtc is not null && _clock.UtcNow - s.OpenedAtUtc.Value < _circuitCooldown;
    }

    private void RecordFailure(ModelTier tier, bool success)
    {
        lock (_circuitLock)
        {
            if (success) { _circuits[tier] = (0, null); return; }
            var failures = (_circuits.TryGetValue(tier, out var s) ? s.Failures : 0) + 1;
            var opened = failures >= _circuitFailureThreshold ? _clock.UtcNow : (_circuits.TryGetValue(tier, out var prev) ? prev.OpenedAtUtc : null);
            _circuits[tier] = (failures, opened);
        }
    }
}

/// <summary>
/// Bounded-agent harness (ticket 15): max turns/tokens/tool-calls/wall-clock per specialist plus
/// the per-journey token budget, enforced in code on every model call. Never prompt-enforced.
/// </summary>
public sealed class HarnessChatClient : IChatClient
{
    private readonly IChatClient _inner;
    private readonly string _agentId;
    private readonly string _journeyId;
    private readonly ModelTier _tier;
    private readonly HarnessCaps _caps;
    private readonly Action<int, int> _recordUsage;
    private readonly Func<long> _journeyTokensUsed;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    public HarnessChatClient(
        IChatClient inner, string agentId, string journeyId, ModelTier tier, HarnessCaps caps,
        Action<int, int> recordUsage, Func<long> journeyTokensUsed)
    {
        _inner = inner;
        _agentId = agentId;
        _journeyId = journeyId;
        _tier = tier;
        _caps = caps;
        _recordUsage = recordUsage;
        _journeyTokensUsed = journeyTokensUsed;
    }

    public int TurnsUsed { get; private set; }
    public long TokensUsed { get; private set; }
    public int ToolCallsUsed { get; private set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (TurnsUsed >= _caps.MaxTurns) throw new HarnessCapExceededException("turns");
        if (_stopwatch.Elapsed > _caps.MaxWallClock) throw new HarnessCapExceededException("wall-clock");

        var materialized = messages.ToList();
        var inputTokens = TokenEstimator.Estimate(string.Join("\n", materialized.Select(m => m.Text ?? "")));
        if (_journeyTokensUsed() + inputTokens > _caps.JourneyTokenBudget)
            throw new ModelBudgetExceededException($"Per-journey token budget {_caps.JourneyTokenBudget} would be exceeded for journey '{_journeyId}'.");

        using var activity = PlatformTracing.Source.StartActivity("agent.model-call");
        activity?.SetTag("journey.id", _journeyId);
        activity?.SetTag("agent.id", _agentId);
        activity?.SetTag("model.tier", _tier.ToString());

        var response = await _inner.GetResponseAsync(materialized, options, cancellationToken).ConfigureAwait(false);
        TurnsUsed++;
        var outputTokens = TokenEstimator.Estimate(response.Text ?? "");
        ToolCallsUsed += response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Count();

        if (TokensUsed + inputTokens + outputTokens > _caps.MaxTokens) throw new HarnessCapExceededException("tokens");
        if (ToolCallsUsed > _caps.MaxToolCalls) throw new HarnessCapExceededException("tool-calls");

        TokensUsed += inputTokens + outputTokens;
        _recordUsage(inputTokens, outputTokens);
        activity?.SetTag("tokens.input", inputTokens);
        activity?.SetTag("tokens.output", outputTokens);
        return response;
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text) { ModelId = response.ModelId };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => _inner.GetService(serviceType, serviceKey);
    public void Dispose() => (_inner as IDisposable)?.Dispose();
}
