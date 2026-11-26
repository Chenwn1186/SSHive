using System.Text.RegularExpressions;
using SSHive.Core.Logging;
using SSHive.Core.Ssh;

namespace SSHive.Core.Dsh;

/// <summary>服务器上的 dsh-web（DeepSeek Harness Web）访问地址。</summary>
public sealed class DshEndpoint
{
    public required string ServerId { get; init; }

    public required string ServerName { get; init; }

    /// <summary>服务器日志里取到的原始地址（自带 token 参数）。</summary>
    public required Uri RawUrl { get; init; }

    /// <summary>经本地隧道映射后的可用地址（尚无隧道时为 null）。</summary>
    public string? LocalUrl { get; set; }

    /// <summary>复用的/新建的隧道本地端口。</summary>
    public int? LocalPort { get; set; }

    /// <summary>匹配/新建的隧道 id（用于确认隧道确实在跑）。</summary>
    public string? TunnelId { get; set; }

    public bool TunnelReady => LocalUrl is not null;

    public int Port => RawUrl.IsDefaultPort
        ? (RawUrl.Scheme == "https" ? 443 : 80)
        : RawUrl.Port;
}

/// <summary>
/// 自动发现 dsh-web 最新访问地址（移植自 <c>dsh_discovery.dart</c>）。
/// 依赖服务器上以 user 服务方式运行的 <c>dsh-web</c>（<c>journalctl --user -u dsh-web</c>）。
/// </summary>
public static class DshDiscovery
{
    /// <summary>从 journald 日志中取最后一条带 token 的 http 地址。</summary>
    public const string JournalCommand =
        "journalctl --user -u dsh-web --no-pager 2>/dev/null | grep -oE 'http://[^ ]*token=[A-Za-z0-9_-]+' | tail -1";

    /// <summary>
    /// 只查本次启动之后的日志（ActiveEnterTimestamp 起点）。
    /// dsh-web 长期不重启时，启动时打印的 token 地址会被 journal 轮转掉；按启动时间取范围更稳。
    /// </summary>
    public const string JournalSinceStartCommand =
        "journalctl --user -u dsh-web --no-pager --since \"$(XDG_RUNTIME_DIR=/run/user/$(id -u) systemctl --user show dsh-web -p ActiveEnterTimestamp --value)\" 2>/dev/null " +
        "| grep -oE 'http://[^ ]*token=[A-Za-z0-9_-]+' | tail -1";

    /// <summary>
    /// dsh-web 是否正在运行：journal 里永远留着上一次启动的地址，
    /// 服务停了也照样能 grep 到，必须先确认 active。
    /// </summary>
    public const string ActiveCommand =
        "XDG_RUNTIME_DIR=/run/user/$(id -u) systemctl --user is-active dsh-web";

    private static readonly Regex UrlPattern = new(
        @"http://\S*token=[A-Za-z0-9_-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static async Task<DshEndpoint?> FetchAsync(
        SshSession session,
        string serverName,
        CancellationToken ct = default)
    {
        if (!session.IsConnected)
        {
            return null;
        }

        try
        {
            var active = (await session.RunCommandAsync(ActiveCommand, ct: ct).ConfigureAwait(false)).Trim();
            if (active != "active")
            {
                LogBus.Instance.Warn(
                    "DSH",
                    $"{serverName}: dsh-web 未运行（当前状态「{active}」），日志里的地址是上次启动留下的，不可用");
                return null;
            }

            var output = await session.RunCommandAsync(JournalCommand, ct: ct).ConfigureAwait(false);
            var url = ExtractUrl(output);
            if (url is null)
            {
                LogBus.Instance.Debug("DSH", $"{serverName}: 日志中未找到 dsh-web 地址");
                return null;
            }

            var endpoint = new DshEndpoint
            {
                ServerId = session.Server.Id,
                ServerName = serverName,
                RawUrl = url,
            };
            LogBus.Instance.Info(
                "DSH",
                $"{serverName}: 发现 dsh-web 地址 {url.Host}:{url.Port}");
            return endpoint;
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("DSH", $"{serverName}: 获取 dsh-web 地址失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>从命令输出中解析出带 token 的地址（取最后一条，即最新启动的实例）。</summary>
    public static Uri? ExtractUrl(string output)
    {
        var matches = UrlPattern.Matches(output);
        if (matches.Count == 0)
        {
            return null;
        }

        return Uri.TryCreate(matches[^1].Value, UriKind.Absolute, out var uri) ? uri : null;
    }

    /// <summary>主机名是否为回环地址。</summary>
    public static bool IsLoopbackHost(string host)
    {
        var value = host.Trim().ToLowerInvariant();
        return value is "127.0.0.1" or "localhost" or "::1" or "[::1]";
    }

    /// <summary>构造本机访问地址（保留原 path 与 query，token 不丢）。</summary>
    public static string BuildLocalUrl(Uri raw, int localPort)
    {
        var scheme = string.IsNullOrEmpty(raw.Scheme) ? "http" : raw.Scheme;
        var path = string.IsNullOrEmpty(raw.AbsolutePath) ? "/" : raw.AbsolutePath;
        var query = string.IsNullOrEmpty(raw.Query) ? string.Empty : raw.Query;
        return $"{scheme}://127.0.0.1:{localPort}{path}{query}";
    }
}
