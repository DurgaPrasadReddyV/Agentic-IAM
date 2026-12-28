using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "policy");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();

DemoWeb.MapDemoState(app, () => new { policyRules = seed.PolicyRules });

app.MapGet("/policy/rules", () => Results.Ok(seed.PolicyRules));

app.MapPost("/policy/evaluate", (EvaluateBody body) =>
{
    var reasons = new List<string>();
    var conflicts = new List<string>();
    var identity = seed.Identities.FirstOrDefault(i => i.Id == body.IdentityId);
    if (identity is null)
    {
        return Results.Ok(new { decision = "deny", reasons = new[] { $"Identity '{body.IdentityId}' not found" }, conflicts, evaluatedEntitlements = Array.Empty<string>() });
    }
    if (identity.Status is "disabled" or "departed")
        reasons.Add("POL-001: identity is disabled/departed");
    if (identity.Kind == "contractor" && identity.EndDate is { } end && end < DemoWeb.DemoNow)
        reasons.Add("POL-002: contractor engagement ended");

    var requested = new HashSet<string>(body.EntitlementIds ?? []);
    if (!string.IsNullOrWhiteSpace(body.BusinessRoleId))
    {
        var role = seed.BusinessRoles.FirstOrDefault(r => r.Id == body.BusinessRoleId);
        if (role is null) reasons.Add($"Business Role '{body.BusinessRoleId}' not found");
        else requested.UnionWith(role.EntitlementIds);
    }
    foreach (var entId in requested)
        if (!seed.Entitlements.Any(e => e.Id == entId))
            reasons.Add($"Entitlement '{entId}' not found in catalog");

    // Held entitlements via the identity's Business Roles.
    var held = new HashSet<string>(
        seed.IdentityRoles.Where(r => r.IdentityId == identity.Id)
            .SelectMany(r => seed.BusinessRoles.Where(b => b.Id == r.BusinessRoleId))
            .SelectMany(b => b.EntitlementIds));

    string[] toxicPair = ["ent-payroll-approve", "ent-journal-post"];
    var combined = new HashSet<string>(requested);
    combined.UnionWith(held);
    if (toxicPair.All(combined.Contains))
    {
        conflicts.Add("POL-003 SoD: ent-payroll-approve + ent-journal-post must never be held together");
        reasons.Add("SoD conflict (see conflicts)");
    }

    return Results.Ok(new
    {
        decision = reasons.Count == 0 ? "allow" : "deny",
        reasons,
        conflicts,
        evaluatedEntitlements = requested.ToList(),
        heldEntitlements = held.ToList(),
    });
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Policy)}");

public sealed record EvaluateBody(string IdentityId, List<string>? EntitlementIds, string? BusinessRoleId);
