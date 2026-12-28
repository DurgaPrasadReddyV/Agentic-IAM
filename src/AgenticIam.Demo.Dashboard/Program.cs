using AgenticIam.Demo.Common;
using AgenticIam.Demo.Dashboard.Components;
using AgenticIam.Demo.ServiceDefaults;

var builder = DemoWeb.DemoBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddHttpClient();
var app = DemoWeb.DemoApp(builder, "dashboard");
app.MapDefaultEndpoints();

app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run($"http://localhost:{DemoWeb.PortFromEnv(DemoPorts.Dashboard)}");
