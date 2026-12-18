using System.Text.Json.Serialization;
using SSHive.Core.Models;

namespace SSHive.Core.Storage;

/// <summary>整份应用配置（非敏感部分）。敏感字段在 <see cref="SecretStore"/>。</summary>
public sealed class AppSettings
{
    [JsonPropertyName("servers")]
    public List<ServerConfig> Servers { get; set; } = new();

    [JsonPropertyName("tunnels")]
    public List<TunnelConfig> Tunnels { get; set; } = new();

    [JsonPropertyName("preferences")]
    public Preferences Preferences { get; set; } = new();
}

/// <summary>用户偏好（键名与 Flutter 版语义对应，但合并进单一文件）。</summary>
public sealed class Preferences
{
    /// <summary>下载目录；为空时用系统"下载"目录。</summary>
    [JsonPropertyName("downloadDirectory")]
    public string? DownloadDirectory { get; set; }

    /// <summary>文本预览字体键（与旧版 <c>sshagent_viewer_font</c> 取值一致）。</summary>
    [JsonPropertyName("viewerFontKey")]
    public string? ViewerFontKey { get; set; }

    /// <summary>按服务器 id 分开的常用路径（名称 + 远端目录）。</summary>
    [JsonPropertyName("favoritePaths")]
    public Dictionary<string, List<FavoritePath>> FavoritePaths { get; set; } = new();

    /// <summary>每个服务器最后一次成功获取的 dsh-web 地址（journal 轮转时兜底）。</summary>
    [JsonPropertyName("dshUrlCache")]
    public Dictionary<string, DshUrlCacheEntry> DshUrlCache { get; set; } = new();

    /// <summary>用户选择"忽略此版本"的版本号（自动更新检查会跳过它）。</summary>
    [JsonPropertyName("skippedVersion")]
    public string? SkippedVersion { get; set; }

    /// <summary>文本/代码预览字体族（逗号分隔的候选）。</summary>
    [JsonPropertyName("viewerFontFamily")]
    public string ViewerFontFamily { get; set; } = "Cascadia Mono, Consolas";

    /// <summary>文本/代码预览字号（DIP）。</summary>
    [JsonPropertyName("viewerFontSize")]
    public double ViewerFontSize { get; set; } = 13;

    /// <summary>文本/代码预览行高（DIP）。</summary>
    [JsonPropertyName("viewerLineHeight")]
    public double ViewerLineHeight { get; set; } = 20;

    /// <summary>字符间距（1/1000 em，0 = 默认）。</summary>
    [JsonPropertyName("viewerCharacterSpacing")]
    public int ViewerCharacterSpacing { get; set; }

    /// <summary>文本/代码预览是否自动换行。</summary>
    [JsonPropertyName("viewerWordWrap")]
    public bool ViewerWordWrap { get; set; }

    /// <summary>文本预览滚轮倍率（1 = 标准）。</summary>
    [JsonPropertyName("viewerScrollFactor")]
    public double ViewerScrollFactor { get; set; } = 1.0;

    /// <summary>网页滚轮倍率（1 = 系统手感）。</summary>
    [JsonPropertyName("webScrollMultiplier")]
    public int WebScrollMultiplier { get; set; } = 1;

    /// <summary>终端滚轮倍率。</summary>
    [JsonPropertyName("terminalScrollMultiplier")]
    public int TerminalScrollMultiplier { get; set; } = 2;

    [JsonPropertyName("verboseLogging")]
    public bool VerboseLogging { get; set; }

    [JsonPropertyName("windowWidth")]
    public int WindowWidth { get; set; }

    [JsonPropertyName("windowHeight")]
    public int WindowHeight { get; set; }

    [JsonPropertyName("windowMaximized")]
    public bool WindowMaximized { get; set; }

    [JsonPropertyName("activeServerId")]
    public string? ActiveServerId { get; set; }

    /// <summary>上次打开的网页标签（退出还原）。</summary>
    [JsonPropertyName("webSessions")]
    public WebSessionsState? WebSessions { get; set; }
}

/// <summary>网页标签还原状态（字段与旧版 <c>sshagent_web_sessions</c> 对齐）。</summary>
public sealed class WebSessionsState
{
    [JsonPropertyName("activeIndex")]
    public int ActiveIndex { get; set; } = -1;

    [JsonPropertyName("sessions")]
    public List<WebSessionState> Sessions { get; set; } = new();
}

public sealed class WebSessionState
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("tunnelId")]
    public string? TunnelId { get; set; }
}

/// <summary>dsh-web 地址缓存：只有服务启动时间没变，token 才仍然有效。</summary>
public sealed class DshUrlCacheEntry
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("serviceStartedAt")]
    public string ServiceStartedAt { get; set; } = string.Empty;

    [JsonPropertyName("savedAt")]
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>文件管理器里的一个常用路径。</summary>
public sealed class FavoritePath
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;
}
