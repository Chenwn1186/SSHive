using SSHive.Core.Text;
using Xunit;

namespace SSHive.Tests;

public sealed class MonospaceWrapTests
{
    private static HighlightedLine Line(string text, int number = 1) => new()
    {
        Number = number,
        Text = text,
        Spans = { new CodeSpan(text, null, false, false) },
    };

    [Fact]
    public void 关闭换行时每行只有一段()
    {
        var segments = MonospaceWrap.Compute(new[] { Line("abcdefghij"), Line("x") }, columns: 0);
        Assert.Equal(2, segments.Count);
        Assert.All(segments, s => Assert.True(s.IsFirst));
    }

    [Fact]
    public void 按列宽硬切()
    {
        var segments = MonospaceWrap.Compute(new[] { Line(new string('a', 25)) }, columns: 10);
        Assert.Equal(3, segments.Count);
        Assert.Equal(new[] { 0, 10, 20 }, segments.Select(s => s.Start));
        Assert.Equal(new[] { 10, 10, 5 }, segments.Select(s => s.Length));
    }

    [Fact]
    public void 优先在词边界断行()
    {
        var segments = MonospaceWrap.Compute(new[] { Line("aaaa bbbb cccc") }, columns: 10);
        Assert.True(segments.Count >= 2);
        // 第一段应在空格处断（"aaaa bbbb "），而不是切在单词中间
        Assert.Equal(10, segments[0].Length);
        Assert.Equal("aaaa bbbb ", Line("aaaa bbbb cccc").Text.Substring(0, segments[0].Length));
    }

    [Fact]
    public void 全角字符按两列计算()
    {
        var segments = MonospaceWrap.Compute(new[] { Line("中文中文中文") }, columns: 4);
        Assert.True(segments.Count >= 3);
        Assert.Equal(2, segments[0].Length); // 4 列只能放 2 个汉字
    }

    [Fact]
    public void 续行保留逻辑行缩进()
    {
        var segments = MonospaceWrap.Compute(new[] { Line("    var x = aaaaaaaa;") }, columns: 12);
        Assert.True(segments.Count >= 2);
        Assert.Equal(4, segments[1].IndentColumns);
        Assert.False(segments[1].IsFirst);
    }

    [Fact]
    public void 空行也产生一段()
    {
        var segments = MonospaceWrap.Compute(new[] { Line(string.Empty) }, columns: 20);
        Assert.Single(segments);
        Assert.Equal(0, segments[0].Length);
    }
}
