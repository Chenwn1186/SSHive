using Microsoft.UI.Xaml;
using SSHive.App.Services;
using SSHive.Core.Logging;

namespace SSHive.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            LogBus.Instance.Error("App", $"未处理异常：{e.Exception}");
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 配置读取是磁盘 IO：不阻塞 UI 线程，完成后再建窗口。
        _ = InitializeAndShowAsync();
    }

    private async Task InitializeAndShowAsync()
    {
        try
        {
            await Task.Run(() => AppHost.Instance.InitializeAsync()).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("App", $"初始化失败：{ex}");
        }

        _window = new MainWindow();
        _window.Activate();
    }
}
