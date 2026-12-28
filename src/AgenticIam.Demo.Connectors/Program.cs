using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "connectors");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();
var grantCounter = 100;
var accountCounter = 100;

DemoWeb.MapDemoState(app, () => new
{
    connectorAccounts = seed.ConnectorAccounts,
    grants = seed.Grants,
    mockHrEvents = seed.MockHrEvents,
    mockAppLifecycleEvents = seed.MockAppLifecycleEvents,
    mockVaultCredentials = seed.MockVaultCredentials,
});

app.MapGet("/connectors", () => Results.Ok(seed.ConnectorAccounts
    .GroupBy(a => a.ConnectorType)
    .Select(g => new { connectorType = g.Key, accountCount = g.Count(), healthy = true, syncLagging = g.Any(a => a.SyncLagging) })
    .ToList()));
app.MapGet("/connectors/{type}/accounts", (string type) =>
    Results.Ok(seed.ConnectorAccounts.Where(a => a.ConnectorType == type).ToList()));
app.MapGet("/connectors/{type}/grants", (string type) =>
    Results.Ok(seed.Grants.Where(g => g.ConnectorType == type).ToList()));

app.MapPost("/connectors/{type}/accounts", (string type, CreateAccount body) =>
{
    lock (gate)
    {
        var created = new ConnectorAccountRec($"conn-{accountCounter++}", type, body.NaturalId, body.Kind ?? "user", body.IdentityId, "active", false);
        seed.ConnectorAccounts.Add(created);
        return Results.Created($"/connectors/{type}/accounts/{created.Id}", created);
    }
});
app.MapPost("/connectors/{type}/accounts/{accountId}/disable", (string type, string accountId) =>
{
    lock (gate)
    {
        var idx = seed.ConnectorAccounts.FindIndex(a => a.Id == accountId && a.ConnectorType == type);
        if (idx < 0) return Results.NotFound(new { error = $"Account '{accountId}' not found in {type}" });
        seed.ConnectorAccounts[idx] = seed.ConnectorAccounts[idx] with { Status = "disabled" };
        return Results.Ok(seed.ConnectorAccounts[idx]);
    }
});
app.MapPost("/connectors/{type}/assign", (string type, GrantBody body) =>
{
    lock (gate)
    {
        if (seed.Grants.Any(g => g.ConnectorType == type && g.ConnectorAccountId == body.AccountId && g.EntitlementId == body.EntitlementId && g.Status == "active"))
            return Results.Ok(new { note = "already granted (idempotent no-op)" });
        var grant = new GrantRec($"gr-{grantCounter++}", type, body.AccountId, body.EntitlementId, "active");
        seed.Grants.Add(grant);
        return Results.Created($"/connectors/{type}/grants/{grant.Id}", grant);
    }
});
app.MapPost("/connectors/{type}/revoke", (string type, GrantBody body) =>
{
    lock (gate)
    {
        var idx = seed.Grants.FindIndex(g => g.ConnectorType == type && g.ConnectorAccountId == body.AccountId && g.EntitlementId == body.EntitlementId && g.Status == "active");
        if (idx < 0) return Results.NotFound(new { error = "No active grant to revoke" });
        seed.Grants[idx] = seed.Grants[idx] with { Status = "revoked" };
        return Results.Ok(seed.Grants[idx]);
    }
});

app.MapGet("/mock-hr/events", () => Results.Ok(seed.MockHrEvents));
app.MapGet("/mock-app-lifecycle/events", () => Results.Ok(seed.MockAppLifecycleEvents));
app.MapGet("/mock-vault/credentials", () => Results.Ok(seed.MockVaultCredentials));

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Connectors)}");

public sealed record CreateAccount(string NaturalId, string? Kind, string? IdentityId);
public sealed record GrantBody(string AccountId, string EntitlementId);
