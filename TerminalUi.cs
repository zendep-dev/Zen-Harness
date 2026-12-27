using System.Diagnostics;

namespace ZenHarness;

internal sealed class TerminalUi
{
    private const string Blue = "\u001b[38;2;72;142;224m";
    private const string Bright = "\u001b[38;2;145;205;255m";
    private const string Muted = "\u001b[38;2;112;132;160m";
    private const string Reset = "\u001b[0m";
    private static readonly string[] Logo = ["██████╗ ███████╗███╗   ██╗", "╚══██╔╝ ██╔════╝████╗  ██║", "  ██╔╝  █████╗  ██╔██╗ ██║", " ██╔╝   ██╔══╝  ██║╚██╗██║", "██████╗ ███████╗██║ ╚████║", "╚═════╝ ╚══════╝╚═╝  ╚═══╝"];

    public static void Initialize()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try { Console.Clear(); }
        catch (IOException) { Console.Write("\u001b[2J\u001b[H"); }
        catch (ArgumentOutOfRangeException) { Console.Write("\u001b[2J\u001b[H"); }
    }

    public void Header(ChatSession session, AppConfig config, long usedTokens = 0, int? contextLimit = null)
    {
        var width = Math.Clamp(GetWidth(), 40, 120);
        var logoWidth = Logo.Max(line => line.Length);
        foreach (var line in Logo)
            Console.WriteLine($"{Blue}{new string(' ', Math.Max(0, (width - logoWidth) / 2))}{line}{Reset}");
        var title = $"v{config.Version}  |  {session.Model}";
        Console.WriteLine($"{Bright}{Center(title, width)}{Reset}");
        Console.WriteLine($"{Muted}{Center(Environment.CurrentDirectory, width)}{Reset}");
        Console.WriteLine($"{Blue}{new string('─', width)}{Reset}");
        DrawContext(usedTokens, contextLimit, width);
        Console.WriteLine($"{Muted}session {session.Id}  ·  /help for commands{Reset}\n");
    }

    public void Prompt() => Console.Write($"{Bright}❯{Reset} ");
    public void BeginResponse() => Console.WriteLine($"{Muted}│ zen{Reset}");

    public void UserMessage(string text) => Console.WriteLine($"\n{Bright}you{Reset}\n{text}\n");

    public void ToolStart(string name) => Console.WriteLine($"{Blue}  ◇ {name}{Reset}");

    public void ToolResult(string text)
    {
        var shortText = text.Length > 240 ? text[..240] + "..." : text;
        Console.WriteLine($"{Muted}  {shortText.Replace("\n", "\n  ")}{Reset}");
    }

    public void HeaderNotice(string message) => Console.WriteLine($"{Muted}{message}{Reset}");

    public static void ShowExit(string sessionId)
    {
        Initialize();
        var width = Math.Clamp(GetWidth(), 40, 120);
        var height = 4;
        try { height = Math.Max(4, Console.WindowHeight); }
        catch (IOException) { }
        catch (ArgumentOutOfRangeException) { }
        var top = Math.Max(0, (height - 10) / 2);
        Console.Write(new string('\n', top));
        foreach (var line in new[] { "██████╗ ███████╗███╗   ██╗", "╚══██╔╝ ██╔════╝████╗  ██║", "  ██╔╝  █████╗  ██╔██╗ ██║", " ██╔╝   ██╔══╝  ██║╚██╗██║", "██████╗ ███████╗██║ ╚████║", "╚═════╝ ╚══════╝╚═╝  ╚═══╝" })
            Console.WriteLine($"{Blue}{Center(line, width)}{Reset}");
        Console.WriteLine();
        Console.WriteLine($"{Muted}{Center("Session saved · " + sessionId, width)}{Reset}");
        Console.WriteLine();
        Console.WriteLine($"{Bright}{Center("Continue this chat", width)}{Reset}");
        Console.WriteLine($"{Blue}{Center($"zen-harness -continue {sessionId}", width)}{Reset}");
        Console.WriteLine();
    }

    public void Status(ChatSession session, UsageStats usage, TimeSpan elapsed, int? contextLimit = null)
    {
        var rate = usage.CompletionTokens is > 0 && elapsed.TotalSeconds > 0
            ? usage.CompletionTokens.Value / elapsed.TotalSeconds : 0;
        var width = Math.Clamp(GetWidth(), 40, 120);
        var used = usage.PromptTokens.HasValue && usage.CompletionTokens.HasValue
            ? usage.PromptTokens.Value + usage.CompletionTokens.Value : (int?)null;
        var context = used.HasValue
            ? contextLimit.HasValue ? $"{used.Value:N0}/{contextLimit.Value:N0} used" : $"~{used.Value:N0} used · limit unknown"
            : "context n/a";
        var line = $"{session.Model}  ·  effort {session.Effort}  ·  {context}  ·  {rate:0.0} tok/s";
        Console.WriteLine($"{Blue}{new string('─', width)}{Reset}");
        Console.WriteLine($"{Muted}{line}{Reset}");
    }

    public void WriteAssistantText(string text)
    {
        Console.Write(text);
        Console.Out.Flush();
    }

    public void EndResponse(UsageStats usage, TimeSpan elapsed)
    {
        var tokens = usage.TotalTokens?.ToString("N0") ?? "n/a";
        var prompt = usage.PromptTokens?.ToString("N0") ?? "n/a";
        var completion = usage.CompletionTokens?.ToString("N0") ?? "n/a";
        Console.WriteLine($"{Muted}  usage {tokens} tokens  ·  prompt {prompt}  ·  output {completion}  ·  {elapsed.TotalSeconds:0.0}s{Reset}");
    }

    private static void DrawContext(long used, int? limit, int width)
    {
        const int barWidth = 24;
        var ratio = limit is > 0 ? Math.Clamp((double)used / limit.Value, 0, 1) : 0;
        var filled = limit.HasValue ? (int)Math.Round(ratio * barWidth) : 0;
        var bar = new string('█', filled) + new string('░', barWidth - filled);
        var label = limit.HasValue ? $"{used:N0}/{limit.Value:N0} used" : used > 0 ? $"~{used:N0} used · limit unknown" : "waiting for usage · limit unknown";
        Console.WriteLine($"{Bright}context{Reset}  {Blue}{bar}{Reset}  {label}");
        Console.WriteLine($"{Muted}{new string('─', width)}{Reset}");
    }

    private static string Center(string value, int width)
    {
        if (value.Length >= width) return value;
        return new string(' ', (width - value.Length) / 2) + value;
    }

    public static int GetWidth()
    {
        try { return Console.WindowWidth > 0 ? Console.WindowWidth : 80; }
        catch (IOException) { return 80; }
        catch (ArgumentOutOfRangeException) { return 80; }
    }
}
