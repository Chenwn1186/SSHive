using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using SSHive.Core.Logging;
using SSHive.Core.Models;

namespace SSHive.Core.Ssh;

public enum SshStatus
{
    Disconnected,
    Connecting,
    Connected,
    Error,
}

/// <summary>PTY 句柄：包一层 <see cref="ShellStream"/>，把尺寸变更与释放收口。</summary>
public sealed class ShellHandle : IDisposable
{
    private readonly ShellStream _stream;

    internal ShellHandle(ShellStream stream) => _stream = stream;

    public Stream Stream => _stream;

    public bool IsOpen => !_disposed;

    private bool _disposed;

    public void ChangeWindowSize(uint columns, uint rows, uint pixelWidth = 0, uint pixelHeight = 0)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _stream.ChangeWindowSize(columns, rows, pixelWidth, pixelHeight);
        }
        catch (ObjectDisposedException)
        {
            // 连接已断开，忽略
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            _stream.Dispose();
        }
        catch
        {
            // 连接已断开时释放可能抛异常
        }
    }
}

/// <summary>
/// 单个服务器的 SSH 连接（与 Flutter 版 <c>ssh_session.dart</c> 语义一致）：
/// 密码/私钥/keyboard-interactive 认证、主机密钥 TOFU、keepalive、
/// 断线自动重连（2/5/10/30s 退避）、PTY、SFTP、远端命令、端口转发。
/// </summary>
public sealed class SshSession : IDisposable
{
    private readonly object _gate = new();
    private readonly ServerConfig _server;

    private SshClient? _client;
    private SftpClient? _sftp;
    private Timer? _reconnectTimer;
    private int _reconnectAttempt;
    private bool _manualDisconnect;
    private bool _disposed;

    public SshSession(ServerConfig server) => _server = server;

    public ServerConfig Server => _server;

    public SshStatus Status { get; private set; } = SshStatus.Disconnected;

    public string? Error { get; private set; }

    public string? HostFingerprint { get; private set; }

    public bool IsConnected => Status == SshStatus.Connected && _client?.IsConnected == true;

    /// <summary>状态/错误变化（可能在后台线程触发）。</summary>
    public event EventHandler? Changed;

    /// <summary>非主动断开（网络中断/被踢），供上层停止隧道。</summary>
    public event EventHandler? ConnectionLost;

    /// <summary>首次连接记录了指纹，需要持久化到配置。</summary>
    public event EventHandler? HostFingerprintChanged;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_disposed || Status == SshStatus.Connecting)
        {
            return;
        }

        _manualDisconnect = false;
        _reconnectTimer?.Dispose();
        _reconnectTimer = null;

        SetStatus(SshStatus.Connecting, null);

        try
        {
            var client = new SshClient(BuildConnectionInfo(_server));
            client.HostKeyReceived += OnHostKeyReceived;
            client.ErrorOccurred += (_, e) =>
                LogBus.Instance.Warn("SSH", $"{_server.DisplayName}: {e.Exception?.Message}");
            client.KeepAliveInterval = _server.KeepaliveSeconds > 0
                ? TimeSpan.FromSeconds(_server.KeepaliveSeconds)
                : TimeSpan.Zero;

            await Task.Run(client.Connect, ct).ConfigureAwait(false);

            lock (_gate)
            {
                _client = client;
            }

            _reconnectAttempt = 0;
            SetStatus(SshStatus.Connected, null);
            LogBus.Instance.Info(
                "SSH",
                $"{_server.DisplayName}: 已连接 {_server.Host}:{_server.Port}");
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("SSH", $"{_server.DisplayName}: 连接失败: {ex.Message}");
            SetStatus(SshStatus.Error, ex.Message);
            ScheduleReconnect();
        }
    }

    /// <summary>主动断开（不触发自动重连）。</summary>
    public async Task DisconnectAsync()
    {
        _manualDisconnect = true;
        _reconnectTimer?.Dispose();
        _reconnectTimer = null;

        SshClient? client;
        SftpClient? sftp;
        lock (_gate)
        {
            client = _client;
            sftp = _sftp;
            _client = null;
            _sftp = null;
        }

        await Task.Run(() =>
        {
            try
            {
                sftp?.Dispose();
            }
            catch
            {
                // 忽略
            }

            try
            {
                if (client is not null)
                {
                    if (client.IsConnected)
                    {
                        client.Disconnect();
                    }

                    client.Dispose();
                }
            }
            catch (Exception ex)
            {
                LogBus.Instance.Debug("SSH", $"{_server.DisplayName}: 断开时异常: {ex.Message}");
            }
        }).ConfigureAwait(false);

        SetStatus(SshStatus.Disconnected, null);
        LogBus.Instance.Info("SSH", $"{_server.DisplayName}: 已断开");
    }

    /// <summary>打开 PTY shell（尺寸由终端 fit 后回报）。</summary>
    public async Task<ShellHandle> OpenShellAsync(
        uint columns,
        uint rows,
        uint pixelWidth = 0,
        uint pixelHeight = 0,
        CancellationToken ct = default)
    {
        var client = _client ?? throw new InvalidOperationException("SSH 未连接，无法打开终端");
        var stream = await Task.Run(
            () => client.CreateShellStream("xterm-256color", columns, rows, pixelWidth, pixelHeight, 8192),
            ct).ConfigureAwait(false);
        return new ShellHandle(stream);
    }

    /// <summary>
    /// 获取 SFTP 客户端（懒创建，独立连接：SSH.NET 不提供复用会话的公开 API）。
    /// 断线/重连后自动重建。
    /// </summary>
    public async Task<SftpClient> GetSftpAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_sftp is { IsConnected: true } existing)
            {
                return existing;
            }
        }

        var client = _client ?? throw new InvalidOperationException("SSH 未连接，无法建立 SFTP 会话");
        var sftp = new SftpClient(client.ConnectionInfo);
        sftp.HostKeyReceived += OnHostKeyReceived;
        sftp.KeepAliveInterval = _server.KeepaliveSeconds > 0
            ? TimeSpan.FromSeconds(_server.KeepaliveSeconds)
            : TimeSpan.Zero;

        await Task.Run(sftp.Connect, ct).ConfigureAwait(false);

        lock (_gate)
        {
            _sftp = sftp;
        }

        LogBus.Instance.Info("SSH", $"{_server.DisplayName}: SFTP 会话已建立");
        return sftp;
    }

    /// <summary>执行一条远端命令并返回输出（stdout 为空时回退到 stderr）。</summary>
    public async Task<string> RunCommandAsync(
        string command,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var client = _client ?? throw new InvalidOperationException("SSH 未连接，无法执行命令");
        var limit = timeout ?? TimeSpan.FromSeconds(20);

        LogBus.Instance.Debug("SSH", $"{_server.DisplayName}: {command}");
        var work = Task.Run(() =>
        {
            using var cmd = client.CreateCommand(command);
            cmd.CommandTimeout = limit;
            var output = cmd.Execute();
            return string.IsNullOrWhiteSpace(output) ? cmd.Error : output;
        }, ct);

        var result = await work.WaitAsync(limit, ct).ConfigureAwait(false);
        return result.Trim();
    }

    /// <summary>创建本地端口转发（由 TunnelRuntime 持有生命周期）。</summary>
    public ForwardedPortLocal CreateLocalForward(string localHost, uint localPort, string remoteHost, uint remotePort)
    {
        var client = _client ?? throw new InvalidOperationException("SSH 未连接，无法建立转发");
        var port = new ForwardedPortLocal(localHost, localPort, remoteHost, remotePort);
        client.AddForwardedPort(port);
        return port;
    }

    public void RemoveForwardedPort(ForwardedPort port)
    {
        try
        {
            _client?.RemoveForwardedPort(port);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Debug("SSH", $"{_server.DisplayName}: 移除转发异常: {ex.Message}");
        }
    }

    /// <summary>测试连接：连上即断，返回结果与主机指纹（不保存任何配置）。</summary>
    public static async Task<(bool Ok, string? Error, string? Fingerprint)> TestAsync(
        ServerConfig server,
        CancellationToken ct = default)
    {
        SshClient? client = null;
        string? fingerprint = null;
        try
        {
            client = new SshClient(BuildConnectionInfo(server));
            client.HostKeyReceived += (_, e) =>
            {
                fingerprint = "SHA256:" + e.FingerPrintSHA256;
                e.CanTrust = true; // 测试连接不校验 TOFU，只把指纹带回给 UI
            };

            await Task.Run(client.Connect, ct).ConfigureAwait(false);
            return (true, null, fingerprint);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, fingerprint);
        }
        finally
        {
            try
            {
                if (client is { IsConnected: true })
                {
                    client.Disconnect();
                }

                client?.Dispose();
            }
            catch
            {
                // 忽略
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _reconnectTimer?.Dispose();
        _reconnectTimer = null;

        SshClient? client;
        SftpClient? sftp;
        lock (_gate)
        {
            client = _client;
            sftp = _sftp;
            _client = null;
            _sftp = null;
        }

        try
        {
            sftp?.Dispose();
        }
        catch
        {
            // 忽略
        }

        try
        {
            client?.Dispose();
        }
        catch
        {
            // 忽略
        }
    }

    private static ConnectionInfo BuildConnectionInfo(ServerConfig server)
    {
        var password = server.Password ?? string.Empty;
        var methods = new List<AuthenticationMethod>();

        if (server.UseKey && !string.IsNullOrWhiteSpace(server.PrivateKey))
        {
            var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(server.PrivateKey));
            var key = string.IsNullOrEmpty(server.Passphrase)
                ? new PrivateKeyFile(keyStream)
                : new PrivateKeyFile(keyStream, server.Passphrase);
            methods.Add(new PrivateKeyAuthenticationMethod(server.Username, key));
        }

        methods.Add(new PasswordAuthenticationMethod(server.Username, password));

        // 部分服务器只允许 keyboard-interactive
        var keyboard = new KeyboardInteractiveAuthenticationMethod(server.Username);
        keyboard.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
            {
                prompt.Response = password;
            }
        };
        methods.Add(keyboard);

        return new ConnectionInfo(server.Host, server.Port, server.Username, methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    private void OnHostKeyReceived(object? sender, HostKeyEventArgs e)
    {
        var fingerprint = "SHA256:" + e.FingerPrintSHA256;
        HostFingerprint = fingerprint;

        var stored = _server.HostFingerprint;
        if (string.IsNullOrEmpty(stored))
        {
            _server.HostFingerprint = fingerprint;
            LogBus.Instance.Info(
                "SSH",
                $"{_server.DisplayName}: 首次连接，记录主机密钥 {e.HostKeyName} 指纹 {fingerprint}");
            HostFingerprintChanged?.Invoke(this, EventArgs.Empty);
            e.CanTrust = true;
            return;
        }

        if (string.Equals(stored, fingerprint, StringComparison.Ordinal))
        {
            e.CanTrust = true;
            return;
        }

        e.CanTrust = false;
        LogBus.Instance.Error(
            "SSH",
            $"{_server.DisplayName}: 主机密钥指纹不匹配！\n已记录: {stored}\n当前: {fingerprint}\n可能遭受中间人攻击，已拒绝连接");
    }

    private void ScheduleReconnect()
    {
        if (_disposed || _manualDisconnect || !_server.AutoReconnect)
        {
            return;
        }

        var delays = new[] { 2, 5, 10, 30 };
        var delay = delays[Math.Min(_reconnectAttempt, delays.Length - 1)];
        _reconnectAttempt++;

        LogBus.Instance.Info(
            "SSH",
            $"{_server.DisplayName}: {delay}s 后自动重连（第 {_reconnectAttempt} 次）");

        _reconnectTimer?.Dispose();
        _reconnectTimer = new Timer(
            _ => _ = ConnectAsync(),
            null,
            TimeSpan.FromSeconds(delay),
            Timeout.InfiniteTimeSpan);
    }

    private void SetStatus(SshStatus status, string? error)
    {
        Status = status;
        Error = error;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>由上层在检测到连接失效时调用（目前由 AppState 的看门狗触发）。</summary>
    internal void NotifyConnectionLost()
    {
        if (_disposed || _manualDisconnect)
        {
            return;
        }

        LogBus.Instance.Warn("SSH", $"{_server.DisplayName}: 连接已断开");
        lock (_gate)
        {
            _client = null;
            _sftp = null;
        }

        SetStatus(SshStatus.Disconnected, null);
        ConnectionLost?.Invoke(this, EventArgs.Empty);
        ScheduleReconnect();
    }
}
