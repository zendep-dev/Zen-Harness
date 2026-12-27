using System.Text.Json.Serialization;

namespace ZenHarness;

internal sealed class ChatSession
{
    public string Id { get; set; } = "";
    public string Model { get; set; } = "";
    public string Workspace { get; set; } = "";
    public List<ChatMessage> Messages { get; set; } = [];
    public string Effort { get; set; } = "default";
    public string? AgentName { get; set; }
    public string? AgentInstructions { get; set; }
    public static ChatSession Create(string model) => new() { Id = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)), Model = model, Workspace = Path.GetFullPath(Environment.CurrentDirectory) };
}

internal sealed class ChatMessage
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = "";
    [JsonPropertyName("content")]
    public string Content { get; set; } = "";
    [JsonPropertyName("tool_call_id")]
    public string? ToolCallId { get; set; }
    [JsonPropertyName("tool_calls")]
    public List<ToolCall>? ToolCalls { get; set; }
    public static ChatMessage System(string content) => new() { Role = "system", Content = content };
    public static ChatMessage User(string content) => new() { Role = "user", Content = content };
    public static ChatMessage Assistant(string content, List<ToolCall>? calls = null) => new() { Role = "assistant", Content = content, ToolCalls = calls };
    public static ChatMessage Tool(string id, string content) => new() { Role = "tool", ToolCallId = id, Content = content };
}

internal sealed class ToolCall
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";
    [JsonPropertyName("type")]
    public string Type { get; set; } = "function";
    [JsonPropertyName("function")]
    public ToolFunction Function { get; set; } = new();
}

internal sealed class ToolFunction
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";
    [JsonPropertyName("arguments")]
    public string Arguments { get; set; } = "{}";
}

[JsonSerializable(typeof(ChatSession))]
[JsonSerializable(typeof(List<ChatSession>))]
[JsonSerializable(typeof(ChatMessage))]
[JsonSerializable(typeof(List<ChatMessage>))]
[JsonSerializable(typeof(List<ToolCall>))]
[JsonSerializable(typeof(ApprovalSettings))]
[JsonSerializable(typeof(System.Text.Json.JsonElement))]
[JsonSerializable(typeof(List<AgentProfile>))]
[JsonSerializable(typeof(ChatRequest))]
[JsonSerializable(typeof(List<ToolDefinition>))]
[JsonSerializable(typeof(ToolDefinition))]
[JsonSerializable(typeof(ToolChoice))]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(StreamOptions))]
internal partial class HarnessJsonContext : JsonSerializerContext;
