using Microsoft.Web.WebView2.Core;
using SSHive.Core.Logging;
using SSHive.Core.Storage;

namespace SSHive.App.Services;

/// <summary>
/// 全应用共享一个 WebView2 环境：Cookie / 缓存 / 登录态跨窗口一致，
/// 且用户数据目录优先沿用旧版（<c>sshive.exe.WebView2</c>），升级后网页仍是登录状态。
/// </summary>
public static class WebViewEnvironmentProvider
{
    private static Task<CoreWebView2Environment>? _environment;

    public static Task<CoreWebView2Environment> GetAsync() => _environment ??= CreateAsync();

    private static async Task<CoreWebView2Environment> CreateAsync()
    {
        var dataFolder = AppPaths.ResolveWebViewDataFolder(AppContext.BaseDirectory);
        Directory.CreateDirectory(dataFolder);

        // 隧道里跑的是明文 http 服务：Chromium 默认会把 http 升级成 https，
        // 那会让 http://127.0.0.1:port 直接打不开（与 Flutter 版保持同一处理）。
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = "--disable-features=HttpsUpgrades",
        };
        var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, dataFolder, options);

        LogBus.Instance.Info("WebView", $"WebView2 环境已就绪（数据目录：{dataFolder}）");
        return environment;
    }
}
