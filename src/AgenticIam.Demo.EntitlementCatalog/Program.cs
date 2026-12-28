using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "entitlementcatalog");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();

DemoWeb.MapDemoState(app, () => new { entitlements = seed.Entitlements, businessRoles = seed.BusinessRoles });

app.MapGet("/entitlements", (string? q) =>
{
    IEnumerable<EntitlementRec> query = seed.Entitlements;
    if (!string.IsNullOrWhiteSpace(q))
        query = query.Where(e => $"{e.Name} {e.Description} {e.Id} {e.ApplicationId}".Contains(q, StringComparison.OrdinalIgnoreCase));
    return Results.Ok(query.ToList());
});
app.MapGet("/entitlements/{id}", (string id) =>
{
    var found = seed.Entitlements.FirstOrDefault(e => e.Id == id);
    return found is null ? Results.NotFound(new { error = $"Entitlement '{id}' not found" }) : Results.Ok(found);
});
app.MapGet("/business-roles", () => Results.Ok(seed.BusinessRoles));
app.MapGet("/business-roles/{id}", (string id) =>
{
    var role = seed.BusinessRoles.FirstOrDefault(r => r.Id == id);
    if (role is null) return Results.NotFound(new { error = $"Business Role '{id}' not found" });
    return Results.Ok(new
    {
        role,
        entitlements = seed.Entitlements.Where(e => role.EntitlementIds.Contains(e.Id)).ToList(),
    });
});
app.MapPost("/entitlements", (CreateEntitlement body) =>
{
    lock (gate)
    {
        if (seed.Entitlements.Any(e => e.Id == body.Id))
            return Results.Conflict(new { error = $"Entitlement '{body.Id}' already exists" });
        var created = new EntitlementRec(body.Id, body.ApplicationId, body.Name, body.Description ?? "", body.Sensitivity ?? "low", body.Privileged);
        seed.Entitlements.Add(created);
        return Results.Created($"/entitlements/{created.Id}", created);
    }
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.EntitlementCatalog)}");

public sealed record CreateEntitlement(string Id, string ApplicationId, string Name, string? Description, string? Sensitivity, bool Privileged);
