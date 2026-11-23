using System;
using System.Collections.Generic;

namespace SSHive.App.Services;

/// <summary>
/// 跨页导航（页签之间互相跳转用）：主页监听页面切换，网页页消费打开标签请求，
/// 文件页消费"选中哪个服务器"的请求。
/// </summary>
public sealed class NavigationService
{
    public static NavigationService Instance { get; } = new();

    public event Action<string>? PageRequested;

    public event Action<Uri, string?, string?>? WebTabRequested;

    public event Action<string>? FileServerRequested;

    public event Action<string, string?>? TerminalRequested;

    public void GoToPage(string tag) => PageRequested?.Invoke(tag);

    public void OpenWebTab(Uri url, string? title = null, string? tunnelId = null) =>
        WebTabRequested?.Invoke(url, title, tunnelId);

    public void ShowFiles(string serverId) => FileServerRequested?.Invoke(serverId);

    public void OpenTerminal(string serverId, string? startDirectory = null) =>
        TerminalRequested?.Invoke(serverId, startDirectory);
}
