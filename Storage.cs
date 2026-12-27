using System.Text.Json;

namespace ZenHarness;

internal static class LocalPaths
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".zen-harness");
    public static string Sessions => Path.Combine(Root, "sessions");
    public static string Settings => Path.Combine(Root, "settings.json");
}

internal sealed class SessionStore
{
    public ChatSession? Load(string id)
    {
        if (id.Length is < 8 or > 64 || id.Any(c => !char.IsAsciiHexDigit(c))) return null;
        var path = Path.Combine(LocalPaths.Sessions, id + ".json");
        try { return JsonSerializer.Deserialize(File.ReadAllText(path), HarnessJsonContext.Default.ChatSession); }
        catch (IOException) { return null; }
        catch (JsonException) { return null; }
    }

    public void Save(ChatSession session)
    {
        Directory.CreateDirectory(LocalPaths.Sessions);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(LocalPaths.Sessions, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(LocalPaths.Sessions, session.Id + ".json");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(session, HarnessJsonContext.Default.ChatSession));
        File.Move(temp, path, true);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}

internal sealed class ApprovalSettings { public bool AlwaysAllowTools { get; set; } public string Workspace { get; set; } = ""; }

internal sealed class ApprovalPolicy
{
    private ApprovalSettings _settings = ReadSettings();
    private readonly string _workspace = Path.GetFullPath(Environment.CurrentDirectory);
    public bool AlwaysAllow => _settings.AlwaysAllowTools && _settings.Workspace == _workspace;
    public bool Approve(string tool, string summary)
    {
        if (AlwaysAllow) return true;
        Console.Write($"\n\u001b[33mAllow {tool}: {summary}? [y/N/a=always allow] \u001b[0m");
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        if (answer == "a") { SetAlwaysAllow(true); return true; }
        return answer is "y" or "yes";
    }

    public void SetAlwaysAllow(bool value)
    {
        _settings = new() { AlwaysAllowTools = value, Workspace = _workspace };
        Directory.CreateDirectory(LocalPaths.Root);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(LocalPaths.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(LocalPaths.Settings, JsonSerializer.Serialize(_settings, HarnessJsonContext.Default.ApprovalSettings));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(LocalPaths.Settings, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static ApprovalSettings ReadSettings()
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(LocalPaths.Settings), HarnessJsonContext.Default.ApprovalSettings) ?? new(); }
        catch { return new(); }
    }
}

internal sealed record AgentProfile(string Name, string Instructions);

internal static class AgentProfiles
{
    private static readonly string Pathname = Path.Combine(LocalPaths.Root, "agents.json");
    public static List<AgentProfile> Load()
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(Pathname), HarnessJsonContext.Default.ListAgentProfile) ?? []; }
        catch { return []; }
    }
    public static void Create(string name, string instructions)
    {
        if (name.Length is < 1 or > 32 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) throw new ArgumentException("Invalid agent name.");
        var profiles = Load();
        profiles.RemoveAll(x => x.Name == name);
        profiles.Add(new(name, instructions));
        Directory.CreateDirectory(LocalPaths.Root);
        File.WriteAllText(Pathname, JsonSerializer.Serialize(profiles, HarnessJsonContext.Default.ListAgentProfile));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Pathname, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}

internal static class SecretRedactor
{
    public static string Redact(string value, string? secret) => string.IsNullOrEmpty(secret) ? value : value.Replace(secret, "[redacted]", StringComparison.Ordinal);
}
