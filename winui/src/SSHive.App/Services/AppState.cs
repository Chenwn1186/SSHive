using System.Net;
using System.Net.Sockets;
using SSHive.Core.Dsh;
using SSHive.Core.Logging;
using SSHive.Core.Models;
using SSHive.Core.Ssh;
using SSHive.Core.Storage;
using SSHive.Core.Tunnels;

namespace SSHive.App.Services;

/// <summary>
/// 全局应用状态：配置 CRUD + 连接编排 + 隧道生命周期（对应 Flutter 版 AppState）。
/// 页面订阅 <see cref="Changed"/> 后自行刷新；所有网络操作都不阻塞调用线程。
/// </summary>
public sealed class AppState
{
    public static AppState Instance { get; } = new();

    private readonly Dictionary<string, SshSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TunnelRuntime> _runtimes = new(StringComparer.Ordinal);

    public ConfigStore ConfigStore { get; } = new();

    public SecretStore SecretStore { get; } = new();

    public AppSettings Settings { get; private set; } = new();

    public bool Loaded { get; private set; }

    public IReadOnlyList<ServerConfig> Servers => Settings.Servers;

    public IReadOnlyList<TunnelConfig> Tunnels => Settings.Tunnels;

    public Preferences Preferences => Settings.Preferences;

    /// <summary>任何状态变化（服务器/隧道/连接/日志无关）。可能在后台线程触发，UI 侧需切回 UI 线程。</summary>
    public event EventHandler? Changed;

    public SshSession? SessionOf(string serverId) =>
        _sessions.TryGetValue(serverId, out var session) ? session : null;

    public TunnelRuntime? RuntimeOf(string tunnelId) =>
        _runtimes.TryGetValue(tunnelId, out var runtime) ? runtime : null;

    public SshStatus StatusOf(string serverId) => SessionOf(serverId)?.Status ?? SshStatus.Disconnected;

    // ---------------------------------------------------------------------
    // 加载与持久化
    // ---------------------------------------------------------------------

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (Loaded)
        {
            return;
        }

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
                LogBus.Instance.Warn("Migrate", $"旧版配置导入失败：{ex.Message}");
            }
        }

        foreach (var server in Settings.Servers)
        {
            SecretStore.Hydrate(server);
        }

        LogBus.Instance.SetVerbose(Settings.Preferences.VerboseLogging);
        Loaded = true;
        LogBus.Instance.Info(
            "App",
            $"配置已加载：{Settings.Servers.Count} 个服务器、{Settings.Tunnels.Count} 条隧道");
        RaiseChanged();
    }

    public async Task SaveSettingsAsync(CancellationToken ct = default)
    {
        await ConfigStore.SaveAsync(Settings, ct).ConfigureAwait(false);
    }

    public async Task SaveSecretsAsync(CancellationToken ct = default)
    {
        await SecretStore.SaveAsync(ct).ConfigureAwait(false);
    }

    private void RememberSecret(ServerConfig server)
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

    // ---------------------------------------------------------------------
    // 服务器 CRUD
    // ---------------------------------------------------------------------

    public async Task AddServerAsync(ServerConfig server, CancellationToken ct = default)
    {
        Settings.Servers.Add(server);
        RememberSecret(server);
        await SaveSettingsAsync(ct).ConfigureAwait(false);
        await SaveSecretsAsync(ct).ConfigureAwait(false);
        RaiseChanged();
    }

    public async Task UpdateServerAsync(ServerConfig server, CancellationToken ct = default)
    {
        var index = Settings.Servers.FindIndex(s => s.Id == server.Id);
        if (index < 0)
        {
            return;
        }

        // 配置变更后旧连接不再可信：断开并丢弃旧会话
        await DisconnectServerAsync(server.Id).ConfigureAwait(false);
        if (_sessions.Remove(server.Id, out var old))
        {
            old.Dispose();
        }

        Settings.Servers[index] = server;
        RememberSecret(server);
        await SaveSettingsAsync(ct).ConfigureAwait(false);
        await SaveSecretsAsync(ct).ConfigureAwait(false);
        RaiseChanged();
    }

    public async Task DeleteServerAsync(string serverId, CancellationToken ct = default)
    {
        await DisconnectServerAsync(serverId).ConfigureAwait(false);

        foreach (var tunnel in Settings.Tunnels.Where(t => t.ServerId == serverId).ToList())
        {
            if (_runtimes.Remove(tunnel.Id, out var runtime))
            {
                runtime.Dispose();
            }
        }

        Settings.Tunnels.RemoveAll(t => t.ServerId == serverId);
        Settings.Servers.RemoveAll(s => s.Id == serverId);

        if (_sessions.Remove(serverId, out var session))
        {
            session.Dispose();
        }

        SecretStore.Remove(serverId);
        await SaveSettingsAsync(ct).ConfigureAwait(false);
        await SaveSecretsAsync(ct).ConfigureAwait(false);
        RaiseChanged();
    }

    // ---------------------------------------------------------------------
    // 隧道 CRUD
    // ---------------------------------------------------------------------

    public async Task AddTunnelAsync(TunnelConfig tunnel, CancellationToken ct = default)
    {
        Settings.Tunnels.Add(tunnel);
        await SaveSettingsAsync(ct).ConfigureAwait(false);
        RaiseChanged();
    }

    public async Task UpdateTunnelAsync(TunnelConfig tunnel, CancellationToken ct = default)
    {
        var index = Settings.Tunnels.FindIndex(t => t.Id == tunnel.Id);
        if (index < 0)
        {
            return;
        }

        if (_runtimes.Remove(tunnel.Id, out var runtime))
        {
            await runtime.StopAsync().ConfigureAwait(false);
            runtime.Dispose();
        }

        Settings.Tunnels[index] = tunnel;
        await SaveSettingsAsync(ct).ConfigureAwait(false);
        RaiseChanged();
    }

    public async Task DeleteTunnelAsync(string tunnelId, CancellationToken ct = default)
    {
        if (_runtimes.Remove(tunnelId, out var runtime))
        {
            await runtime.StopAsync().ConfigureAwait(false);
            runtime.Dispose();
        }

        Settings.Tunnels.RemoveAll(t => t.Id == tunnelId);
        await SaveSettingsAsync(ct).ConfigureAwait(false);
        RaiseChanged();
    }

    // ---------------------------------------------------------------------
    // 连接编排
    // ---------------------------------------------------------------------

    public async Task ConnectServerAsync(string serverId)
    {
        var server = Settings.Servers.FirstOrDefault(s => s.Id == serverId);
        if (server is null)
        {
            return;
        }

        if (!_sessions.TryGetValue(serverId, out var session))
        {
            session = new SshSession(server);
            session.Changed += (_, _) =>
            {
                RaiseChanged();
                if (session.IsConnected)
                {
                    FireAndForget(() => StartAutoTunnelsAsync(serverId));
                }
            };
            session.ConnectionLost += (_, _) => FireAndForget(() => StopTunnelsOfAsync(serverId));
            session.HostFingerprintChanged += (_, _) => FireAndForget(() => SaveSettingsAsync());
            _sessions[serverId] = session;
        }

        await session.ConnectAsync().ConfigureAwait(false);
        // 连接过程可能记录了主机指纹，持久化
        await SaveSettingsAsync().ConfigureAwait(false);
        RaiseChanged();
    }

    public async Task DisconnectServerAsync(string serverId)
    {
        await StopTunnelsOfAsync(serverId).ConfigureAwait(false);

        if (_sessions.TryGetValue(serverId, out var session))
        {
            await session.DisconnectAsync().ConfigureAwait(false);
        }

        RaiseChanged();
    }

    public async Task StartTunnelAsync(string tunnelId)
    {
        var tunnel = Settings.Tunnels.FirstOrDefault(t => t.Id == tunnelId);
        if (tunnel is null)
        {
            return;
        }

        if (!_sessions.TryGetValue(tunnel.ServerId, out var session) || !session.IsConnected)
        {
            LogBus.Instance.Warn("Tunnel", $"{tunnel.DisplayName}: 请先连接服务器");
            return;
        }

        if (!_runtimes.TryGetValue(tunnelId, out var runtime))
        {
            runtime = new TunnelRuntime(tunnel, session);
            runtime.Changed += (_, _) => RaiseChanged();
            _runtimes[tunnelId] = runtime;
        }

        await runtime.StartAsync().ConfigureAwait(false);
        RaiseChanged();
    }

    public async Task StopTunnelAsync(string tunnelId)
    {
        if (_runtimes.TryGetValue(tunnelId, out var runtime))
        {
            await runtime.StopAsync().ConfigureAwait(false);
        }

        RaiseChanged();
    }

    public async Task StartAutoTunnelsAsync(string serverId)
    {
        foreach (var tunnel in Settings.Tunnels.Where(t => t.ServerId == serverId && t.AutoStart).ToList())
        {
            if (RuntimeOf(tunnel.Id)?.IsRunning != true)
            {
                await StartTunnelAsync(tunnel.Id).ConfigureAwait(false);
            }
        }
    }

    public async Task StopTunnelsOfAsync(string serverId)
    {
        foreach (var tunnel in Settings.Tunnels.Where(t => t.ServerId == serverId).ToList())
        {
            if (_runtimes.TryGetValue(tunnel.Id, out var runtime))
            {
                await runtime.StopAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>启动后自动连接标记了 autoConnect 的服务器。</summary>
    public async Task ApplyAutoConnectAsync()
    {
        foreach (var server in Settings.Servers.Where(s => s.AutoConnect).ToList())
        {
            try
            {
                await ConnectServerAsync(server.Id).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogBus.Instance.Warn("SSH", $"{server.DisplayName}: 自动连接失败: {ex.Message}");
            }
        }
    }

    public async Task ShutdownAsync()
    {
        foreach (var tunnel in _runtimes.Values.ToList())
        {
            await tunnel.StopAsync().ConfigureAwait(false);
            tunnel.Dispose();
        }

        _runtimes.Clear();

        foreach (var session in _sessions.Values.ToList())
        {
            await session.DisconnectAsync().ConfigureAwait(false);
            session.Dispose();
        }

        _sessions.Clear();
    }

    // ---------------------------------------------------------------------
    // dsh-web 发现后的本地地址保障
    // ---------------------------------------------------------------------

    /// <summary>
    /// 确保该地址可在本机访问：复用已有隧道（没跑就先启），否则按需新建并启动一条；
    /// 隧道没有真正监听时抛异常，而不是返回一个打不开的地址。
    /// </summary>
    /// <summary>
    /// 获取 dsh-web 地址：优先从 journal 读；读不到（启动日志被轮转）时，
    /// 只有在服务启动时间未变的情况下才复用上次缓存（token 不会变）。
    /// </summary>
    public async Task<DshEndpoint?> DiscoverDshAsync(
        SshSession session,
        string serverName,
        CancellationToken ct = default)
    {
        var endpoint = await DshDiscovery.FetchAsync(session, serverName, ct).ConfigureAwait(false);
        if (endpoint is not null)
        {
            RememberDshUrl(endpoint);
            return endpoint;
        }

        var serverId = session.Server.Id;
        if (!Settings.Preferences.DshUrlCache.TryGetValue(serverId, out var cached))
        {
            return null;
        }

        if (!Uri.TryCreate(cached.Url, UriKind.Absolute, out var raw))
        {
            Settings.Preferences.DshUrlCache.Remove(serverId);
            _ = SaveSettingsAsync();
            return null;
        }

        var currentStart = (await session.RunCommandAsync(DshDiscovery.StartTimeCommand, ct: ct).ConfigureAwait(false)).Trim();
        if (!DshDiscovery.CacheMatches(cached.ServiceStartedAt, currentStart))
        {
            Settings.Preferences.DshUrlCache.Remove(serverId);
            _ = SaveSettingsAsync();
            LogBus.Instance.Info("DSH", $"{serverName}: 缓存地址已失效（服务重启过），已丢弃");
            return null;
        }

        LogBus.Instance.Info(
            "DSH",
            $"{serverName}: journal 中取不到 token，改用缓存地址 {raw.Host}:{raw.Port}（服务未重启）");
        return new DshEndpoint
        {
            ServerId = serverId,
            ServerName = serverName,
            RawUrl = raw,
            ServiceStartedAt = cached.ServiceStartedAt,
            FromCache = true,
        };
    }

    private void RememberDshUrl(DshEndpoint endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint.ServiceStartedAt))
        {
            return;
        }

        Settings.Preferences.DshUrlCache[endpoint.ServerId] = new DshUrlCacheEntry
        {
            Url = endpoint.RawUrl.ToString(),
            ServiceStartedAt = endpoint.ServiceStartedAt,
        };
        _ = SaveSettingsAsync();
    }

    public async Task<string> EnsureDshLocalUrlAsync(DshEndpoint endpoint)
    {
        var tunnelId = endpoint.TunnelId;
        var localPort = endpoint.LocalPort;

        if (tunnelId is null || localPort is null)
        {
            var port = PickFreeLocalPort(endpoint.Port);
            if (port is null)
            {
                throw new InvalidOperationException($"{endpoint.Port} 起始的 60 个本地端口均已占用，无法建立隧道");
            }

            var tunnel = new TunnelConfig
            {
                ServerId = endpoint.ServerId,
                Name = $"dsh-web ({endpoint.ServerName})",
                LocalPort = port.Value,
                RemoteHost = "127.0.0.1",
                RemotePort = endpoint.Port,
                AutoStart = true,
                OpenOnStart = false,
            };
            await AddTunnelAsync(tunnel).ConfigureAwait(false);
            tunnelId = tunnel.Id;
            localPort = port.Value;
            endpoint.TunnelId = tunnelId;
            endpoint.LocalPort = localPort;
            LogBus.Instance.Info(
                "DSH",
                $"已为 dsh-web 建立隧道 127.0.0.1:{localPort} → 127.0.0.1:{endpoint.Port}");
        }

        // SSH 断开时隧道会被整体停掉，但配置仍在：不启动就直接开地址只会卡在加载中
        if (RuntimeOf(tunnelId)?.IsRunning != true)
        {
            await StartTunnelAsync(tunnelId).ConfigureAwait(false);
            LogBus.Instance.Info("DSH", $"隧道 127.0.0.1:{localPort} 未运行，已尝试启动");
        }

        await WaitListeningAsync(localPort.Value).ConfigureAwait(false);
        if (!await IsListeningAsync(localPort.Value).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"隧道 127.0.0.1:{localPort} 未监听（服务器未连接或启动失败）");
        }

        endpoint.LocalUrl = DshDiscovery.BuildLocalUrl(endpoint.RawUrl, localPort.Value);
        return endpoint.LocalUrl;
    }

    /// <summary>已有同端口、回环目标的隧道时直接复用。</summary>
    public void MatchExistingTunnel(DshEndpoint endpoint)
    {
        foreach (var tunnel in Settings.Tunnels.Where(t =>
                     t.ServerId == endpoint.ServerId &&
                     t.RemotePort == endpoint.Port &&
                     DshDiscovery.IsLoopbackHost(t.RemoteHost)))
        {
            endpoint.TunnelId = tunnel.Id;
            endpoint.LocalPort = tunnel.LocalPort;
            endpoint.LocalUrl = DshDiscovery.BuildLocalUrl(endpoint.RawUrl, tunnel.LocalPort);
            return;
        }
    }

    private static int? PickFreeLocalPort(int preferred)
    {
        for (var port = preferred; port < preferred + 60 && port < 65535; port++)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return port;
            }
            catch (SocketException)
            {
                // 端口被占用，继续探测下一个
            }
        }

        return null;
    }

    private static async Task WaitListeningAsync(int port, int attempts = 20)
    {
        for (var i = 0; i < attempts; i++)
        {
            if (await IsListeningAsync(port).ConfigureAwait(false))
            {
                return;
            }

            await Task.Delay(200).ConfigureAwait(false);
        }
    }

    private static async Task<bool> IsListeningAsync(int port)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(300);
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------------

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private static void FireAndForget(Func<Task> action)
    {
        _ = RunAsync(action);

        static async Task RunAsync(Func<Task> work)
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogBus.Instance.Error("App", $"后台任务失败：{ex.Message}");
            }
        }
    }
}
