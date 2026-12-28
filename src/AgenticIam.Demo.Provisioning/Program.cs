using System.Net.Http.Json;
using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "provisioning");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();
var http = new HttpClient();
var jobs = new List<JobRec>();
var jobCounter = 1;

DemoWeb.MapDemoState(app, () => new { jobs });

app.MapGet("/provisioning/jobs", () => Results.Ok(jobs));
app.MapGet("/provisioning/jobs/{jobId}", (string jobId) =>
{
    var found = jobs.FirstOrDefault(j => j.Id == jobId);
    return found is null ? Results.NotFound(new { error = $"Job '{jobId}' not found" }) : Results.Ok(found);
});

app.MapPost("/provisioning/execute", async (ExecuteBody body) =>
{
    var mode = string.IsNullOrWhiteSpace(body.Mode) ? "grant" : body.Mode;
    lock (gate)
    {
        var existing = jobs.FirstOrDefault(j => j.AccessRequestId == body.AccessRequestId && j.ApprovalToken == body.ApprovalToken && j.Mode == mode);
        if (existing is not null) return Results.Ok(existing);
    }

    // Validate the approval token against the Approval Service; read the request from its owning service.
    AccessRequestRec? requestRec = null;
    try
    {
        requestRec = await http.GetFromJsonAsync<AccessRequestRec>($"http://localhost:{DemoPorts.AccessRequest}/access-requests/{body.AccessRequestId}");
    }
    catch { requestRec = seed.AccessRequests.FirstOrDefault(r => r.Id == body.AccessRequestId); }
    if (requestRec is null) return Results.NotFound(new { error = $"Access Request '{body.AccessRequestId}' not found" });
    var approvals = await http.GetFromJsonAsync<List<ApprovalRec>>($"http://localhost:{DemoPorts.Approval}/approvals?status=approved");
    var approval = approvals?.FirstOrDefault(a => a.AccessRequestId == body.AccessRequestId && a.ApprovalToken == body.ApprovalToken);
    if (approval is null)
        return Results.Json(new { error = "No approved approval record matches this accessRequestId + approvalToken" }, statusCode: 403);

    var entitlementIds = new HashSet<string>(requestRec.EntitlementIds);
    if (!string.IsNullOrWhiteSpace(requestRec.BusinessRoleId))
    {
        var role = seed.BusinessRoles.FirstOrDefault(r => r.Id == requestRec.BusinessRoleId);
        if (role is not null) entitlementIds.UnionWith(role.EntitlementIds);
    }

    var results = new List<object>();
    foreach (var entId in entitlementIds)
    {
        var entitlement = seed.Entitlements.FirstOrDefault(e => e.Id == entId);
        var appRec = entitlement is null ? null : seed.Applications.FirstOrDefault(a => a.Id == entitlement.ApplicationId);
        var connectorType = appRec?.SystemType ?? "REST";
        var account = seed.ConnectorAccounts.FirstOrDefault(a => a.ConnectorType == connectorType && a.IdentityId == requestRec.RequesterId && a.Kind == "user")
                      ?? seed.ConnectorAccounts.FirstOrDefault(a => a.ConnectorType == connectorType && a.IdentityId == requestRec.RequesterId);
        if (account is null)
        {
            results.Add(new { entitlementId = entId, status = "failed", detail = $"no {connectorType} connector account for {requestRec.RequesterId}" });
            continue;
        }
        var action = mode == "revoke" ? "revoke" : "assign";
        var resp = await http.PostAsJsonAsync(
            $"http://localhost:{DemoPorts.Connectors}/connectors/{connectorType}/{action}",
            new { accountId = account.Id, entitlementId = entId });
        results.Add(new { entitlementId = entId, connectorType, connectorAccountId = account.Id, action, httpStatus = (int)resp.StatusCode });
    }

    JobRec job;
    lock (gate)
    {
        job = new JobRec($"job-{jobCounter++:000}", body.AccessRequestId, body.ApprovalToken, mode, "executed", results);
        jobs.Add(job);
    }
    return Results.Created($"/provisioning/jobs/{job.Id}", job);
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Provisioning)}");

public sealed record ExecuteBody(string AccessRequestId, string ApprovalToken, string? Mode);
public sealed record JobRec(string Id, string AccessRequestId, string ApprovalToken, string Mode, string Status, IReadOnlyList<object> Results);
