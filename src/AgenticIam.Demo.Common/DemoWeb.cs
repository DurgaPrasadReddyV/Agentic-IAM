using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AgenticIam.Demo.Common;

/// <summary>Fixed demo ports (map Notes) and shared web conventions for every Demo Service.</summary>
public static class DemoPorts
{
    public const int Identity = 5101;
    public const int Lifecycle = 5102;
    public const int AppCatalog = 5103;
    public const int EntitlementCatalog = 5104;
    public const int Policy = 5105;
    public const int AccessRequest = 5106;
    public const int Approval = 5107;
    public const int Provisioning = 5108;
    public const int Connectors = 5109;
    public const int Certification = 5110;
    public const int Reconciliation = 5111;
    public const int AuditRisk = 5112;
    public const int Pam = 5113;
    public const int MachineIdentity = 5114;
    public const int Dashboard = 5199;
}

public static class DemoWeb
{
    /// <summary>Fixed "today" for the demo so seeded expiries behave consistently whenever it is run.</summary>
    public static readonly DateTimeOffset DemoNow = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    public static WebApplicationBuilder DemoBuilder(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        // Demo-only: let the browser dashboard (different port) fetch /state. Localhost only in practice.
        builder.Services.AddCors(options =>
            options.AddPolicy("demo-dashboard", policy =>
                policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
        return builder;
    }

    public static WebApplication DemoApp(WebApplicationBuilder builder, string serviceName)
    {
        var app = builder.Build();
        app.UseCors("demo-dashboard");
        app.Use(async (ctx, next) =>
        {
            await next();
            Console.WriteLine($"[{serviceName}] {ctx.Request.Method} {ctx.Request.Path}{ctx.Request.QueryString} -> {ctx.Response.StatusCode} caller={Caller(ctx)}");
        });
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok", service = serviceName }));
        return app;
    }

    public static void MapDemoState(WebApplication app, Func<object> snapshot) =>
        app.MapGet("/state", () => Results.Json(snapshot()));

    /// <summary>Port to bind: DEMO_PORT env (set by the Aspire AppHost) else the fixed standalone default.</summary>
    public static int PortFromEnv(int defaultPort) =>
        int.TryParse(Environment.GetEnvironmentVariable("DEMO_PORT"), out var port) ? port : defaultPort;

    public static string Caller(HttpContext ctx)
    {
        var header = ctx.Request.Headers["X-User-Id"].FirstOrDefault();
        return string.IsNullOrWhiteSpace(header) ? "anonymous" : header;
    }
}
