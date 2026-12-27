using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZenHarness;

internal sealed class OpenAiCompatibleClient(HttpClient http, Uri baseUri)
{
    public async Task<List<string>> ListModelsAsync()
    {
        using var response = await http.GetAsync(BuildEndpoint("models"));
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("data").EnumerateArray()
            .Select(x => x.TryGetProperty("id", out var id) ? id.GetString() : null)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Cast<string>().ToList();
    }

    public async Task<int?> GetContextLimitAsync(string model)
    {
        using var response = await http.GetAsync(BuildEndpoint("models"));
        if (!response.IsSuccessStatusCode) return null;
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        if (!json.RootElement.TryGetProperty("data", out var models) || models.ValueKind != JsonValueKind.Array) return null;
        foreach (var item in models.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var id) || !string.Equals(id.GetString(), model, StringComparison.Ordinal)) continue;
            foreach (var key in new[] { "context_length", "context_window", "max_model_len", "max_input_tokens" })
                if (item.TryGetProperty(key, out var value) && value.TryGetInt32(out var limit) && limit > 0) return limit;
            if (item.TryGetProperty("top_provider", out var provider))
                foreach (var key in new[] { "context_length", "max_input_tokens" })
                    if (provider.TryGetProperty(key, out var value) && value.TryGetInt32(out var limit) && limit > 0) return limit;
        }
        return await ModelContextCatalog.FindAsync(model, baseUri.Host);
    }

    public async Task<string> CompleteTextAsync(string model, List<ChatMessage> messages)
    {
        var response = await StreamAsync(model, messages, [], "default", _ => { }, CancellationToken.None);
        return response.Text;
    }

    public async Task<ProviderResult> StreamAsync(string model, List<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools, string effort, Action<string> onText, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BuildEndpoint("chat/completions"));
        var normalizedEffort = effort.Trim().ToLowerInvariant();
        if (normalizedEffort is not ("default" or "low" or "high" or "max"))
            throw new ArgumentOutOfRangeException(nameof(effort), "Effort must be default, low, high, or max.");
        var payload = new ChatRequest(model, messages, true, tools.Count > 0 ? tools : null,
            tools.Count > 0 ? new ToolChoice() : null, normalizedEffort == "default" ? null : normalizedEffort,
            new StreamOptions());
        request.Content = JsonContent.Create(payload, HarnessJsonContext.Default.ChatRequest);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}: {Limit(body, 500)}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = new StringBuilder();
        var calls = new SortedDictionary<int, ToolCallBuffer>();
        var data = new StringBuilder();
        var usage = new UsageStats();
        var totalBytes = 0;
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            totalBytes += Encoding.UTF8.GetByteCount(line) + 1;
            if (totalBytes > 8 * 1024 * 1024) throw new JsonException("Streaming response exceeds 8 MiB.");
            if (line.Length == 0)
            {
                if (data.Length > 0 && !ProcessEvent(data.ToString(), text, calls, usage, onText)) break;
                data.Clear();
                continue;
            }
            if (line.StartsWith(':')) continue;
            if (line.StartsWith("event:", StringComparison.Ordinal)) continue;
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line[5..].TrimStart());
            }
        }
        if (data.Length > 0) ProcessEvent(data.ToString(), text, calls, usage, onText);
        return new(text.ToString(), calls.Values.Select(x => x.Build()).Where(x => x is not null).Cast<ToolCall>().ToList(), usage);
    }

    public Task<ProviderResult> StreamAsync(string model, List<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools, Action<string> onText, CancellationToken cancellationToken)
        => StreamAsync(model, messages, tools, "default", onText, cancellationToken);

    private static bool ProcessEvent(string raw, StringBuilder text, SortedDictionary<int, ToolCallBuffer> calls,
        UsageStats usage, Action<string> onText)
    {
        if (raw == "[DONE]") return false;
        using var json = JsonDocument.Parse(raw);
        if (json.RootElement.TryGetProperty("usage", out var usageJson))
        {
            usage.PromptTokens = ReadInt(usageJson, "prompt_tokens");
            usage.CompletionTokens = ReadInt(usageJson, "completion_tokens");
            usage.TotalTokens = ReadInt(usageJson, "total_tokens");
        }
        if (!json.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) return true;
        var delta = choices[0].GetProperty("delta");
        if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
        {
            var chunk = content.GetString() ?? "";
            text.Append(chunk);
            onText(chunk);
        }
        if (delta.TryGetProperty("tool_calls", out var toolCalls))
        {
            foreach (var item in toolCalls.EnumerateArray())
            {
                var index = item.GetProperty("index").GetInt32();
                if (!calls.TryGetValue(index, out var buffer)) calls[index] = buffer = new();
                if (item.TryGetProperty("id", out var id)) buffer.Id.Append(id.GetString());
                if (item.TryGetProperty("function", out var function))
                {
                    if (function.TryGetProperty("name", out var name)) buffer.Name.Append(name.GetString());
                    if (function.TryGetProperty("arguments", out var args)) buffer.Arguments.Append(args.GetString());
                }
            }
        }
        return true;
    }

    private Uri BuildEndpoint(string path)
    {
        var root = baseUri.AbsoluteUri.TrimEnd('/');
        if (!root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root += "/v1";
        return new Uri($"{root}/{path}");
    }
    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max] + "...";
    private static int? ReadInt(JsonElement value, string property)
        => value.TryGetProperty(property, out var item) && item.TryGetInt32(out var result) ? result : null;

    private sealed class ToolCallBuffer
    {
        public StringBuilder Id { get; } = new();
        public StringBuilder Name { get; } = new();
        public StringBuilder Arguments { get; } = new();
        public ToolCall? Build()
        {
            if (Id.Length == 0 || Name.Length == 0) return null;
            if (Arguments.Length > 64 * 1024) throw new JsonException("Tool arguments exceed 64 KiB.");
            using var _ = JsonDocument.Parse(Arguments.Length == 0 ? "{}" : Arguments.ToString(), new JsonDocumentOptions { MaxDepth = 32 });
            return new() { Id = Id.ToString(), Function = new() { Name = Name.ToString(), Arguments = Arguments.ToString() } };
        }
    }
}

internal sealed record ProviderResult(string Text, List<ToolCall> ToolCalls, UsageStats Usage, TimeSpan Elapsed = default);
internal sealed record ChatRequest(
    [property: JsonPropertyName("model")] string model,
    [property: JsonPropertyName("messages")] List<ChatMessage> messages,
    [property: JsonPropertyName("stream")] bool stream,
    [property: JsonPropertyName("tools")] IReadOnlyList<ToolDefinition>? tools,
    [property: JsonPropertyName("tool_choice")] ToolChoice? tool_choice,
    [property: JsonPropertyName("reasoning_effort")] string? reasoning_effort,
    [property: JsonPropertyName("stream_options")] StreamOptions stream_options);
internal sealed class StreamOptions
{
    [JsonPropertyName("include_usage")]
    public bool IncludeUsage { get; set; } = true;
}
internal sealed class ToolChoice
{
    [JsonPropertyName("type")]
    public string type { get; set; } = "auto";
}

internal sealed class UsageStats
{
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public int? TotalTokens { get; set; }
}

internal static class ModelContextCatalog
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private static readonly Dictionary<string, int> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<int?> FindAsync(string model, string providerHost)
    {
        var provider = ProviderKey(providerHost);
        if (provider is null) return null;
        var key = provider + "/" + model;
        lock (Cache)
            if (Cache.TryGetValue(key, out var cached)) return cached;
        try
        {
            using var response = await Http.GetAsync("https://models.dev/api.json");
            if (!response.IsSuccessStatusCode) return null;
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(),
                new JsonDocumentOptions { MaxDepth = 64 });
            if (!document.RootElement.TryGetProperty(provider, out var providerEntry) ||
                !providerEntry.TryGetProperty("models", out var models) ||
                !models.TryGetProperty(model, out var modelEntry) ||
                !modelEntry.TryGetProperty("limit", out var limits) ||
                !limits.TryGetProperty("context", out var context) ||
                !context.TryGetInt32(out var value) || value <= 0)
                return null;
            lock (Cache) Cache[key] = value;
            return value;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException)
        {
            return null;
        }
    }

    private static string? ProviderKey(string host)
    {
        var normalized = host.ToLowerInvariant();
        if (normalized.Contains("openai", StringComparison.Ordinal)) return "openai";
        if (normalized.Contains("openrouter", StringComparison.Ordinal)) return "openrouter";
        if (normalized.Contains("anthropic", StringComparison.Ordinal) || normalized.Contains("claude", StringComparison.Ordinal)) return "anthropic";
        if (normalized.Contains("googleapis", StringComparison.Ordinal) || normalized.Contains("generativelanguage", StringComparison.Ordinal)) return "google";
        if (normalized.Contains("groq", StringComparison.Ordinal)) return "groq";
        if (normalized.Contains("together", StringComparison.Ordinal)) return "togetherai";
        if (normalized.Contains("fireworks", StringComparison.Ordinal)) return "fireworks";
        if (normalized.Contains("deepseek", StringComparison.Ordinal)) return "deepseek";
        if (normalized.Contains("x.ai", StringComparison.Ordinal) || normalized.Contains("xai", StringComparison.Ordinal)) return "xai";
        if (normalized.Contains("opencode", StringComparison.Ordinal)) return "opencode";
        return null;
    }

    internal static string? ProviderKeyForTests(string host) => ProviderKey(host);
}
