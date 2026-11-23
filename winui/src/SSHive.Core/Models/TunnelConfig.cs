using System.Globalization;
using System.Text.Json.Serialization;

namespace SSHive.Core.Models;

/// <summary>端口转发隧道：本地端口 → 远端 <c>remoteHost:remotePort</c>（经由 SSH 连接）。</summary>
public sealed class TunnelConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = NewId();

    [JsonPropertyName("serverId")]
    public string ServerId { get; set; } = string.Empty;

    /// <summary>隧道名称（如 "SD WebUI"）。</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>本地监听端口；只绑 127.0.0.1。</summary>
    [JsonPropertyName("localPort")]
    public int LocalPort { get; set; } = 8080;

    /// <summary>远端目标主机（相对 SSH 服务器而言，通常为 127.0.0.1）。</summary>
    [JsonPropertyName("remoteHost")]
    public string RemoteHost { get; set; } = "127.0.0.1";

    [JsonPropertyName("remotePort")]
    public int RemotePort { get; set; } = 8080;

    /// <summary>服务器连接成功后自动启动该隧道。</summary>
    [JsonPropertyName("autoStart")]
    public bool AutoStart { get; set; } = true;

    /// <summary>隧道启动后自动打开 WebUI（可选）。</summary>
    [JsonPropertyName("openOnStart")]
    public bool OpenOnStart { get; set; } = true;

    [JsonIgnore]
    public string Summary =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"127.0.0.1:{LocalPort} → {RemoteHost}:{RemotePort}");

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Summary : Name;

    public TunnelConfig Copy() => new()
    {
        Id = Id,
        ServerId = ServerId,
        Name = Name,
        LocalPort = LocalPort,
        RemoteHost = RemoteHost,
        RemotePort = RemotePort,
        AutoStart = AutoStart,
        OpenOnStart = OpenOnStart,
    };

    private static string NewId() =>
        $"tun_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{DateTime.Now.Microsecond % 100000}";
}
