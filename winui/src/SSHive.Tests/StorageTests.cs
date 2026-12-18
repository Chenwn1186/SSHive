using System.Text.Json;
using SSHive.Core.Models;
using SSHive.Core.Storage;
using Xunit;

namespace SSHive.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _dir;

    public StorageTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "sshive-tests-" + Guid.NewGuid().ToString("N"));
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
            // 忽略清理失败
        }
    }

    [Fact]
    public async Task 配置往返保持字段名与内容()
    {
        var path = Path.Combine(_dir, "settings.json");
        var store = new ConfigStore(path);
        var settings = new AppSettings
        {
            Servers =
            {
                new ServerConfig
                {
                    Id = "srv_1",
                    Name = "测试机",
                    Host = "example.com",
                    Port = 2222,
                    Username = "user",
                    AuthType = "key",
                    SocksPort = 1080,
                    HostFingerprint = "SHA256:abc",
                    Password = "should-not-be-serialized",
                },
            },
            Tunnels =
            {
                new TunnelConfig { Id = "tun_1", ServerId = "srv_1", LocalPort = 8080, RemotePort = 80 },
            },
        };

        await store.SaveAsync(settings);
        var raw = await File.ReadAllTextAsync(path);
        Assert.Contains("\"authType\"", raw, StringComparison.Ordinal);
        Assert.Contains("\"socksPort\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("should-not-be-serialized", raw, StringComparison.Ordinal);
        Assert.Contains("测试机", raw, StringComparison.Ordinal); // 中文不转义

        var loaded = await store.LoadAsync();
        var server = Assert.Single(loaded.Servers);
        Assert.Equal("srv_1", server.Id);
        Assert.Equal(2222, server.Port);
        Assert.Equal(1080, server.SocksPort);
        Assert.Equal("SHA256:abc", server.HostFingerprint);
        Assert.Null(server.Password);
        Assert.Equal(8080, Assert.Single(loaded.Tunnels).LocalPort);
    }

    [Fact]
    public async Task 配置损坏时另存并返回空配置()
    {
        var path = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(path, "{ not json ");

        var loaded = await new ConfigStore(path).LoadAsync();

        Assert.Empty(loaded.Servers);
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
    }

    [Fact]
    public async Task 凭据DPAPI往返()
    {
        var path = Path.Combine(_dir, "secrets.dat");
        var store = new SecretStore(path);
        store.Set("srv_1", new ServerSecret { Password = "p@ss", PrivateKey = "-----BEGIN-----", Passphrase = "pp" });
        await store.SaveAsync();

        var reloaded = new SecretStore(path);
        await reloaded.LoadAsync();

        var secret = reloaded.Get("srv_1");
        Assert.NotNull(secret);
        Assert.Equal("p@ss", secret!.Password);
        Assert.Equal("pp", secret.Passphrase);

        // 落盘必须是密文：不能出现明文
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.DoesNotContain("p@ss"u8.ToArray(), bytes);
    }

    [Fact]
    public async Task 凭据损坏时不抛异常且隔离文件()
    {
        var path = Path.Combine(_dir, "secrets.dat");
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4, 5 });

        var store = new SecretStore(path);
        await store.LoadAsync();

        Assert.Empty(store.Snapshot());
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(_dir, "secrets.dat.unreadable-*"));
    }

    [Fact]
    public void 数据路径可由测试重定向()
    {
        AppPaths.LocalRootOverride = _dir;
        try
        {
            Assert.Equal(Path.Combine(_dir, "settings.json"), AppPaths.SettingsFile);
            Assert.Equal(Path.Combine(_dir, "secrets.dat"), AppPaths.SecretsFile);
        }
        finally
        {
            AppPaths.LocalRootOverride = null;
        }
    }

    [Fact]
    public void 旧版配置目录指向漫游AppData()
    {
        AppPaths.RoamingRootOverride = _dir;
        try
        {
            Assert.Equal(Path.Combine(_dir, "com.chenwnx", "SSHive"), AppPaths.LegacyConfigDirectory);
        }
        finally
        {
            AppPaths.RoamingRootOverride = null;
        }
    }

    [Fact]
    public void WebView2目录优先复用安装目录旁旧数据()
    {
        var install = Path.Combine(_dir, "install");
        Directory.CreateDirectory(Path.Combine(install, "sshive.exe.WebView2"));

        Assert.Equal(
            Path.Combine(install, "sshive.exe.WebView2"),
            AppPaths.ResolveWebViewDataFolder(install));

        // 没有旧目录时回落到 LOCALAPPDATA
        Assert.Equal(
            AppPaths.DefaultWebViewDataFolder,
            AppPaths.ResolveWebViewDataFolder(Path.Combine(_dir, "empty")));
    }

    [Fact]
    public void 默认配置序列化为新对象()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}");
        Assert.NotNull(settings);
        Assert.Empty(settings!.Servers);
        Assert.Equal(1.0, settings.Preferences.ViewerScrollFactor);
    }


    [Fact]
    public void 常用路径按服务器分开保存并往返()
    {
        var settings = new AppSettings();
        settings.Preferences.FavoritePaths["srv_a"] = new List<FavoritePath>
        {
            new() { Name = "项目", Path = "/data/proj" },
        };
        settings.Preferences.FavoritePaths["srv_b"] = new List<FavoritePath>
        {
            new() { Name = "日志", Path = "/var/log" },
        };

        var json = JsonSerializer.Serialize(settings);
        var restored = JsonSerializer.Deserialize<AppSettings>(json)!;

        Assert.Equal("项目", restored.Preferences.FavoritePaths["srv_a"][0].Name);
        Assert.Equal("/data/proj", restored.Preferences.FavoritePaths["srv_a"][0].Path);
        Assert.Equal("日志", restored.Preferences.FavoritePaths["srv_b"][0].Name);
        Assert.Equal("/var/log", restored.Preferences.FavoritePaths["srv_b"][0].Path);
    }
}
