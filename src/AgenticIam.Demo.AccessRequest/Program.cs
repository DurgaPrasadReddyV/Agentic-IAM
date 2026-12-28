using System.Net.Http.Json;
using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "accessrequest");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();
var http = new HttpClient();
var counter = 4;

DemoWeb.MapDemoState(app, () => new { accessRequests = seed.AccessRequests });

app.MapGet("/access-requests", () => Results.Ok(seed.AccessRequests));
app.MapGet("/access-requests/{id}", (string id) =>
{
    var found = seed.AccessRequests.FirstOrDefault(r => r.Id == id);
    return found is null ? Results.NotFound(new { error = $"Access Request '{id}' not found" }) : Results.Ok(found);
});
app.MapPost("/access-requests", async (CreateRequest body) =>
{
    AccessRequestRec created;
    lock (gate)
    {
        created = new AccessRequestRec(
            $"req-{counter++:000}",
            body.RequesterId, body.ApplicationId ?? "app-finance-wh",
            body.EntitlementIds ?? [], body.BusinessRoleId,
            body.Justification ?? "", body.Privileged, "submitted");
        seed.AccessRequests.Add(created);
    }
    try
    {
        await http.PostAsJsonAsync($"http://localhost:{DemoPorts.Approval}/approvals",
            new { accessRequestId = created.Id, requiredRole = body.Privileged ? "iam-admin" : "manager" });
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[accessrequest] approval auto-create failed for {created.Id}: {ex.Message}");
    }
    return Results.Created($"/access-requests/{created.Id}", created);
});
app.MapPost("/access-requests/{id}/cancel", (string id) => SetStatus(id, "cancelled"));
// Internal: called by the Approval Service on approve/reject (not exposed as a chat tool).
app.MapPost("/access-requests/{id}/status", (string id, StatusBody body) => SetStatus(id, body.Status));

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.AccessRequest)}");

IResult SetStatus(string id, string status)
{
    lock (gate)
    {
        var idx = seed.AccessRequests.FindIndex(r => r.Id == id);
        if (idx < 0) return Results.NotFound(new { error = $"Access Request '{id}' not found" });
        seed.AccessRequests[idx] = seed.AccessRequests[idx] with { Status = status };
        return Results.Ok(seed.AccessRequests[idx]);
    }
}

public sealed record CreateRequest(string RequesterId, string? ApplicationId, List<string>? EntitlementIds, string? BusinessRoleId, string? Justification, bool Privileged);
public sealed record StatusBody(string Status);
