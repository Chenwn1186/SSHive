using SSHive.Core.Ssh;
using Xunit;

namespace SSHive.Tests;

/// <summary>
/// 与 Flutter 版 <c>test/ssh_command_parser_test.dart</c> 一一对应的行为契约（16 条）。
/// </summary>
public sealed class SshCommandParserTests
{
    [Fact]
    public void 解析多L加p和用户主机()
    {
        var r = SshCommandParser.Parse(
            "ssh -L 8080:localhost:80 -L 8443:localhost:443 -p 2222 user@example.com");

        Assert.Equal("user", r.Username);
        Assert.Equal("example.com", r.Host);
        Assert.Equal(2222, r.Port);
        Assert.Equal(2, r.Tunnels.Count);
        Assert.Equal(new ParsedTunnel(8080, "localhost", 80), r.Tunnels[0]);
        Assert.Equal(new ParsedTunnel(8443, "localhost", 443), r.Tunnels[1]);
        Assert.Null(r.SocksPort);
    }

    [Fact]
    public void 短格式L默认localhost()
    {
        var r = SshCommandParser.Parse("ssh -L 8080:80 user@example.com");

        var t = Assert.Single(r.Tunnels);
        Assert.Equal(8080, t.LocalPort);
        Assert.Equal("localhost", t.RemoteHost);
        Assert.Equal(80, t.RemotePort);
    }

    [Fact]
    public void bind地址形式()
    {
        var r = SshCommandParser.Parse("ssh -L 0.0.0.0:8080:example.com:80 user@h");

        var t = Assert.Single(r.Tunnels);
        Assert.Equal(8080, t.LocalPort);
        Assert.Equal("example.com", t.RemoteHost);
        Assert.Equal(80, t.RemotePort);
    }

    [Fact]
    public void D解析为socks端口()
    {
        var r = SshCommandParser.Parse("ssh -D 1080 -N user@example.com");

        Assert.Equal(1080, r.SocksPort);
    }

    [Fact]
    public void 紧贴形式L()
    {
        var r = SshCommandParser.Parse("ssh -L8080:127.0.0.1:80 user@h");

        var t = Assert.Single(r.Tunnels);
        Assert.Equal(8080, t.LocalPort);
        Assert.Equal("127.0.0.1", t.RemoteHost);
    }

    [Fact]
    public void oPort与默认22()
    {
        Assert.Equal(2222, SshCommandParser.Parse("ssh -o Port=2222 user@h").Port);
        Assert.Equal(22, SshCommandParser.Parse("ssh user@h").Port);
    }

    [Fact]
    public void 目标地址host加端口()
    {
        var r = SshCommandParser.Parse("ssh user@example.com:2200");

        Assert.Equal(2200, r.Port);
        Assert.Equal("example.com", r.Host);
    }

    [Fact]
    public void 引号包裹的L参数()
    {
        var r = SshCommandParser.Parse("ssh \"-L 8080:localhost:80\" user@h");

        var t = Assert.Single(r.Tunnels);
        Assert.Equal(8080, t.LocalPort);
    }

    [Fact]
    public void 无用户名()
    {
        var r = SshCommandParser.Parse("ssh -p 22 example.com");

        Assert.Null(r.Username);
        Assert.Equal("example.com", r.Host);
    }

    [Fact]
    public void 忽略i并给出警告()
    {
        var r = SshCommandParser.Parse("ssh -i ~/.ssh/id_rsa user@h");

        Assert.NotEmpty(r.Warnings);
        Assert.Contains("-i", r.Warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public void 忽略布尔开关()
    {
        var r = SshCommandParser.Parse("ssh -N -f -v -L 1:2 user@h");

        var t = Assert.Single(r.Tunnels);
        Assert.Equal(1, t.LocalPort);
    }

    [Fact]
    public void IPv6方括号bind()
    {
        var r = SshCommandParser.Parse("ssh -L [::1]:8080:localhost:80 user@h");

        var t = Assert.Single(r.Tunnels);
        Assert.Equal(8080, t.LocalPort);
        Assert.Equal("localhost", t.RemoteHost);
    }

    [Fact]
    public void 多行与前导空格容错()
    {
        var r = SshCommandParser.Parse("  \n  ssh  -p 22  user@h\n");

        Assert.Equal("h", r.Host);
    }

    [Fact]
    public void 空命令抛异常()
    {
        Assert.Throws<SshCommandFormatException>(() => SshCommandParser.Parse(""));
        Assert.Throws<SshCommandFormatException>(() => SshCommandParser.Parse("ssh -N -f"));
    }

    [Fact]
    public void L参数错误抛异常()
    {
        Assert.Throws<SshCommandFormatException>(() => SshCommandParser.Parse("ssh -L abc user@h"));
    }

    [Fact]
    public void 无用户名且无p时默认22()
    {
        var r = SshCommandParser.Parse("ssh myserver.com");

        Assert.Null(r.Username);
        Assert.Equal("myserver.com", r.Host);
        Assert.Equal(22, r.Port);
    }
}
