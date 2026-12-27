using System.Text;

namespace ZenHarness;

internal static class HarnessApp
{
    public static async Task<int> RunAsync(string[] args)
    {
        TerminalUi.Initialize();
        var config = AppConfig.Load();
        if (config.BaseUrl is null || config.ApiKey is null)
        {
            Console.Error.WriteLine("Set AI_BASE_URL and AI_API_KEY in the environment.");
            return 1;
        }
        if (!Uri.TryCreate(config.BaseUrl, UriKind.Absolute, out var endpoint) || !IsSafeEndpoint(endpoint))
        {
            Console.Error.WriteLine("AI_BASE_URL must be HTTPS (HTTP is limited to loopback) and cannot contain credentials, query, or fragment.");
            return 1;
        }

        var sessions = new SessionStore();
        var session = args.Length == 2 && args[0] == "-continue"
            ? sessions.Load(args[1])
            : ChatSession.Create(config.Model);
        if (session is null)
        {
            Console.Error.WriteLine("Session not found or invalid.");
            return 1;
        }
        if (session.Workspace != Path.GetFullPath(Environment.CurrentDirectory))
        {
            Console.Error.WriteLine("This session is bound to a different workspace.");
            return 1;
        }
        sessions.Save(session);

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        http.DefaultRequestHeaders.Authorization = new("Bearer", config.ApiKey);
        var provider = new OpenAiCompatibleClient(http, endpoint);
        var approvals = new ApprovalPolicy();
        if (approvals.AlwaysAllow)
            Console.WriteLine("\u001b[33mWARNING: persistent no-confirmation mode is ON for this workspace. Model-generated commands and writes can run without asking. Use /trust off to disable.\u001b[0m");
        var tools = new ToolRegistry(new ToolContext(Environment.CurrentDirectory, approvals));
        var agent = new AgentLoop(provider, tools, sessions);
        var ui = new TerminalUi();
        var lastUsage = new UsageStats();
        int? contextLimit = null;
        try { contextLimit = await provider.GetContextLimitAsync(session.Model); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException) { }
        if (!contextLimit.HasValue && int.TryParse(Environment.GetEnvironmentVariable("AI_CONTEXT_LIMIT"), out var configuredLimit) && configuredLimit > 0)
            contextLimit = configuredLimit;
        ui.Header(session, config, session.Messages.Sum(x => EstimateTokens(x.Content)), contextLimit);
        ui.Status(session, lastUsage, TimeSpan.Zero, contextLimit);

        while (true)
        {
            ui.Prompt();
            var input = Console.ReadLine();
            if (input is null || input.Trim() is "/exit" or "/quit") break;
            if (string.IsNullOrWhiteSpace(input)) continue;
            var previousModel = session.Model;
            if (await HandleCommand(input.Trim(), session, sessions, provider, approvals, config))
            {
                if (!string.Equals(previousModel, session.Model, StringComparison.Ordinal))
                {
                    try { contextLimit = await provider.GetContextLimitAsync(session.Model); }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException) { contextLimit = null; }
                    if (!contextLimit.HasValue && int.TryParse(Environment.GetEnvironmentVariable("AI_CONTEXT_LIMIT"), out var fallbackLimit) && fallbackLimit > 0)
                        contextLimit = fallbackLimit;
                    ui.Status(session, lastUsage, TimeSpan.Zero, contextLimit);
                }
                continue;
            }

            ui.UserMessage(input);
            session.Messages.Add(ChatMessage.User(input));
            sessions.Save(session);
            try
            {
                ui.BeginResponse();
                var response = await agent.RespondAsync(session, new UiWriter(ui), CancellationToken.None, ui);
                ui.EndResponse(response.Usage, response.Elapsed);
                lastUsage = response.Usage;
                ui.Status(session, lastUsage, response.Elapsed, contextLimit);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException)
            {
                Console.WriteLine($"\n\u001b[31mRequest failed: {Redact(ex.Message, config)}\u001b[0m");
                ui.Status(session, lastUsage, TimeSpan.Zero, contextLimit);
            }
            sessions.Save(session);
        }

        TerminalUi.ShowExit(session.Id);
        return 0;
    }

    private static async Task<bool> HandleCommand(string input, ChatSession session, SessionStore sessions,
        OpenAiCompatibleClient provider, ApprovalPolicy approvals, AppConfig config)
    {
        if (input == "/effort")
        {
            Console.WriteLine($"Effort: [{session.Effort}]  default | low | high | max");
            return true;
        }
        if (input.StartsWith("/effort ", StringComparison.Ordinal))
        {
            var effort = input[8..].Trim().ToLowerInvariant();
            if (effort is not ("default" or "low" or "high" or "max"))
                Console.WriteLine("Usage: /effort default|low|high|max");
            else
            {
                session.Effort = effort;
                sessions.Save(session);
                Console.WriteLine($"Effort set to {effort}.");
            }
            return true;
        }
        if (input == "/model list")
        {
            foreach (var model in await provider.ListModelsAsync()) Console.WriteLine(model);
            return true;
        }
        if (input.StartsWith("/model ", StringComparison.Ordinal))
        {
            session.Model = input[7..].Trim();
            sessions.Save(session);
            Console.WriteLine($"Model set to {session.Model}");
            return true;
        }
        if (input == "/session")
        {
            Console.WriteLine($"Session {session.Id} | {session.Messages.Count} messages | model {session.Model}");
            return true;
        }
        if (input == "/compact")
        {
            await CompactAsync(session, provider);
            sessions.Save(session);
            return true;
        }
        if (input == "/trust on")
        {
            Console.WriteLine("WARNING: this permanently disables tool confirmations for this OS user. Model-generated shell commands and file writes can run without asking. Type TRUST to continue:");
            if (Console.ReadLine() == "TRUST")
            {
                approvals.SetAlwaysAllow(true);
                Console.WriteLine("Persistent no-confirmation mode enabled. Use /trust off to restore confirmations.");
            }
            else Console.WriteLine("No changes made.");
            return true;
        }
        if (input == "/trust off")
        {
            approvals.SetAlwaysAllow(false);
            Console.WriteLine("Tool confirmations are enabled.");
            return true;
        }
        if (input == "/trust")
        {
            Console.WriteLine(approvals.AlwaysAllow ? "No-confirmation mode is ON." : "Tool confirmations are ON.");
            return true;
        }
        if (input == "/agent list")
        {
            foreach (var profile in AgentProfiles.Load()) Console.WriteLine($"{profile.Name}: {profile.Instructions}");
            return true;
        }
        if (input.StartsWith("/agent create ", StringComparison.Ordinal))
        {
            var parts = input[14..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) Console.WriteLine("Usage: /agent create <name> <instructions>");
            else
            {
                AgentProfiles.Create(parts[0], parts[1]);
                Console.WriteLine($"Agent '{parts[0]}' created. Use /agent use {parts[0]}.");
            }
            return true;
        }
        if (input.StartsWith("/agent use ", StringComparison.Ordinal))
        {
            var name = input[11..].Trim();
            var profile = AgentProfiles.Load().FirstOrDefault(x => x.Name == name);
            if (profile is null) Console.WriteLine("Agent not found.");
            else
            {
                session.AgentName = profile.Name;
                session.AgentInstructions = profile.Instructions;
                var system = session.Messages.FirstOrDefault(x => x.Role == "system");
                if (system is not null) system.Content = AgentLoop.BuildSystemPrompt(profile.Instructions);
                sessions.Save(session);
                Console.WriteLine($"Using agent '{name}'.");
            }
            return true;
        }
        if (input.StartsWith("/agent run ", StringComparison.Ordinal))
        {
            var parts = input[11..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) Console.WriteLine("Usage: /agent run <name> <task>");
            else
            {
                var profile = AgentProfiles.Load().FirstOrDefault(x => x.Name == parts[0]);
                if (profile is null) Console.WriteLine("Agent not found.");
                else
                {
                    var child = ChatSession.Create(session.Model);
                    child.AgentName = profile.Name;
                    child.AgentInstructions = profile.Instructions;
                    child.Messages.Add(ChatMessage.User(parts[1]));
                    sessions.Save(child);
                    Console.WriteLine($"\n\u001b[38;2;123;145;174mStarting agent {profile.Name} | session {child.Id}\u001b[0m");
                    try { await new AgentLoop(provider, new ToolRegistry(new ToolContext(session.Workspace, approvals)), sessions).RespondAsync(child, new UiWriter(new TerminalUi()), CancellationToken.None, new TerminalUi()); }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException)
                    { Console.WriteLine($"\n\u001b[31mAgent failed: {Redact(ex.Message, config)}\u001b[0m"); }
                    Console.WriteLine($"\nResume agent session with: zen-harness -continue {child.Id}");
                }
            }
            return true;
        }
        if (input == "/agent use default")
        {
            session.AgentName = null;
            session.AgentInstructions = null;
            var system = session.Messages.FirstOrDefault(x => x.Role == "system");
            if (system is not null) system.Content = AgentLoop.BuildSystemPrompt(null);
            sessions.Save(session);
            Console.WriteLine("Using default agent.");
            return true;
        }
        if (input == "/help")
        {
            Console.WriteLine("/model list | /model <id> | /effort [default|low|high|max] | /compact | /session | /trust [on|off] | /agent list | /agent create <name> <instructions> | /agent use <name|default> | /agent run <name> <task> | /exit");
            return true;
        }
        return false;
    }

    private static bool IsSafeEndpoint(Uri endpoint)
    {
        if (endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0) return false;
        if (endpoint.Scheme == "https") return true;
        return endpoint.Scheme == "http" && (endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            System.Net.IPAddress.TryParse(endpoint.Host, out var address) && System.Net.IPAddress.IsLoopback(address));
    }

    private static async Task CompactAsync(ChatSession session, OpenAiCompatibleClient provider)
    {
        if (session.Messages.Count < 5) { Console.WriteLine("Not enough history to compact."); return; }
        var split = session.Messages.FindIndex(Math.Max(1, session.Messages.Count / 2), x => x.Role == "user");
        if (split < 2) { Console.WriteLine("No complete earlier turn can be compacted yet."); return; }
        var old = session.Messages.Skip(1).Take(split - 1).ToList();
        var summaryPrompt = new List<ChatMessage>
        {
            ChatMessage.System("Summarize this conversation for continuity. Keep decisions, constraints, names, and unresolved tasks. Be concise."),
            ChatMessage.User(string.Join("\n", old.Select(m => $"{m.Role}: {m.Content}")))
        };
        var summary = await provider.CompleteTextAsync(session.Model, summaryPrompt);
        session.Messages = [session.Messages[0], ChatMessage.System($"Earlier conversation summary: {summary}"), .. session.Messages.Skip(split)];
        Console.WriteLine("Earlier conversation compacted.");
    }

    private static string Redact(string value, AppConfig config)
        => SecretRedactor.Redact(SecretRedactor.Redact(value, config.ApiKey), config.BaseUrl);

    private static int EstimateTokens(string text) => string.IsNullOrWhiteSpace(text) ? 0 : Math.Max(1, text.Length / 4);

    internal sealed class UiWriter : TextWriter
    {
        public UiWriter(TerminalUi ui) => Ui = ui;
        public TerminalUi Ui { get; }
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => Ui.WriteAssistantText(value.ToString());
        public override void Write(string? value) { if (value is not null) Ui.WriteAssistantText(value); }
        public override void WriteLine() => Console.WriteLine();
        public override void WriteLine(string? value) { if (value is not null) Ui.WriteAssistantText(value); Console.WriteLine(); }
    }
}

internal sealed record AppConfig(string? BaseUrl, string? ApiKey, string Model, string Version)
{
    public static AppConfig Load() => new(Environment.GetEnvironmentVariable("AI_BASE_URL"),
        Environment.GetEnvironmentVariable("AI_API_KEY"), Environment.GetEnvironmentVariable("AI_MODEL") ?? "(select model)",
        typeof(AppConfig).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
}
