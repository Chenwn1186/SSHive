using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SSHive.Core.Logging;

namespace SSHive.Core.Storage;

/// <summary>小工具：原子写文件（先写 .tmp 再替换），避免断电/崩溃留下半截 JSON。</summary>
internal static class FileUtil
{
    public static async Task WriteAtomicAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = path + ".tmp";
        await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await fs.WriteAsync(bytes, ct).ConfigureAwait(false);
            await fs.FlushAsync(ct).ConfigureAwait(false);
        }

        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>配置读写：<c>%LOCALAPPDATA%\SSHive\settings.json</c>。</summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // 中文不转义，配置文件人工可读（与 Dart 版 jsonEncode 行为一致）
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;

    public ConfigStore(string? path = null) => _path = path ?? AppPaths.SettingsFile;

    public string Path => _path;

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new AppSettings();
            }

            var json = await File.ReadAllTextAsync(_path, Encoding.UTF8, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new AppSettings();
            }

            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            LogBus.Instance.Error("Store", $"读取配置失败：{ex.Message}");
            TryBackupCorrupt();
            return new AppSettings();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
        await FileUtil.WriteAtomicAsync(_path, bytes, ct).ConfigureAwait(false);
    }

    private void TryBackupCorrupt()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            var backup = $"{_path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(_path, backup, overwrite: true);
            LogBus.Instance.Warn("Store", $"配置已损坏，原文件已另存：{backup}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogBus.Instance.Warn("Store", $"损坏配置另存失败：{ex.Message}");
        }
    }
}
