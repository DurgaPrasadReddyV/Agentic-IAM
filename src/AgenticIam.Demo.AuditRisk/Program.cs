using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "auditrisk");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();

DemoWeb.MapDemoState(app, () => new { auditEvents = seed.AuditEvents, risks = seed.Risks });

app.MapPost("/audit/events", (HttpContext ctx, AppendBody body) =>
{
    lock (gate)
    {
        var prev = seed.AuditEvents.Count - 1;
        var ev = SeedCast.MakeAudit(prev + 1, DemoWeb.DemoNow, body.ActorId ?? DemoWeb.Caller(ctx), body.Action, body.Target, body.Details ?? "", seed.AuditEvents[prev].Hash);
        seed.AuditEvents.Add(ev);
        return Results.Created($"/audit/events/{ev.Seq}", ev);
    }
});
app.MapGet("/audit/events", (int? tail) =>
{
    IEnumerable<AuditEventRec> q = seed.AuditEvents;
    if (tail is { } n && n > 0) q = q.TakeLast(n);
    return Results.Ok(q.ToList());
});
app.MapGet("/audit/verify", () =>
{
    lock (gate)
    {
        for (var i = 0; i < seed.AuditEvents.Count; i++)
        {
            var ev = seed.AuditEvents[i];
            var recomputed = SeedCast.MakeAudit(ev.Seq, ev.AtUtc, ev.ActorId, ev.Action, ev.Target, ev.Details, ev.PrevHash);
            if (recomputed.Hash != ev.Hash || recomputed.PrevHash != (i == 0 ? "GENESIS" : seed.AuditEvents[i - 1].Hash))
                return Results.Ok(new { intact = false, brokenAtSeq = ev.Seq, eventCount = seed.AuditEvents.Count });
        }
        return Results.Ok(new { intact = true, eventCount = seed.AuditEvents.Count });
    }
});
app.MapGet("/risk/high-risk", () => Results.Ok(seed.Risks.Where(r => r.Score >= 70).ToList()));
app.MapGet("/risk/{identityId}", (string identityId) =>
{
    var found = seed.Risks.FirstOrDefault(r => r.IdentityId == identityId);
    return found is null
        ? Results.Ok(new { identityId, score = 0, signals = new[] { "no seeded risk signals" } })
        : Results.Ok(found);
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.AuditRisk)}");

public sealed record AppendBody(string? ActorId, string Action, string Target, string? Details);
