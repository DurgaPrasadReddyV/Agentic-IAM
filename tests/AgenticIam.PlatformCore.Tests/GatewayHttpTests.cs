using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgenticIam.PlatformCore.Tests;

public class GatewayHttpTests : IClassFixture<GatewayHttpTests.PlatformFactory>
{
    public sealed class PlatformFactory : WebApplicationFactory<Program>
    {
        public string CheckpointDirectory { get; } = Path.Combine(
            Path.GetTempPath(), "agentic-iam-http-" + Guid.NewGuid().ToString("N")[..8]);

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Platform:CheckpointDirectory"] = CheckpointDirectory,
            }));
    }

    private readonly PlatformFactory _factory;
    public GatewayHttpTests(PlatformFactory factory) => _factory = factory;

    private HttpClient Client(string? userId)
    {
        var client = _factory.CreateClient();
        if (userId is not null) client.DefaultRequestHeaders.Add("X-User-Id", userId);
        return client;
    }

    [Fact]
    public async Task Healthz_reports_ok()
    {
        var response = await Client(null).GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Missing_caller_identity_is_unauthorized()
    {
        var response = await Client(null).PostAsJsonAsync("/api/journeys", new
        {
            eventType = "hr.joiner", text = "new hire", identityId = "jane.doe",
            entitlements = new[] { "payroll.read" }, privileged = false, sodConflict = false,
        });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Journey_lifecycle_over_http_pause_approve_complete()
    {
        var client = Client("requester-1");
        var create = await client.PostAsJsonAsync("/api/journeys", new
        {
            eventType = "hr.joiner", text = "new hire needs payroll access", identityId = "jane.doe",
            entitlements = new[] { "payroll.read" }, privileged = false, sodConflict = false,
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        using var doc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal("AwaitingApproval", root.GetProperty("status").GetString());
        var journeyId = root.GetProperty("journeyId").GetString()!;
        Assert.Equal("manager", root.GetProperty("requiredApproverRole").GetString());

        // Wrong role -> 409. Approver must be distinct from the caller (requester-1):
        // self-approval is rejected by segregation of duties (APR-06).
        var wrongRole = await client.PostAsJsonAsync($"/api/journeys/{journeyId}/approvals", new { approverRole = "iam-admin", approverUserId = "iam-admin-1" });
        Assert.Equal(HttpStatusCode.Conflict, wrongRole.StatusCode);

        var approve = await client.PostAsJsonAsync($"/api/journeys/{journeyId}/approvals", new { approverRole = "manager", approverUserId = "manager-1" });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        using var approved = JsonDocument.Parse(await approve.Content.ReadAsStringAsync());
        Assert.Equal("Completed", approved.RootElement.GetProperty("status").GetString());
        Assert.Contains("payroll.read", approved.RootElement.GetProperty("provisionedEntitlements").EnumerateArray().Select(e => e.GetString()));

        var fetched = await client.GetAsync($"/api/journeys/{journeyId}");
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
    }

    [Fact]
    public async Task Unroutable_journey_returns_422()
    {
        var response = await Client("requester-2").PostAsJsonAsync("/api/journeys", new
        {
            eventType = "mystery.event", text = "hello there", identityId = "jane.doe",
            entitlements = Array.Empty<string>(), privileged = false, sodConflict = false,
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    public sealed class QuotaFactory : WebApplicationFactory<Program>
    {
        public string CheckpointDirectory { get; } = Path.Combine(
            Path.GetTempPath(), "agentic-iam-quota-" + Guid.NewGuid().ToString("N")[..8]);

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Platform:CheckpointDirectory"] = CheckpointDirectory,
                ["Platform:RateLimitRequestsPerMinute"] = "2",
            }));
    }

    [Fact]
    public async Task Request_quota_returns_429_after_limit()
    {
        await using var factory = new QuotaFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-User-Id", "quota-user");
        var body = new
        {
            eventType = "hr.leaver", text = "employee terminated", identityId = "gone.user",
            entitlements = Array.Empty<string>(), privileged = false, sodConflict = false,
        };
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/journeys", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/journeys", body)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/journeys", body)).StatusCode);
    }
}
