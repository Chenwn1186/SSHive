using System.Text;

namespace SSHive.Core.Text;

/// <summary>
/// 智能文本解码（移植自 <c>lib/services/text_decoder.dart</c>）：
/// BOM → 严格 UTF-8 → GBK/GB18030 → 宽容 UTF-8 兜底。
/// 解决国内服务器上 GBK 文件预览乱码的问题。
/// </summary>
public static class TextDecoder
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static Encoding? _gbk;

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        // 1) BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        // 2) 严格 UTF-8
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 3) GBK
            try
            {
                return Gbk.GetString(bytes);
            }
            catch
            {
                // 4) 兜底：宽容解码，绝不崩溃
                return Encoding.UTF8.GetString(bytes);
            }
        }
    }

    private static Encoding Gbk
    {
        get
        {
            if (_gbk is not null)
            {
                return _gbk;
            }

            // .NET 10 的 CodePages 已在共享框架内；注册后才能 GetEncoding(936)
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            try
            {
                _gbk = Encoding.GetEncoding(936);
            }
            catch (NotSupportedException)
            {
                _gbk = Encoding.UTF8;
            }

            return _gbk;
        }
    }
}
