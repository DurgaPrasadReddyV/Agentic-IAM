using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgenticIam.PlatformCore;

/// <summary>
/// HTTP client from the PlatformCore shell into the local demo services (Identity, Entitlement
/// Catalog, Policy, Access Request, Approval, Provisioning, Connectors). Used for context
/// enrichment before specialist drafting, deterministic policy evaluation, and execution after
/// approval. All calls are best-effort: failures return null/empty so stub behaviour remains
/// the fallback when services are not configured/running. Base URLs resolve from Aspire service
/// discovery configuration (<c>services:{name}:http:0</c>) with fixed localhost ports as fallback.
/// </summary>
public sealed class DemoServiceClient(IReadOnlyDictionary<string, string> bases)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Dictionary<string, int> DefaultPorts = new()
    {
        ["identity"] = 5101, ["lifecycle"] = 5102, ["appcatalog"] = 5103, ["entitlementcatalog"] = 5104,
        ["policy"] = 5105, ["accessrequest"] = 5106, ["approval"] = 5107, ["provisioning"] = 5108,
        ["connectors"] = 5109, ["certification"] = 5110, ["reconciliation"] = 5111, ["auditrisk"] = 5112,
        ["pam"] = 5113, ["machineidentity"] = 5114,
    };

    public static DemoServiceClient FromConfig(Func<string, string?> lookup)
    {
        var map = new Dictionary<string, string>();
        foreach (var (name, port) in DefaultPorts)
            map[name] = lookup($"services:{name}:http:0")?.TrimEnd('/') ?? $"http://localhost:{port}";
        return new DemoServiceClient(map);
    }

    private string Base(string service) =>
        bases.TryGetValue(service, out var b) ? b.TrimEnd('/') : $"http://localhost:{DefaultPorts[service]}";

    private sealed record IdentityDto(string Id, string Name, string Kind, string Department, string Status, string? ManagerId);
    private sealed record RoleDto(string Id, string Name, IReadOnlyList<string> EntitlementIds);
    private sealed record EntitlementDto(string Id, string Name, string Description, string ApplicationId);
    private sealed record ConnectorAccountDto(string Id, string ConnectorType, string? IdentityId, string Status);
    private sealed record GrantDto(string Id, string ConnectorAccountId, string EntitlementId, string Status);

    public async Task<string> EnrichContextAsync(string identityId, string text, CancellationToken cancellationToken = default)
    {
        var lines = new List<string>();
        try
        {
            var acting = await GetAsync<IdentityDto>("identity", $"/identities/{identityId}", cancellationToken).ConfigureAwait(false);
            if (acting is not null)
                lines.Add($"Identity {acting.Id} '{acting.Name}' kind={acting.Kind} dept={acting.Department} status={acting.Status} manager={acting.ManagerId ?? "-"}");

            var target = await ResolveIdentityIdAsync(text, identityId, cancellationToken).ConfigureAwait(false) is { } tid
                ? await GetAsync<IdentityDto>("identity", $"/identities/{tid}", cancellationToken).ConfigureAwait(false)
                : null;
            if (target is not null)
            {
                // Roles are fetched for the target even when target == acting identity: read-only
                // queries about oneself previously got no role context and hallucinated holdings.
                if (target.Id != identityId)
                    lines.Add($"Identity {target.Id} '{target.Name}' kind={target.Kind} dept={target.Department} status={target.Status} manager={target.ManagerId ?? "-"}");
                var roles = await GetAsync<RoleListDto>("identity", $"/identities/{target.Id}/roles", cancellationToken).ConfigureAwait(false);
                if (roles is not null && roles.BusinessRoles.Count > 0)
                    lines.Add($"Business Roles for {target.Id}: " + string.Join("; ", roles.BusinessRoles.Select(r => $"{r.Id} '{r.Name}' entitlements=[{string.Join(",", r.EntitlementIds)}]")));
            }

            var lower = text.ToLowerInvariant();
            foreach (var kw in new[] { "payroll", "warehouse", "journal", "personnel", "sudo", "reader", "approver", "administrator", "payment" })
            {
                if (!lower.Contains(kw, StringComparison.Ordinal)) continue;
                var hits = await GetAsync<List<EntitlementDto>>("entitlementcatalog", $"/entitlements?q={Uri.EscapeDataString(kw)}", cancellationToken).ConfigureAwait(false);
                if (hits is not null)
                    foreach (var e in hits.Take(2))
                        lines.Add($"Entitlement {e.Id} '{e.Name}' app={e.ApplicationId} - {e.Description}");
            }

            var entIds = Regex.Matches(text, @"ent-[a-z0-9-]+").Select(m => m.Value).Distinct().ToList();
            if (entIds.Count > 0 && target is not null)
            {
                var verdict = await EvaluatePolicyAsync(target.Id, entIds, cancellationToken).ConfigureAwait(false);
                if (verdict is not null)
                    lines.Add($"Policy evaluation for {target.Id} on [{string.Join(",", entIds)}]: {(verdict.Blocked ? $"DENY {verdict.Code} {verdict.Reason}" : "allow")}");
            }

            var apps = await GetAsync<List<JsonElement>>("appcatalog", "/applications", cancellationToken).ConfigureAwait(false);
            if (apps is not null && apps.Count > 0)
                lines.Add("Applications: " + string.Join("; ", apps.Take(4).Select(a =>
                    $"{Str(a, "id")}={Str(a, "name")}({Str(a, "systemType")}/{Str(a, "status")})")));
        }
        catch
        {
            // Best-effort enrichment: seeded RAG policies remain the fallback.
        }
        return lines.Count == 0 ? "" : "Live demo-service context:\n" + string.Join("\n", lines);
    }

    public async Task<CriticVerdict?> EvaluatePolicyAsync(string identityId, IReadOnlyList<string> entitlementIds, CancellationToken cancellationToken = default)
    {
        var (ok, body) = await PostJsonAsync("policy", "/policy/evaluate", new { identityId, entitlementIds }, cancellationToken).ConfigureAwait(false);
        if (!ok) return null;
        try
        {
            var root = JsonNode.Parse(body)!;
            var decision = root["decision"]?.GetValue<string>() ?? "";
            if (decision.Equals("allow", StringComparison.OrdinalIgnoreCase)) return CriticVerdict.Pass;
            var reasons = (root["reasons"] as JsonArray)?.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0) ?? [];
            var conflicts = (root["conflicts"] as JsonArray)?.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0) ?? [];
            return new CriticVerdict(true, "POL-DEMO-001", string.Join("; ", reasons.Concat(conflicts)));
        }
        catch { return null; }
    }

    /// <summary>Executes an approved plan against the demo services:
    /// create Access Request → approve in Approval Service → Provisioning execute (→ Connectors).
    /// Returns an evidence detail string, or null on any failure (caller falls back to stub estate).</summary>
    public async Task<string?> ExecuteProvisioningAsync(DraftPlan plan, string approverId, string approverRole, CancellationToken cancellationToken = default)
    {
        try
        {
            var applicationId = "app-payroll";
            if (plan.Entitlements.Count > 0)
            {
                var ent = await GetAsync<EntitlementDto>("entitlementcatalog", $"/entitlements/{Uri.EscapeDataString(plan.Entitlements[0])}", cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(ent?.ApplicationId)) applicationId = ent!.ApplicationId;
            }

            var (rok, rbody) = await PostJsonAsync("accessrequest", "/access-requests", new
            {
                requesterId = plan.IdentityId,
                applicationId,
                entitlementIds = plan.Entitlements,
                businessRoleId = (string?)null,
                justification = plan.Summary,
                privileged = plan.Privileged,
            }, cancellationToken).ConfigureAwait(false);
            if (!rok) return null;
            var requestId = Str(JsonNode.Parse(rbody)!, "id");
            if (string.IsNullOrEmpty(requestId)) return null;

            var pending = await GetAsync<List<JsonElement>>("approval", "/approvals?status=pending", cancellationToken).ConfigureAwait(false);
            var approvalRec = pending?.FirstOrDefault(a => Str(a, "accessRequestId") == requestId);
            string approvalId;
            string requiredRole;
            if (approvalRec is { } found)
            {
                approvalId = Str(found, "id");
                requiredRole = Str(found, "requiredRole");
            }
            else
            {
                requiredRole = plan.Privileged ? "iam-admin" : "manager";
                var (aok, abody) = await PostJsonAsync("approval", "/approvals", new { accessRequestId = requestId, requiredRole }, cancellationToken).ConfigureAwait(false);
                if (!aok) return null;
                approvalId = Str(JsonNode.Parse(abody)!, "id");
            }
            if (string.IsNullOrEmpty(approvalId)) return null;

            var (a2ok, abody2) = await PostJsonAsync("approval", $"/approvals/{approvalId}/approve",
                new { approverId, approverRole = requiredRole }, cancellationToken).ConfigureAwait(false);
            if (!a2ok) return null;
            var token = Str(JsonNode.Parse(abody2)!, "approvalToken");
            if (string.IsNullOrEmpty(token)) return null;

            var (pok, pbody) = await PostJsonAsync("provisioning", "/provisioning/execute",
                new { accessRequestId = requestId, approvalToken = token, mode = "grant" }, cancellationToken).ConfigureAwait(false);
            if (!pok) return null;
            var jobId = Str(JsonNode.Parse(pbody)!, "id");
            return $"demoAccessRequest={requestId}; demoApproval={approvalId}; provisioningJob={jobId}; entitlements={string.Join(",", plan.Entitlements)}";
        }
        catch { return null; }
    }

    public async Task<string?> ResolveIdentityIdAsync(string text, string fallbackId, CancellationToken cancellationToken = default)
    {
        var identities = await GetAsync<List<IdentityDto>>("identity", "/identities", cancellationToken).ConfigureAwait(false);
        if (identities is null) return fallbackId;
        var tokens = Regex.Matches(text.ToLowerInvariant(), @"[a-z]{3,}").Select(m => m.Value).ToHashSet();
        var match = identities.FirstOrDefault(i => tokens.Contains(i.Name.Split(' ', '.', StringSplitOptions.RemoveEmptyEntries)[0].ToLowerInvariant()));
        return match?.Id ?? fallbackId;
    }

    public async Task<string?> DeprovisionIdentityAsync(string identityId, CancellationToken cancellationToken = default)
    {
        try
        {
            var (dok, _) = await PostJsonAsync("identity", $"/identities/{identityId}/disable", new { }, cancellationToken).ConfigureAwait(false);
            if (!dok) return null;
            var accountsDisabled = 0;
            var grantsRevoked = 0;
            foreach (var type in new[] { "AD", "Entra ID", "LDAP", "SQL", "Linux", "REST" })
            {
                var accounts = await GetAsync<List<ConnectorAccountDto>>("connectors", $"/connectors/{Uri.EscapeDataString(type)}/accounts", cancellationToken).ConfigureAwait(false) ?? [];
                var mine = accounts.Where(a => a.IdentityId == identityId).ToList();
                var grants = await GetAsync<List<GrantDto>>("connectors", $"/connectors/{Uri.EscapeDataString(type)}/grants", cancellationToken).ConfigureAwait(false) ?? [];
                foreach (var acct in mine)
                {
                    foreach (var grant in grants.Where(g => g.ConnectorAccountId == acct.Id && g.Status == "active"))
                    {
                        var (rok, _) = await PostJsonAsync("connectors", $"/connectors/{Uri.EscapeDataString(type)}/revoke",
                            new { accountId = acct.Id, entitlementId = grant.EntitlementId }, cancellationToken).ConfigureAwait(false);
                        if (rok) grantsRevoked++;
                    }
                    var (aok, _) = await PostJsonAsync("connectors", $"/connectors/{Uri.EscapeDataString(type)}/accounts/{acct.Id}/disable", new { }, cancellationToken).ConfigureAwait(false);
                    if (aok) accountsDisabled++;
                }
            }
            return $"identity={identityId} disabled in Identity Service; connectorAccountsDisabled={accountsDisabled}; grantsRevoked={grantsRevoked}";
        }
        catch { return null; }
    }

    private async Task<T?> GetAsync<T>(string service, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var resp = await Http.GetAsync($"{Base(service)}{path}", cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return default;
            return await resp.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false);
        }
        catch { return default; }
    }

    private async Task<(bool Ok, string Body)> PostJsonAsync(string service, string path, object body, CancellationToken cancellationToken)
    {
        try
        {
            using var resp = await Http.PostAsJsonAsync($"{Base(service)}{path}", body, Json, cancellationToken).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return (resp.IsSuccessStatusCode, text);
        }
        catch { return (false, ""); }
    }

    private sealed record RoleListDto(IReadOnlyList<RoleDto> BusinessRoles);

    private static string Str(JsonNode node, string property) =>
        node[property]?.GetValue<string>() ?? "";
    private static string Str(JsonElement el, string property) =>
        el.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
}
