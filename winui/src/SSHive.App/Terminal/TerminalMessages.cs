using System.Text.Json;

namespace SSHive.App.Terminal;

/// <summary>
/// 终端宿主页发来的消息（JS → 原生）。字段与 <c>Terminal/terminal.js</c> 一致。
/// 抽成独立类型是为了能单测解析逻辑，不必启动 WebView。
/// </summary>
public sealed record TerminalMessage(
    string Type,
    string? Text = null,
    int Columns = 0,
    int Rows = 0,
    int Chunks = 0,
    int Bytes = 0,
    int Total = 0)
{
    public static TerminalMessage Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var type = root.TryGetProperty("t", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString() ?? "unknown"
            : "unknown";

        return new TerminalMessage(
            type,
            Text: GetString(root, "v"),
            Columns: GetInt(root, "cols"),
            Rows: GetInt(root, "rows"),
            Chunks: GetInt(root, "chunks"),
            Bytes: GetInt(root, "bytes"),
            Total: GetInt(root, "total"));
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static int GetInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
        {
            return 0;
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt32(out var value) => value,
            JsonValueKind.String when int.TryParse(element.GetString(), out var parsed) => parsed,
            _ => 0,
        };
    }
}

/// <summary>原生 → JS 的信封序列化（只做这一件事，保证两边字段名一致）。</summary>
public static class TerminalEnvelope
{
    public static string Data(string base64) => JsonSerializer.Serialize(new { t = "d", v = base64 });

    public static string Paste(string base64) => JsonSerializer.Serialize(new { t = "p", v = base64 });

    public static string Command(string command) => JsonSerializer.Serialize(new { t = "c", v = command });

    public static string ScrollSensitivity(int multiplier) => JsonSerializer.Serialize(new { t = "s", v = multiplier });

    public static string Theme(object theme) => JsonSerializer.Serialize(new { t = "theme", v = theme });
}
