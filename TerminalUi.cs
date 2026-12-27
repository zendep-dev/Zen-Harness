using System.Diagnostics;

namespace ZenHarness;

internal sealed class TerminalUi
{
    private const string Blue = "\u001b[38;2;72;142;224m";
    private const string Bright = "\u001b[38;2;145;205;255m";
    private const string Muted = "\u001b[38;2;112;132;160m";
    private const string Reset = "\u001b[0m";

    public static void Initialize()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try { Console.Clear(); }
        catch (IOException) { Console.Write("\u001b[2J\u001b[H"); }
        catch (ArgumentOutOfRangeException) { Console.Write("\u001b[2J\u001b[H"); }
    }

    public void Header(ChatSession session, AppConfig config, long totalTokens = 0)
    {
        Console.WriteLine($"{Blue}ZEN-HARNESS{Reset}  {Muted}v{config.Version}  |  {session.Model}  |  effort: {session.Effort}  |  total: {totalTokens} tokens{Reset}");
        Console.WriteLine($"{Blue}{new string('─', Math.Clamp(GetWidth(), 32, 100) - 1)}{Reset}");
        Console.WriteLine($"{Muted}Session {session.Id}  |  /help  /effort  /model  /exit{Reset}\n");
    }

    public void Prompt() => Console.Write($"{Bright}❯{Reset} ");
    public void BeginResponse() => Console.WriteLine($"{Muted}│ zen{Reset}");

    public void WriteAssistantText(string text)
    {
        Console.Write(text);
        Console.Out.Flush();
    }

    public void EndResponse(UsageStats usage, TimeSpan elapsed)
    {
        Console.WriteLine();
        var rate = usage.CompletionTokens is > 0 && elapsed.TotalSeconds > 0
            ? usage.CompletionTokens.Value / elapsed.TotalSeconds : 0;
        var tokens = usage.TotalTokens?.ToString() ?? "n/a";
        var prompt = usage.PromptTokens?.ToString() ?? "n/a";
        var completion = usage.CompletionTokens?.ToString() ?? "n/a";
        Console.WriteLine($"{Muted}└─ tokens {tokens} (prompt {prompt}, output {completion})  |  {rate:0.0} tok/s{Reset}\n");
    }

    public static int GetWidth()
    {
        try { return Console.WindowWidth > 0 ? Console.WindowWidth : 80; }
        catch (IOException) { return 80; }
        catch (ArgumentOutOfRangeException) { return 80; }
    }
}
