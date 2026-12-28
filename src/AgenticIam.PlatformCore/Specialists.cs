using System.Text.Json;

namespace AgenticIam.PlatformCore;

public sealed record SpecialistDescriptor(SpecialistKind Kind, string Id, string Instructions, ModelTier Tier, HarnessCaps Caps);

/// <summary>
/// Specialist catalogue (tickets 08/09): supervisor selects exactly one specialist per hop;
/// specialists only draft/gather/triage — they never execute writes.
/// </summary>
public static class SpecialistCatalog
{
    public static SpecialistDescriptor For(SpecialistKind kind) => kind switch
    {
        SpecialistKind.Lifecycle => new(kind, "lifecycle-specialist",
            "You are the lifecycle specialist. Draft a joiner/mover plan as JSON with fields complete, identityId, entitlements, privileged, sodConflict, summary. Return ONLY JSON like {\"complete\":true,\"identityId\":\"<identity-id>\",\"entitlements\":[\"<entitlement-id>\"],\"privileged\":false,\"sodConflict\":false,\"summary\":\"<one line>\"}. Always carry the requested entitlements from the FACTS/context into your entitlements list, even if they look privileged or conflicting — deterministic critics and approvers decide, not you. Judge privileged from the entitlements themselves (admin, sudo, payment-approval and similar authorities are privileged) and set privileged=true if any entitlement is privileged in nature, even when FACTS say privileged=false. You never execute writes.",
            ModelTier.Mid, HarnessCaps.SpecialistDefault with { MaxTurns = 4, MaxWallClock = TimeSpan.FromMinutes(5) }),
        SpecialistKind.AccessRequest => new(kind, "access-request-specialist",
            "You are the access-request specialist. Draft an entitlement recommendation with evidence as JSON with fields complete, identityId, entitlements, privileged, sodConflict, summary. Return ONLY JSON like {\"complete\":true,\"identityId\":\"<identity-id>\",\"entitlements\":[\"<entitlement-id>\"],\"privileged\":false,\"sodConflict\":false,\"summary\":\"<one line>\"}. Always carry the requested entitlements from the FACTS/context into your entitlements list, even if they look privileged or conflicting — deterministic critics and approvers decide, not you. Judge privileged from the entitlements themselves (admin, sudo, payment-approval and similar authorities are privileged) and set privileged=true if any entitlement is privileged in nature, even when FACTS say privileged=false. You never execute writes.",
            ModelTier.Mid, HarnessCaps.SpecialistDefault with { MaxTurns = 8, MaxWallClock = TimeSpan.FromMinutes(5) }),
        SpecialistKind.Certification => new(kind, "certification-specialist",
            "You are the certification specialist. Gather evidence and draft keep/revoke recommendations as JSON with fields complete, identityId, entitlements, privileged, sodConflict, summary. Return ONLY JSON like {\"complete\":true,\"identityId\":\"<identity-id>\",\"entitlements\":[\"<entitlement-id>\"],\"privileged\":false,\"sodConflict\":false,\"summary\":\"<one line>\"}. Always carry the requested entitlements from the FACTS/context into your entitlements list, even if they look privileged or conflicting — deterministic critics and approvers decide, not you. Judge privileged from the entitlements themselves (admin, sudo, payment-approval and similar authorities are privileged) and set privileged=true if any entitlement is privileged in nature, even when FACTS say privileged=false.",
            ModelTier.Mid, HarnessCaps.SpecialistDefault with { MaxTurns = 4, MaxWallClock = TimeSpan.FromMinutes(5) }),
        SpecialistKind.Risk => new(kind, "risk-specialist",
            "You are the read-only risk specialist. Triage the anomaly and return JSON with fields complete, identityId, entitlements, privileged, sodConflict, summary. Return ONLY JSON like {\"complete\":true,\"identityId\":\"<identity-id>\",\"entitlements\":[\"<entitlement-id>\"],\"privileged\":false,\"sodConflict\":false,\"summary\":\"<one line>\"}. You never execute writes.",
            ModelTier.Mid, HarnessCaps.SpecialistDefault with { MaxTurns = 3, MaxWallClock = TimeSpan.FromMinutes(5) }),
        SpecialistKind.PolicyCritic => new(kind, "policy-critic",
            "You are the policy critic. Review the draft plan against this rubric: (1) target identity matches the request, (2) entitlements are proportionate and least-privilege for the stated need, (3) summary is consistent with the plan and makes no grant/approval claims, (4) no required information is missing. Return JSON {\"verdict\":\"PASS\"|\"NOTE\",\"summary\":\"...\"}. Deterministic rules have already run; add judgement only, never block, never approve.",
            ModelTier.Cheap, HarnessCaps.SpecialistDefault with { MaxTurns = 2, MaxTokens = 4_000, MaxWallClock = TimeSpan.FromMinutes(5) }),
        SpecialistKind.IdentityQuery => new(kind, "identity-query-specialist",
            "You are the identity query specialist (read-only). Answer the question from the live context provided. Return ONLY JSON like {\"complete\":true,\"identityId\":\"<target-id>\",\"entitlements\":[\"<currently-held-entitlement-id>\"],\"privileged\":false,\"sodConflict\":false,\"summary\":\"<the answer>\"}. Entitlements listed are currently held (for display), not a grant proposal. You never execute writes. Only answer IAM identity/entitlement questions; for greetings or off-topic text, the summary should politely state that you handle IAM identity and access questions.",
            ModelTier.Mid, HarnessCaps.SpecialistDefault with { MaxTurns = 3, MaxWallClock = TimeSpan.FromMinutes(5) }),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

/// <summary>Schema-validates a specialist draft (ticket 12: grounded, schema-validated outputs).</summary>
public static class DraftPlanParser
{
    public static DraftPlan? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(text[start..(end + 1)]);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!TryGetProp(root, "identityId", out var idEl) || idEl.ValueKind != JsonValueKind.String) return null;

            // Lenient on real-model shape drift: entitlements may be a bare string or missing;
            // booleans may arrive as strings; a missing "complete" is inferred from a present identity.
            var entitlements = new List<string>();
            if (TryGetProp(root, "entitlements", out var entEl))
            {
                if (entEl.ValueKind == JsonValueKind.Array)
                    entitlements.AddRange(entEl.EnumerateArray()
                        .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ToString())
                        .Where(s => s.Length > 0));
                else if (entEl.ValueKind == JsonValueKind.String)
                    entitlements.AddRange((entEl.GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            bool Bool(string name, bool fallback = false) =>
                TryGetProp(root, name, out var el)
                    ? el.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? el.GetBoolean()
                        : el.ValueKind == JsonValueKind.String && bool.TryParse(el.GetString(), out var b) ? b : fallback
                    : fallback;
            string Str(string name, string fallback = "") =>
                TryGetProp(root, name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? fallback : fallback;

            var complete = TryGetProp(root, "complete", out _) ? Bool("complete") : true;
            return new DraftPlan(idEl.GetString()!, entitlements, Bool("privileged"), Bool("sodConflict"), Str("summary"), complete);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGetProp(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}

public sealed record CriticVerdict(bool Blocked, string Code, string Reason)
{
    public static readonly CriticVerdict Pass = new(false, "PASS", "Deterministic policy checks passed.");
}

/// <summary>Deterministic-first critic (ticket 09): code rules run before any agent critic or approver sees a plan.</summary>
public static class DeterministicCritic
{
    // Stub entitlement catalogue; gateways/context tickets replace this with the real catalogue.
    public static readonly IReadOnlySet<string> KnownEntitlements = new HashSet<string>(StringComparer.Ordinal)
    {
        "payroll.read", "payroll.write", "vpn.access", "crm.read", "db.admin", "hr.read",
    };

    public static CriticVerdict Evaluate(DraftPlan plan)
    {
        if (plan.Privileged && plan.SodConflict)
            return new CriticVerdict(true, "POL-SOD-01", "Hard SoD block: privileged entitlement carries a segregation-of-duties conflict.");
        var unknown = plan.Entitlements.FirstOrDefault(e => !KnownEntitlements.Contains(e));
        if (unknown is not null)
            return new CriticVerdict(true, "POL-CATALOG-01", $"Unknown entitlement '{unknown}' is not in the entitlement catalogue.");
        return CriticVerdict.Pass;
    }
}
