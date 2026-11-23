using System.Security.Cryptography;
using System.Text.Json;
using SSHive.Core.Logging;
using SSHive.Core.Models;

namespace SSHive.Core.Storage;

/// <summary>一次旧版数据导入的结果（只含计数，绝不包含任何凭据内容）。</summary>
public sealed record LegacyImportResult(
    bool Imported,
    int Servers,
    int Tunnels,
    int WebSessions,
    string? Message = null);

/// <summary>
/// 旧版（Flutter）配置迁移。
/// <para>
/// 旧版使用 <c>flutter_secure_storage_windows</c> 4.x 的 <c>DpapiJsonFileMapStorage</c>：
/// 整份"key → value 字符串"映射序列化为 JSON，用 <b>DPAPI CurrentUser、无附加熵</b>
/// 加密后写入 <c>%APPDATA%\com.chenwnx\SSHive\flutter_secure_storage.dat</c>。
/// </para>
/// <para>
/// 旧版把服务器的 <c>password/privateKey/passphrase</c> 一起序列化在
/// <c>sshagent_servers</c> 的 JSON 里，因此这里导入后要立即拆到 <see cref="SecretStore"/>，
/// 不留在明文配置文件中。
/// </para>
/// <para>迁移只读旧文件，不修改、不删除它（用户可能还要回退到旧版）。</para>
/// </summary>
public sealed class LegacyFlutterStore
{
    private const string ServersKey = "sshagent_servers";
    private const string TunnelsKey = "sshagent_tunnels";
    private const string WebSessionsKey = "sshagent_web_sessions";
    private const string ViewerFontKey = "sshagent_viewer_font";
    private const string ViewerScrollKey = "sshagent_viewer_scroll_factor";
    private const string WebScrollKey = "sshagent_web_scroll_multiplier";
    private const string TerminalScrollKey = "sshagent_terminal_scroll_multiplier";
    private const string DownloadDirKey = "sshagent_download_dir";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _dataFilePath;

    public LegacyFlutterStore(string? dataFilePath = null) =>
        _dataFilePath = dataFilePath ?? AppPaths.LegacySecureStoreFile;

    public string DataFilePath => _dataFilePath;

    public bool Exists => File.Exists(_dataFilePath);

    /// <summary>
    /// 读取并解密旧版数据文件。文件不存在/无法解密/JSON 非法时返回 null（不抛异常）。
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>?> TryReadAllAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_dataFilePath))
        {
            return null;
        }

        try
        {
            var encrypted = await File.ReadAllBytesAsync(_dataFilePath, ct).ConfigureAwait(false);
            if (encrypted.Length == 0)
            {
                return null;
            }

            // 旧版：CryptProtectData(..., entropy: null, flags: 0) → DPAPI CurrentUser、无附加熵
            var plain = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(plain, JsonOptions);
            return map;
        }
        catch (CryptographicException ex)
        {
            LogBus.Instance.Warn("Migrate", $"旧版配置无法解密（可能换了 Windows 用户）：{ex.Message}");
            return null;
        }
        catch (JsonException ex)
        {
            LogBus.Instance.Warn("Migrate", $"旧版配置格式不正确：{ex.Message}");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogBus.Instance.Warn("Migrate", $"读取旧版配置失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 把旧版数据导入到 <paramref name="settings"/> 与 <paramref name="secrets"/>。
    /// 调用方负责在成功后持久化两者。
    /// </summary>
    public async Task<LegacyImportResult> ImportAsync(
        AppSettings settings,
        SecretStore secrets,
        CancellationToken ct = default)
    {
        var map = await TryReadAllAsync(ct).ConfigureAwait(false);
        if (map is null)
        {
            return new LegacyImportResult(false, 0, 0, 0, "未找到可用的旧版配置");
        }

        var importedServers = new List<LegacyServerDto>();
        if (map.TryGetValue(ServersKey, out var serversJson) && !string.IsNullOrWhiteSpace(serversJson))
        {
            try
            {
                importedServers = JsonSerializer.Deserialize<List<LegacyServerDto>>(serversJson, JsonOptions) ?? new();
            }
            catch (JsonException ex)
            {
                LogBus.Instance.Warn("Migrate", $"服务器列表解析失败：{ex.Message}");
            }
        }

        var importedTunnels = new List<TunnelConfig>();
        if (map.TryGetValue(TunnelsKey, out var tunnelsJson) && !string.IsNullOrWhiteSpace(tunnelsJson))
        {
            try
            {
                importedTunnels = JsonSerializer.Deserialize<List<TunnelConfig>>(tunnelsJson, JsonOptions) ?? new();
            }
            catch (JsonException ex)
            {
                LogBus.Instance.Warn("Migrate", $"隧道列表解析失败：{ex.Message}");
            }
        }

        // 合并：按 id 去重（不覆盖用户在新版里已经改过的同名条目）
        var existingServerIds = settings.Servers.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var dto in importedServers.Where(s => !string.IsNullOrEmpty(s.Id) && !existingServerIds.Contains(s.Id)))
        {
            var server = dto.ToServerConfig();

            // 旧版把敏感字段一起序列化在服务器 JSON 里 → 立即拆到凭据存储
            if (!string.IsNullOrEmpty(dto.Password) ||
                !string.IsNullOrEmpty(dto.PrivateKey) ||
                !string.IsNullOrEmpty(dto.Passphrase))
            {
                secrets.Set(server.Id, new ServerSecret
                {
                    Password = dto.Password,
                    PrivateKey = dto.PrivateKey,
                    Passphrase = dto.Passphrase,
                });
            }

            settings.Servers.Add(server);
        }

        var existingTunnelIds = settings.Tunnels.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var tunnel in importedTunnels.Where(t => !existingTunnelIds.Contains(t.Id)))
        {
            settings.Tunnels.Add(tunnel);
        }

        // 偏好项（旧版是独立的字符串键）
        var preferences = settings.Preferences;
        if (map.TryGetValue(ViewerFontKey, out var font) && !string.IsNullOrWhiteSpace(font))
        {
            preferences.ViewerFontKey = font;
        }

        if (map.TryGetValue(ViewerScrollKey, out var viewerScroll) &&
            double.TryParse(viewerScroll, out var factor) && factor > 0 && factor <= 8)
        {
            preferences.ViewerScrollFactor = factor;
        }

        if (map.TryGetValue(WebScrollKey, out var webScroll) && int.TryParse(webScroll, out var webMultiplier))
        {
            preferences.WebScrollMultiplier = Math.Clamp(webMultiplier, 1, 10);
        }

        if (map.TryGetValue(TerminalScrollKey, out var terminalScroll) &&
            int.TryParse(terminalScroll, out var terminalMultiplier))
        {
            preferences.TerminalScrollMultiplier = Math.Clamp(terminalMultiplier, 1, 10);
        }

        if (map.TryGetValue(DownloadDirKey, out var downloadDir) && !string.IsNullOrWhiteSpace(downloadDir))
        {
            preferences.DownloadDirectory = downloadDir;
        }

        var webSessions = 0;
        if (map.TryGetValue(WebSessionsKey, out var webSessionsJson) && !string.IsNullOrWhiteSpace(webSessionsJson))
        {
            try
            {
                var state = JsonSerializer.Deserialize<WebSessionsState>(webSessionsJson, JsonOptions);
                if (state is not null)
                {
                    settings.Preferences.WebSessions = state;
                    webSessions = state.Sessions.Count;
                }
            }
            catch (JsonException ex)
            {
                LogBus.Instance.Debug("Migrate", $"网页标签状态解析失败（忽略）：{ex.Message}");
            }
        }

        var serverCount = settings.Servers.Count;
        var tunnelCount = settings.Tunnels.Count;
        LogBus.Instance.Info(
            "Migrate",
            $"已从旧版导入：服务器 {serverCount} 个、隧道 {tunnelCount} 条、网页标签 {webSessions} 个" +
            $"（来源：{_dataFilePath}）");

        return new LegacyImportResult(true, serverCount, tunnelCount, webSessions);
    }

    /// <summary>把内存中的 JSON 映射加密写成旧版格式（仅测试与导出用）。</summary>
    internal static byte[] ProtectForTest(IReadOnlyDictionary<string, string> map)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(map);
        return ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser);
    }

    /// <summary>
    /// 旧版服务器 JSON 的映射（包含敏感字段）。<see cref="ServerConfig"/> 上的
    /// <c>Password/PrivateKey/Passphrase</c> 标了 <c>JsonIgnore</c>，所以导入必须走 DTO。
    /// </summary>
    private sealed class LegacyServerDto
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public string? Host { get; set; }

        public int Port { get; set; } = 22;

        public string? Username { get; set; }

        public string? AuthType { get; set; }

        public string? Password { get; set; }

        public string? PrivateKey { get; set; }

        public string? Passphrase { get; set; }

        public int KeepaliveSeconds { get; set; } = 30;

        public bool AutoConnect { get; set; }

        public bool AutoReconnect { get; set; } = true;

        public string? HostFingerprint { get; set; }

        public int SocksPort { get; set; }

        public ServerConfig ToServerConfig() => new()
        {
            Id = string.IsNullOrEmpty(Id) ? $"srv_{Guid.NewGuid():N}" : Id,
            Name = Name ?? string.Empty,
            Host = Host ?? string.Empty,
            Port = Port,
            Username = Username ?? string.Empty,
            AuthType = string.IsNullOrEmpty(AuthType) ? "password" : AuthType,
            KeepaliveSeconds = KeepaliveSeconds,
            AutoConnect = AutoConnect,
            AutoReconnect = AutoReconnect,
            HostFingerprint = HostFingerprint,
            SocksPort = SocksPort,
        };
    }
}
