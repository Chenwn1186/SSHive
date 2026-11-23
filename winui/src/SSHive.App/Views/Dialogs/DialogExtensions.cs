using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SSHive.App.Views.Dialogs;

public static class DialogExtensions
{
    /// <summary>WinUI 3 的 ContentDialog 必须显式给 XamlRoot，否则 ShowAsync 会抛异常。</summary>
    public static Task<ContentDialogResult> ShowAsync(this ContentDialog dialog, XamlRoot? root)
    {
        if (root is not null)
        {
            dialog.XamlRoot = root;
        }

        return dialog.ShowAsync().AsTask();
    }
}
