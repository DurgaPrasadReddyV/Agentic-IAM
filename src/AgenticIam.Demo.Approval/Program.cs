using System.Net.Http.Json;
using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "approval");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();
var http = new HttpClient();
var apprCounter = 100;

DemoWeb.MapDemoState(app, () => new { approvals = seed.Approvals });

app.MapGet("/approvals", (string? status) =>
{
    IEnumerable<ApprovalRec> q = seed.Approvals;
    if (!string.IsNullOrWhiteSpace(status)) q = q.Where(a => a.Status == status);
    return Results.Ok(q.ToList());
});
app.MapGet("/approvals/{id}", (string id) =>
{
    var found = seed.Approvals.FirstOrDefault(a => a.Id == id);
    return found is null ? Results.NotFound(new { error = $"Approval '{id}' not found" }) : Results.Ok(found);
});
app.MapPost("/approvals", (CreateApproval body) =>
{
    lock (gate)
    {
        var created = new ApprovalRec($"appr-{apprCounter++:000}", body.AccessRequestId, body.RequiredRole,
            "pending", null, null, null, DemoWeb.DemoNow.AddHours(4), "auto-created on access request creation");
        seed.Approvals.Add(created);
        return Results.Created($"/approvals/{created.Id}", created);
    }
});
app.MapPost("/approvals/{id}/approve", async (string id, DecideBody body) =>
{
    ApprovalRec decided;
    lock (gate)
    {
        var idx = seed.Approvals.FindIndex(a => a.Id == id);
        if (idx < 0) return Results.NotFound(new { error = $"Approval '{id}' not found" });
        var rec = seed.Approvals[idx];
        if (rec.Status != "pending") return Results.Conflict(new { error = $"Approval '{id}' is already {rec.Status} (single-use)" });
        if (rec.ExpiresAtUtc < DemoWeb.DemoNow) return Results.Json(new { error = "Approval expired" }, statusCode: 410);
        if (!string.Equals(body.ApproverRole, rec.RequiredRole, StringComparison.OrdinalIgnoreCase))
            return Results.Json(new { error = $"Approver role '{body.ApproverRole}' does not match required role '{rec.RequiredRole}'" }, statusCode: 403);
        decided = rec with
        {
            Status = "approved",
            ApproverId = body.ApproverId,
            ApproverRole = body.ApproverRole,
            ApprovalToken = $"tok-{rec.AccessRequestId}-{rec.Id}",
        };
        seed.Approvals[idx] = decided;
    }
    await SetRequestStatus(decided.AccessRequestId, "approved");
    return Results.Ok(decided);
});
app.MapPost("/approvals/{id}/reject", async (string id, DecideBody body) =>
{
    ApprovalRec decided;
    lock (gate)
    {
        var idx = seed.Approvals.FindIndex(a => a.Id == id);
        if (idx < 0) return Results.NotFound(new { error = $"Approval '{id}' not found" });
        var rec = seed.Approvals[idx];
        if (rec.Status != "pending") return Results.Conflict(new { error = $"Approval '{id}' is already {rec.Status}" });
        decided = rec with { Status = "rejected", ApproverId = body.ApproverId, ApproverRole = body.ApproverRole, Reason = body.Reason };
        seed.Approvals[idx] = decided;
    }
    await SetRequestStatus(decided.AccessRequestId, "rejected");
    return Results.Ok(decided);
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Approval)}");

async Task SetRequestStatus(string requestId, string status)
{
    try
    {
        await http.PostAsJsonAsync($"http://localhost:{DemoPorts.AccessRequest}/access-requests/{requestId}/status", new { status });
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[approval] cross-service status update failed for {requestId}: {ex.Message}");
    }
}

public sealed record DecideBody(string ApproverId, string ApproverRole, string? Reason);
public sealed record CreateApproval(string AccessRequestId, string RequiredRole);
