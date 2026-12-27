using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZenHarness;

internal sealed class TerminalUi
{
    private static string Blue = "\u001b[38;2;72;142;224m";
    private static string Bright = "\u001b[38;2;145;205;255m";
    private static string Muted = "\u001b[38;2;112;132;160m";
    private static string Reset = "\u001b[0m";
    private static readonly string[] Logo = ["██████╗ ███████╗███╗   ██╗", "╚══██╔╝ ██╔════╝████╗  ██║", "  ██╔╝  █████╗  ██╔██╗ ██║", " ██╔╝   ██╔══╝  ██║╚██╗██║", "██████╗ ███████╗██║ ╚████║", "╚═════╝ ╚══════╝╚═╝  ╚═══╝"];

    public static void Initialize()
    {
        ConfigureTerminal();
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try { Console.Clear(); }
        catch (IOException) { if (AnsiEnabled) Console.Write("\u001b[2J\u001b[H"); }
        catch (ArgumentOutOfRangeException) { if (AnsiEnabled) Console.Write("\u001b[2J\u001b[H"); }
    }

    private static bool AnsiEnabled { get; set; } = true;

    private static void ConfigureTerminal()
    {
        AnsiEnabled = !RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || EnableWindowsVirtualTerminal();
        if (AnsiEnabled) return;

        Blue = Bright = Muted = Reset = string.Empty;
    }

    private static bool EnableWindowsVirtualTerminal()
    {
        const int stdOutputHandle = -11;
        const uint enableVirtualTerminalProcessing = 0x0004;
        var handle = GetStdHandle(stdOutputHandle);
        if (handle == nint.Zero || handle == new nint(-1)) return false;
        if (!GetConsoleMode(handle, out var mode)) return false;
        return SetConsoleMode(handle, mode | enableVirtualTerminalProcessing);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(nint consoleHandle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(nint consoleHandle, uint mode);

    public void Header(ChatSession session, AppConfig config)
    {
        var width = Math.Clamp(GetWidth(), 40, 120);
        var logoWidth = Logo.Max(line => line.Length);
        foreach (var line in Logo)
            Console.WriteLine($"{Blue}{new string(' ', Math.Max(0, (width - logoWidth) / 2))}{line}{Reset}");
        var title = $"v{config.Version}  |  {session.Model}";
        Console.WriteLine($"{Bright}{Center(title, width)}{Reset}");
        Console.WriteLine($"{Muted}{Center(Environment.CurrentDirectory, width)}{Reset}");
        Console.WriteLine($"{Blue}{new string('─', width)}{Reset}");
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
        var lines = new List<string> { "", "██████╗ ███████╗███╗   ██╗", "╚══██╔╝ ██╔════╝████╗  ██║", "  ██╔╝  █████╗  ██╔██╗ ██║", " ██╔╝   ██╔══╝  ██║╚██╗██║", "██████╗ ███████╗██║ ╚████║", "╚═════╝ ╚══════╝╚═╝  ╚═══╝", "", "Session saved · " + sessionId, "", "CONTINUE THIS CHAT", $"zen-harness -continue {sessionId}", "" };
        Console.Write(new string('\n', Math.Max(0, (height - lines.Count) / 2)));
        foreach (var line in lines)
        {
            var color = line.StartsWith("zen-harness ", StringComparison.Ordinal) ? Bright : line.StartsWith("CONTINUE", StringComparison.Ordinal) ? Bright : Blue;
            Console.WriteLine($"{color}{Center(line, width)}{Reset}");
        }
    }

    public void Status(ChatSession session, UsageStats usage, TimeSpan elapsed)
    {
        var rate = usage.CompletionTokens is > 0 && elapsed.TotalSeconds > 0
            ? usage.CompletionTokens.Value / elapsed.TotalSeconds : 0;
        var width = Math.Clamp(GetWidth(), 40, 120);
        var tokens = usage.TotalTokens?.ToString("N0") ?? "n/a";
        var line = $"{session.Model}  ·  effort {session.Effort}  ·  {tokens} tokens  ·  {rate:0.0} tok/s";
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
