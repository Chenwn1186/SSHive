using SSHive.Core.Update;
using Xunit;

namespace SSHive.Tests;

/// <summary>对应 Flutter 版 <c>update_service_test.dart</c> 的解析与脚本用例。</summary>
public sealed class UpdateServiceTests
{
    [Fact]
    public void 从releases页面地址取tag()
    {
        Assert.Equal("v1.0.4", UpdateService.ParseTagFromUrl(
            "https://github.com/Chenwn1186/SSHive/releases/tag/v1.0.4"));
        Assert.Null(UpdateService.ParseTagFromUrl("https://github.com/Chenwn1186/SSHive/releases"));
        Assert.Null(UpdateService.ParseTagFromUrl(null));
    }

    [Fact]
    public void 从expanded_assets片段取资产直链()
    {
        const string html = """
            <a href="/Chenwn1186/SSHive/releases/download/v2.0.0/SSHive-Windows-x64.zip">zip</a>
            <a href="/Chenwn1186/SSHive/releases/download/v2.0.0/SSHive-2.0.0.apk">apk</a>
            <a href="/Chenwn1186/SSHive/releases/download/v2.0.0/notes.txt">notes</a>
            """;

        var urls = UpdateService.ParseAssetUrlsFromAssetsHtml(html);
        Assert.Equal(3, urls.Count);
        Assert.All(urls, u => Assert.StartsWith("https://github.com/", u, StringComparison.Ordinal));
        Assert.Equal(
            "https://github.com/Chenwn1186/SSHive/releases/download/v2.0.0/SSHive-Windows-x64.zip",
            UpdateService.ParseZipUrlFromAssetsHtml(html));
    }

    [Fact]
    public void Windows包优先选名字带windows的zip()
    {
        const string html = """
            <a href="/r/releases/download/v1/a-source.zip">a</a>
            <a href="/r/releases/download/v1/SSHive-Windows-x64.zip">b</a>
            """;
        Assert.Contains("SSHive-Windows-x64.zip", UpdateService.ParseZipUrlFromAssetsHtml(html), StringComparison.Ordinal);
    }

    [Fact]
    public void 更新助手脚本等进程退出并镜像覆盖()
    {
        var script = UpdateService.BuildApplyScript(
            @"C:\stage", @"D:\app", "sshive.exe", 1234, @"C:\stage");

        Assert.Contains(":wait", script, StringComparison.Ordinal);
        Assert.Contains("tasklist /FI \"PID eq %PID%\"", script, StringComparison.Ordinal);
        Assert.Contains("robocopy \"%SRC%\" \"%DST%\" /MIR", script, StringComparison.Ordinal);
        Assert.Contains("/XD EBWebView sshive.exe.WebView2", script, StringComparison.Ordinal);
        Assert.Contains("start \"\" \"%DST%\\sshive.exe\"", script, StringComparison.Ordinal);
        Assert.Contains("rd /s /q", script, StringComparison.Ordinal);
    }

    [Fact]
    public void 纯ASCII路径的助手脚本不含任何非ASCII字符()
    {
        var script = UpdateService.BuildApplyScript(
            @"C:\stage", @"D:pp", "sshive.exe", 1, @"C:\stage");
        Assert.All(script, ch => Assert.True(ch < 128, $"发现非 ASCII 字符：{ch}"));
    }

    [Fact]
    public void 中文路径按系统OEM代码页可无损写盘()
    {
        var root = Path.Combine(Path.GetTempPath(), "SSHive更新测试");
        var stage = Path.Combine(root, "暂存");
        var install = Path.Combine(root, "应用");
        Directory.CreateDirectory(stage);
        Directory.CreateDirectory(install);
        try
        {
            var script = UpdateService.BuildApplyScript(stage, install, "sshive.exe", 1, stage);
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            var oem = System.Text.Encoding.GetEncoding(
                System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            var roundTrip = oem.GetString(oem.GetBytes(script));
            Assert.Equal(script, roundTrip);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }


    [Fact]
    public void 资产名与旧版更新器约定一致()
    {
        Assert.Equal("SSHive-2.1.0-windows-x64.zip", UpdateService.AssetName("2.1.0"));
    }

    [Fact]
    public void 忽略版本只匹配同一版本()
    {
        var available = new UpdateInfo(UpdateStatus.Available, "2.0.0", "2.1.0");
        Assert.True(UpdateService.IsSkipped(available, "2.1.0"));
        Assert.False(UpdateService.IsSkipped(available, "2.0.9"));
        Assert.False(UpdateService.IsSkipped(available, null));
        Assert.False(UpdateService.IsSkipped(new UpdateInfo(UpdateStatus.UpToDate, "2.0.0", "2.0.0"), "2.0.0"));
    }


    [Fact]
    public void 发布说明转换为纯文本()
    {
        var markdown = string.Join(Environment.NewLine, new[]
        {
            "## 修复",
            string.Empty,
            "**现象**：底部提示条不消失",
            string.Empty,
            "- `busy` 未复位",
            "- 新增超时保护",
            string.Empty,
            "见 [发布页](https://example.com)。",
        });

        var text = ReleaseNotes.ToPlainText(markdown);
        Assert.DoesNotContain("##", text);
        Assert.DoesNotContain("**", text);
        Assert.DoesNotContain("`", text);
        Assert.Contains("修复", text);
        Assert.Contains("• busy 未复位", text);
        Assert.Contains("见 发布页。", text);
    }

    [Fact]
    public void 空发布说明返回空串()
    {
        Assert.Equal(string.Empty, ReleaseNotes.ToPlainText(null));
        Assert.Equal(string.Empty, ReleaseNotes.ToPlainText("   "));
    }
}
