using System.Text;
using Microsoft.UI.Xaml.Controls;
using SSHive.App.Terminal;
using SSHive.Core.Logging;
using SSHive.Core.Ssh;

namespace SSHive.App.Terminal;

/// <summary>
/// 一个终端会话：SSH PTY ↔ xterm.js（TerminalHost）。
/// 只做三件事：远端字节喂给 JS、JS 输入写回 SSH、尺寸变化同步给 PTY。
/// </summary>
public sealed class TerminalSession : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private ShellHandle? _shell;
    private bool _pumping;

    private static int _counter;

    public TerminalSession(string serverId, string serverName, TerminalHost host)
    {
        ServerId = serverId;
        ServerName = serverName;
        Host = host;
        Title = $"终端 {++_counter}";

        Host.Input += OnInput;
        Host.Resized += OnResized;
        Host.TitleChanged += OnTitleChanged;
        Host.Bell += OnBell;
        Host.ErrorReceived += OnError;
    }

    public string ServerId { get; }

    public string ServerName { get; }

    public TerminalHost Host { get; }

    public string Title { get; set; }

    public bool Connected { get; private set; }

    public string? Error { get; private set; }

    public event EventHandler? Changed;

    public async Task ConnectAsync(SshSession ssh, string? startDirectory = null)
    {
        try
        {
            // 建 PTY 前先等一帧，让 xterm 的 fit 报出真实行列（拿不到就用 120x40 兜底）
            var cols = 120u;
            var rows = 40u;
            _shell = await ssh.OpenShellAsync(cols, rows);
            Connected = true;
            Error = null;
            LogBus.Instance.Info(
                "Terminal",
                $"{Title}: 已连接 {ssh.Server.DisplayName}（{cols}x{rows}）");

            if (!string.IsNullOrEmpty(startDirectory))
            {
                await Task.Delay(400);
                var escaped = startDirectory.Replace("'", "'\\''", StringComparison.Ordinal);
                WriteInput($"cd '{escaped}'\r");
                LogBus.Instance.Info("Terminal", $"{Title}: 已进入目录 {startDirectory}");
            }

            Changed?.Invoke(this, EventArgs.Empty);
            _ = PumpAsync(_cts.Token);
        }
        catch (Exception ex)
        {
            Connected = false;
            Error = ex.Message;
            LogBus.Instance.Error("Terminal", $"{Title}: 连接失败: {ex.Message}");
            Host.WriteText($"\u001b[31m连接失败：{ex.Message}\u001b[0m\r\n");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void WriteInput(string text)
    {
        var shell = _shell;
        if (shell is null || !Connected || string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            shell.Stream.Write(bytes, 0, bytes.Length);
            shell.Stream.Flush();
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Terminal", $"{Title}: 写入远端失败: {ex.Message}");
        }
    }

    /// <summary>发送控制序列（底部按键快捷栏用）。</summary>
    public void SendSequence(string sequence) => WriteInput(sequence);

    public async Task CloseAsync()
    {
        Connected = false;
        _cts.Cancel();
        var shell = _shell;
        _shell = null;

        if (shell is not null)
        {
            await Task.Run(() =>
            {
                try
                {
                    shell.Stream.Close();
                }
                catch
                {
                    // 忽略
                }

                shell.Dispose();
            });
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Host.Input -= OnInput;
        Host.Resized -= OnResized;
        Host.TitleChanged -= OnTitleChanged;
        Host.Bell -= OnBell;
        Host.ErrorReceived -= OnError;
        _cts.Cancel();
        _cts.Dispose();

        try
        {
            _shell?.Dispose();
        }
        catch
        {
            // 忽略
        }
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        if (_pumping)
        {
            return;
        }

        _pumping = true;
        var shell = _shell;
        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested && shell is not null)
            {
                var read = await shell.Stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                Host.Write(buffer.AsSpan(0, read));

                // 背压：JS 侧积压太多就等一下，避免内存无限涨
                while (Host.PendingBytes > 512 * 1024 && !ct.IsCancellationRequested)
                {
                    await Task.Delay(30, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Terminal", $"{Title}: 读取远端输出失败: {ex.Message}");
        }
        finally
        {
            _pumping = false;
            Connected = false;
            Host.WriteText("\r\n\u001b[33m[连接已断开]\u001b[0m\r\n");
            LogBus.Instance.Info("Terminal", $"{Title}: 连接已断开");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnInput(object? sender, string text) => WriteInput(text);

    private void OnResized(object? sender, (int Columns, int Rows) size)
    {
        try
        {
            _shell?.ChangeWindowSize((uint)size.Columns, (uint)size.Rows);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Debug("Terminal", $"{Title}: PTY 尺寸同步失败: {ex.Message}");
        }
    }

    private void OnTitleChanged(object? sender, string title)
    {
        if (string.IsNullOrWhiteSpace(title) || title == Title)
        {
            return;
        }

        Title = title;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnBell(object? sender, EventArgs e)
    {
        try
        {
            MessageBeep(0x00000040); // MB_ICONASTERISK
        }
        catch
        {
            // 忽略
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    private void OnError(object? sender, string message) =>
        LogBus.Instance.Error("Terminal", $"{Title}: {message}");
}
