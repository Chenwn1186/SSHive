using System.Text;

namespace SSHive.Core.Text;

/// <summary>一段"可视行"：逻辑行按列宽切出来的一段。</summary>
public sealed record CodeSegment(
    int LineIndex,
    int Start,
    int Length,
    bool IsFirst,
    int IndentColumns);

/// <summary>
/// 等宽字体下的换行断点计算（对齐 VS Code 的 simple 策略）：
/// 按可视列数切分，中文/全角算 2 列、Tab 对齐到制表位；优先在空格/标点处断行，
/// 断不出来再硬切。全部是纯字符串运算，不依赖 UI 测量。
/// </summary>
public static class MonospaceWrap
{
    private const string BreakAfter = " ,;:)]}>/-";

    private const string BreakBefore = "([{<";

    /// <summary>把逻辑行切成可视行；<paramref name="columns"/> ≤ 0 表示不换行（每行一段）。</summary>
    public static List<CodeSegment> Compute(IReadOnlyList<HighlightedLine> lines, int columns, int tabSize = 4)
    {
        var result = new List<CodeSegment>(lines.Count + 16);

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var text = line.Text;
            if (text.Length == 0)
            {
                result.Add(new CodeSegment(index, 0, 0, true, 0));
                continue;
            }

            if (columns <= 0)
            {
                result.Add(new CodeSegment(index, 0, text.Length, true, 0));
                continue;
            }

            var indent = LeadingColumns(text, tabSize);
            if (indent >= columns - 1)
            {
                // 缩进本身都快占满一列，续行不再缩进，否则永远放不下
                indent = 0;
            }

            var start = 0;
            var first = true;
            while (start < text.Length)
            {
                var segmentIndent = first ? 0 : indent;
                var limit = Math.Max(1, columns - segmentIndent);
                var end = FindBreak(text, start, limit, tabSize);
                result.Add(new CodeSegment(index, start, end - start, first, segmentIndent));
                start = end;
                first = false;
            }
        }

        return result;
    }

    private static int LeadingColumns(string text, int tabSize)
    {
        var columns = 0;
        foreach (var ch in text)
        {
            if (ch == ' ')
            {
                columns++;
            }
            else if (ch == '\t')
            {
                columns += tabSize - (columns % tabSize);
            }
            else
            {
                break;
            }
        }

        return columns;
    }

    private static int FindBreak(string text, int start, int limit, int tabSize)
    {
        var columns = 0;
        var lastBreakAfter = -1;
        var lastBreakBefore = -1;

        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            var width = ch == '	' ? tabSize - (columns % tabSize) : (IsFullWidth(ch) ? 2 : 1);

            if (columns + width > limit && i > start)
            {
                if (lastBreakAfter > start)
                {
                    return lastBreakAfter;
                }

                if (lastBreakBefore > start)
                {
                    return lastBreakBefore;
                }

                return i;
            }

            columns += width;

            if (BreakAfter.IndexOf(ch) >= 0)
            {
                lastBreakAfter = i + 1;
            }
            else if (BreakBefore.IndexOf(ch) >= 0)
            {
                lastBreakBefore = i;
            }
        }

        return text.Length;
    }

    private static bool IsFullWidth(char ch) =>
        ch is >= '\u1100' and <= '\u115F' ||
        ch is >= '\u2E80' and <= '\uA4CF' ||
        ch is >= '\uAC00' and <= '\uD7A3' ||
        ch is >= '\uF900' and <= '\uFAFF' ||
        ch is >= '\uFE30' and <= '\uFE4F' ||
        ch is >= '\uFF00' and <= '\uFF60' ||
        ch is >= '\uFFE0' and <= '\uFFE6';
}
