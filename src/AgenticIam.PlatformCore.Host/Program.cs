using System.Security.Claims;
using AgenticIam.Demo.ServiceDefaults;
using AgenticIam.PlatformCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;

// Agentic IAM platform core host (ticket 20). In production, OIDC/mTLS are terminated at the
// ingress and the authenticated user identity is propagated downstream on every call; the
// X-User-Id header mode below is a local-dev stand-in only and is never used when
// Platform:Auth:Authority is configured.
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

var stub = new StubChatClient();
var openRouterKey = builder.Configuration["OPENROUTER_API_KEY"];
var gateway = string.IsNullOrWhiteSpace(openRouterKey)
    ? ModelGateway.WithStubProviders(stub)
    : ModelGateway.WithOpenRouterProviders(
        openRouterKey,
        builder.Configuration["OPENROUTER_MODEL"] ?? "openai/gpt-4o-mini",
        builder.Configuration["OPENROUTER_BASE_URL"] ?? "https://openrouter.ai/api/v1",
        builder.Configuration["OPENROUTER_MODEL_CHEAP"]);
builder.Services.AddSingleton(stub);
builder.Services.AddSingleton(gateway);
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var checkpointDirectory = config["Platform:CheckpointDirectory"];
    if (string.IsNullOrWhiteSpace(checkpointDirectory))
        checkpointDirectory = Path.Combine(Path.GetTempPath(), "agentic-iam-platform-core", "checkpoints");
    var approvalMinutes = config.GetValue<int?>("Platform:ApprovalExpiryMinutes") ?? 15;
    var demoClient = DemoServiceClient.FromConfig(name => config[name]);
    var guardrails = new GuardrailOptions(
        config.GetValue<int?>("Platform:Guardrails:MaxInputCharacters") ?? 16_000,
        config.GetValue<int?>("Platform:Guardrails:MaxEventTypeLength") ?? 128,
        config.GetValue<bool?>("Platform:Guardrails:EnableModelScreening") ?? true);
    return new JourneyEngine(checkpointDirectory, gateway, approvalExpiry: TimeSpan.FromMinutes(approvalMinutes), demoClient: demoClient, guardrails: guardrails);
});
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    return new FixedWindowQuotaService(
        config.GetValue<int?>("Platform:RateLimitRequestsPerMinute") ?? 60,
        config.GetValue<long?>("Platform:TokenQuotaPerMinute") ?? 50_000);
});

var authority = builder.Configuration["Platform:Auth:Authority"];
var useOidc = !string.IsNullOrWhiteSpace(authority);
if (useOidc)
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.Authority = authority;
            options.Audience = builder.Configuration["Platform:Auth:Audience"];
            options.MapInboundClaims = false;
        });
    builder.Services.AddAuthorization();
}

var app = builder.Build();
app.MapDefaultEndpoints();
if (string.IsNullOrWhiteSpace(openRouterKey))
    app.Logger.LogWarning("No OPENROUTER_API_KEY configured; PlatformCore using the stub model provider (deterministic drafts).");
if (useOidc)
{
    app.UseAuthentication();
    app.UseAuthorization();
}
else
{
    app.Logger.LogWarning("Platform core running in dev-header identity mode (X-User-Id). Production must configure Platform:Auth:Authority (OIDC) behind the ingress with mTLS; never expose this mode externally.");
}

app.MapGet("/healthz", () => Results.Ok(new
{
    status = "ok",
    service = "platform-core",
    authMode = useOidc ? "oidc" : "dev-header",
    journeyDefinitions = JourneyDefinitionRegistry.Default.GetDefault().Version,
}));

var api = useOidc ? app.MapGroup("/api").RequireAuthorization() : app.MapGroup("/api");

api.MapPost("/journeys", async (CreateJourneyRequest body, HttpContext http, JourneyEngine engine, FixedWindowQuotaService quota) =>
{
    var userId = CallerUserId(http, useOidc);
    if (userId is null) return Unauthorized();
    if (!quota.TryAcquireRequest(userId)) return TooMany("request rate quota exceeded");
    if (!quota.TryReserveTokens(userId, 4_000)) return TooMany("token quota exceeded");

    var request = new JourneyRequest(
        body.EventType, body.Text, body.IdentityId,
        body.Entitlements ?? [], body.Privileged, body.SodConflict,
        new CallerIdentity(userId), body.Source);
    try
    {
        var snapshot = await engine.StartAsync(request, http.RequestAborted);
        quota.RecordTokens(userId, snapshot.TokensUsed);
        return Results.Created($"/api/journeys/{snapshot.JourneyId}", JourneyResponse.From(snapshot));
    }
    catch (UnroutableJourneyException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: 422);
    }
    catch (GuardrailBlockedException ex)
    {
        // Input guardrails reject before routing/model calls: oversize → 413, injection/identity → 403.
        var statusCode = ex.Code.StartsWith("INP-SIZE", StringComparison.Ordinal) ? StatusCodes.Status413RequestEntityTooLarge : StatusCodes.Status403Forbidden;
        return Results.Json(new { error = ex.Reason, code = ex.Code }, statusCode: statusCode);
    }
    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
    {
        // Provider/workflow transient failures (e.g. free-tier connection aborts) surface as
        //502, not an unhandled 500 — the journey was not created and is safe to retry.
        var detail = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
        return Results.Json(new { error = $"Upstream model/provider failure: {detail}", code = "UPSTREAM-001" }, statusCode: StatusCodes.Status502BadGateway);
    }
});

api.MapGet("/journeys/{journeyId}", async (string journeyId, HttpContext http, JourneyEngine engine) =>
{
    if (CallerUserId(http, useOidc) is null) return Unauthorized();
    try
    {
        return Results.Ok(JourneyResponse.From(await engine.GetAsync(journeyId, http.RequestAborted)));
    }
    catch (JourneyNotFoundException)
    {
        return Results.NotFound(new { error = $"Journey '{journeyId}' was not found." });
    }
});

api.MapPost("/journeys/{journeyId}/approvals", async (string journeyId, ApproveRequest body, HttpContext http, JourneyEngine engine) =>
{
    var caller = CallerUserId(http, useOidc);
    if (caller is null) return Unauthorized();
    try
    {
        var snapshot = await engine.ApproveAsync(journeyId, body.ApproverUserId ?? caller, body.ApproverRole, body.PlanHash, http.RequestAborted);
        return Results.Ok(JourneyResponse.From(snapshot));
    }
    catch (JourneyNotFoundException) { return Results.NotFound(new { error = $"Journey '{journeyId}' was not found." }); }
    catch (ApprovalRejectedException ex) { return Results.Json(new { error = ex.Reason }, statusCode: 409); }
    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
    {
        var detail = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
        return Results.Json(new { error = $"Upstream model/provider failure: {detail}", code = "UPSTREAM-001" }, statusCode: StatusCodes.Status502BadGateway);
    }
});

api.MapPost("/journeys/{journeyId}/rejections", async (string journeyId, ApproveRequest body, HttpContext http, JourneyEngine engine) =>
{
    var caller = CallerUserId(http, useOidc);
    if (caller is null) return Unauthorized();
    try
    {
        var snapshot = await engine.RejectAsync(journeyId, body.ApproverUserId ?? caller, body.ApproverRole, http.RequestAborted);
        return Results.Ok(JourneyResponse.From(snapshot));
    }
    catch (JourneyNotFoundException) { return Results.NotFound(new { error = $"Journey '{journeyId}' was not found." }); }
    catch (ApprovalRejectedException ex) { return Results.Json(new { error = ex.Reason }, statusCode: 409); }
    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
    {
        var detail = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
        return Results.Json(new { error = $"Upstream model/provider failure: {detail}", code = "UPSTREAM-001" }, statusCode: StatusCodes.Status502BadGateway);
    }
});

var port = int.TryParse(Environment.GetEnvironmentVariable("DEMO_PORT"), out var demonPort) ? demonPort : 5150;
app.Run($"http://localhost:{port}");

static string? CallerUserId(HttpContext http, bool useOidc)
{
    if (useOidc)
        return http.User.FindFirstValue("sub") ?? http.User.FindFirstValue(ClaimTypes.NameIdentifier);
    var header = http.Request.Headers["X-User-Id"].FirstOrDefault();
    return string.IsNullOrWhiteSpace(header) ? null : header;
}

static IResult Unauthorized() => Results.Json(new { error = "Authenticated caller identity is required (X-User-Id in dev mode, OIDC subject in production)." }, statusCode: 401);
static IResult TooMany(string reason) => Results.Json(new { error = reason }, statusCode: 429);

public sealed record CreateJourneyRequest(
    string? EventType, string? Text, string IdentityId,
    List<string>? Entitlements, bool Privileged, bool SodConflict, string? Source);

public sealed record ApproveRequest(string ApproverRole, string? PlanHash = null, string? ApproverUserId = null);

public sealed record JourneyResponse(
    string JourneyId, string Status, string Phase, string Path, DraftPlan? Plan, string? PlanHash,
    string? RequiredApproverRole, DateTimeOffset? ApprovalExpiresAtUtc, long TokensUsed, decimal CostUsd,
    string? BlockReason, string? DegradationSummary, IReadOnlyList<string> ProvisionedEntitlements,
    IReadOnlyList<JourneyEvent> Events)
{
    public static JourneyResponse From(JourneySnapshot s) => new(
        s.JourneyId, s.Status.ToString(), s.Phase, s.Path.ToString(), s.Plan, s.PlanHash,
        s.RequiredApproverRole, s.ApprovalExpiresAtUtc, s.TokensUsed, s.CostUsd,
        s.BlockReason, s.DegradationSummary, s.ProvisionedEntitlements, s.Events);
}

/// <summary>Dual edge quotas (ticket 15): request rate AND token budget per user, fixed 1-minute window.</summary>
public sealed class FixedWindowQuotaService(int requestsPerMinute, long tokensPerMinute, IClock? clock = null)
{
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly Dictionary<string, (DateTimeOffset WindowStart, int Requests, long Tokens)> _users = new();
    private readonly Lock _lock = new();

    private (DateTimeOffset, int, long) Current(string userId)
    {
        var now = _clock.UtcNow;
        if (_users.TryGetValue(userId, out var entry) && now - entry.WindowStart < TimeSpan.FromMinutes(1))
            return entry;
        var fresh = (now, 0, 0L);
        _users[userId] = fresh;
        return fresh;
    }

    public bool TryAcquireRequest(string userId)
    {
        lock (_lock)
        {
            var (start, requests, tokens) = Current(userId);
            if (requests >= requestsPerMinute) return false;
            _users[userId] = (start, requests + 1, tokens);
            return true;
        }
    }

    public bool TryReserveTokens(string userId, long estimatedTokens)
    {
        lock (_lock)
        {
            var (_, _, tokens) = Current(userId);
            return tokens + estimatedTokens <= tokensPerMinute;
        }
    }

    public void RecordTokens(string userId, long tokens)
    {
        lock (_lock)
        {
            var (start, requests, current) = Current(userId);
            _users[userId] = (start, requests, current + tokens);
        }
    }
}

public partial class Program;
