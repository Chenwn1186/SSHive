using Microsoft.UI;
using Microsoft.Windows.Storage.Pickers;
using SSHive.Core.Logging;

namespace SSHive.App.Services;

/// <summary>
/// 系统文件选择器（Windows App SDK 的 Storage.Pickers）：
/// 专为 unpackaged WinUI 3 设计，直接传 WindowId，不需要 IInitializeWithWindow，
/// 也不会像旧版 Windows.Storage.Pickers 那样在无包身份下抛 combase E_INVALIDARG。
/// </summary>
public static class Pickers
{
    private static WindowId WindowId()
    {
        var window = App.MainWindow ?? throw new InvalidOperationException("主窗口尚未创建");
        return window.AppWindow.Id;
    }

    /// <summary>“另存为”对话框；返回完整目标路径，用户取消返回 null。</summary>
    public static async Task<string?> PickSaveFileAsync(string suggestedName, string? suggestedFolder)
    {
        var picker = new FileSavePicker(WindowId())
        {
            SuggestedFileName = suggestedName,
            SuggestedStartLocation = PickerLocationId.Downloads,
            ShowOverwritePrompt = true,
        };
        if (!string.IsNullOrEmpty(suggestedFolder) && Directory.Exists(suggestedFolder))
        {
            picker.SuggestedFolder = suggestedFolder;
        }

        var extension = Path.GetExtension(suggestedName);
        picker.FileTypeChoices.Add(
            string.IsNullOrEmpty(extension) ? "所有文件" : "文件",
            new List<string> { string.IsNullOrEmpty(extension) ? "*" : extension });

        var result = await picker.PickSaveFileAsync();
        LogBus.Instance.Debug("Files", $"另存为返回：{result?.Path ?? "<取消>"}");
        return string.IsNullOrEmpty(result?.Path) ? null : result.Path;
    }

    /// <summary>“打开文件”对话框（多选）；返回本地文件完整路径，用户取消返回空列表。</summary>
    public static async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = new FileOpenPicker(WindowId())
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
        };
        picker.FileTypeFilter.Add("*");

        var results = await picker.PickMultipleFilesAsync();
        if (results is null)
        {
            return Array.Empty<string>();
        }

        var paths = results
            .Select(r => r.Path)
            .Where(p => !string.IsNullOrEmpty(p))
            .ToList();
        LogBus.Instance.Debug("Files", $"选择上传文件：{paths.Count} 个");
        return paths;
    }

    /// <summary>“选择文件夹”对话框；返回目录路径，用户取消返回 null。</summary>
    public static async Task<string?> PickFolderAsync(string? suggestedFolder)
    {
        var picker = new FolderPicker(WindowId())
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
        };
        if (!string.IsNullOrEmpty(suggestedFolder) && Directory.Exists(suggestedFolder))
        {
            picker.SuggestedFolder = suggestedFolder;
        }

        var result = await picker.PickSingleFolderAsync();
        LogBus.Instance.Debug("Files", $"选择文件夹返回：{result?.Path ?? "<取消>"}");
        return string.IsNullOrEmpty(result?.Path) ? null : result.Path;
    }
}
