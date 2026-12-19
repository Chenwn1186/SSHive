using System.Text.Json;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace SSHive.App.Services;

/// <summary>
/// VS Code Material Icon Theme 图标解析：直接读取随应用打包的 material-icons.json，
/// 按文件名 / 扩展名 / 文件夹名匹配图标，支持 VS Code 同款完整图标集。
/// </summary>
public static class FileIconTheme
{
    private sealed class IconDefinition
    {
        public string? IconPath { get; set; }
    }

    private sealed class Manifest
    {
        public Dictionary<string, IconDefinition> IconDefinitions { get; set; } = new();

        public Dictionary<string, string> FileExtensions { get; set; } = new();

        public Dictionary<string, string> FileNames { get; set; } = new();

        public Dictionary<string, string> FolderNames { get; set; } = new();

        public Dictionary<string, string> FolderNamesExpanded { get; set; } = new();

        public string File { get; set; } = "file";

        public string Folder { get; set; } = "folder";

        public string FolderExpanded { get; set; } = "folder-open";
    }

    private static readonly Lazy<Manifest> ManifestLazy = new(LoadManifest);
    private static readonly Dictionary<string, SvgImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public static ImageSource? GetIcon(string name, bool isDirectory, bool expanded)
    {
        var file = ResolveIconFile(name, isDirectory, expanded);
        lock (Gate)
        {
            if (Cache.TryGetValue(file, out var cached))
            {
                return cached;
            }

            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", file);
            if (!File.Exists(path))
            {
                return null;
            }

            var source = new SvgImageSource(new Uri($"ms-appx:///Assets/Icons/{file}"));
            Cache[file] = source;
            return source;
        }
    }

    private static string ResolveIconFile(string name, bool isDirectory, bool expanded)
    {
        var manifest = ManifestLazy.Value;
        var lower = name.ToLowerInvariant();
        string? id = null;

        if (isDirectory)
        {
            var map = expanded ? manifest.FolderNamesExpanded : manifest.FolderNames;
            if (!map.TryGetValue(lower, out id))
            {
                id = expanded ? manifest.FolderExpanded : manifest.Folder;
            }
        }
        else
        {
            if (!manifest.FileNames.TryGetValue(lower, out id))
            {
                var bestLength = -1;
                for (var i = 0; i < lower.Length; i++)
                {
                    if (i > 0 && lower[i - 1] != '.')
                    {
                        continue;
                    }

                    var suffix = lower[i..];
                    if (manifest.FileExtensions.TryGetValue(suffix, out var extensionId) && suffix.Length > bestLength)
                    {
                        bestLength = suffix.Length;
                        id = extensionId;
                    }
                }

                id ??= manifest.File;
            }
        }

        if (id is not null && manifest.IconDefinitions.TryGetValue(id, out var definition) &&
            !string.IsNullOrEmpty(definition.IconPath))
        {
            return Path.GetFileName(definition.IconPath);
        }

        var fallbackId = isDirectory ? (expanded ? manifest.FolderExpanded : manifest.Folder) : manifest.File;
        if (manifest.IconDefinitions.TryGetValue(fallbackId, out var fallback) &&
            !string.IsNullOrEmpty(fallback.IconPath))
        {
            return Path.GetFileName(fallback.IconPath);
        }

        return isDirectory ? (expanded ? "folder-open.svg" : "folder.svg") : "file.svg";
    }

    private static Manifest LoadManifest()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "material-icons.json");
            if (!File.Exists(path))
            {
                return new Manifest();
            }

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<Manifest>(
                       json,
                       new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   ?? new Manifest();
        }
        catch
        {
            return new Manifest();
        }
    }
}
