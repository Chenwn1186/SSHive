using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SSHive.Core.Logging;

namespace SSHive.Core.Update;

public enum UpdateStatus
{
    Failed,
    UpToDate,
    Available,
}

public sealed record UpdateInfo(
    UpdateStatus Status,
    string CurrentVersion,
    string? LatestVersion = null,
    string? Notes = null,
    string? DownloadUrl = null,
    long? DownloadBytes = null,
    string? ReleaseUrl = null,
    string? Error = null,
    bool ViaWebFallback = false);

/// <summary>
/// 应用内更新（移植自 <c>update_service.dart</c>）：
/// GitHub API → 失败降级到 github.com（国内网络下 API 常不可达）→
/// 下载绿色包 → 解包 → 助手脚本等进程退出后覆盖并重启。
/// </summary>
public static class UpdateService
{
    public const string Repo = "Chenwn1186/SSHive";
    public const string RepoUrl = "https://github.com/" + Repo;
    public const string FakeVersionEnv = "SSHIVE_FAKE_VERSION";

    private const string ApiLatest = "https://api.github.com/repos/" + Repo + "/releases/latest";
    private const string LatestPage = RepoUrl + "/releases/latest";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private const int DownloadAttempts = 3;

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SSHive", CurrentVersion()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static string CurrentVersion()
    {
        var fake = Environment.GetEnvironmentVariable(FakeVersionEnv)?.Trim();
        if (!string.IsNullOrEmpty(fake))
        {
            LogBus.Instance.Warn("Update", $"{FakeVersionEnv}={fake} —— 按此版本比较（仅用于测试更新流程）");
            return fake;
        }

        var asm = Assembly.GetEntryAssembly() ?? typeof(UpdateService).Assembly;
        var informational = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+', StringComparison.Ordinal);
            return plus > 0 ? informational[..plus] : informational;
        }

        return asm.GetName().Version?.ToString(3) ?? "2.0.0";
    }

    public static int CompareVersions(string a, string b) => VersionComparer.Compare(a, b);

    /// <summary>发布资产命名约定（与 Flutter 版更新器保持一致）：<c>SSHive-&lt;version&gt;-windows-x64.zip</c>。</summary>
    public static string AssetName(string version) => $"SSHive-{version}-windows-x64.zip";

    /// <summary>该版本是否被用户"忽略此版本"。</summary>
    public static bool IsSkipped(UpdateInfo info, string? skippedVersion) =>
        info.Status == UpdateStatus.Available &&
        !string.IsNullOrWhiteSpace(info.LatestVersion) &&
        !string.IsNullOrWhiteSpace(skippedVersion) &&
        CompareVersions(info.LatestVersion!, skippedVersion!) == 0;

    /// <summary>安装目录是否可写（更新助手要在那里覆盖文件；Program Files 需要管理员）。</summary>
    public static bool CanWriteInstallDirectory(out string? error)
    {
        error = null;
        var installDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        try
        {
            var probe = Path.Combine(installDir, $".write-probe-{Environment.ProcessId}");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = $"安装目录不可写：{installDir}" + Environment.NewLine + ex.Message;
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // 解析（纯函数，便于单测）
    // ---------------------------------------------------------------------

    /// <summary>从 <c>https://github.com/&lt;repo&gt;/releases/tag/v1.2.3</c> 里取出 tag。</summary>
    public static string? ParseTagFromUrl(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        var match = Regex.Match(url, @"/releases/tag/([^/?#]+)", RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        var tag = Uri.UnescapeDataString(match.Groups[1].Value.Trim());
        return tag.Length == 0 ? null : tag;
    }

    /// <summary>从 <c>releases/expanded_assets/&lt;tag&gt;</c> 片段里取出资产下载地址。</summary>
    public static List<string> ParseAssetUrlsFromAssetsHtml(string html)
    {
        var result = new List<string>();
        foreach (Match match in Regex.Matches(html, "href=\"([^\"]+)\"", RegexOptions.IgnoreCase))
        {
            var href = match.Groups[1].Value.Trim();
            if (!href.Contains("/releases/download/", StringComparison.Ordinal))
            {
                continue;
            }

            if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(href);
            }
            else if (href.StartsWith('/'))
            {
                result.Add("https://github.com" + href);
            }
            else
            {
                result.Add("https://github.com/" + href);
            }
        }

        return result;
    }

    public static string? ParseZipUrlFromAssetsHtml(string html)
    {
        var urls = ParseAssetUrlsFromAssetsHtml(html)
            .Where(u => u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return urls.FirstOrDefault(u => u.Contains("windows", StringComparison.OrdinalIgnoreCase))
               ?? urls.FirstOrDefault();
    }

    // ---------------------------------------------------------------------
    // 检查更新
    // ---------------------------------------------------------------------

    public static async Task<UpdateInfo> CheckAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion();
        var errors = new List<string>();

        try
        {
            var info = await CheckViaApiAsync(current, ct).ConfigureAwait(false);
            if (info is not null)
            {
                return info;
            }
        }
        catch (Exception ex)
        {
            errors.Add($"API 不可用（{ex.Message}）");
        }

        try
        {
            var info = await CheckViaFallbackAsync(current, ct).ConfigureAwait(false);
            if (info is not null)
            {
                return info;
            }

            errors.Add("网页路径未能解析出版本信息");
        }
        catch (Exception ex)
        {
            errors.Add($"网页路径失败（{ex.Message}）");
        }

        LogBus.Instance.Warn("Update", $"检查更新失败：{string.Join("；", errors)}");
        return new UpdateInfo(UpdateStatus.Failed, current, Error: string.Join("\n", errors));
    }

    private static async Task<UpdateInfo?> CheckViaApiAsync(string current, CancellationToken ct)
    {
        using var response = await Http.GetAsync(ApiLatest, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new UpdateInfo(UpdateStatus.UpToDate, current, current, ReleaseUrl: RepoUrl + "/releases",
                Error: "仓库暂无已发布的版本");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub API 返回 {(int)response.StatusCode}");
        }

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var root = document.RootElement;

        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString()?.Trim() : null;
        var latest = VersionComparer.Normalize(tag ?? string.Empty);
        if (string.IsNullOrEmpty(latest))
        {
            throw new FormatException("API 缺少 tag_name");
        }

        string? zipUrl = null;
        long? zipBytes = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString()?.ToLowerInvariant() ?? string.Empty
                    : string.Empty;
                if (zipUrl is null && name.EndsWith(".zip", StringComparison.Ordinal) &&
                    !name.Contains("macos", StringComparison.Ordinal))
                {
                    zipUrl = asset.TryGetProperty("browser_download_url", out var urlElement)
                        ? urlElement.GetString()
                        : null;
                    zipBytes = asset.TryGetProperty("size", out var sizeElement) &&
                               sizeElement.TryGetInt64(out var size)
                        ? size
                        : null;
                }
            }
        }

        var notes = root.TryGetProperty("body", out var body) ? body.GetString()?.Trim() : null;
        var releaseUrl = root.TryGetProperty("html_url", out var htmlUrl) ? htmlUrl.GetString() : null;
        return BuildInfo(current, latest, notes, zipUrl, zipBytes, releaseUrl, viaWebFallback: false);
    }

    private static async Task<UpdateInfo?> CheckViaFallbackAsync(string current, CancellationToken ct)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = Timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SSHive", current));

        using var head = await client.GetAsync(LatestPage, ct).ConfigureAwait(false);
        var location = head.Headers.Location?.ToString();
        var tag = ParseTagFromUrl(location);
        if (string.IsNullOrEmpty(tag))
        {
            var html = await head.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            tag = ParseTagFromUrl(Regex.Match(html, @"/releases/tag/[^""\s>]+").Value);
        }

        if (string.IsNullOrEmpty(tag))
        {
            throw new FormatException("未能从 releases/latest 解析出版本号");
        }

        var latest = VersionComparer.Normalize(tag);
        string? zipUrl = null;
        try
        {
            var assetsHtml = await client
                .GetStringAsync($"{RepoUrl}/releases/expanded_assets/{tag}", ct)
                .ConfigureAwait(false);
            zipUrl = ParseZipUrlFromAssetsHtml(assetsHtml);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Debug("Update", $"读取资产列表失败：{ex.Message}");
        }

        LogBus.Instance.Info(
            "Update",
            $"降级路径命中：{tag}" + (zipUrl is null ? "（未取到 Windows 包链接）" : "，Windows 包已取到"));
        return BuildInfo(current, latest, null, zipUrl, null, $"{RepoUrl}/releases/tag/{tag}", viaWebFallback: true);
    }

    private static UpdateInfo BuildInfo(
        string current,
        string latest,
        string? notes,
        string? zipUrl,
        long? zipBytes,
        string? releaseUrl,
        bool viaWebFallback)
    {
        var newer = CompareVersions(latest, current) > 0;
        LogBus.Instance.Info(
            "Update",
            $"检查更新：当前 {current}，最新 {latest} → {(newer ? "有新版本" : "已是最新")}" +
            (viaWebFallback ? "（降级路径）" : string.Empty));
        return new UpdateInfo(
            newer ? UpdateStatus.Available : UpdateStatus.UpToDate,
            current,
            latest,
            notes,
            zipUrl,
            zipBytes,
            releaseUrl,
            null,
            viaWebFallback);
    }

    // ---------------------------------------------------------------------
    // 下载与安装
    // ---------------------------------------------------------------------

    public static async Task<string> DownloadAsync(
        UpdateInfo info,
        IProgress<(long Received, long? Total)>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(info.DownloadUrl))
        {
            throw new InvalidOperationException("该版本没有提供 Windows 包");
        }

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SSHive",
            "update");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, $"SSHive-{info.LatestVersion ?? "latest"}-windows-x64.zip");

        Exception? last = null;
        for (var attempt = 1; attempt <= DownloadAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }

                await DownloadOnceAsync(info.DownloadUrl, file, info.DownloadBytes, progress, ct)
                    .ConfigureAwait(false);
                LogBus.Instance.Info("Update", $"更新包已下载：{file}（第 {attempt} 次尝试）");
                return file;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                LogBus.Instance.Warn("Update", $"下载第 {attempt} 次失败：{ex.Message}");
                if (attempt < DownloadAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct).ConfigureAwait(false);
                }
            }
        }

        throw last ?? new InvalidOperationException("下载失败");
    }

    private static async Task DownloadOnceAsync(
        string url,
        string file,
        long? expectedBytes,
        IProgress<(long, long?)>? progress,
        CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? expectedBytes;
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = File.Create(file);

        var buffer = new byte[81920];
        long received = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            received += read;
            progress?.Report((received, total));
        }

        if (total is > 0 && received != total)
        {
            throw new IOException($"下载不完整：{received}/{total}");
        }
    }

    /// <summary>解包绿色包，返回解包目录（内含新的 sshive.exe）。</summary>
    public static async Task<string> StageAsync(string zipPath, UpdateInfo info, CancellationToken ct = default)
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SSHive",
            "update");
        var destination = Path.Combine(root, $"staged-{info.LatestVersion ?? "new"}");
        if (Directory.Exists(destination))
        {
            Directory.Delete(destination, recursive: true);
        }

        Directory.CreateDirectory(destination);

        var tar = Path.Combine(
            Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows",
            "System32",
            "tar.exe");
        var extracted = false;
        if (File.Exists(tar))
        {
            await Task.Run(
                () => Process.Start(new ProcessStartInfo(tar, $"-xf \"{zipPath}\" -C \"{destination}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                })?.WaitForExit(), ct).ConfigureAwait(false);
            extracted = File.Exists(Path.Combine(destination, "sshive.exe"));
        }

        if (!extracted)
        {
            await Task.Run(
                () => Process.Start(new ProcessStartInfo(
                    "powershell",
                    $"-NoProfile -ExecutionPolicy Bypass -Command \"Expand-Archive -LiteralPath '{zipPath}' -DestinationPath '{destination}' -Force\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                })?.WaitForExit(), ct).ConfigureAwait(false);
            extracted = File.Exists(Path.Combine(destination, "sshive.exe"));
        }

        if (!extracted)
        {
            throw new InvalidOperationException("解包后没有找到 sshive.exe，更新包结构不符合预期");
        }

        LogBus.Instance.Info("Update", $"Windows 更新已解包：{destination}");
        return destination;
    }

    /// <summary>生成"等应用退出 → 镜像覆盖安装目录 → 重启 → 清理"的批处理脚本（纯 ASCII）。</summary>
    public static string BuildApplyScript(
        string stagedDir,
        string installDir,
        string exeName,
        int pid,
        string cleanupDir)
    {
        // cmd.exe 在本机默认代码页 936，脚本里出现中文会乱码甚至让 robocopy 参数解析失败。
        // 用 8.3 短路径把中文目录转成纯 ASCII（转换失败时保留原路径并告警）。
        stagedDir = ToShortPath(stagedDir);
        installDir = ToShortPath(installDir);
        cleanupDir = ToShortPath(cleanupDir);
        if (!IsAscii(stagedDir) || !IsAscii(installDir))
        {
            // 短路径不可用时退回原路径：脚本按 OEM 代码页写盘，中文仍可被 cmd 正确解析
            LogBus.Instance.Debug("Update", "安装目录无法转成 8.3 短路径，脚本将按系统 OEM 代码页写入");
        }

        var builder = new StringBuilder();
        builder.AppendLine("@echo off");
        builder.AppendLine("setlocal enableextensions");
        builder.AppendLine("rem Wait for the running SSHive to exit, then mirror the staged");
        builder.AppendLine("rem release into the install directory and relaunch it.");
        builder.AppendLine($"set \"SRC={stagedDir}\"");
        builder.AppendLine($"set \"DST={installDir}\"");
        builder.AppendLine($"set \"PID={pid}\"");
        builder.AppendLine("set /a tries=0");
        builder.AppendLine(":wait");
        builder.AppendLine("tasklist /FI \"PID eq %PID%\" 2>nul | findstr /C:\"%PID%\" >nul");
        builder.AppendLine("if errorlevel 1 goto apply");
        builder.AppendLine("set /a tries+=1");
        builder.AppendLine("if %tries% GTR 180 goto apply");
        builder.AppendLine("timeout /t 1 /nobreak >nul");
        builder.AppendLine("goto wait");
        builder.AppendLine(":apply");
        builder.AppendLine("robocopy \"%SRC%\" \"%DST%\" /MIR /XJ " +
                           "/XD EBWebView sshive.exe.WebView2 sshagent.exe.WebView2 " +
                           "/XF *.zip /R:3 /W:1 /NFL /NDL /NJH /NJS /NP");
        builder.AppendLine($"start \"\" \"%DST%\\{exeName}\"");
        builder.AppendLine($"rd /s /q \"{cleanupDir}\" 2>nul");
        builder.AppendLine("endlocal");
        return builder.ToString();
    }

    private static bool IsAscii(string value) => value.All(ch => ch < 128);

    /// <summary>系统 OEM 代码页（中文 Windows 上是 936）。</summary>
    private static Encoding OemEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    private static string ToShortPath(string path)
    {
        try
        {
            var buffer = new StringBuilder(1024);
            var length = GetShortPathName(path, buffer, buffer.Capacity);
            if (length > 0 && length < buffer.Capacity)
            {
                return buffer.ToString(0, length);
            }
        }
        catch
        {
            // 忽略，退回原路径
        }

        return path;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferLength);

    /// <summary>启动助手脚本完成覆盖与重启，然后退出当前进程。</summary>
    public static void Apply(string stagedDir, string exeName, string cleanupDir)
    {
        var installDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var script = Path.Combine(Path.GetDirectoryName(stagedDir) ?? stagedDir, "apply_update.cmd");
        File.WriteAllText(
            script,
            BuildApplyScript(stagedDir, installDir.TrimEnd('\\'), exeName, Environment.ProcessId, cleanupDir),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        LogBus.Instance.Info("Update", $"启动更新助手：{script}（安装目录 {installDir}）");
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });

        LogBus.Instance.Info("Update", "应用即将退出以完成更新…");
        Task.Delay(600).GetAwaiter().GetResult();
        Environment.Exit(0);
    }
}
