using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using SSHive.App.Services;
using SSHive.Core.Logging;

namespace SSHive.App.Views.Preview;

/// <summary>Markdown 预览：复用仓库 assets/md_viewer（markdown-it + KaTeX + highlight.js），离线可用。</summary>
public sealed partial class MarkdownViewer : UserControl
{
    private bool _initialized;
    private bool _ready;
    private string? _pendingMarkdown;
    private bool _dark;

    public MarkdownViewer()
    {
        InitializeComponent();
    }

    /// <summary>设置主题（跟随应用深浅色）。</summary>
    public void SetTheme(bool dark)
    {
        _dark = dark;
        Post(new { t = "theme", v = dark ? "dark" : "light" });
    }

    public async Task LoadAsync(string markdown, bool dark)
    {
        _dark = dark;
        _pendingMarkdown = markdown;

        try
        {
            if (!_initialized)
            {
                _initialized = true;
                var environment = await WebViewEnvironmentProvider.GetAsync();
                await Web.EnsureCoreWebView2Async(environment);

                var core = Web.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.SetVirtualHostNameToFolderMapping(
                    "md.sshive.local",
                    Path.Combine(AppContext.BaseDirectory, "Markdown"),
                    CoreWebView2HostResourceAccessKind.DenyCors);
                core.WebMessageReceived += OnWebMessageReceived;
                Web.Source = new Uri("https://md.sshive.local/viewer.html");
            }

            if (_ready)
            {
                Render();
            }
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Preview", $"Markdown 预览初始化失败：{ex.Message}");
        }
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(args.WebMessageAsJson);
            var type = document.RootElement.TryGetProperty("t", out var t) ? t.GetString() : null;

            switch (type)
            {
                case "ready":
                    _ready = true;
                    SetTheme(_dark);
                    Render();
                    break;
                case "open":
                    if (document.RootElement.TryGetProperty("v", out var url) &&
                        Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri))
                    {
                        _ = Windows.System.Launcher.LaunchUriAsync(uri);
                    }

                    break;
            }
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Preview", $"Markdown 消息解析失败：{ex.Message}");
        }
    }

    private void Render()
    {
        if (_pendingMarkdown is null)
        {
            return;
        }

        Post(new { t = "md", v = _pendingMarkdown });
    }

    private void Post(object message)
    {
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(message);
            Web.CoreWebView2?.PostWebMessageAsJson(json);
        }
        catch
        {
            // 页面尚未就绪时忽略
        }
    }
}
