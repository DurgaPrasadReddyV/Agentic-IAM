using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "certification");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();

DemoWeb.MapDemoState(app, () => new { campaigns = seed.Campaigns, items = seed.CertItems });

app.MapGet("/certification-campaigns", () => Results.Ok(seed.Campaigns));
app.MapGet("/certification-campaigns/{id}/items", (string id) =>
    Results.Ok(seed.CertItems.Where(i => i.CampaignId == id).ToList()));
app.MapGet("/certification-items/{id}", (string id) =>
{
    var found = seed.CertItems.FirstOrDefault(i => i.Id == id);
    return found is null ? Results.NotFound(new { error = $"Certification item '{id}' not found" }) : Results.Ok(found);
});
app.MapPost("/certification-items/{id}/decision", (string id, DecideBody body) =>
{
    lock (gate)
    {
        var idx = seed.CertItems.FindIndex(i => i.Id == id);
        if (idx < 0) return Results.NotFound(new { error = $"Certification item '{id}' not found" });
        var newStatus = body.Decision.Equals("revoke", StringComparison.OrdinalIgnoreCase) ? "revoked" : "certified";
        seed.CertItems[idx] = seed.CertItems[idx] with { Status = newStatus };
        return Results.Ok(new { item = seed.CertItems[idx], deciderId = body.DeciderId });
    }
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Certification)}");

public sealed record DecideBody(string DeciderId, string Decision);
