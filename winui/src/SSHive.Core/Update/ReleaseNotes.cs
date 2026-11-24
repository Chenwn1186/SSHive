using System.Text.RegularExpressions;

namespace SSHive.Core.Update;

/// <summary>把 GitHub Release 的 Markdown 说明转成设置页可直接显示的纯文本。</summary>
public static class ReleaseNotes
{
    private const int MaxLength = 4000;

    public static string ToPlainText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var text = markdown.Replace("\r\n", "\n");
        text = Regex.Replace(text, @"^#{1,6}\s*", string.Empty, RegexOptions.Multiline);
        text = Regex.Replace(text, @"^\s*[-*+]\s+", "• ", RegexOptions.Multiline);
        text = Regex.Replace(text, @"^\s*>\s?", string.Empty, RegexOptions.Multiline);
        text = Regex.Replace(text, @"!\[[^\]]*\]\([^)]*\)", string.Empty);
        text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1");
        text = text.Replace("**", string.Empty).Replace("__", string.Empty).Replace("`", string.Empty);
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        text = text.Trim();

        return text.Length <= MaxLength ? text : text[..MaxLength] + "\n…（说明过长已截断）";
    }
}
