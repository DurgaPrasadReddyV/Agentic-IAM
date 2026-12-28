using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "machineidentity");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();
var linkCounter = 100;
var rotationPlans = new List<object>();

DemoWeb.MapDemoState(app, () => new { nonHumanIdentities = seed.Nhis, ownerLinks = seed.OwnerLinks, rotationPlans });

app.MapGet("/non-human-identities", () => Results.Ok(seed.Nhis.Select(WithDays).ToList()));
app.MapGet("/non-human-identities/orphan-risk", () =>
{
    var vacant = seed.OwnerLinks.Where(l => l.IdentityId is null || l.Status == "vacant").Select(l => l.NhiId).ToHashSet();
    return Results.Ok(seed.Nhis.Where(n => vacant.Contains(n.Id)).Select(WithDays).ToList());
});
app.MapGet("/non-human-identities/{id}", (string id) =>
{
    var found = seed.Nhis.FirstOrDefault(n => n.Id == id);
    return found is null ? Results.NotFound(new { error = $"Non-Human Identity '{id}' not found" }) : Results.Ok(WithDays(found));
});
app.MapGet("/owner-links", () => Results.Ok(seed.OwnerLinks));
app.MapPost("/owner-links", (CreateLink body) =>
{
    lock (gate)
    {
        var existingIdx = seed.OwnerLinks.FindIndex(l => l.NhiId == body.NhiId && l.IdentityId is null);
        OwnerLinkRec link;
        if (existingIdx >= 0)
        {
            link = seed.OwnerLinks[existingIdx] with { IdentityId = body.IdentityId, Status = "active" };
            seed.OwnerLinks[existingIdx] = link;
        }
        else
        {
            link = new OwnerLinkRec($"link-{linkCounter++}", body.NhiId, body.IdentityId, "active");
            seed.OwnerLinks.Add(link);
        }
        return Results.Created($"/owner-links/{link.Id}", link);
    }
});
app.MapPost("/non-human-identities/{id}/rotation-plans", (string id, RotationBody body) =>
{
    lock (gate)
    {
        var nhi = seed.Nhis.FirstOrDefault(n => n.Id == id);
        if (nhi is null) return Results.NotFound(new { error = $"Non-Human Identity '{id}' not found" });
        var plan = new
        {
            id = $"rot-{rotationPlans.Count + 1:000}",
            nhiId = id,
            credentialName = body.CredentialName,
            note = string.IsNullOrWhiteSpace(body.Note) ? "draft rotation plan (demo — no credential is actually rotated)" : body.Note,
            status = "draft",
        };
        rotationPlans.Add(plan);
        return Results.Created($"/non-human-identities/{id}/rotation-plans", plan);
    }
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.MachineIdentity)}");

object WithDays(NhiRec nhi) => new
{
    nhi.Id,
    nhi.ApplicationId,
    nhi.Name,
    credentials = nhi.Credentials.Select(c => new
    {
        c.Kind,
        c.Name,
        c.ExpiresAtUtc,
        daysUntilExpiry = (int)(c.ExpiresAtUtc - DemoWeb.DemoNow).TotalDays,
    }).ToList(),
};

public sealed record CreateLink(string NhiId, string IdentityId);
public sealed record RotationBody(string? CredentialName, string? Note);
