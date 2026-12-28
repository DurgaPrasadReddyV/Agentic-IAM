using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "lifecycle");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();

DemoWeb.MapDemoState(app, () => new { lifecycleEvents = seed.LifecycleEvents });

app.MapGet("/lifecycle-events", () => Results.Ok(seed.LifecycleEvents));
app.MapGet("/lifecycle-events/{id}", (string id) =>
{
    var found = seed.LifecycleEvents.FirstOrDefault(e => e.Id == id);
    return found is null ? Results.NotFound(new { error = $"Lifecycle event '{id}' not found" }) : Results.Ok(found);
});
app.MapPost("/lifecycle-events/{id}/process", (string id) =>
{
    lock (gate)
    {
        var idx = seed.LifecycleEvents.FindIndex(e => e.Id == id);
        if (idx < 0) return Results.NotFound(new { error = $"Lifecycle event '{id}' not found" });
        var ev = seed.LifecycleEvents[idx];
        if (ev.Status == "processed")
            return Results.Ok(new { ev, note = "already processed (idempotent demo)" });
        seed.LifecycleEvents[idx] = ev with { Status = "processed" };
        return Results.Ok(new
        {
            processed = seed.LifecycleEvents[idx],
            note = "Expected changes only — the chat agent sequences Identity/Provisioning/Connector calls to realise them.",
        });
    }
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Lifecycle)}");
