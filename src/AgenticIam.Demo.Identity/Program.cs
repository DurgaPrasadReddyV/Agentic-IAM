using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "identity");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();

DemoWeb.MapDemoState(app, () => new { identities = seed.Identities, accounts = seed.Accounts, identityRoles = seed.IdentityRoles });

app.MapGet("/identities", () => Results.Ok(seed.Identities));
app.MapGet("/identities/{id}", (string id) =>
{
    var found = seed.Identities.FirstOrDefault(i => i.Id == id);
    return found is null ? Results.NotFound(new { error = $"Identity '{id}' not found" }) : Results.Ok(found);
});
app.MapGet("/identities/{id}/accounts", (string id) =>
    Results.Ok(seed.Accounts.Where(a => a.IdentityId == id).ToList()));
app.MapGet("/identities/{id}/roles", (string id) =>
{
    var roles = seed.IdentityRoles.Where(r => r.IdentityId == id)
        .Select(r => seed.BusinessRoles.FirstOrDefault(b => b.Id == r.BusinessRoleId))
        .Where(b => b is not null).ToList();
    return Results.Ok(new { identityId = id, businessRoles = roles });
});

app.MapPost("/identities", (CreateIdentity body) =>
{
    lock (gate)
    {
        if (seed.Identities.Any(i => i.Id == body.Id))
            return Results.Conflict(new { error = $"Identity '{body.Id}' already exists" });
        var created = new IdentityRec(body.Id, body.Name, body.Kind ?? "employee", body.Department ?? "Finance",
            body.ManagerId, "active", body.SponsorId, body.EndDate);
        seed.Identities.Add(created);
        return Results.Created($"/identities/{created.Id}", created);
    }
});
app.MapPost("/identities/{id}/disable", (string id) => SetStatus(id, "disabled"));
app.MapPost("/identities/{id}/enable", (string id) => SetStatus(id, "active"));

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Identity)}");

IResult SetStatus(string id, string status)
{
    lock (gate)
    {
        var idx = seed.Identities.FindIndex(i => i.Id == id);
        if (idx < 0) return Results.NotFound(new { error = $"Identity '{id}' not found" });
        seed.Identities[idx] = seed.Identities[idx] with { Status = status };
        return Results.Ok(seed.Identities[idx]);
    }
}

public sealed record CreateIdentity(string Id, string Name, string? Kind, string? Department, string? ManagerId, string? SponsorId, DateTimeOffset? EndDate);
