using AgenticIam.Demo.Common;
using Aspire.Hosting;

// Agentic IAM local demo AppHost: launches every Demo Service, the Blazor dashboard, and the
// Blazor web chat, each on its fixed port (DEMO_PORT env, unproxied http endpoint) with
// /health health checks from ServiceDefaults. Chat gets service-discovery references to all
// services and waits for them to be healthy first.
// Run:  aspire run --project src\AgenticIam.Demo.AppHost\AgenticIam.Demo.AppHost.csproj
// OpenRouter settings pass through from the shell environment when set:
//   OPENROUTER_API_KEY, OPENROUTER_MODEL, OPENROUTER_BASE_URL.
// Aspire injects OTEL_EXPORTER_OTLP_ENDPOINT into each resource so logs/traces/metrics
// from ServiceDefaults land in the Aspire dashboard.
var builder = DistributedApplication.CreateBuilder(args);

var identity = builder.AddDotnetProject("identity", @"..\AgenticIam.Demo.Identity\AgenticIam.Demo.Identity.csproj")
    .WithHttpEndpoint(port: DemoPorts.Identity, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Identity.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var lifecycle = builder.AddDotnetProject("lifecycle", @"..\AgenticIam.Demo.Lifecycle\AgenticIam.Demo.Lifecycle.csproj")
    .WithHttpEndpoint(port: DemoPorts.Lifecycle, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Lifecycle.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var appcatalog = builder.AddDotnetProject("appcatalog", @"..\AgenticIam.Demo.AppCatalog\AgenticIam.Demo.AppCatalog.csproj")
    .WithHttpEndpoint(port: DemoPorts.AppCatalog, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.AppCatalog.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var entitlementcatalog = builder.AddDotnetProject("entitlementcatalog", @"..\AgenticIam.Demo.EntitlementCatalog\AgenticIam.Demo.EntitlementCatalog.csproj")
    .WithHttpEndpoint(port: DemoPorts.EntitlementCatalog, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.EntitlementCatalog.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var policy = builder.AddDotnetProject("policy", @"..\AgenticIam.Demo.Policy\AgenticIam.Demo.Policy.csproj")
    .WithHttpEndpoint(port: DemoPorts.Policy, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Policy.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var accessrequest = builder.AddDotnetProject("accessrequest", @"..\AgenticIam.Demo.AccessRequest\AgenticIam.Demo.AccessRequest.csproj")
    .WithHttpEndpoint(port: DemoPorts.AccessRequest, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.AccessRequest.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var approval = builder.AddDotnetProject("approval", @"..\AgenticIam.Demo.Approval\AgenticIam.Demo.Approval.csproj")
    .WithHttpEndpoint(port: DemoPorts.Approval, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Approval.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var provisioning = builder.AddDotnetProject("provisioning", @"..\AgenticIam.Demo.Provisioning\AgenticIam.Demo.Provisioning.csproj")
    .WithHttpEndpoint(port: DemoPorts.Provisioning, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Provisioning.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var connectors = builder.AddDotnetProject("connectors", @"..\AgenticIam.Demo.Connectors\AgenticIam.Demo.Connectors.csproj")
    .WithHttpEndpoint(port: DemoPorts.Connectors, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Connectors.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var certification = builder.AddDotnetProject("certification", @"..\AgenticIam.Demo.Certification\AgenticIam.Demo.Certification.csproj")
    .WithHttpEndpoint(port: DemoPorts.Certification, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Certification.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var reconciliation = builder.AddDotnetProject("reconciliation", @"..\AgenticIam.Demo.Reconciliation\AgenticIam.Demo.Reconciliation.csproj")
    .WithHttpEndpoint(port: DemoPorts.Reconciliation, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Reconciliation.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var auditrisk = builder.AddDotnetProject("auditrisk", @"..\AgenticIam.Demo.AuditRisk\AgenticIam.Demo.AuditRisk.csproj")
    .WithHttpEndpoint(port: DemoPorts.AuditRisk, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.AuditRisk.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var pam = builder.AddDotnetProject("pam", @"..\AgenticIam.Demo.Pam\AgenticIam.Demo.Pam.csproj")
    .WithHttpEndpoint(port: DemoPorts.Pam, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Pam.ToString()).WithHttpHealthCheck("/health", endpointName: "http");
var machineidentity = builder.AddDotnetProject("machineidentity", @"..\AgenticIam.Demo.MachineIdentity\AgenticIam.Demo.MachineIdentity.csproj")
    .WithHttpEndpoint(port: DemoPorts.MachineIdentity, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.MachineIdentity.ToString()).WithHttpHealthCheck("/health", endpointName: "http");

var dashboard = builder.AddDotnetProject("dashboard", @"..\AgenticIam.Demo.Dashboard\AgenticIam.Demo.Dashboard.csproj")
    .WithHttpEndpoint(port: DemoPorts.Dashboard, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", DemoPorts.Dashboard.ToString()).WithHttpHealthCheck("/health", endpointName: "http");

// PlatformCore (ingress -> intent router -> context -> specialists -> critics -> approval -> executor)
// is the system the Blazor chat UI talks to; it holds the OpenRouter key and calls the demo services.
var platformcore = builder.AddDotnetProject("platformcore", @"..\AgenticIam.PlatformCore.Host\AgenticIam.PlatformCore.Host.csproj")
    .WithHttpEndpoint(port: 5150, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", "5150").WithHttpHealthCheck("/health", endpointName: "http")
    .WithReference(identity).WaitFor(identity)
    .WithReference(appcatalog).WaitFor(appcatalog)
    .WithReference(entitlementcatalog).WaitFor(entitlementcatalog)
    .WithReference(policy).WaitFor(policy)
    .WithReference(accessrequest).WaitFor(accessrequest)
    .WithReference(approval).WaitFor(approval)
    .WithReference(provisioning).WaitFor(provisioning)
    .WithReference(connectors).WaitFor(connectors);

var chat = builder.AddDotnetProject("chat", @"..\AgenticIam.Demo.Chat\AgenticIam.Demo.Chat.csproj")
    .WithHttpEndpoint(port: 5160, name: "http", isProxied: false).WithEnvironment("DEMO_PORT", "5160").WithHttpHealthCheck("/health", endpointName: "http")
    .WithReference(platformcore).WaitFor(platformcore);

// Keys may be supplied via this AppHost's appsettings.json (OPENROUTER_* keys) or the launching shell environment.
// The secret goes to PlatformCore's Model Gateway only; chat receives just the model id for display.
string? Setting(string key) => builder.Configuration[key] ?? Environment.GetEnvironmentVariable(key);
foreach (var key in new[] { "OPENROUTER_API_KEY", "OPENROUTER_BASE_URL", "OPENROUTER_MODEL_CHEAP" })
{
    var value = Setting(key);
    if (!string.IsNullOrWhiteSpace(value)) platformcore.WithEnvironment(key, value);
}
foreach (var key in new[] { "OPENROUTER_MODEL" })
{
    var value = Setting(key);
    if (!string.IsNullOrWhiteSpace(value)) { platformcore.WithEnvironment(key, value); chat.WithEnvironment(key, value); }
}

builder.Build().Run();
