using Windows.Storage;
using Windows.Storage.Pickers;

namespace SSHive.App.Services;

/// <summary>文件/文件夹选择器（unpackaged 应用必须用窗口句柄初始化）。</summary>
public static class Pickers
{
    public static async Task<StorageFile?> PickSaveFileAsync(string suggestedName, nint windowHandle)
    {
        var picker = new FileSavePicker
        {
            SuggestedFileName = suggestedName,
            SuggestedStartLocation = PickerLocationId.Downloads,
        };
        picker.FileTypeChoices.Add("所有文件", new List<string> { "*" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
        return await picker.PickSaveFileAsync();
    }

    public static async Task<StorageFolder?> PickFolderAsync(nint windowHandle)
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
        };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
        return await picker.PickSingleFolderAsync();
    }
}
