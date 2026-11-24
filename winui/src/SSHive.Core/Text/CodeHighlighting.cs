using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace SSHive.Core.Text;

/// <summary>一行里的一段同色文本。</summary>
public sealed record CodeSpan(string Text, string? Foreground, bool Bold, bool Italic);

/// <summary>高亮后的一行。</summary>
public sealed class HighlightedLine
{
    public int Number { get; set; }

    /// <summary>整行纯文本（换行断点计算用，避免每次从 Spans 拼接）。</summary>
    public string Text { get; set; } = string.Empty;

    public List<CodeSpan> Spans { get; } = new();
}

/// <summary>
/// 原生语法高亮：TextMateSharp（VS Code 的 TextMate 语法与主题），
/// 由 <c>NativeCodeViewer</c> 用 RichTextBlock 渲染，文字走系统 ClearType，不会像 WebView 那样发糊。
/// </summary>
public static class CodeHighlighting
{
    private const int MaxChars = 384 * 1024;
    private const int MaxLines = 6000;

    private static readonly Dictionary<string, string> Scopes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "source.cs",
        [".csx"] = "source.cs",
        [".dart"] = "source.dart",
        [".py"] = "source.python",
        [".pyw"] = "source.python",
        [".js"] = "source.js",
        [".mjs"] = "source.js",
        [".cjs"] = "source.js",
        [".jsx"] = "source.js.jsx",
        [".ts"] = "source.ts",
        [".tsx"] = "source.tsx",
        [".go"] = "source.go",
        [".rs"] = "source.rust",
        [".c"] = "source.c",
        [".h"] = "source.c",
        [".cpp"] = "source.cpp",
        [".cc"] = "source.cpp",
        [".cxx"] = "source.cpp",
        [".hpp"] = "source.cpp",
        [".hh"] = "source.cpp",
        [".java"] = "source.java",
        [".kt"] = "source.kotlin",
        [".kts"] = "source.kotlin",
        [".swift"] = "source.swift",
        [".m"] = "source.objc",
        [".mm"] = "source.objc++",
        [".sh"] = "source.shell",
        [".bash"] = "source.shell",
        [".zsh"] = "source.shell",
        [".ps1"] = "source.powershell",
        [".psm1"] = "source.powershell",
        [".bat"] = "source.batchfile",
        [".cmd"] = "source.batchfile",
        [".json"] = "source.json",
        [".jsonc"] = "source.json.comments",
        [".yaml"] = "source.yaml",
        [".yml"] = "source.yaml",
        [".toml"] = "source.toml",
        [".ini"] = "source.ini",
        [".cfg"] = "source.ini",
        [".xml"] = "text.xml",
        [".html"] = "text.html.basic",
        [".htm"] = "text.html.basic",
        [".xaml"] = "text.xml",
        [".css"] = "source.css",
        [".scss"] = "source.css.scss",
        [".less"] = "source.css.less",
        [".sql"] = "source.sql",
        [".md"] = "text.html.markdown",
        [".vue"] = "text.html.vue",
        [".php"] = "source.php",
        [".rb"] = "source.ruby",
        [".lua"] = "source.lua",
        [".r"] = "source.r",
        [".pl"] = "source.perl",
        [".cmake"] = "source.cmake",
        [".gradle"] = "source.groovy",
        [".groovy"] = "source.groovy",
        [".diff"] = "source.diff",
        [".patch"] = "source.diff",
        [".tex"] = "text.tex.latex",
        [".proto"] = "source.proto",
        [".graphql"] = "source.graphql",
        [".vim"] = "source.viml",
        [".dockerfile"] = "source.dockerfile",
    };

    private static readonly object Gate = new();
    private static readonly Dictionary<bool, (Registry Registry, Theme Theme, string[] Colors)> Registries = new();

    public static bool IsSupported(string extension) => Scopes.ContainsKey(extension);

    /// <summary>高亮整份文本；超出上限或语法不支持时返回 null（调用方退回纯文本）。</summary>
    public static List<HighlightedLine>? Highlight(string text, string extension, bool dark)
    {
        if (!Scopes.TryGetValue(extension, out var scope) ||
            text.Length > MaxChars ||
            text.Count(c => c == '\n') > MaxLines)
        {
            return null;
        }

        try
        {
            var (registry, theme, colors) = GetRegistry(dark);
            var grammar = registry.LoadGrammar(scope);
            if (grammar is null)
            {
                return null;
            }

            var lines = new List<HighlightedLine>();
            IStateStack? state = null;

            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                var result = grammar.TokenizeLine(new LineText(line), state, TimeSpan.FromSeconds(2));
                state = result.RuleStack;

                var model = new HighlightedLine();
                foreach (var token in result.Tokens)
                {
                    var start = Math.Clamp(token.StartIndex, 0, line.Length);
                    var end = Math.Clamp(token.EndIndex, start, line.Length);
                    if (end <= start)
                    {
                        continue;
                    }

                    string? color = null;
                    var bold = false;
                    var italic = false;
                    var rules = theme.Match(token.Scopes);
                    if (rules.Count > 0)
                    {
                        var rule = rules[0];
                        if (rule.foreground >= 0 && rule.foreground < colors.Length)
                        {
                            color = colors[rule.foreground];
                        }

                        // FontStyle.NotSet = -1：按位与会得到 true，导致整篇文字被误判成粗斜体
                        if (rule.fontStyle != FontStyle.NotSet)
                        {
                            bold = (rule.fontStyle & FontStyle.Bold) != 0;
                            italic = (rule.fontStyle & FontStyle.Italic) != 0;
                        }
                    }

                    model.Spans.Add(new CodeSpan(line[start..end], color, bold, italic));
                }

                model.Number = lines.Count + 1;
                model.Text = line;
                lines.Add(model);
            }

            return lines;
        }
        catch
        {
            return null;
        }
    }

    private static (Registry Registry, Theme Theme, string[] Colors) GetRegistry(bool dark)
    {
        lock (Gate)
        {
            if (Registries.TryGetValue(dark, out var cached))
            {
                return cached;
            }

            var options = new RegistryOptions(dark ? ThemeName.DarkPlus : ThemeName.LightPlus);
            var registry = new Registry(options);
            var theme = registry.GetTheme();
            var colors = registry.GetColorMap().ToArray();
            var result = (registry, theme, colors);
            Registries[dark] = result;
            return result;
        }
    }
}
