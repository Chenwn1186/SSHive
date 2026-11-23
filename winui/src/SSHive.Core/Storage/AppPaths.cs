namespace SSHive.Core.Storage;

/// <summary>
/// 应用数据位置。全部集中在这里，便于测试覆盖与排障。
/// </summary>
public static class AppPaths
{
    private const string ProductFolder = "SSHive";
    private const string LegacyCompanyFolder = "com.chenwnx";

    /// <summary>测试用：把"本地数据根"重定向到临时目录。仅程序集内可见。</summary>
    internal static string? LocalRootOverride { get; set; }

    /// <summary>测试用：把"漫游数据根"（旧版配置所在处）重定向。仅程序集内可见。</summary>
    internal static string? RoamingRootOverride { get; set; }

    public static string LocalRoot =>
        LocalRootOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductFolder);

    public static string RoamingRoot =>
        RoamingRootOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string SettingsFile => Path.Combine(LocalRoot, "settings.json");

    public static string SecretsFile => Path.Combine(LocalRoot, "secrets.dat");

    public static string LogsDirectory => Path.Combine(LocalRoot, "logs");

    public static string DefaultDownloadDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>旧版（Flutter）配置目录：<c>%APPDATA%\com.chenwnx\SSHive</c>。</summary>
    public static string LegacyConfigDirectory => Path.Combine(RoamingRoot, LegacyCompanyFolder, ProductFolder);

    /// <summary>
    /// 旧版（Flutter）flutter_secure_storage 的落盘文件：
    /// <c>%APPDATA%\com.chenwnx\SSHivelutter_secure_storage.dat</c>
    /// （DPAPI 加密的 JSON：key → value 字符串映射）。
    /// </summary>
    public static string LegacySecureStoreFile =>
        Path.Combine(LegacyConfigDirectory, "flutter_secure_storage.dat");

    /// <summary>新版 WebView2 用户数据目录（旧版目录不存在时使用）。</summary>
    public static string DefaultWebViewDataFolder => Path.Combine(LocalRoot, "EBWebView");

    /// <summary>
    /// 解析 WebView2 用户数据目录：优先沿用安装目录旁的旧版目录（<c>sshive.exe.WebView2</c>），
    /// 这样升级后网页登录态不丢；否则用 <see cref="DefaultWebViewDataFolder"/>。
    /// </summary>
    public static string ResolveWebViewDataFolder(string installDirectory)
    {
        if (!string.IsNullOrWhiteSpace(installDirectory))
        {
            var legacy = Path.Combine(installDirectory, "sshive.exe.WebView2");
            if (Directory.Exists(legacy))
            {
                return legacy;
            }
        }

        return DefaultWebViewDataFolder;
    }

    public static string EnsureLocalRoot()
    {
        Directory.CreateDirectory(LocalRoot);
        return LocalRoot;
    }
}
