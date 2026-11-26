using SSHive.Core.Dsh;
using SSHive.Core.Files;
using Xunit;

namespace SSHive.Tests;

/// <summary>对应 Flutter 版 <c>dsh_discovery_test.dart</c>，外加 SFTP 路径工具。</summary>
public sealed class DshAndPathTests
{
    [Fact]
    public void 解析journalctl单行输出()
    {
        var url = DshDiscovery.ExtractUrl(
            "[INFO] listening http://127.0.0.1:3080/?token=abcDEF123");
        Assert.NotNull(url);
        Assert.Equal(3080, url!.Port);
        Assert.Equal("abcDEF123", url.Query.TrimStart('?').Split('=')[1]);
    }

    [Fact]
    public void 多行时取最后一条()
    {
        var output = """
            http://127.0.0.1:3080/?token=old
            http://127.0.0.1:3090/?token=newToken
            """;
        var url = DshDiscovery.ExtractUrl(output);
        Assert.Equal(3090, url!.Port);
    }

    [Fact]
    public void 日志前后有其它内容也能提取()
    {
        var url = DshDiscovery.ExtractUrl("foo\nbar http://10.0.0.1:8080/x?token=t1 baz\nend");
        Assert.NotNull(url);
        Assert.Equal("10.0.0.1", url!.Host);
    }

    [Fact]
    public void 没有token的地址不会被误取()
    {
        Assert.Null(DshDiscovery.ExtractUrl("http://127.0.0.1:3080/ 没有 token"));
    }

    [Fact]
    public void 保留path与token主机换成本地回环()
    {
        var raw = new Uri("http://192.168.1.5:3080/ui/?token=abc");
        var local = DshDiscovery.BuildLocalUrl(raw, 15080);
        Assert.Equal("http://127.0.0.1:15080/ui/?token=abc", local);
    }

    [Fact]
    public void 无path时补默认路径()
    {
        var raw = new Uri("http://example.com:8080");
        Assert.Equal("http://127.0.0.1:9000/", DshDiscovery.BuildLocalUrl(raw, 9000));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("::1", true)]
    [InlineData("[::1]", true)]
    [InlineData("172.18.168.30", false)]
    [InlineData("example.com", false)]
    public void 回环地址判定(string host, bool expected)
    {
        Assert.Equal(expected, DshDiscovery.IsLoopbackHost(host));
    }

    [Theory]
    [InlineData("/", "a", "/a")]
    [InlineData("/home", "a", "/home/a")]
    [InlineData("/home/", "a", "/home/a")]
    public void Sftp路径拼接(string directory, string name, string expected)
    {
        Assert.Equal(expected, SftpBrowser.Join(directory, name));
    }

    [Theory]
    [InlineData("/home/user/file.txt", "/home/user")]
    [InlineData("/home/user/dir", "/home/user")]
    [InlineData("/home", "/")]
    [InlineData("/", "/")]
    public void Sftp父目录(string path, string expected)
    {
        Assert.Equal(expected, SftpBrowser.ParentOf(path));
    }

    [Theory]
    [InlineData("/home/user/file.txt", "file.txt")]
    [InlineData("/home/user/dir/", "dir")]
    [InlineData("/", "")]
    public void Sftp文件名(string path, string expected)
    {
        Assert.Equal(expected, SftpBrowser.NameOf(path));
    }


    [Fact]
    public void 启动时间查询命令按服务启动时间取日志()
    {
        Assert.Contains("ActiveEnterTimestamp", DshDiscovery.JournalSinceStartCommand);
        Assert.Contains("token=", DshDiscovery.JournalSinceStartCommand);
    }


    [Fact]
    public void 缓存只在服务启动时间一致时有效()
    {
        Assert.True(DshDiscovery.CacheMatches("Thu 2026-11-26 08:16:44 CST", "Thu 2026-11-26 08:16:44 CST"));
        Assert.True(DshDiscovery.CacheMatches("  x  ", "x"));
        Assert.False(DshDiscovery.CacheMatches("x", "y"));
        Assert.False(DshDiscovery.CacheMatches(null, "x"));
        Assert.False(DshDiscovery.CacheMatches("x", ""));
    }
}
