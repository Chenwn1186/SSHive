using SSHive.Core.Update;

namespace SSHive.App.Services;

/// <summary>
/// 更新检查结果的应用级缓存：启动时静默检查一次，设置页与状态栏共用同一份结果，
/// 避免每次进设置页都重新请求 GitHub。
/// </summary>
public static class UpdateNotifier
{
    private static bool _checking;

    public static UpdateInfo? Last { get; private set; }

    public static event Action<UpdateInfo>? Changed;

    public static async Task<UpdateInfo?> CheckAsync(bool force = false)
    {
        if (_checking)
        {
            return Last;
        }

        if (!force && Last is { Status: UpdateStatus.Available })
        {
            return Last;
        }

        _checking = true;
        try
        {
            var info = await UpdateService.CheckAsync().ConfigureAwait(false);
            Last = info;
            Changed?.Invoke(info);
            return info;
        }
        catch
        {
            return Last;
        }
        finally
        {
            _checking = false;
        }
    }
}
