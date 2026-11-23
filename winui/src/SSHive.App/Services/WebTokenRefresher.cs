using SSHive.Core.Dsh;
using SSHive.Core.Logging;

namespace SSHive.App.Services;

/// <summary>dsh-web 的 token 每小时/每次重启都会变，加载前换成服务器日志里的最新地址。</summary>
public static class WebTokenRefresher
{
    public static async Task<Uri?> RefreshAsync(WebSession session)
    {
        if (session.TunnelId is null ||
            !session.Url.QueryParameters().ContainsKey("token"))
        {
            return null;
        }

        try
        {
            var state = AppState.Instance;
            var tunnel = state.Tunnels.FirstOrDefault(t => t.Id == session.TunnelId);
            if (tunnel is null)
            {
                return null;
            }

            var server = state.Servers.FirstOrDefault(s => s.Id == tunnel.ServerId);
            var ssh = server is null ? null : state.SessionOf(server.Id);
            if (server is null || ssh is null || !ssh.IsConnected)
            {
                return null;
            }

            var endpoint = await DshDiscovery.FetchAsync(ssh, server.DisplayName).ConfigureAwait(false);
            if (endpoint is null)
            {
                return null;
            }

            state.MatchExistingTunnel(endpoint);
            var freshUrl = await state.EnsureDshLocalUrlAsync(endpoint).ConfigureAwait(false);
            if (!Uri.TryCreate(freshUrl, UriKind.Absolute, out var fresh))
            {
                return null;
            }

            // 只允许换 token：路径不同就不跳，避免把标签带到别的页面
            var oldPath = string.IsNullOrEmpty(session.Url.AbsolutePath) ? "/" : session.Url.AbsolutePath;
            if (!string.Equals(fresh.AbsolutePath, oldPath, StringComparison.Ordinal))
            {
                return null;
            }

            if (fresh.ToString() != session.Url.ToString())
            {
                LogBus.Instance.Debug("Web", $"dsh token 已刷新 → {fresh}");
            }

            return fresh;
        }
        catch (Exception ex)
        {
            LogBus.Instance.Debug("Web", $"刷新 dsh token 失败：{ex.Message}");
            return null;
        }
    }

    private static IDictionary<string, string> QueryParameters(this Uri uri)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var query = uri.Query;
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index > 0)
            {
                result[Uri.UnescapeDataString(pair[..index])] = Uri.UnescapeDataString(pair[(index + 1)..]);
            }
        }

        return result;
    }
}
