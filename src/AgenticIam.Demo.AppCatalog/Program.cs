using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "appcatalog");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();

DemoWeb.MapDemoState(app, () => new { applications = seed.Applications });

app.MapGet("/applications", () => Results.Ok(seed.Applications));
app.MapGet("/applications/{id}", (string id) =>
{
    var found = seed.Applications.FirstOrDefault(a => a.Id == id);
    return found is null ? Results.NotFound(new { error = $"Application '{id}' not found" }) : Results.Ok(found);
});
app.MapPost("/applications", (CreateApplication body) =>
{
    lock (gate)
    {
        if (seed.Applications.Any(a => a.Id == body.Id))
            return Results.Conflict(new { error = $"Application '{body.Id}' already exists" });
        var created = new ApplicationRec(body.Id, body.Name, body.RiskTier ?? "medium", body.OwnerIdentityId, body.SystemType ?? "REST", "active");
        seed.Applications.Add(created);
        return Results.Created($"/applications/{created.Id}", created);
    }
});
app.MapPost("/applications/{id}/retire", (string id) =>
{
    lock (gate)
    {
        var idx = seed.Applications.FindIndex(a => a.Id == id);
        if (idx < 0) return Results.NotFound(new { error = $"Application '{id}' not found" });
        seed.Applications[idx] = seed.Applications[idx] with { Status = "retired" };
        return Results.Ok(seed.Applications[idx]);
    }
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.AppCatalog)}");

public sealed record CreateApplication(string Id, string Name, string? RiskTier, string OwnerIdentityId, string? SystemType);
