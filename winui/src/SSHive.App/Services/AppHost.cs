using SSHive.Core.Logging;
using SSHive.Core.Models;
using SSHive.Core.Storage;

namespace SSHive.App.Services;

/// <summary>
/// 应用级服务容器（最小化，不引入 DI 框架）：配置 / 凭据 / 设置。
/// 后续的 SSH、隧道、网页、终端管理器都挂在这里，由窗口与页面共享。
/// </summary>
public sealed class AppHost
{
    public static AppHost Instance { get; } = new();

    public ConfigStore ConfigStore { get; } = new();

    public SecretStore SecretStore { get; } = new();

    public AppSettings Settings { get; private set; } = new();

    public bool Initialized { get; private set; }

    /// <summary>加载配置与凭据。可重复调用（幂等）。</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (Initialized)
        {
            return;
        }

        // 首次运行（还没有 settings.json）时，先尝试从旧版 Flutter 应用导入配置。
        var isFreshInstall = !File.Exists(AppPaths.SettingsFile);

        Settings = await ConfigStore.LoadAsync(ct).ConfigureAwait(false);
        await SecretStore.LoadAsync(ct).ConfigureAwait(false);

        if (isFreshInstall)
        {
            try
            {
                var result = await new LegacyFlutterStore().ImportAsync(Settings, SecretStore, ct)
                    .ConfigureAwait(false);
                if (result.Imported)
                {
                    await ConfigStore.SaveAsync(Settings, ct).ConfigureAwait(false);
                    await SecretStore.SaveAsync(ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                // 迁移失败不阻断启动：日志里给出原因，用户仍可手动添加服务器
                LogBus.Instance.Warn("Migrate", $"旧版配置导入失败：{ex.Message}");
            }
        }

        foreach (var server in Settings.Servers)
        {
            SecretStore.Hydrate(server);
        }

        LogBus.Instance.SetVerbose(Settings.Preferences.VerboseLogging);
        LogBus.Instance.Info(
            "App",
            $"配置已加载：{Settings.Servers.Count} 个服务器、{Settings.Tunnels.Count} 条隧道");
        Initialized = true;
    }

    /// <summary>保存配置（写入 settings.json）。</summary>
    public async Task SaveSettingsAsync(CancellationToken ct = default)
    {
        await ConfigStore.SaveAsync(Settings, ct).ConfigureAwait(false);
    }

    /// <summary>保存凭据（写入 DPAPI 加密的 secrets.dat）。</summary>
    public async Task SaveSecretsAsync(CancellationToken ct = default)
    {
        await SecretStore.SaveAsync(ct).ConfigureAwait(false);
    }

    /// <summary>把内存里的敏感字段写入凭据存储（新增/编辑服务器后调用）。</summary>
    public void RememberSecret(ServerConfig server)
    {
        if (string.IsNullOrEmpty(server.Password) &&
            string.IsNullOrEmpty(server.PrivateKey) &&
            string.IsNullOrEmpty(server.Passphrase))
        {
            SecretStore.Remove(server.Id);
            return;
        }

        SecretStore.Set(server.Id, new ServerSecret
        {
            Password = server.Password,
            PrivateKey = server.PrivateKey,
            Passphrase = server.Passphrase,
        });
    }
}
