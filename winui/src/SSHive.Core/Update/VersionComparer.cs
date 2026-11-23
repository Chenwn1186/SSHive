using System.Globalization;

namespace SSHive.Core.Update;

/// <summary>
/// 语义化版本比较（移植自 <c>update_service.dart</c> 的 <c>compareVersions</c>）。
/// 容忍 <c>v1.2.3</c> / <c>1.2</c> / <c>1.2.3+4</c>；非法段按 0 处理。
/// </summary>
public static class VersionComparer
{
    /// <summary>返回 &gt;0 表示 <paramref name="a"/> 比 <paramref name="b"/> 新。</summary>
    public static int Compare(string a, string b)
    {
        var x = Parse(a);
        var y = Parse(b);
        for (var i = 0; i < 3; i++)
        {
            if (x[i] != y[i])
            {
                return x[i] > y[i] ? 1 : -1;
            }
        }

        return 0;
    }

    /// <summary>把 tag 规范化为版本号（去掉前缀 <c>v</c>/<c>V</c> 与首尾空白）。</summary>
    public static string Normalize(string tag)
    {
        var trimmed = tag.Trim();
        return trimmed.Length > 0 && (trimmed[0] == 'v' || trimmed[0] == 'V') ? trimmed[1..] : trimmed;
    }

    private static int[] Parse(string version)
    {
        var value = version.Trim();
        if (value.Length > 0 && (value[0] == 'v' || value[0] == 'V'))
        {
            value = value[1..];
        }

        // 去掉 +build
        var plus = value.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            value = value[..plus];
        }

        var result = new int[3];
        var segments = value.Split('.');
        for (var i = 0; i < segments.Length && i < 3; i++)
        {
            result[i] = LeadingNumber(segments[i]);
        }

        return result;
    }

    private static int LeadingNumber(string segment)
    {
        var end = 0;
        while (end < segment.Length && char.IsAsciiDigit(segment[end]))
        {
            end++;
        }

        return end > 0 &&
               int.TryParse(segment[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }
}
