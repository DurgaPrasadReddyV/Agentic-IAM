using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "pam");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();
var counter = 3;

DemoWeb.MapDemoState(app, () => new { pamAccounts = seed.PamAccounts, pamSessions = seed.PamSessions });

app.MapGet("/pam/accounts", () => Results.Ok(seed.PamAccounts));
app.MapGet("/pam/sessions", () => Results.Ok(seed.PamSessions));
app.MapPost("/pam/sessions", (CreateSession body) =>
{
    lock (gate)
    {
        var created = new PamSessionRec($"sess-{counter++:000}", body.AccountId, body.IdentityId, "jit", body.TtlMinutes ?? 60, "active");
        seed.PamSessions.Add(created);
        return Results.Created($"/pam/sessions/{created.Id}", created);
    }
});
app.MapPost("/pam/sessions/{id}/expire", (string id) =>
{
    lock (gate)
    {
        var idx = seed.PamSessions.FindIndex(s => s.Id == id);
        if (idx < 0) return Results.NotFound(new { error = $"Session '{id}' not found" });
        seed.PamSessions[idx] = seed.PamSessions[idx] with { Status = "expired" };
        return Results.Ok(seed.PamSessions[idx]);
    }
});
app.MapPost("/pam/break-glass", (CreateSession body) =>
{
    lock (gate)
    {
        var created = new PamSessionRec($"sess-{counter++:000}", body.AccountId, body.IdentityId, "break-glass", body.TtlMinutes ?? 30, "active");
        seed.PamSessions.Add(created);
        return Results.Created($"/pam/sessions/{created.Id}", created);
    }
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Pam)}");

public sealed record CreateSession(string AccountId, string IdentityId, int? TtlMinutes);
