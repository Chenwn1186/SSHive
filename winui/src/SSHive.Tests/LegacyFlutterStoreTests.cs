using System.Text.Json;
using SSHive.Core.Storage;
using Xunit;

namespace SSHive.Tests;

/// <summary>
/// 旧版（Flutter）配置迁移：格式为 DPAPI(CurrentUser, 无熵) 包裹的 JSON map。
/// 这里用同一算法造夹具，验证解析、字段映射、凭据拆分与幂等。
/// </summary>
public sealed class LegacyFlutterStoreTests : IDisposable
{
    private readonly string _dir;

    public LegacyFlutterStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "sshive-legacy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string WriteLegacyFile(Dictionary<string, string> map)
    {
        var path = Path.Combine(_dir, "flutter_secure_storage.dat");
        File.WriteAllBytes(path, LegacyFlutterStore.ProtectForTest(map));
        return path;
    }

    [Fact]
    public async Task 导入服务器隧道与偏好并拆分凭据()
    {
        var serversJson = JsonSerializer.Serialize(new object[]
        {
            new
            {
                id = "srv_1",
                name = "测试机",
                host = "example.com",
                port = 2222,
                username = "user",
                authType = "password",
                password = "p@ssw0rd",
                privateKey = (string?)null,
                passphrase = (string?)null,
                keepaliveSeconds = 30,
                autoConnect = true,
                autoReconnect = true,
                hostFingerprint = "SHA256:abc",
                socksPort = 1080,
            },
        });
        var tunnelsJson = JsonSerializer.Serialize(new object[]
        {
            new
            {
                id = "tun_1",
                serverId = "srv_1",
                name = "WebUI",
                localPort = 8080,
                remoteHost = "127.0.0.1",
                remotePort = 80,
                autoStart = true,
                openOnStart = false,
            },
        });
        var webSessionsJson = JsonSerializer.Serialize(new
        {
            activeIndex = 0,
            sessions = new[] { new { url = "http://127.0.0.1:8080/", title = "WebUI", tunnelId = "tun_1" } },
        });

        var path = WriteLegacyFile(new Dictionary<string, string>
        {
            ["sshagent_servers"] = serversJson,
            ["sshagent_tunnels"] = tunnelsJson,
            ["sshagent_web_sessions"] = webSessionsJson,
            ["sshagent_web_scroll_multiplier"] = "2",
            ["sshagent_terminal_scroll_multiplier"] = "3",
            ["sshagent_viewer_scroll_factor"] = "1.5",
            ["sshagent_download_dir"] = @"D:\Downloads",
        });

        var settings = new AppSettings();
        var secrets = new SecretStore(Path.Combine(_dir, "secrets.dat"));

        var result = await new LegacyFlutterStore(path).ImportAsync(settings, secrets);

        Assert.True(result.Imported);
        var server = Assert.Single(settings.Servers);
        Assert.Equal("srv_1", server.Id);
        Assert.Equal(2222, server.Port);
        Assert.Equal("SHA256:abc", server.HostFingerprint);
        Assert.Equal(1080, server.SocksPort);

        // 凭据必须进 SecretStore，而不是留在配置对象里
        var secret = secrets.Get("srv_1");
        Assert.NotNull(secret);
        Assert.Equal("p@ssw0rd", secret!.Password);

        var tunnel = Assert.Single(settings.Tunnels);
        Assert.Equal(8080, tunnel.LocalPort);
        Assert.Equal("WebUI", tunnel.Name);

        Assert.Equal(2, settings.Preferences.WebScrollMultiplier);
        Assert.Equal(3, settings.Preferences.TerminalScrollMultiplier);
        Assert.Equal(1.5, settings.Preferences.ViewerScrollFactor);
        Assert.Equal(@"D:\Downloads", settings.Preferences.DownloadDirectory);
        Assert.Single(settings.Preferences.WebSessions!.Sessions);
    }

    [Fact]
    public async Task 重复导入不产生重复条目()
    {
        var serversJson = JsonSerializer.Serialize(new object[]
        {
            new { id = "srv_1", host = "h", username = "u", authType = "password", port = 22 },
        });
        var path = WriteLegacyFile(new Dictionary<string, string> { ["sshagent_servers"] = serversJson });

        var settings = new AppSettings();
        var secrets = new SecretStore(Path.Combine(_dir, "secrets.dat"));
        var store = new LegacyFlutterStore(path);

        await store.ImportAsync(settings, secrets);
        await store.ImportAsync(settings, secrets);

        Assert.Single(settings.Servers);
    }

    [Fact]
    public async Task 文件不存在时安全返回()
    {
        var settings = new AppSettings();
        var secrets = new SecretStore(Path.Combine(_dir, "secrets.dat"));

        var result = await new LegacyFlutterStore(Path.Combine(_dir, "nope.dat")).ImportAsync(settings, secrets);

        Assert.False(result.Imported);
        Assert.Empty(settings.Servers);
    }

    [Fact]
    public async Task 损坏文件不抛异常()
    {
        var path = Path.Combine(_dir, "flutter_secure_storage.dat");
        await File.WriteAllBytesAsync(path, new byte[] { 9, 9, 9 });

        var settings = new AppSettings();
        var secrets = new SecretStore(Path.Combine(_dir, "secrets.dat"));

        var result = await new LegacyFlutterStore(path).ImportAsync(settings, secrets);

        Assert.False(result.Imported);
    }
}
