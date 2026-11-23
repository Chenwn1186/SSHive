using Renci.SshNet;
using Renci.SshNet.Common;
using SSHive.Core.Logging;
using SSHive.Core.Models;
using SSHive.Core.Ssh;

namespace SSHive.Core.Tunnels;

public enum TunnelStatus
{
    Stopped,
    Starting,
    Running,
    Error,
}

/// <summary>
/// 一条端口转发的运行时（与 Flutter 版 <c>tunnel_runtime.dart</c> 行为一致）：
/// 在 127.0.0.1:localPort 监听，经 SSH 转发到 remoteHost:remotePort。
/// 只绑回环地址，不对外暴露。
/// </summary>
public sealed class TunnelRuntime : IDisposable
{
    private readonly TunnelConfig _config;
    private readonly SshSession _session;
    private ForwardedPortLocal? _port;
    private int _connections;
    private bool _disposed;

    public TunnelRuntime(TunnelConfig config, SshSession session)
    {
        _config = config;
        _session = session;
        _session.Changed += OnSessionChanged;
        _session.ConnectionLost += OnSessionChanged;
    }

    public TunnelConfig Config => _config;

    public TunnelStatus Status { get; private set; } = TunnelStatus.Stopped;

    public string? Error { get; private set; }

    public int ConnectionCount => Volatile.Read(ref _connections);

    public bool IsRunning => Status == TunnelStatus.Running;

    public event EventHandler? Changed;

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_disposed || Status is TunnelStatus.Starting or TunnelStatus.Running)
        {
            return;
        }

        if (!_session.IsConnected)
        {
            Status = TunnelStatus.Error;
            Error = "服务器未连接";
            LogBus.Instance.Warn("Tunnel", $"{_config.DisplayName}: 服务器未连接，无法启动");
            RaiseChanged();
            return;
        }

        Status = TunnelStatus.Starting;
        Error = null;
        RaiseChanged();

        try
        {
            var port = _session.CreateLocalForward(
                "127.0.0.1",
                (uint)_config.LocalPort,
                _config.RemoteHost,
                (uint)_config.RemotePort);
            port.RequestReceived += OnRequestReceived;
            port.Exception += OnPortException;

            await Task.Run(port.Start, ct).ConfigureAwait(false);

            _port = port;
            Status = TunnelStatus.Running;
            Error = null;
            RaiseChanged();
            LogBus.Instance.Info(
                "Tunnel",
                $"{_config.DisplayName}: 监听 127.0.0.1:{_config.LocalPort} → {_config.RemoteHost}:{_config.RemotePort}");
        }
        catch (Exception ex)
        {
            _port?.Dispose();
            _port = null;
            Status = TunnelStatus.Error;
            Error = ex.Message;
            RaiseChanged();
            LogBus.Instance.Error("Tunnel", $"{_config.DisplayName}: 启动失败: {ex.Message}");
        }
    }

    public Task StopAsync()
    {
        var port = _port;
        _port = null;

        if (port is not null)
        {
            port.RequestReceived -= OnRequestReceived;
            port.Exception -= OnPortException;
            try
            {
                port.Stop();
            }
            catch (Exception ex)
            {
                LogBus.Instance.Debug("Tunnel", $"{_config.DisplayName}: 停止时异常: {ex.Message}");
            }

            _session.RemoveForwardedPort(port);
            try
            {
                port.Dispose();
            }
            catch
            {
                // 忽略
            }
        }

        Status = TunnelStatus.Stopped;
        Error = null;
        RaiseChanged();
        LogBus.Instance.Info("Tunnel", $"{_config.DisplayName}: 已停止");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.Changed -= OnSessionChanged;
        _session.ConnectionLost -= OnSessionChanged;
        _ = StopAsync();
    }

    private void OnRequestReceived(object? sender, PortForwardEventArgs e) =>
        Interlocked.Increment(ref _connections);

    private void OnPortException(object? sender, ExceptionEventArgs e)
    {
        Error = e.Exception.Message;
        Status = TunnelStatus.Error;
        RaiseChanged();
        LogBus.Instance.Error("Tunnel", $"{_config.DisplayName}: 转发异常: {e.Exception.Message}");
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        // SSH 断开（非重连中）时，隧道随之停止
        if (Status != TunnelStatus.Stopped &&
            !_session.IsConnected &&
            _session.Status != SshStatus.Connecting)
        {
            _ = StopAsync();
            LogBus.Instance.Info("Tunnel", $"{_config.DisplayName}: SSH 断开，隧道已停止");
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
