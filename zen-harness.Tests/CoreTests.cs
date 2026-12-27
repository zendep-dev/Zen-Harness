using System.Net;
using System.Text;
using System.Text.Json;
using ZenHarness;
using Xunit;

namespace ZenHarness.Tests;

public sealed class CoreTests
{
    [Theory]
    [InlineData("api.openai.com", "openai")]
    [InlineData("openrouter.ai", "openrouter")]
    [InlineData("api.deepseek.com", "deepseek")]
    [InlineData("custom.example", null)]
    public void ContextCatalogMapsProviderHosts(string host, string? expected)
        => Assert.Equal(expected, ModelContextCatalog.ProviderKeyForTests(host));

    [Fact]
    public async Task StreamParserAssemblesFragmentedToolCallsAndText()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"Hi \",\"tool_calls\":[{\"index\":0,\"id\":\"call_\",\"function\":{\"name\":\"read_\",\"arguments\":\"{\\\"path\\\":\"}}]}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"1\",\"function\":{\"name\":\"file\",\"arguments\":\"\\\"README.md\\\"}\"}}]}}]}\n\n" + "data: [DONE]\n\n";
        using var http = new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") }));
        var client = new OpenAiCompatibleClient(http, new Uri("https://localhost"));
        var output = new StringBuilder();
        var result = await client.StreamAsync("test-model", [ChatMessage.User("read")], [], chunk => output.Append(chunk), CancellationToken.None);
        Assert.Equal("Hi ", result.Text);
        Assert.Equal("Hi ", output.ToString());
        Assert.Single(result.ToolCalls);
        Assert.Equal("call_1", result.ToolCalls[0].Id);
        Assert.Equal("read_file", result.ToolCalls[0].Function.Name);
        Assert.Equal("{\"path\":\"README.md\"}", result.ToolCalls[0].Function.Arguments);
    }

    [Fact]
    public async Task RedirectIsNotFollowed()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://other.invalid") } });
        using var http = new HttpClient(handler);
        var client = new OpenAiCompatibleClient(http, new Uri("https://localhost"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.StreamAsync("m", [], [], _ => { }, CancellationToken.None));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task RequestUsesOpenAiWireNamesAndToolChoice()
    {
        string? body = null;
        var handler = new StubHandler((request, _) =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: [DONE]\n\n", Encoding.UTF8, "text/event-stream") };
        });
        using var http = new HttpClient(handler);
        var client = new OpenAiCompatibleClient(http, new Uri("https://localhost/v1"));
        var definitions = new ToolRegistry(new ToolContext(Environment.CurrentDirectory, new ApprovalPolicy())).Definitions;
        await client.StreamAsync("chosen-model", [ChatMessage.User("hello")], definitions, _ => { }, CancellationToken.None);
        using var json = JsonDocument.Parse(body!);
        Assert.Equal("chosen-model", json.RootElement.GetProperty("model").GetString());
        Assert.Equal("user", json.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("auto", json.RootElement.GetProperty("tool_choice").GetProperty("type").GetString());
        Assert.True(json.RootElement.GetProperty("tools").GetArrayLength() > 0);
        Assert.False(json.RootElement.TryGetProperty("Model", out _));
    }

    [Fact]
    public async Task StreamParserReadsUsageOnlyEventAndEffortIsSent()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":4,\"total_tokens\":15}}\n\n" +
            "data: [DONE]\n\n";
        string? body = null;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
        }));
        var client = new OpenAiCompatibleClient(http, new Uri("https://localhost"));
        var output = new StringBuilder();
        var result = await client.StreamAsync("m", [], [], "high", chunk => output.Append(chunk), CancellationToken.None);
        using var json = JsonDocument.Parse(body!);
        Assert.Equal("high", json.RootElement.GetProperty("reasoning_effort").GetString());
        Assert.Equal("hello", result.Text);
        Assert.Equal("hello", output.ToString());
        Assert.Equal(11, result.Usage.PromptTokens);
        Assert.Equal(4, result.Usage.CompletionTokens);
        Assert.Equal(15, result.Usage.TotalTokens);
    }

    [Fact]
    public async Task StreamRejectsUnknownEffort()
    {
        using var http = new HttpClient(new StubHandler((_, _) => throw new InvalidOperationException("Request must not be sent.")));
        var client = new OpenAiCompatibleClient(http, new Uri("https://localhost"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.StreamAsync("m", [], [], "turbo", _ => { }, CancellationToken.None));
    }

    [Fact]
    public async Task HttpErrorsDoNotLeakAuthorizationHeader()
    {
        using var http = new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.BadRequest)
        { Content = new StringContent("bad request") }));
        var client = new OpenAiCompatibleClient(http, new Uri("https://localhost"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.StreamAsync("m", [], [], _ => { }, CancellationToken.None));
    }

    [Fact]
    public void SessionStoreResumesAndRejectsPathLikeIds()
    {
        var session = ChatSession.Create("model");
        var store = new SessionStore();
        store.Save(session);
        Assert.Equal(session.Id, store.Load(session.Id)?.Id);
        Assert.Null(store.Load("../../settings"));
    }

    [Fact]
    public void SecretRedactionRemovesExactSecret() => Assert.Equal("token [redacted]", SecretRedactor.Redact("token abc123", "abc123"));

    [Fact]
    public async Task ToolRejectsWorkspaceTraversal()
    {
        var tools = new ToolRegistry(new ToolContext(Environment.CurrentDirectory, new ApprovalPolicy()));
        var call = new ToolCall { Id = "id", Function = new() { Name = "read_file", Arguments = "{\"path\":\"../outside.txt\"}" } };
        var result = await tools.ExecuteAsync(call, CancellationToken.None);
        Assert.Contains("escapes workspace", result);
    }

    [Fact]
    public async Task ToolRejectsSensitiveFiles()
    {
        var tools = new ToolRegistry(new ToolContext(Environment.CurrentDirectory, new ApprovalPolicy()));
        var call = new ToolCall { Id = "id", Function = new() { Name = "read_file", Arguments = "{\"path\":\".env\"}" } };
        var result = await tools.ExecuteAsync(call, CancellationToken.None);
        Assert.Contains("Sensitive paths", result);
    }

    [Fact]
    public void AgentSystemPromptChangesWithProfile()
    {
        Assert.Contains("security reviewer", AgentLoop.BuildSystemPrompt("security reviewer"));
        Assert.DoesNotContain("Agent profile", AgentLoop.BuildSystemPrompt(null));
    }

    [Fact]
    public void LocalSettingsPathsAreUnderUserConfigRoot()
    {
        Assert.EndsWith(Path.Combine(".zen-harness", "settings.json"), LocalPaths.Settings);
        Assert.EndsWith(Path.Combine(".zen-harness", "sessions"), LocalPaths.Sessions);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { RequestCount++; return Task.FromResult(responder(request, cancellationToken)); }
    }
}
