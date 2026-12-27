using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

var baseUrl = Environment.GetEnvironmentVariable("AI_BASE_URL");
var apiKey = Environment.GetEnvironmentVariable("AI_API_KEY");
var model = Environment.GetEnvironmentVariable("AI_MODEL") ?? "(select model)";
Console.OutputEncoding = System.Text.Encoding.UTF8;

if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
{
    Console.Error.WriteLine("Set AI_BASE_URL and AI_API_KEY before starting.");
    return 1;
}
if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint) ||
    (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp))
{
    Console.Error.WriteLine("AI_BASE_URL must be an absolute HTTP(S) URL.");
    return 1;
}

using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
client.Timeout = Timeout.InfiniteTimeSpan;
client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
var messages = new List<ChatMessage>();
DrawHeader(model);

while (true)
{
    Console.Write("\u001b[38;2;111;171;235m❯\u001b[0m ");
    var input = Console.ReadLine();
    if (input is null || input.Trim() is "/exit" or "/quit") break;
    if (string.IsNullOrWhiteSpace(input)) continue;
    if (input.Trim() == "/model list")
    {
        await ListModels(client, endpoint);
        continue;
    }
    if (input.StartsWith("/model ", StringComparison.Ordinal))
    {
        var requested = input[7..].Trim();
        if (requested.Length == 0) Console.WriteLine($"Current model: {model}");
        else { model = requested; Console.WriteLine($"Model set to {model}"); }
        continue;
    }

    messages.Add(new("user", input));
    Console.WriteLine("\u001b[38;5;245m│ you\u001b[0m");
    Console.WriteLine($"  {input}\n");
    Console.WriteLine("\u001b[38;5;245m│ zen\u001b[0m");
    try
    {
        var answer = await StreamChat(client, endpoint, model, messages);
        messages.Add(new("assistant", answer));
    }
    catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException)
    {
        messages.RemoveAt(messages.Count - 1);
        Console.WriteLine($"\n\u001b[31mRequest failed: {SafeMessage(ex)}\u001b[0m");
    }
}
return 0;

static void DrawHeader(string model)
{
    var width = Math.Clamp(Console.WindowWidth - 4, 36, 96);
    const string blue = "\u001b[38;2;42;112;190m";
    const string brightBlue = "\u001b[38;2;111;171;235m";
    const string muted = "\u001b[38;2;123;145;174m";
    const string reset = "\u001b[0m";
    var directory = Truncate(Environment.CurrentDirectory, width - 4);
    var details = Truncate($"v0.1.1 | by zendep | {model}", width - 4);
    var title = "ZEN-HARNESS";

    Console.WriteLine($"{blue}┌{new string('─', width)}┐{reset}");
    Console.WriteLine($"{blue}│{reset}  {brightBlue}\u001b[1m{title}{reset}{new string(' ', Math.Max(0, width - title.Length - 2))}{blue}│{reset}");
    WriteHeaderLine($"{muted}{details}{reset}", details.Length, width, blue, reset);
    WriteHeaderLine($"{muted}{directory}{reset}", directory.Length, width, blue, reset);
    Console.WriteLine($"{blue}└{new string('─', width)}┘{reset}");
    Console.WriteLine("\u001b[38;2;123;145;174m/model list  ·  /model <id>  ·  /exit\u001b[0m\n");
}

static void WriteHeaderLine(string text, int visibleLength, int width, string blue, string reset)
    => Console.WriteLine($"{blue}│{reset}  {text}{new string(' ', Math.Max(0, width - visibleLength - 2))}{blue}│{reset}");

static string Truncate(string value, int maxLength)
    => value.Length <= maxLength ? value : "..." + value[^(maxLength - 3)..];

static async Task<string> StreamChat(HttpClient client, Uri baseUri, string model, List<ChatMessage> messages)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, BuildEndpoint(baseUri, "chat/completions"));
    request.Content = JsonContent.Create(new { model, messages, stream = true });
    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    if (!response.IsSuccessStatusCode)
    {
        var body = await response.Content.ReadAsStringAsync();
        throw new HttpRequestException($"HTTP {(int)response.StatusCode}: {Limit(Redact(body), 500)}");
    }

    await using var stream = await response.Content.ReadAsStreamAsync();
    using var reader = new StreamReader(stream);
    var result = new StringBuilder();
    while (await reader.ReadLineAsync() is { } line)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
        var data = line[5..].Trim();
        if (data == "[DONE]") break;
        using var json = JsonDocument.Parse(data);
        if (!json.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
        var delta = choices[0].GetProperty("delta");
        if (!delta.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String) continue;
        var text = content.GetString();
        if (text is null) continue;
        Console.Write(text);
        result.Append(text);
    }
    Console.WriteLine();
    return result.ToString();
}

static async Task ListModels(HttpClient client, Uri baseUri)
{
    try
    {
        using var response = await client.GetAsync(BuildEndpoint(baseUri, "models"));
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"Model listing failed (HTTP {(int)response.StatusCode}).");
            return;
        }
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        if (!json.RootElement.TryGetProperty("data", out var data))
        {
            Console.WriteLine("Provider response has no model list.");
            return;
        }
        foreach (var item in data.EnumerateArray())
            if (item.TryGetProperty("id", out var id)) Console.WriteLine(id.GetString());
    }
    catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException)
    {
        Console.WriteLine($"Model listing failed: {SafeMessage(ex)}");
    }
}

static Uri BuildEndpoint(Uri baseUri, string path)
{
    var root = baseUri.AbsoluteUri.TrimEnd('/');
    if (!root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root += "/v1";
    return new Uri($"{root}/{path}");
}

static string SafeMessage(Exception ex)
    => Limit(Redact(ex.Message), 500);

static string Redact(string text)
{
    var key = Environment.GetEnvironmentVariable("AI_API_KEY");
    return string.IsNullOrEmpty(key) ? text : text.Replace(key, "[redacted]", StringComparison.Ordinal);
}

static string Limit(string text, int length) => text.Length <= length ? text : text[..length] + "...";

sealed record ChatMessage(string role, string content);
