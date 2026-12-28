using AgenticIam.Demo.Chat.Components;
using AgenticIam.Demo.Common;
using AgenticIam.Demo.ServiceDefaults;

// Agentic IAM demo chat — Blazor Server UI wired into PlatformCore (the ingress/system of record):
// journeys are POSTed to PlatformCore.Host (auth + quotas → intent router → context builder →
// supervisor/specialists via Model Gateway → critics → shell approval → executor → demo services).
// This app holds no model key and executes no tools itself.
var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<SeedCast>(_ => SeedCast.Create());
var platformCoreBase = builder.Configuration["services:platformcore:http:0"] ?? "http://localhost:5150";
builder.Services.AddHttpClient("platformcore", client =>
{
    client.BaseAddress = new Uri(platformCoreBase.TrimEnd('/') + "/");
    // A journey runs several sequential model calls (classifier + specialist + critic) and can
    // legitimately take minutes on free-rate-limited models; the 100s default would cancel it.
    client.Timeout = TimeSpan.FromMinutes(30);
});
var app = DemoWeb.DemoApp(builder, "chat");
app.MapDefaultEndpoints();

DemoWeb.MapDemoState(app, () => new { mode = "blazor-platformcore-client", platformCore = platformCoreBase });

app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run($"http://localhost:{DemoWeb.PortFromEnv(5160)}");
