using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SSHive.App.Controls;

/// <summary>
/// 分栏拖拽条：鼠标悬停时显示左右缩放光标（WinUI 的 ProtectedCursor 只能在派生类里设置）。
/// </summary>
public sealed class ResizeGrip : ContentControl
{
    public ResizeGrip()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        UseSystemFocusVisuals = false;
    }
}
