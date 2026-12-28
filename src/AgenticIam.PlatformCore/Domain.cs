using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace AgenticIam.PlatformCore;

public enum JourneyPath
{
    JoinerLifecycle,
    AccessRequest,
    PrivilegedAccessRequest,
    LeaverDeprovisioning,
    CertificationCampaign,
    RiskTriage,
    ReadOnlyQuery,
    OutOfScope,
}

public enum SpecialistKind
{
    Lifecycle,
    AccessRequest,
    Certification,
    Risk,
    PolicyCritic,
    IdentityQuery,
}

public enum ModelTier
{
    Cheap,
    Mid,
}

public enum JourneyStatus
{
    Drafting,
    AwaitingApproval,
    Completed,
    BlockedByPolicy,
    NeedsHumanReview,
    Rejected,
    Failed,
}

public enum JourneyPhase
{
    Received,
    Draft,
    DeterministicCritic,
    AgentCritic,
    ApprovalPending,
    Provision,
    Verify,
    Terminal,
}

public sealed record CallerIdentity(string UserId, string? DisplayName = null);

public sealed record JourneyRequest(
    string? EventType,
    string? Text,
    string IdentityId,
    IReadOnlyList<string> Entitlements,
    bool Privileged,
    bool SodConflict,
    CallerIdentity Caller,
    string? Source = null);

public sealed record RoutedJourney(JourneyPath Path, SpecialistKind? Specialist, bool DeterministicBypass, string Reason);

/// <summary>Harness caps enforced in code, never in prompts (ticket 15, clause 02-C4/C5).</summary>
public sealed record HarnessCaps(
    int MaxTurns,
    int MaxTokens,
    int MaxToolCalls,
    TimeSpan MaxWallClock,
    long JourneyTokenBudget)
{
    public static HarnessCaps SpecialistDefault => new(
        MaxTurns: 4,
        MaxTokens: 8_000,
        MaxToolCalls: 3,
        MaxWallClock: TimeSpan.FromSeconds(60),
        JourneyTokenBudget: 20_000);
}

public sealed record DraftPlan(
    string IdentityId,
    IReadOnlyList<string> Entitlements,
    bool Privileged,
    bool SodConflict,
    string Summary,
    bool Complete);

public sealed class ApprovalRecord
{
    public string PlanHash { get; set; } = "";
    public string TargetIdentityId { get; set; } = "";
    public string RequiredRole { get; set; } = "";
    public string ApprovedByUserId { get; set; } = "";
    public string ApprovedByRole { get; set; } = "";
    public DateTimeOffset IssuedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public bool Consumed { get; set; }
}

public sealed record JourneyEvent(int Seq, string Type, string Phase, string Detail, DateTimeOffset AtUtc);

public sealed class JourneyState
{
    public string JourneyId { get; set; } = Guid.NewGuid().ToString("N");
    public JourneyPath Path { get; set; }
    public SpecialistKind? Specialist { get; set; }
    public JourneyStatus Status { get; set; } = JourneyStatus.Drafting;
    public JourneyPhase Phase { get; set; } = JourneyPhase.Received;
    public string CallerUserId { get; set; } = "";
    public string IdentityId { get; set; } = "";
    public List<string> RequestedEntitlements { get; set; } = [];
    public bool Privileged { get; set; }
    public bool SodConflict { get; set; }
    public string DefinitionId { get; set; } = "";
    public string DefinitionVersion { get; set; } = "";
    public string DefinitionDigest { get; set; } = "";
    public DraftPlan? Plan { get; set; }
    public string? PlanHash { get; set; }
    public ApprovalRecord? Approval { get; set; }
    public List<JourneyEvent> Events { get; set; } = [];
    public Dictionary<string, List<string>> StubEstate { get; set; } = [];
    public List<string> DisabledAccounts { get; set; } = [];
    public List<string> ExecutedIdempotencyKeys { get; set; } = [];
    public string? BlockReason { get; set; }
    public string? DegradationSummary { get; set; }
    /// <summary>Entitlement/identity ids grounded in the request or live enrichment context;
    /// the validation stage requires draft plans to stay within them (see PlanValidator).</summary>
    public List<string> GroundedEntitlementIds { get; set; } = [];
    public List<string> GroundedIdentityIds { get; set; } = [];
    public bool HasLiveEnrichment { get; set; }
    /// <summary>Sanitised user text for the in-run relevance judge only. Transient by design:
    /// never persisted to the checkpointed journey JSON (approval pauses rehydrate without it —
    /// validation has already run by then).</summary>
    [JsonIgnore]
    public string? RequestedText { get; set; }
    public string? MafSessionId { get; set; }
    public string? LastMafCheckpointId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed record JourneySnapshot(
    string JourneyId,
    JourneyStatus Status,
    string Phase,
    JourneyPath Path,
    DraftPlan? Plan,
    string? PlanHash,
    string? RequiredApproverRole,
    DateTimeOffset? ApprovalExpiresAtUtc,
    long TokensUsed,
    decimal CostUsd,
    string? BlockReason,
    string? DegradationSummary,
    IReadOnlyList<string> ProvisionedEntitlements,
    IReadOnlyList<JourneyEvent> Events);

/// <summary>A version-pinned journey definition; digest binds the exact version a journey started on.</summary>
public sealed class JourneyDefinition
{
    public required string Id { get; init; }
    public required string Version { get; init; }
    public required IReadOnlyList<string> Steps { get; init; }

    public string Digest => Hashing.Sha256Hex($"{Id}|{Version}|{string.Join(">", Steps)}");
}

public sealed class JourneyDefinitionRegistry
{
    private readonly List<JourneyDefinition> _definitions;

    public JourneyDefinitionRegistry(IEnumerable<JourneyDefinition> definitions) => _definitions = definitions.ToList();

    public static JourneyDefinitionRegistry Default { get; } = new([
        new JourneyDefinition
        {
            Id = "iam-journey",
            Version = "1",
            Steps = ["draft", "deterministic-critic", "agent-critic", "approval", "provision", "verify"],
        },
    ]);

    public JourneyDefinition GetDefault() => _definitions[0];

    public JourneyDefinition? Find(string id, string version) =>
        _definitions.FirstOrDefault(d => d.Id == id && d.Version == version);
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>Manually advanced clock for tests and golden scenarios.</summary>
public sealed class ManualClock(DateTimeOffset start) : IClock
{
    public DateTimeOffset UtcNow { get; private set; } = start;
    public void Advance(TimeSpan by) => UtcNow += by;
    public void Set(DateTimeOffset value) => UtcNow = value;
}

public static class Hashing
{
    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}

public static class TokenEstimator
{
    public static int Estimate(string text) => Math.Max(1, (int)Math.Ceiling(text.Length / 4.0));
}

public static class PlanHasher
{
    public static string Hash(DraftPlan plan) => Hashing.Sha256Hex(
        $"{plan.IdentityId}|{string.Join(",", plan.Entitlements.OrderBy(e => e, StringComparer.Ordinal))}|{plan.Privileged}|{plan.SodConflict}|{plan.Summary}");
}

public sealed class UnroutableJourneyException(string message) : Exception(message);
public sealed class HarnessCapExceededException(string cap) : Exception($"Harness cap exceeded: {cap}") { public string Cap { get; } = cap; }
public sealed class ModelBudgetExceededException(string message) : Exception(message);
public sealed class CircuitOpenException(string provider) : Exception($"Circuit is open for provider '{provider}'");
public sealed class StructuredOutputException(string message) : Exception(message);
public sealed class ApprovalRejectedException(string reason) : Exception(reason) { public string Reason { get; } = reason; }
public sealed class JourneyVersionMismatchException(string message) : Exception(message);
public sealed class JourneyNotFoundException(string journeyId) : Exception($"Journey '{journeyId}' was not found");
