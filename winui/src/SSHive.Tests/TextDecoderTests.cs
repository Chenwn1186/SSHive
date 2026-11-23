using System.Text;
using SSHive.Core.Text;
using Xunit;

namespace SSHive.Tests;

/// <summary>对应 Flutter 版 <c>text_decoder_test.dart</c> 的编码探测用例。</summary>
public sealed class TextDecoderTests
{
    [Fact]
    public void Utf8中文正常解码()
    {
        var bytes = Encoding.UTF8.GetBytes("中文内容");
        Assert.Equal("中文内容", TextDecoder.Decode(bytes));
    }

    [Fact]
    public void Gbk中文解码()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding(936).GetBytes("中文内容");
        Assert.Equal("中文内容", TextDecoder.Decode(bytes));
    }

    [Fact]
    public void Utf8Bom解码()
    {
        var payload = Encoding.UTF8.GetBytes("hello");
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(payload).ToArray();
        Assert.Equal("hello", TextDecoder.Decode(bytes));
    }

    [Fact]
    public void Utf16LeBom解码()
    {
        var payload = Encoding.Unicode.GetBytes("中文A");
        var bytes = new byte[] { 0xFF, 0xFE }.Concat(payload).ToArray();
        Assert.Equal("中文A", TextDecoder.Decode(bytes));
    }

    [Fact]
    public void Utf16BeBom解码()
    {
        var payload = Encoding.BigEndianUnicode.GetBytes("中文B");
        var bytes = new byte[] { 0xFE, 0xFF }.Concat(payload).ToArray();
        Assert.Equal("中文B", TextDecoder.Decode(bytes));
    }

    [Fact]
    public void 混合Ascii与中文()
    {
        var bytes = Encoding.UTF8.GetBytes("abc 中文 123");
        Assert.Equal("abc 中文 123", TextDecoder.Decode(bytes));
    }

    [Fact]
    public void 空字节串()
    {
        Assert.Equal(string.Empty, TextDecoder.Decode(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void 二进制不崩溃()
    {
        var bytes = new byte[] { 0x00, 0xFF, 0x00, 0x80, 0x7F };
        var text = TextDecoder.Decode(bytes);
        Assert.NotNull(text);
    }
}
