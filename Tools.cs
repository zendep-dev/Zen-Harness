using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZenHarness;

internal sealed record ToolDefinition(
    [property: JsonPropertyName("type")] string type,
    [property: JsonPropertyName("function")] ToolSpec function);
internal sealed record ToolSpec(
    [property: JsonPropertyName("name")] string name,
    [property: JsonPropertyName("description")] string description,
    [property: JsonPropertyName("parameters")] JsonElement parameters);
internal sealed record ToolContext(string Workspace, ApprovalPolicy Approvals);
internal delegate Task<string> ToolHandler(JsonElement arguments, CancellationToken cancellationToken);

internal sealed class ToolRegistry
{
    private readonly Dictionary<string, (ToolDefinition Definition, ToolHandler Handler, bool RequiresApproval)> _tools = new(StringComparer.Ordinal);
    private readonly ToolContext _context;
    public ToolRegistry(ToolContext context)
    {
        _context = context;
        Add("read_file", "Read a UTF-8 text file inside the workspace", "{\"path\":{\"type\":\"string\"}}",
            (a, _) => Task.FromResult(ReadFile(context.Workspace, Required(a, "path"))), false);
        Add("search_files", "Search text in workspace files", "{\"query\":{\"type\":\"string\"},\"glob\":{\"type\":\"string\"}}",
            (a, ct) => Task.FromResult(Search(context.Workspace, Required(a, "query"), Optional(a, "glob") ?? "**/*", ct)), false);
        Add("git_status", "Show git status", "{}", (_, ct) => Git(context.Workspace, ["status", "--short", "--branch"], ct), false);
        Add("git_diff", "Show git diff", "{\"staged\":{\"type\":\"boolean\"}}", (a, ct) => Git(context.Workspace,
            a.TryGetProperty("staged", out var staged) && staged.GetBoolean() ? ["diff", "--cached", "--", "."] : ["diff", "--", "."], ct), false);
        Add("write_file", "Create or replace a workspace file", "{\"path\":{\"type\":\"string\"},\"content\":{\"type\":\"string\"}}",
            (a, _) => Task.FromResult(WriteFile(context.Workspace, Required(a, "path"), Required(a, "content"))), true);
        Add("run_command", "Run a command in the workspace", "{\"command\":{\"type\":\"string\"},\"args\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}}",
            (a, ct) => RunCommand(context.Workspace, Required(a, "command"), a.TryGetProperty("args", out var args) ? args.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [], ct), true);
    }

    public IReadOnlyList<ToolDefinition> Definitions => _tools.Values.Select(x => x.Definition).ToArray();
    public async Task<string> ExecuteAsync(ToolCall call, CancellationToken ct)
    {
        if (!_tools.TryGetValue(call.Function.Name, out var tool)) return "Error: unknown tool.";
        using var args = JsonDocument.Parse(call.Function.Arguments, new JsonDocumentOptions { MaxDepth = 32 });
        if (tool.RequiresApproval && !_context.Approvals.Approve(call.Function.Name, Summarize(call.Function.Name, args.RootElement)))
            return "Tool denied by user.";
        try { return await tool.Handler(args.RootElement, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException)
        { return $"Tool error: {ex.Message}"; }
    }

    private void Add(string name, string description, string propertiesJson, ToolHandler handler, bool approval)
    {
        using var properties = JsonDocument.Parse(propertiesJson);
        var schema = JsonDocument.Parse($"{{\"type\":\"object\",\"properties\":{properties.RootElement.GetRawText()},\"required\":[],\"additionalProperties\":false}}").RootElement.Clone();
        _tools.Add(name, (new("function", new(name, description, schema)), handler, approval));
    }

    private static string Required(JsonElement a, string name) => a.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new ArgumentException($"Missing string argument: {name}");
    private static string? Optional(JsonElement a, string name) => a.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string Summarize(string name, JsonElement args) => Limit($"{name} {args.GetRawText()}", 300);

    private static string Resolve(string workspace, string relative)
    {
        if (Path.IsPathRooted(relative)) throw new ArgumentException("Absolute paths are not allowed.");
        if (relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(IsSensitiveName)) throw new ArgumentException("Sensitive paths are not available to tools.");
        var root = Path.GetFullPath(workspace) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(workspace, relative));
        if (!full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new ArgumentException("Path escapes workspace.");
        var current = Path.GetFullPath(workspace);
        var segments = Path.GetRelativePath(current, full).Split(Path.DirectorySeparatorChar);
        if (segments.Any(IsSensitiveName)) throw new ArgumentException("Sensitive paths are not available to tools.");
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (File.Exists(current) || Directory.Exists(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Symlink paths are not allowed.");
        }
        if (segments.Any(x => x is ".git" or ".zen-harness")) throw new ArgumentException("Sensitive metadata paths are not allowed.");
        return full;
    }

    private static string ReadFile(string workspace, string path)
    {
        var full = Resolve(workspace, path);
        if (!File.Exists(full)) throw new FileNotFoundException("File not found.");
        var info = new FileInfo(full);
        if (info.Length > 1024 * 1024) throw new IOException("File exceeds 1 MiB limit.");
        return File.ReadAllText(full);
    }

    private static string WriteFile(string workspace, string path, string content)
    {
        var full = Resolve(workspace, path);
        if (content.Length > 1024 * 1024) throw new IOException("Content exceeds 1 MiB limit.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return "File written.";
    }

    private static string Search(string workspace, string query, string glob, CancellationToken ct)
    {
        var matches = new List<string>();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(workspace));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (matches.Count >= 100) break;
            var directory = pending.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory).ToArray(); }
            catch (IOException) { continue; }
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry);
                if (name.StartsWith('.') || name is "bin" or "obj" or "node_modules" || IsSensitiveName(name)) continue;
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0) { pending.Push(entry); continue; }
                var relative = Path.GetRelativePath(workspace, entry);
                if (!GlobMatch(relative, glob) || new FileInfo(entry).Length > 512 * 1024) continue;
                try
                {
                    var lines = File.ReadLines(entry).Select((text, index) => (text, index)).Where(x => x.text.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(10);
                    matches.AddRange(lines.Select(x => $"{relative}:{x.index + 1}: {Limit(x.text, 240)}"));
                    if (matches.Count >= 100) break;
                }
                catch (IOException) { }
            }
        }
        return matches.Count == 0 ? "No matches." : string.Join('\n', matches);
    }

    private static bool GlobMatch(string path, string glob) => glob == "**/*" || glob == "*" || path.EndsWith(glob.TrimStart('*'), StringComparison.OrdinalIgnoreCase);
    private static bool IsSensitiveName(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower is ".env" or "id_rsa" or "id_ed25519" or "credentials" or "secrets.json" or "settings.json" ||
            lower.StartsWith(".env.", StringComparison.Ordinal) || lower.EndsWith(".pem", StringComparison.Ordinal) || lower.EndsWith(".key", StringComparison.Ordinal);
    }
    private static async Task<string> Git(string workspace, string[] args, CancellationToken ct) => await RunProcess(workspace, "git", args, ct);
    private static async Task<string> RunCommand(string workspace, string command, string[] args, CancellationToken ct)
    {
        if (Path.IsPathRooted(command) || command.Contains('/') || command.Contains('\\')) throw new ArgumentException("Command must be a program name, not a path.");
        return await RunProcess(workspace, command, args, ct);
    }
    private static async Task<string> RunProcess(string workspace, string command, string[] args, CancellationToken ct)
    {
        if (args.Length > 64 || args.Any(x => x.Length > 4096)) throw new ArgumentException("Command arguments exceed limits.");
        using var process = new Process { StartInfo = new ProcessStartInfo(command) { WorkingDirectory = workspace, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true } };
        process.StartInfo.Environment.Clear();
        process.StartInfo.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "";
        process.StartInfo.Environment["HOME"] = Environment.GetEnvironmentVariable("HOME") ?? "";
        process.StartInfo.Environment["SYSTEMROOT"] = Environment.GetEnvironmentVariable("SYSTEMROOT") ?? "";
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { try { process.Kill(true); } catch { } throw; }
        return Limit(await stdout + await stderr, 16 * 1024);
    }
    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
