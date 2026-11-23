using Microsoft.UI.Xaml;
using SSHive.App.Services;
using SSHive.Core.Logging;

namespace SSHive.App;

public partial class App : Application
{
    private Window? _window;

    /// <summary>主窗口句柄（文件选择器等 WinRT API 需要）。</summary>
    public static nint MainWindowHandle { get; set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            LogBus.Instance.Error("App", $"未处理异常：{e.Exception}");
            WriteCrashLog("UnhandledException", e.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog("AppDomain", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            WriteCrashLog("UnobservedTask", e.Exception);
        };
    }

    /// <summary>崩溃兜底：GUI 进程没有控制台，异常必须落盘才能事后排查。</summary>
    private static void WriteCrashLog(string source, Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(SSHive.Core.Storage.AppPaths.LogsDirectory);
            var file = Path.Combine(SSHive.Core.Storage.AppPaths.LogsDirectory, "crash.log");
            File.AppendAllText(
                file,
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] {source}" + Environment.NewLine +
                (exception?.ToString() ?? "(null)") + Environment.NewLine + Environment.NewLine);
        }
        catch
        {
            // 记不下来也不能再抛
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        LogFile.Initialize(Path.Combine(
            SSHive.Core.Storage.AppPaths.LogsDirectory, "sshive.log"));
        // 配置读取是磁盘 IO：不阻塞 UI 线程，完成后再建窗口。
        _ = InitializeAndShowAsync();
    }

    private async Task InitializeAndShowAsync()
    {
        try
        {
            await Task.Run(() => AppState.Instance.LoadAsync()).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("App", $"初始化失败：{ex}");
        }

        _window = new MainWindow();
        _window.Activate();

        // 自动连接放在窗口显示之后：避免启动时先卡在网络上
        _ = AppState.Instance.ApplyAutoConnectAsync();
    }
}
