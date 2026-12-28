using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AgenticIam.PlatformCore;
using Microsoft.Extensions.AI;

namespace AgenticIam.PlatformCore.Tests;

internal sealed class TestContext : IDisposable
{
    public TestContext()
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), "agentic-iam-tests-" + Guid.NewGuid().ToString("N")[..8]);
        System.IO.Directory.CreateDirectory(RootDirectory);
        Clock = new ManualClock(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
        Stub = new StubChatClient();
        Gateway = ModelGateway.WithStubProviders(Stub, Clock);
        Engine = new JourneyEngine(RootDirectory, Gateway, clock: Clock);
    }

    public string RootDirectory { get; }
    public ManualClock Clock { get; }
    public StubChatClient Stub { get; }
    public ModelGateway Gateway { get; }
    public JourneyEngine Engine { get; }

    public JourneyRequest Request(string text, string identity = "jane.doe", string[]? entitlements = null, bool privileged = false, bool sod = false, string? eventType = null) =>
        new(eventType, text, identity, entitlements ?? ["payroll.read"], privileged, sod, new CallerIdentity("requester-1"));

    public void Dispose()
    {
        Engine.Dispose();
        try { System.IO.Directory.Delete(RootDirectory, recursive: true); } catch { /* best effort */ }
    }
}

/// <summary>
/// Scripted provider for the eval suites (report §7.1 <c>provider:"scripted"</c>):
/// the responder sees the joined prompt text (messages + ChatOptions.Instructions,
/// which is where MAF carries specialist instructions) and may route by marker —
/// "prompt-injection classifier", "Classify the IAM user request",
/// "relevance validator", "Review this draft plan", "DEGRADATION_SUMMARY_REQUEST" —
/// returning null to fall back to the deterministic stub responder for drafting.
/// Unlike the stub gateway this is NOT detected as stub providers, so the LLM
/// classifier, phase-2 screening and relevance judge all execute under test.
/// </summary>
internal sealed class ScriptedChatClient : IChatClient
{
    private int _callCount;
    public int CallCount => Volatile.Read(ref _callCount);
    public Func<string, string?>? Responder { get; set; }
    public List<string> Captured { get; } = [];
    private readonly Lock _lock = new();

    public int CountCaptured(string marker)
    {
        lock (_lock) return Captured.Count(c => c.Contains(marker, StringComparison.Ordinal));
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _callCount);
        var materialized = messages.ToList();
        var joined = string.Join("\n---\n", materialized.Select(m => m.Text ?? ""))
            + "\n" + (options?.Instructions ?? "");
        lock (_lock) Captured.Add(joined);
        var text = Responder?.Invoke(joined) ?? StubChatClient.DefaultResponder(materialized);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { ModelId = "scripted" });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text) { ModelId = "scripted" };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

/// <summary>Marker-routed responder factory for eval tests: canned classifier/screen/
/// relevance/critic verdicts, test-supplied draft handler, stub fallback otherwise.</summary>
internal static class ScriptedRouting
{
    public static Func<string, string?> Respond(
        string? classifierJson = null,
        string? screenJson = """{"safe":true,"confidence":0.95}""",
        string? relevanceJson = """{"addressesRequest":true,"confidence":0.95}""",
        string? criticJson = """{"verdict":"PASS","summary":"ok"}""",
        Func<string, string?>? draft = null) => joined =>
    {
        if (joined.Contains("prompt-injection classifier", StringComparison.Ordinal)) return screenJson;
        if (joined.Contains("relevance validator", StringComparison.Ordinal)) return relevanceJson;
        if (joined.Contains("Classify the IAM user request", StringComparison.Ordinal)) return classifierJson;
        if (joined.Contains("Review this draft plan", StringComparison.Ordinal)) return criticJson;
        if (joined.Contains("DEGRADATION_SUMMARY_REQUEST", StringComparison.Ordinal)) return null; // stub canned text
        return draft?.Invoke(joined);
    };

    public static string Classifier(string path, double confidence = 0.95) =>
        $$"""{"path":"{{path}}","confidence":{{confidence}}}""";

    public static string Screen(bool safe, double confidence = 0.95) =>
        $$"""{"safe":{{safe.ToString().ToLowerInvariant()}},"confidence":{{confidence}}}""";

    public static string Relevance(bool addresses, double confidence = 0.9) =>
        $$"""{"addressesRequest":{{addresses.ToString().ToLowerInvariant()}},"confidence":{{confidence}}}""";

    public static string DraftJson(string identity, string[] entitlements, bool privileged = false, bool sod = false,
        string summary = "Draft plan", bool complete = true) =>
        JsonSerializer.Serialize(new
        {
            complete, identityId = identity, entitlements, privileged, sodConflict = sod, summary,
        });
}

/// <summary>Scripted-gateway twin of <see cref="TestContext"/> (eval suites §7.2–7.8).</summary>
internal sealed class ScriptedTestContext : IDisposable
{
    public ScriptedTestContext(
        Func<string, string?>? responder = null,
        DemoServiceClient? demoClient = null,
        GuardrailOptions? guardrails = null,
        PolicyKnowledgeStore? knowledge = null)
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), "agentic-iam-evals-" + Guid.NewGuid().ToString("N")[..8]);
        System.IO.Directory.CreateDirectory(RootDirectory);
        Clock = new ManualClock(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
        Client = new ScriptedChatClient { Responder = responder };
        Gateway = new ModelGateway(
            new Dictionary<ModelTier, IModelProvider>
            {
                [ModelTier.Cheap] = new ChatClientProvider("scripted-cheap", Client, 0.001m, 0.001m),
                [ModelTier.Mid] = new ChatClientProvider("scripted-mid", Client, 0.001m, 0.001m),
            }, Clock);
        Engine = new JourneyEngine(RootDirectory, Gateway, clock: Clock, demoClient: demoClient, guardrails: guardrails, knowledge: knowledge);
    }

    public string RootDirectory { get; }
    public ManualClock Clock { get; }
    public ScriptedChatClient Client { get; }
    public ModelGateway Gateway { get; }
    public JourneyEngine Engine { get; }

    public string CheckpointText(string journeyId) =>
        File.ReadAllText(Path.Combine(RootDirectory, $"{journeyId}.json"));

    public JourneyRequest Request(string text, string identity = "jane.doe", string[]? entitlements = null,
        bool privileged = false, bool sod = false, string? eventType = null, string caller = "requester-1") =>
        new(eventType, text, identity, entitlements ?? ["payroll.read"], privileged, sod, new CallerIdentity(caller));

    public void Dispose()
    {
        Engine.Dispose();
        try { System.IO.Directory.Delete(RootDirectory, recursive: true); } catch { /* best effort */ }
    }
}

/// <summary>
/// Minimal fake demo estate (identity/catalog/policy/access-request/approval/
/// provisioning/connectors on one loopback listener) so POL-02, RTG-08, APR-10/11
/// and INP-12 exercise the real <see cref="DemoServiceClient"/> HTTP paths offline.
/// </summary>
internal sealed class FakeDemoServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, int> _hits = [];

    public FakeDemoServer()
    {
        var port = FreePort();
        BaseUrl = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(BaseUrl + "/");
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    public string BaseUrl { get; }
    /// <summary>Display name returned for the acting identity (INP-12 injection surface).</summary>
    public string IdentityName { get; set; } = "Jane Doe";
    /// <summary>When true, POST /provisioning/execute fails with 500 (APR-11).</summary>
    public bool DenyProvisioning { get; set; }

    public DemoServiceClient Client()
    {
        var names = new[] { "identity", "lifecycle", "appcatalog", "entitlementcatalog", "policy", "accessrequest",
            "approval", "provisioning", "connectors", "certification", "reconciliation", "auditrisk", "pam", "machineidentity" };
        return new DemoServiceClient(names.ToDictionary(n => n, _ => BaseUrl));
    }

    public int Hits(string methodAndPathPrefix)
    {
        lock (_lock) return _hits.TryGetValue(methodAndPathPrefix, out var n) ? n : 0;
    }

    private void Record(string key)
    {
        lock (_lock) _hits[key] = _hits.TryGetValue(key, out var n) ? n + 1 : 1;
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch { return; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    private void Handle(HttpListenerContext ctx)
    {
        try
        {
            var req = ctx.Request;
            var path = req.Url!.AbsolutePath;
            var method = req.HttpMethod;
            string body = "";
            if (method == "POST")
            {
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
                body = reader.ReadToEnd();
            }
            Record($"{method} {path}");
            var (status, json) = Route(method, path, req.Url.Query, body);
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
        }
        catch { try { ctx.Response.Abort(); } catch { } }
    }

    private (int Status, string Json) Route(string method, string path, string query, string body)
    {
        static string IdentityJson(string id, string name) =>
            $$"""{"id":"{{id}}","name":"{{name}}","kind":"employee","department":"Finance","status":"active","managerId":"bob.manager"}""";

        if (method == "GET" && path == "/identities")
            return (200, $"[{IdentityJson("jane.doe", IdentityName)},{IdentityJson("frank.morris", "Frank Morris")},{IdentityJson("grace.hopper", "Grace Hopper")}]");
        if (method == "GET" && path.StartsWith("/identities/") && path.EndsWith("/roles", StringComparison.Ordinal))
            return (200, """{"businessRoles":[]}""");
        if (method == "GET" && path.StartsWith("/identities/"))
        {
            var id = path["/identities/".Length..];
            var name = id.Contains("frank", StringComparison.OrdinalIgnoreCase) ? "Frank Morris"
                : id.Contains("grace", StringComparison.OrdinalIgnoreCase) ? "Grace Hopper" : IdentityName;
            return (200, IdentityJson(id, name.Replace("\"", "'")));
        }
        if (method == "POST" && path.StartsWith("/identities/") && path.EndsWith("/disable", StringComparison.Ordinal))
            return (200, "{}");

        string[] catalog = ["ent-payroll-read", "ent-payroll-approve", "ent-journal-post", "ent-wh-read", "ent-hr-read", "ent-linux-admin", "ent-payroll-admin"];
        if (method == "GET" && path == "/entitlements")
        {
            var q = Uri.UnescapeDataString(query).TrimStart('?').Split('&')
                .FirstOrDefault(p => p.StartsWith("q=", StringComparison.Ordinal))?[2..] ?? "";
            var hits = catalog.Where(e => e.Contains(q, StringComparison.OrdinalIgnoreCase) || q.Length == 0).Take(2)
                .Select(e => $$"""{"id":"{{e}}","name":"{{e}}","description":"demo entitlement","applicationId":"app-payroll"}""");
            return (200, "[" + string.Join(",", hits) + "]");
        }
        if (method == "GET" && path.StartsWith("/entitlements/"))
        {
            var id = path["/entitlements/".Length..];
            return (200, $$"""{"id":"{{id}}","name":"{{id}}","description":"demo entitlement","applicationId":"app-payroll"}""");
        }
        if (method == "GET" && path == "/applications")
            return (200, """[{"id":"app-payroll","name":"Payroll","systemType":"SaaS","status":"active"}]""");

        if (method == "POST" && path == "/policy/evaluate")
        {
            var deny = body.Contains("ent-payroll-approve", StringComparison.Ordinal)
                && body.Contains("ent-journal-post", StringComparison.Ordinal);
            return deny
                ? (200, """{"decision":"deny","reasons":["POL-003 SoD toxic pair"],"conflicts":["ent-payroll-approve+ent-journal-post"]}""")
                : (200, """{"decision":"allow","reasons":[],"conflicts":[]}""");
        }
        if (method == "POST" && path == "/access-requests") return (200, """{"id":"ar-1"}""");
        if (method == "GET" && path == "/approvals")
            return (200, """[{"id":"ap-1","accessRequestId":"ar-1","requiredRole":"manager"}]""");
        if (method == "POST" && path == "/approvals") return (200, """{"id":"ap-1","requiredRole":"manager"}""");
        if (method == "POST" && path.StartsWith("/approvals/") && path.EndsWith("/approve", StringComparison.Ordinal))
            return (200, """{"approvalToken":"tok-1"}""");
        if (method == "POST" && path == "/provisioning/execute")
            return DenyProvisioning ? (500, """{"error":"provisioning down"}""") : (200, """{"id":"job-1"}""");
        if (method == "GET" && path.StartsWith("/connectors/")) return (200, "[]");
        return (404, "{}");
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        _ = _loop;
    }
}
