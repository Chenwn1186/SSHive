using SSHive.Core.Update;
using Xunit;

namespace SSHive.Tests;

/// <summary>对应 Flutter 版 <c>update_service_test.dart</c> 的「版本比较」用例。</summary>
public sealed class VersionComparerTests
{
    [Fact]
    public void 常见写法()
    {
        Assert.True(VersionComparer.Compare("1.0.1", "1.0.0") > 0);
        Assert.True(VersionComparer.Compare("1.0.0", "1.0.1") < 0);
        Assert.Equal(0, VersionComparer.Compare("1.0.0", "1.0.0"));

        // 前缀 v / 后缀 +build 都要容忍
        Assert.True(VersionComparer.Compare("v1.2.0", "1.1.9") > 0);
        Assert.Equal(0, VersionComparer.Compare("1.2.3+4", "1.2.3"));

        // 段数不足按 0 补齐
        Assert.Equal(0, VersionComparer.Compare("1.3", "1.3.0"));
        Assert.True(VersionComparer.Compare("2", "1.9.9") > 0);

        // 非法内容不炸
        Assert.Equal(0, VersionComparer.Compare("abc", "0.0.0"));
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("V2.0.0", "2.0.0")]
    [InlineData(" 1.0.7 ", "1.0.7")]
    public void Normalize去掉v前缀(string tag, string expected)
    {
        Assert.Equal(expected, VersionComparer.Normalize(tag));
    }
}
