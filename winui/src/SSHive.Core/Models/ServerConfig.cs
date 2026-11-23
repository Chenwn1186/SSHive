using System.Text.Json.Serialization;

namespace SSHive.Core.Models;

/// <summary>
/// 服务器连接配置。
/// <para>
/// 密码 / 私钥 / 口令属于敏感信息，<b>不</b>随本对象持久化（见 <c>SecretStore</c>）；
/// 运行期由 <c>SecretStore</c> 回填到 <see cref="Password"/> 等属性上。
/// </para>
/// <para>JSON 字段名与 Flutter 版完全一致，保证旧配置可直接迁移、两边可互读。</para>
/// </summary>
public sealed class ServerConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = NewId();

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("host")]
    public string Host { get; set; } = string.Empty;

    [JsonPropertyName("port")]
    public int Port { get; set; } = 22;

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    /// <summary><c>password</c> = 密码登录；<c>key</c> = 私钥登录。</summary>
    [JsonPropertyName("authType")]
    public string AuthType { get; set; } = "password";

    [JsonPropertyName("keepaliveSeconds")]
    public int KeepaliveSeconds { get; set; } = 30;

    [JsonPropertyName("autoConnect")]
    public bool AutoConnect { get; set; }

    [JsonPropertyName("autoReconnect")]
    public bool AutoReconnect { get; set; } = true;

    /// <summary>主机密钥指纹（TOFU，首次连接记录，格式 <c>SHA256:xxx</c>）。</summary>
    [JsonPropertyName("hostFingerprint")]
    public string? HostFingerprint { get; set; }

    /// <summary>SOCKS5 动态转发端口（0 = 关闭）。</summary>
    [JsonPropertyName("socksPort")]
    public int SocksPort { get; set; }

    [JsonIgnore]
    public string? Password { get; set; }

    [JsonIgnore]
    public string? PrivateKey { get; set; }

    [JsonIgnore]
    public string? Passphrase { get; set; }

    [JsonIgnore]
    public bool UseKey => string.Equals(AuthType, "key", StringComparison.OrdinalIgnoreCase);

    /// <summary>卡片/日志里显示的名字：没起名就用主机。</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Host : Name;

    public ServerConfig Copy() => new()
    {
        Id = Id,
        Name = Name,
        Host = Host,
        Port = Port,
        Username = Username,
        AuthType = AuthType,
        KeepaliveSeconds = KeepaliveSeconds,
        AutoConnect = AutoConnect,
        AutoReconnect = AutoReconnect,
        HostFingerprint = HostFingerprint,
        SocksPort = SocksPort,
        Password = Password,
        PrivateKey = PrivateKey,
        Passphrase = Passphrase,
    };

    private static string NewId() =>
        $"srv_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{DateTime.Now.Microsecond % 100000}";
}
