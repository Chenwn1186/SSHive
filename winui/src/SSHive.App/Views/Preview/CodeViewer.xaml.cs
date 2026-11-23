using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using SSHive.App.Services;
using SSHive.Core.Logging;

namespace SSHive.App.Views.Preview;

/// <summary>
/// 代码预览：WebView2 + highlight.js（190+ 语言，离线）。
/// 选择 WebView 而不是自绘：语言覆盖与高亮质量远好于自研，且大文件由浏览器滚动/渲染。
/// </summary>
public sealed partial class CodeViewer : UserControl
{
    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp",
        [".csx"] = "csharp",
        [".dart"] = "dart",
        [".py"] = "python",
        [".pyw"] = "python",
        [".js"] = "javascript",
        [".mjs"] = "javascript",
        [".cjs"] = "javascript",
        [".jsx"] = "javascript",
        [".ts"] = "typescript",
        [".tsx"] = "typescript",
        [".go"] = "go",
        [".rs"] = "rust",
        [".c"] = "c",
        [".h"] = "c",
        [".cpp"] = "cpp",
        [".cc"] = "cpp",
        [".cxx"] = "cpp",
        [".hpp"] = "cpp",
        [".hh"] = "cpp",
        [".java"] = "java",
        [".kt"] = "kotlin",
        [".kts"] = "kotlin",
        [".swift"] = "swift",
        [".m"] = "objectivec",
        [".mm"] = "objectivec",
        [".sh"] = "bash",
        [".bash"] = "bash",
        [".zsh"] = "bash",
        [".fish"] = "bash",
        [".ps1"] = "powershell",
        [".psm1"] = "powershell",
        [".bat"] = "batch",
        [".cmd"] = "batch",
        [".json"] = "json",
        [".jsonc"] = "json",
        [".yaml"] = "yaml",
        [".yml"] = "yaml",
        [".toml"] = "ini",
        [".ini"] = "ini",
        [".cfg"] = "ini",
        [".conf"] = "nginx",
        [".properties"] = "properties",
        [".xml"] = "xml",
        [".html"] = "xml",
        [".htm"] = "xml",
        [".xaml"] = "xml",
        [".css"] = "css",
        [".scss"] = "scss",
        [".less"] = "less",
        [".sql"] = "sql",
        [".md"] = "markdown",
        [".vue"] = "xml",
        [".php"] = "php",
        [".rb"] = "ruby",
        [".lua"] = "lua",
        [".r"] = "r",
        [".pl"] = "perl",
        [".cmake"] = "cmake",
        [".gradle"] = "groovy",
        [".groovy"] = "groovy",
        [".diff"] = "diff",
        [".patch"] = "diff",
        [".tex"] = "latex",
        [".proto"] = "protobuf",
        [".graphql"] = "graphql",
        [".vim"] = "vim",
        [".dockerfile"] = "dockerfile",
        [".makefile"] = "makefile",
    };

    private bool _initialized;
    private bool _ready;
    private bool _dark;
    private string _text = string.Empty;
    private string _language = string.Empty;

    public CodeViewer()
    {
        InitializeComponent();
    }

    /// <summary>按扩展名返回 highlight.js 语言 id；未知返回空串（交给自动识别）。</summary>
    public static string LanguageFor(string extension) =>
        Languages.TryGetValue(extension, out var language) ? language : string.Empty;

    public static bool IsSupported(string extension) => Languages.ContainsKey(extension);

    public async Task LoadAsync(string text, string extension, bool dark)
    {
        _text = text;
        _language = LanguageFor(extension);
        _dark = dark;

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
                    "code.sshive.local",
                    Path.Combine(AppContext.BaseDirectory, "Markdown"),
                    CoreWebView2HostResourceAccessKind.DenyCors);
                core.WebMessageReceived += OnWebMessageReceived;
                Web.Source = new Uri("https://code.sshive.local/code.html");
            }

            if (_ready)
            {
                Render();
            }
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Preview", $"代码预览初始化失败：{ex.Message}");
        }
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(args.WebMessageAsJson);
            if (document.RootElement.TryGetProperty("t", out var type) && type.GetString() == "ready")
            {
                _ready = true;
                Post(new { t = "theme", v = _dark ? "dark" : "light" });
                Render();
            }
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Preview", $"代码预览消息解析失败：{ex.Message}");
        }
    }

    private void Render()
    {
        Post(new { t = "code", v = _text, lang = _language });
    }

    private void Post(object message)
    {
        try
        {
            Web.CoreWebView2?.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(message));
        }
        catch
        {
            // 页面未就绪时忽略
        }
    }
}
