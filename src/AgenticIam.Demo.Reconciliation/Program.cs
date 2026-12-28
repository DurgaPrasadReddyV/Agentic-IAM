using System.Net.Http.Json;
using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
var app = DemoWeb.DemoApp(builder, "reconciliation");
app.MapDefaultEndpoints();
var seed = SeedCast.Create();
var gate = new Lock();
var http = new HttpClient();
var findings = new List<object>();
var runs = new List<object>();
var runCounter = 1;

DemoWeb.MapDemoState(app, () => new { findings, runs });

app.MapGet("/reconciliation/findings", () => Results.Ok(findings));
app.MapGet("/reconciliation/runs", () => Results.Ok(runs));

app.MapPost("/reconciliation/runs", async () =>
{
    var accounts = await http.GetFromJsonAsync<List<ConnectorAccountRec>>(
        $"http://localhost:{DemoPorts.Connectors}/connectors/AD/accounts") ?? [];
    // Pull every connector's accounts+grants by walking the connector list.
    var types = await http.GetFromJsonAsync<List<ConnectorSummary>>($"http://localhost:{DemoPorts.Connectors}/connectors") ?? [];
    var allAccounts = new List<ConnectorAccountRec>(accounts);
    var allGrants = new List<GrantRec>();
    foreach (var t in types)
    {
        var accts = await http.GetFromJsonAsync<List<ConnectorAccountRec>>($"http://localhost:{DemoPorts.Connectors}/connectors/{t.ConnectorType}/accounts") ?? [];
        if (t.ConnectorType != "AD") allAccounts.AddRange(accts);
        var grants = await http.GetFromJsonAsync<List<GrantRec>>($"http://localhost:{DemoPorts.Connectors}/connectors/{t.ConnectorType}/grants") ?? [];
        allGrants.AddRange(grants.Where(g => g.Status == "active"));
    }

    var fresh = new List<object>();
    foreach (var acct in allAccounts.Where(a => a.Status == "active" && a.IdentityId == "id-frank"))
        fresh.Add(new { kind = "orphan-account", detail = $"{acct.ConnectorType} account {acct.NaturalId} ({acct.Id}) still active for departed identity id-frank" });

    foreach (var expected in seed.ExpectedGrants)
    {
        var satisfied = allGrants.Any(g => g.ConnectorType == expected.ConnectorType && g.EntitlementId == expected.EntitlementId
            && allAccounts.Any(a => a.Id == g.ConnectorAccountId && a.IdentityId == expected.IdentityId));
        if (!satisfied)
            fresh.Add(new { kind = "missing-grant", detail = $"expected {expected.ConnectorType} grant {expected.EntitlementId} for {expected.IdentityId} is absent" });
    }
    foreach (var grant in allGrants)
    {
        var owner = allAccounts.FirstOrDefault(a => a.Id == grant.ConnectorAccountId);
        var expected = owner?.IdentityId is not null && seed.ExpectedGrants.Any(e =>
            e.IdentityId == owner.IdentityId && e.ConnectorType == grant.ConnectorType && e.EntitlementId == grant.EntitlementId);
        if (!expected)
            fresh.Add(new { kind = "extra-grant", detail = $"{grant.ConnectorType} grant {grant.EntitlementId} on {grant.ConnectorAccountId} is not expected" });
    }

    object run;
    lock (gate)
    {
        findings.Clear();
        findings.AddRange(fresh);
        run = new { id = $"run-{runCounter++:000}", atUtc = DemoWeb.DemoNow, findingCount = fresh.Count };
        runs.Add(run);
    }
    return Results.Created("/reconciliation/runs", new { run, findings = fresh });
});

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Reconciliation)}");

public sealed record ConnectorSummary(string ConnectorType, int AccountCount, bool Healthy, bool SyncLagging);
