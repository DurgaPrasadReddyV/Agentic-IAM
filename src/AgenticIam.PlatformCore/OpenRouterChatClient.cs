using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace AgenticIam.PlatformCore;

/// <summary>
/// OpenAI-compatible OpenRouter provider for the Model Gateway (ticket 15 provider abstraction):
/// non-streaming chat completions over HTTPS, Bearer-key auth from configuration/environment.
/// Used by specialist ChatClientAgents through the harness-capped gateway clients; when no key is
/// configured the Host falls back to <see cref="StubChatClient"/>.
/// </summary>
public sealed class OpenRouterChatClient(string apiKey, string model, string baseUrl = "https://openrouter.ai/api/v1") : IChatClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly string _baseUrl = baseUrl.TrimEnd('/');

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var materialized = messages.ToList();
        if (Environment.GetEnvironmentVariable("OPENROUTER_DEBUG") == "1")
            Console.WriteLine($"[openrouter-debug] request model={model} msgs={materialized.Count} :: {string.Join(" | ", materialized.Select(m => m.Role + ":" + TruncHead(ContentText(m), 140)))}");
        var payloadMessages = new JsonArray();
        // MAF passes agent instructions via ChatOptions, not as a message: prepend them as the system
        // message or specialist prompts (persona + policy prefix) never reach the model.
        if (!string.IsNullOrWhiteSpace(options?.Instructions))
            payloadMessages.Add(new JsonObject { ["role"] = "system", ["content"] = options.Instructions });
        foreach (var m in materialized)
            payloadMessages.Add(new JsonObject { ["role"] = RoleString(m.Role), ["content"] = ContentText(m) });
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = payloadMessages,
            ["stream"] = false,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

        using var resp = await Http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"OpenRouter HTTP {(int)resp.StatusCode}: {body}", null, resp.StatusCode);

        var root = JsonNode.Parse(body)!;
        var text = root["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
        if (Environment.GetEnvironmentVariable("OPENROUTER_DEBUG") == "1")
            Console.WriteLine($"[openrouter-debug] response: {(text.Length > 500 ? text[..500] : text)}");
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { ModelId = model };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text) { ModelId = model };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }

    private static string TruncHead(string s, int n) => s.Length <= n ? s : s[..n];

    private static string RoleString(ChatRole role) =>
        role == ChatRole.System ? "system" :
        role == ChatRole.Assistant ? "assistant" :
        role == ChatRole.Tool ? "tool" : "user";

    private static string ContentText(ChatMessage message)
    {
        var joined = string.Join("", message.Contents.OfType<TextContent>().Select(c => c.Text));
        return joined.Length > 0 ? joined : message.Text ?? "";
    }
}
