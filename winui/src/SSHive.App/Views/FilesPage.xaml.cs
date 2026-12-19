using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SSHive.App.Services;
using SSHive.App.Views.Preview;
using SSHive.Core.Files;
using SSHive.Core.Logging;
using SSHive.Core.Models;
using SSHive.Core.Text;
using SSHive.Core.Storage;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.UI.Xaml.Media.Animation;

namespace SSHive.App.Views;

/// <summary>资源管理器树里的一行（供 ListView 绑定）。</summary>
public sealed class FileTreeRow : INotifyPropertyChanged
{
    private string _chevronGlyph = "\uE76C";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public bool IsDirectory { get; set; }

    public int Depth { get; set; }

    public string Glyph { get; set; } = "\uE7C3";

    public Brush IconBrush { get; set; } = new SolidColorBrush(Colors.Gray);

    public Thickness Indent { get; set; }

    public Visibility ChevronVisibility { get; set; } = Visibility.Collapsed;

    public string ChevronGlyph
    {
        get => _chevronGlyph;
        set
        {
            if (_chevronGlyph == value)
            {
                return;
            }

            _chevronGlyph = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChevronGlyph)));
        }
    }

    // ListViewItem 的无障碍名称默认取 ToString()：用文件名而不是类型名
    public override string ToString() => Name;
}

/// <summary>上传队列中的一个文件（供悬浮胶囊详情列表绑定）。</summary>
public sealed class UploadItem : INotifyPropertyChanged
{
    private string _status = "等待";
    private double _progress;
    private string _detail = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public required string FileName { get; init; }

    public required string LocalPath { get; init; }

    public required string RemotePath { get; init; }

    public string Status
    {
        get => _status;
        set
        {
            if (_status == value)
            {
                return;
            }

            _status = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        }
    }

    public double Progress
    {
        get => _progress;
        set
        {
            if (Math.Abs(_progress - value) < 0.0001)
            {
                return;
            }

            _progress = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Progress)));
        }
    }

    public string Detail
    {
        get => _detail;
        set
        {
            if (_detail == value)
            {
                return;
            }

            _detail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
        }
    }
}

/// <summary>
/// 文件页：VS Code 风格的资源管理器（增量插入/删除行，展开不重建、不丢滚动位置）+ 可拖拽分栏 +
/// 面包屑 + 预览标签。
/// </summary>
public sealed partial class FilesPage : UserControl
{
    private const int TextPreviewLimit = 2 * 1024 * 1024;
    private const int ImagePreviewLimit = 32 * 1024 * 1024;
    private const double MinExplorerWidth = 220;
    private const double MaxExplorerWidth = 640;

    private sealed class Node
    {
        public required string Path { get; init; }

        public required string Name { get; init; }

        public bool IsDirectory { get; init; }

        public int Depth { get; init; }

        public bool Expanded { get; set; }

        public bool Loaded { get; set; }

        public bool Loading { get; set; }

        public List<Node> Children { get; } = new();

        public Node? Parent { get; init; }
    }

    private sealed class PreviewTab
    {
        public required string Path { get; init; }

        public required string Title { get; init; }

        public required UIElement Content { get; set; }
    }

    private sealed class UploadPlan
    {
        public List<(string LocalPath, string RemotePath)> Files { get; } = new();

        public List<string> RemoteDirectories { get; } = new();

        public List<string> TopLevelNames { get; } = new();
    }

    private sealed class UploadBatch
    {
        public required SftpBrowser Browser { get; init; }

        public required List<string> Directories { get; init; }

        public required List<UploadItem> Items { get; init; }
    }

    private readonly ObservableCollection<FileTreeRow> _rows = new();
    private readonly Dictionary<string, FileTreeRow> _rowByPath = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Node> _nodesByPath = new(StringComparer.Ordinal);
    private readonly List<PreviewTab> _tabs = new();

    private SftpBrowser? _browser;
    private Node? _root;
    private string _serverId = string.Empty;
    private string _builtServerId = string.Empty;
    private string? _pendingServerId;
    private string? _selectedPath;
    private int _activeTab = -1;
    private static readonly string[] ViewerFonts =
    {
        "Cascadia Mono",
        "Cascadia Code",
        "Consolas",
        "Courier New",
    };

    private bool _suppressSelection;
    private bool _suppressViewerSettings;
    private bool _startupFileOpened;

    private readonly ObservableCollection<UploadItem> _uploadItems = new();
    private readonly Queue<UploadBatch> _pendingUploadBatches = new();
    private bool _uploadWorkerRunning;
    private bool _uploadDetailsOpen;
    private bool _uploadPaused;
    private readonly UploadPauseController _uploadPause = new();
    private CancellationTokenSource? _uploadCts;
    private Button? _uploadPauseButton;
    private Button? _uploadCancelButton;
    private TextBlock? _uploadSummaryText;
    private CancellationTokenSource? _capsuleHideCts;
    private Storyboard? _capsuleStoryboard;

    public FilesPage()
    {
        InitializeComponent();
        TreeList.ItemsSource = _rows;
        // ListView 会把右键事件标记为已处理，必须用 handledEventsToo 才能收到
        TreeList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnTreePointerPressed), true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        NavigationService.Instance.FileServerRequested -= OnFileServerRequested;
        NavigationService.Instance.FileServerRequested += OnFileServerRequested;
        AppState.Instance.Changed -= OnAppStateChanged;
        AppState.Instance.Changed += OnAppStateChanged;

        BuildServerList();
        InitializeViewerSettings();

        if (ServerCombo.Items.Count == 0)
        {
            StatusText.Text = "没有服务器";
            UpdateFavoritesBar();
            return;
        }

        var servers = AppState.Instance.Servers.ToList();
        var wanted = _pendingServerId ?? AppState.Instance.Preferences.ActiveServerId;
        var index = 0;
        if (!string.IsNullOrEmpty(wanted))
        {
            var found = servers.FindIndex(s => s.Id == wanted);
            if (found >= 0)
            {
                index = found;
            }
        }

        if (ServerCombo.SelectedIndex != index)
        {
            ServerCombo.SelectedIndex = index;
        }
        else if (_browser is null)
        {
            SelectServer(servers[index].Id);
        }

        UpdateFavoritesBar();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        NavigationService.Instance.FileServerRequested -= OnFileServerRequested;
        AppState.Instance.Changed -= OnAppStateChanged;
    }

    private void OnFileServerRequested(string serverId)
    {
        _pendingServerId = serverId;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnFileServerRequested(serverId));
            return;
        }

        var servers = AppState.Instance.Servers.ToList();
        var index = servers.FindIndex(s => s.Id == serverId);
        if (index >= 0)
        {
            ServerCombo.SelectedIndex = index;
        }
    }

    private void OnAppStateChanged(object? sender, EventArgs e)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnAppStateChanged(sender, e));
            return;
        }

        if (ServerCombo.Items.Count != AppState.Instance.Servers.Count)
        {
            BuildServerList();
        }

        if (_browser is null && !string.IsNullOrEmpty(_serverId) &&
            AppState.Instance.SessionOf(_serverId)?.IsConnected == true)
        {
            SelectServer(_serverId);
        }

        UpdateFavoritesBar();
    }

    private void BuildServerList()
    {
        var servers = AppState.Instance.Servers.ToList();
        ServerCombo.ItemsSource = servers;
        ServerCombo.DisplayMemberPath = nameof(ServerConfig.DisplayName);
        if (servers.Count > 0 && ServerCombo.SelectedIndex < 0)
        {
            ServerCombo.SelectedIndex = 0;
        }
    }

    private void OnServerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ServerCombo.SelectedItem is ServerConfig server)
        {
            SelectServer(server.Id);
        }
    }

    private bool _splitterDragging;
    private double _splitterStartX;
    private double _splitterStartWidth;

    private void OnSplitterPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _splitterDragging = true;
        _splitterStartX = e.GetCurrentPoint(this).Position.X;
        _splitterStartWidth = ExplorerColumn.ActualWidth;
        Splitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnSplitterMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_splitterDragging)
        {
            return;
        }

        var delta = e.GetCurrentPoint(this).Position.X - _splitterStartX;
        ExplorerColumn.Width = new GridLength(
            Math.Clamp(_splitterStartWidth + delta, MinExplorerWidth, MaxExplorerWidth));
        e.Handled = true;
    }

    private void OnSplitterReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_splitterDragging)
        {
            return;
        }

        _splitterDragging = false;
        Splitter.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void SelectServer(string serverId)
    {
        if (string.IsNullOrEmpty(serverId))
        {
            return;
        }

        if (string.Equals(serverId, _builtServerId, StringComparison.Ordinal) && _browser is not null)
        {
            return;
        }

        _serverId = serverId;
        AppState.Instance.Preferences.ActiveServerId = serverId;

        var ssh = AppState.Instance.SessionOf(serverId);
        if (ssh is null || !ssh.IsConnected)
        {
            _browser = null;
            _builtServerId = string.Empty;
            _root = null;
            _nodesByPath.Clear();
            _rowByPath.Clear();
            _rows.Clear();
            StatusText.Text = "服务器未连接";
            UpdateFavoritesBar();
            return;
        }

        _browser = new SftpBrowser(ssh);
        _builtServerId = serverId;
        _root = new Node { Path = "/", Name = "/", IsDirectory = true, Depth = 0, Expanded = true };
        _nodesByPath.Clear();
        _rowByPath.Clear();
        _rows.Clear();
        _nodesByPath["/"] = _root;
        _ = LoadChildrenAsync(_root, expand: true);
        UpdateFavoritesBar();
    }

    // ---------------------------------------------------------------------
    // 树（增量更新）
    // ---------------------------------------------------------------------

    private async Task LoadChildrenAsync(Node node, bool expand)
    {
        if (_browser is null || node.Loaded || node.Loading)
        {
            if (expand && node.Loaded)
            {
                Expand(node);
            }

            return;
        }

        node.Loading = true;
        StatusText.Text = "加载中…";
        try
        {
            var entries = await _browser.ListAsync(node.Path);

            await RunOnUiAsync(() =>
            {
                node.Children.Clear();
                foreach (var entry in entries)
                {
                    var child = new Node
                    {
                        Path = entry.FullPath,
                        Name = entry.Name,
                        IsDirectory = entry.IsDirectory,
                        Depth = node.Depth + 1,
                        Parent = node,
                    };
                    node.Children.Add(child);
                    _nodesByPath[child.Path] = child;
                }

                node.Loaded = true;
                node.Expanded = true;
                if (_rowByPath.TryGetValue(node.Path, out var row))
                {
                    row.ChevronGlyph = "\uE70D";
                }
                else
                {
                    _rows.Add(CreateRow(node));
                }

                InsertChildRows(node);
                StatusText.Text = $"{entries.Count} 项";

                if (node == _root && !_startupFileOpened)
                {
                    _startupFileOpened = true;
                    _ = TryOpenStartupFileAsync();
                }
            });
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Files", $"读取目录失败 {node.Path}: {ex.Message}");
            await RunOnUiAsync(() => StatusText.Text = $"读取失败：{ex.Message}");
        }
        finally
        {
            node.Loading = false;
        }
    }

    private FileTreeRow CreateRow(Node node)
    {
        var (glyph, color) = IconFor(node.Name, node.IsDirectory);
        if (node.IsDirectory)
        {
            glyph = node.Expanded ? "" : "";
        }

        var row = new FileTreeRow
        {
            Name = node.Name,
            Path = node.Path,
            IsDirectory = node.IsDirectory,
            Depth = node.Depth,
            Glyph = glyph,
            IconBrush = new SolidColorBrush(color),
            Indent = new Thickness(6 + node.Depth * 14, 0, 0, 0),
            ChevronGlyph = node.Expanded ? "\uE70D" : "\uE76C",
            ChevronVisibility = node.IsDirectory ? Visibility.Visible : Visibility.Collapsed,
        };
        _rowByPath[node.Path] = row;
        return row;
    }

    private int IndexOfRow(string path) =>
        _rowByPath.TryGetValue(path, out var row) ? _rows.IndexOf(row) : -1;

    private void InsertChildRows(Node node)
    {
        if (!node.Expanded)
        {
            return;
        }

        var insertAt = IndexOfRow(node.Path);
        if (insertAt < 0)
        {
            return;
        }

        InsertSubtreeRows(node, insertAt + 1);
    }

    private int InsertSubtreeRows(Node node, int insertAt)
    {
        foreach (var child in node.Children)
        {
            _rows.Insert(insertAt++, CreateRow(child));
            if (child.Expanded && child.Children.Count > 0)
            {
                insertAt = InsertSubtreeRows(child, insertAt);
            }
        }

        return insertAt;
    }

    private void RemoveChildRows(Node node)
    {
        var parentIndex = IndexOfRow(node.Path);
        if (parentIndex < 0)
        {
            return;
        }

        var removeAt = parentIndex + 1;
        while (removeAt < _rows.Count && _rows[removeAt].Depth > node.Depth)
        {
            _rowByPath.Remove(_rows[removeAt].Path);
            _rows.RemoveAt(removeAt);
        }
    }

    private void Expand(Node node)
    {
        if (node.Expanded)
        {
            return;
        }

        node.Expanded = true;
        if (_rowByPath.TryGetValue(node.Path, out var row))
        {
            row.ChevronGlyph = "\uE70D";
        }

        InsertChildRows(node);
    }

    private void Collapse(Node node)
    {
        if (!node.Expanded)
        {
            return;
        }

        node.Expanded = false;
        if (_rowByPath.TryGetValue(node.Path, out var row))
        {
            row.ChevronGlyph = "\uE76C";
        }

        RemoveChildRows(node);
    }

    private void OnChevronClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FileTreeRow row })
        {
            _ = ToggleAsync(row.Path);
        }
    }

    private async void OnTreeItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FileTreeRow row)
        {
            return;
        }

        _selectedPath = row.Path;
        _contextRow = null;
        if (row.IsDirectory)
        {
            await ToggleAsync(row.Path);
        }
        else
        {
            await OpenPreviewAsync(row.Path, row.Name);
        }
    }

    private async Task ToggleAsync(string path)
    {
        if (!_nodesByPath.TryGetValue(path, out var node) || !node.IsDirectory)
        {
            return;
        }

        if (!node.Loaded)
        {
            await LoadChildrenAsync(node, expand: true);
            return;
        }

        if (node.Expanded)
        {
            Collapse(node);
        }
        else
        {
            Expand(node);
        }
    }

    private void OnTreeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || TreeList.SelectedItem is not FileTreeRow row)
        {
            return;
        }

        _selectedPath = row.Path;
        UpdateBreadcrumb(row.Path);
    }

    private void OnCollapseClick(object sender, RoutedEventArgs e)
    {
        CollapseAll(_root);
        StatusText.Text = "已折叠";
    }

    private void CollapseAll(Node? node)
    {
        if (node is null)
        {
            return;
        }

        foreach (var child in node.Children)
        {
            if (child.IsDirectory && child.Expanded)
            {
                Collapse(child);
            }

            CollapseAll(child);
        }
    }

    private void UpdateBreadcrumb(string path)
    {
        var segments = new List<string> { "/" };
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            segments.Add(part);
        }

        Breadcrumb.ItemsSource = segments;
    }

    private async void OnBreadcrumbClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        var segments = Breadcrumb.ItemsSource as List<string>;
        if (segments is null || args.Index < 0)
        {
            return;
        }

        var target = args.Index == 0 ? "/" : "/" + string.Join('/', segments.Skip(1).Take(args.Index));
        await NavigateToAsync(target);
    }

    private async Task NavigateToAsync(string path)
    {
        if (_root is null || _browser is null)
        {
            StatusText.Text = "服务器未连接";
            return;
        }

        var normalized = string.IsNullOrEmpty(path) ? "/" : path;
        if (normalized != "/")
        {
            normalized = "/" + normalized.Trim('/');
        }

        if (normalized == "/")
        {
            await EnsureDirectoryExpandedAsync(_root);
            SelectPath("/");
            return;
        }

        var current = _root;
        await EnsureDirectoryExpandedAsync(current);

        foreach (var part in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = current.Children.FirstOrDefault(child =>
                child.IsDirectory && string.Equals(child.Name, part, StringComparison.Ordinal));
            if (next is null)
            {
                StatusText.Text = $"路径不存在：{normalized}";
                return;
            }

            current = next;
            await EnsureDirectoryExpandedAsync(current);
        }

        SelectPath(current.Path);
    }

    /// <summary>确保目录已加载并展开（路径跳转时父级可能处于折叠或正在加载状态）。</summary>
    private async Task EnsureDirectoryExpandedAsync(Node node)
    {
        for (var i = 0; i < 100 && node.Loading; i++)
        {
            await Task.Delay(50);
        }

        if (!node.Loaded)
        {
            await LoadChildrenAsync(node, expand: true);
        }
        else if (!node.Expanded)
        {
            Expand(node);
        }
    }

    private void SelectPath(string path)
    {
        if (!_rowByPath.TryGetValue(path, out var row))
        {
            return;
        }

        _suppressSelection = true;
        try
        {
            TreeList.SelectedItem = row;
            TreeList.ScrollIntoView(row);
        }
        finally
        {
            _suppressSelection = false;
        }

        _selectedPath = path;
        UpdateBreadcrumb(path);
    }

    /// <summary>调试/验收用：SSHIVE_OPEN_FILE=远端路径 启动后直接打开该文件。</summary>
    private async Task TryOpenStartupFileAsync()
    {
        var path = Environment.GetEnvironmentVariable("SSHIVE_OPEN_FILE");
        if (string.IsNullOrEmpty(path) || _browser is null)
        {
            return;
        }

        try
        {
            await NavigateToAsync(SftpBrowser.ParentOf(path));
            await OpenPreviewAsync(path, SftpBrowser.NameOf(path));

            // 验收用：SSHIVE_DOWNLOAD_FILE 直接走一次下载流程（触发保存对话框）
            var download = Environment.GetEnvironmentVariable("SSHIVE_DOWNLOAD_FILE");
            if (!string.IsNullOrEmpty(download) && _rowByPath.TryGetValue(download, out var downloadRow))
            {
                // 选择器的 COM 调用必须在 UI 线程
                await Task.Delay(2500);
                var completion = new TaskCompletionSource();
                DispatcherQueue.TryEnqueue(async () =>
                {
                    try
                    {
                        await DownloadRowAsync(downloadRow);
                    }
                    finally
                    {
                        completion.TrySetResult();
                    }
                });
                await completion.Task;
            }
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Files", $"打开启动文件失败：{ex.Message}");
        }
    }

    // ---------------------------------------------------------------------
    // 预览
    // ---------------------------------------------------------------------

    private PreviewTab? ActiveTab =>
        _activeTab >= 0 && _activeTab < _tabs.Count ? _tabs[_activeTab] : null;

    private async Task OpenPreviewAsync(string path, string name)
    {
        if (_browser is null)
        {
            return;
        }

        var existing = _tabs.FindIndex(t => string.Equals(t.Path, path, StringComparison.Ordinal));
        if (existing >= 0)
        {
            ActivateTab(existing);
            return;
        }

        try
        {
            var content = await BuildPreviewContentAsync(path, name);
            content.Visibility = Visibility.Collapsed;
            PreviewArea.Children.Add(content);
            _tabs.Add(new PreviewTab { Path = path, Title = name, Content = content });
            _activeTab = _tabs.Count - 1;
            UpdateTabStrip();
            SyncPreviewVisibility();
            EmptyHint.Visibility = Visibility.Collapsed;
            UpdateBreadcrumb(path);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Files", $"预览失败 {path}: {ex.Message}");
            StatusText.Text = $"预览失败：{ex.Message}";
        }
    }

    private async Task<FrameworkElement> BuildPreviewContentAsync(string path, string name)
    {
        if (_browser is null)
        {
            throw new InvalidOperationException("未连接服务器");
        }

        var extension = Path.GetExtension(name).ToLowerInvariant();
        FrameworkElement content;
        if (extension is ".md" or ".markdown")
        {
            var (bytes, truncated) = await _browser.ReadAsync(path, TextPreviewLimit);
            var text = TextDecoder.Decode(bytes) + (truncated ? "\n\n…（文件过大，已截断）" : string.Empty);
            var viewer = new MarkdownViewer();
            await viewer.LoadAsync(text, IsDarkTheme());
            content = viewer;
        }
        else if (IsImage(extension))
        {
            var (bytes, _) = await _browser.ReadAsync(path, ImagePreviewLimit);
            var bitmap = new BitmapImage();
            using (var stream = new MemoryStream(bytes))
            {
                await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            }

            content = new ScrollViewer
            {
                Content = new Image
                {
                    Source = bitmap,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }
        else
        {
            var (bytes, truncated) = await _browser.ReadAsync(path, TextPreviewLimit);
            var text = TextDecoder.Decode(bytes);
            if (text.Contains('\0'))
            {
                content = new TextBlock
                {
                    Text = "二进制文件，无法预览。可用「下载」保存到本地。",
                    Margin = new Thickness(16),
                    Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
                };
            }
            else
            {
                var note = truncated ? Environment.NewLine + Environment.NewLine + "…（文件过大，已截断）" : string.Empty;
                var dark = IsDarkTheme();
                var highlighted = CodeHighlighting.IsSupported(extension)
                    ? await Task.Run(() => CodeHighlighting.Highlight(text + note, extension, dark))
                    : null;

                if (highlighted is not null)
                {
                    var code = new NativeCodeViewer();
                    code.ApplySettings(
                        AppState.Instance.Preferences.ViewerFontFamily,
                        AppState.Instance.Preferences.ViewerFontSize,
                        AppState.Instance.Preferences.ViewerLineHeight,
                        AppState.Instance.Preferences.ViewerCharacterSpacing,
                        AppState.Instance.Preferences.ViewerWordWrap);
                    code.SetContent(highlighted);
                    AutomationProperties.SetAutomationId(code, "FilePreviewCode");
                    content = code;
                }
                else
                {
                    var viewer = new TextViewer();
                    viewer.ApplySettings(
                        AppState.Instance.Preferences.ViewerFontFamily,
                        AppState.Instance.Preferences.ViewerFontSize,
                        AppState.Instance.Preferences.ViewerLineHeight,
                        AppState.Instance.Preferences.ViewerCharacterSpacing,
                        AppState.Instance.Preferences.ViewerWordWrap);
                    viewer.SetText(text + note);
                    AutomationProperties.SetAutomationId(viewer, "FilePreviewText");
                    content = viewer;
                }
            }
        }

        content.HorizontalAlignment = HorizontalAlignment.Stretch;
        content.VerticalAlignment = VerticalAlignment.Stretch;
        return content;
    }

    private async void OnRefreshPreviewClick(object sender, RoutedEventArgs e)
    {
        var tab = ActiveTab;
        if (tab is null || _browser is null)
        {
            return;
        }

        PreviewRefreshButton.IsEnabled = false;
        try
        {
            var content = await BuildPreviewContentAsync(tab.Path, tab.Title);
            if (!_tabs.Contains(tab))
            {
                return;
            }

            var old = tab.Content;
            content.Visibility = Visibility.Visible;
            PreviewArea.Children.Remove(old);
            PreviewArea.Children.Add(content);
            tab.Content = content;
            SyncPreviewVisibility();
            StatusText.Text = $"已刷新 {tab.Title}";
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Files", $"刷新预览失败 {tab.Path}: {ex.Message}");
            StatusText.Text = $"刷新失败：{ex.Message}";
            await MessageAsync("刷新失败", ex.Message);
        }
        finally
        {
            PreviewRefreshButton.IsEnabled = true;
        }
    }

    private async void OnDownloadPreviewClick(object sender, RoutedEventArgs e)
    {
        if (ActiveTab is not { } tab)
        {
            return;
        }

        await DownloadRowAsync(new FileTreeRow
        {
            Name = tab.Title,
            Path = tab.Path,
            IsDirectory = false,
        });
    }

    private void UpdateTabStrip()
    {
        TabStrip.Children.Clear();

        for (var i = 0; i < _tabs.Count; i++)
        {
            var index = i;
            var tab = _tabs[i];
            var active = i == _activeTab;

            var chip = new Border
            {
                Height = 30,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 4, 3),
                Background = active
                    ? GetBrush("CardBackgroundFillColorSecondaryBrush", Colors.DimGray)
                    : new SolidColorBrush(Colors.Transparent),
                // 边框厚度恒定（只用颜色区分选中），避免切换标签时标签条高度跳动 1px
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = active
                    ? GetBrush("AccentFillColorDefaultBrush", Colors.SteelBlue)
                    : new SolidColorBrush(Colors.Transparent),
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock
            {
                Text = tab.Title,
                MaxWidth = 170,
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var close = new Button
            {
                Content = "✕",
                FontSize = 9,
                Padding = new Thickness(5, 0, 5, 0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            close.Click += (_, _) => CloseTab(index);
            row.Children.Add(close);

            chip.Child = row;
            chip.PointerPressed += (_, _) => ActivateTab(index);
            TabStrip.Children.Add(chip);
        }

        PreviewActions.Visibility = _tabs.Count > 0 && _activeTab >= 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ActivateTab(int index)
    {
        if (index < 0 || index >= _tabs.Count)
        {
            return;
        }

        _activeTab = index;
        UpdateTabStrip();
        SyncPreviewVisibility();
        UpdateBreadcrumb(_tabs[index].Path);
    }

    private void CloseTab(int index)
    {
        if (index < 0 || index >= _tabs.Count)
        {
            return;
        }

        PreviewArea.Children.Remove(_tabs[index].Content);
        _tabs.RemoveAt(index);
        if (_activeTab >= _tabs.Count)
        {
            _activeTab = _tabs.Count - 1;
        }

        UpdateTabStrip();
        SyncPreviewVisibility();
        EmptyHint.Visibility = _tabs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncPreviewVisibility()
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            _tabs[i].Content.Visibility = i == _activeTab ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ---------------------------------------------------------------------
    // 文件操作
    // ---------------------------------------------------------------------

    private Node? SelectedNode =>
        !string.IsNullOrEmpty(_selectedPath) && _nodesByPath.TryGetValue(_selectedPath, out var node)
            ? node
            : null;

    private string CurrentDirectory() =>
        SelectedNode is { } node
            ? node.IsDirectory
                ? node.Path
                : SftpBrowser.ParentOf(node.Path)
            : "/";

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        var target = SelectedNode;
        if (target is { IsDirectory: false } file &&
            _nodesByPath.TryGetValue(SftpBrowser.ParentOf(file.Path), out var parent) &&
            parent.IsDirectory)
        {
            target = parent;
        }

        if (target is null && ActiveTab is { } tab &&
            _nodesByPath.TryGetValue(SftpBrowser.ParentOf(tab.Path), out var tabParent) &&
            tabParent.IsDirectory)
        {
            target = tabParent;
        }

        target ??= _root;
        if (target is { IsDirectory: true })
        {
            await RefreshNodeAsync(target);
        }
    }

    private async void OnMkdirClick(object sender, RoutedEventArgs e)
    {
        var directory = CurrentDirectory();
        if (_browser is null)
        {
            return;
        }

        var name = await PromptAsync("新建文件夹", "文件夹名称", string.Empty);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            await _browser.CreateDirectoryAsync(SftpBrowser.Join(directory, name.Trim()));
            RefreshPath(directory);
        }
        catch (Exception ex)
        {
            await MessageAsync("新建失败", ex.Message);
        }
    }

    private async void OnRenameClick(object sender, RoutedEventArgs e)
    {
        var node = SelectedNode;
        if (_browser is null || node is null || node.Path == "/")
        {
            return;
        }

        var name = await PromptAsync("重命名", "新名称", node.Name);
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == node.Name)
        {
            return;
        }

        try
        {
            await _browser.RenameAsync(node.Path, SftpBrowser.Join(SftpBrowser.ParentOf(node.Path), name.Trim()));
            RefreshPath(SftpBrowser.ParentOf(node.Path));
        }
        catch (Exception ex)
        {
            await MessageAsync("重命名失败", ex.Message);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (SelectedNode is { } node && _rowByPath.TryGetValue(node.Path, out var row))
        {
            await DeleteRowAsync(row);
        }
    }

    private async void OnMenuDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_contextRow is { } row)
        {
            await DeleteRowAsync(row);
        }
    }

    private async Task DeleteRowAsync(FileTreeRow row)
    {
        if (_browser is null || row.Path == "/")
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "删除",
            Content = $"确定删除「{row.Name}」？" + (row.IsDirectory ? "\n目录必须为空。" : string.Empty),
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            await _browser.DeleteAsync(row.Path, row.IsDirectory);
            RefreshPath(SftpBrowser.ParentOf(row.Path));
        }
        catch (Exception ex)
        {
            await MessageAsync("删除失败", ex.Message);
        }
    }

    private async void OnPropsClick(object sender, RoutedEventArgs e)
    {
        var node = SelectedNode;
        if (_browser is null || node is null)
        {
            return;
        }

        try
        {
            var entry = await _browser.GetAttributesAsync(node.Path);
            await MessageAsync(
                "属性",
                $"名称：{entry.Name}\n路径：{entry.FullPath}\n类型：{(entry.IsDirectory ? "目录" : "文件")}\n" +
                $"大小：{entry.Length} 字节\n修改时间：{entry.Modified:yyyy-MM-dd HH:mm:ss}\n权限：{entry.Permissions}");
        }
        catch (Exception ex)
        {
            await MessageAsync("读取属性失败", ex.Message);
        }
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (SelectedNode is { } node && _rowByPath.TryGetValue(node.Path, out var row))
        {
            await DownloadRowAsync(row);
        }
    }

    private FileTreeRow? _contextRow;

    private void OnTreePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(TreeList);
        if (!point.Properties.IsRightButtonPressed || FindRow(e.OriginalSource as DependencyObject) is not { } row)
        {
            return;
        }

        _contextRow = row;
        _selectedPath = row.Path;
        UpdateBreadcrumb(row.Path);

        if (_rowByPath.TryGetValue(row.Path, out var rowItem))
        {
            _suppressSelection = true;
            try
            {
                TreeList.SelectedItem = rowItem;
            }
            finally
            {
                _suppressSelection = false;
            }
        }

        // 不处理事件，让 ListView 自己的 ContextFlyout 正常弹出
    }

    private void OnTreeContextMenuOpening(object sender, object e)
    {
        var row = _contextRow;
        if (row is null && SelectedNode is { } node)
        {
            _rowByPath.TryGetValue(node.Path, out row);
        }

        MenuTerminal.IsEnabled = row is not null;
        MenuCopyPath.IsEnabled = row is not null;
        MenuFavorite.IsEnabled = row is not null && !string.IsNullOrEmpty(_serverId);
        MenuUpload.IsEnabled = row is not null && _browser is not null;
        MenuDownload.IsEnabled = row is not null;
        MenuDelete.IsEnabled = row is not null && _browser is not null && row.Path != "/";
        if (row is not null)
        {
            MenuUpload.Text = row.IsDirectory ? "上传文件到此处…" : "上传文件到所在目录…";
            MenuDownload.Text = row.IsDirectory ? "下载文件夹到本地" : "下载文件到本地";
            MenuDelete.Text = row.IsDirectory ? "删除文件夹" : "删除文件";
        }
    }

    private void OnMenuTerminalClick(object sender, RoutedEventArgs e)
    {
        if (_contextRow is { } row)
        {
            NavigationService.Instance.OpenTerminal(
                _serverId,
                row.IsDirectory ? row.Path : SftpBrowser.ParentOf(row.Path));
            NavigationService.Instance.GoToPage("terminal");
        }
    }

    private async void OnMenuDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_contextRow is { } row)
        {
            await DownloadRowAsync(row);
        }
    }
    private void OnMenuCopyPathClick(object sender, RoutedEventArgs e)
    {
        if (_contextRow is not { } row)
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(row.Path);
        Clipboard.SetContent(package);
        StatusText.Text = $"已复制路径：{row.Path}";
    }

    private async void OnMenuFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (_contextRow is { } row)
        {
            await AddFavoriteAsync(row);
        }
    }

    private static List<FavoritePath>? FindFavorites(string serverId)
    {
        if (string.IsNullOrEmpty(serverId))
        {
            return null;
        }

        return AppState.Instance.Preferences.FavoritePaths.TryGetValue(serverId, out var list)
            ? list
            : null;
    }

    private static List<FavoritePath> GetOrCreateFavorites(string serverId)
    {
        var favorites = AppState.Instance.Preferences.FavoritePaths;
        if (!favorites.TryGetValue(serverId, out var list))
        {
            list = new List<FavoritePath>();
            favorites[serverId] = list;
        }

        return list;
    }

    private void UpdateFavoritesBar()
    {
        FavoritesStrip.Children.Clear();
        var list = FindFavorites(_serverId);
        if (list is null || list.Count == 0)
        {
            FavoritesBar.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var favorite in list)
        {
            var name = favorite.Name;
            var path = favorite.Path;
            var button = new Button
            {
                Content = name,
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4),
                IsEnabled = _browser is not null,
            };
            ToolTipService.SetToolTip(button, path);
            button.Click += async (_, _) => await NavigateToAsync(path);
            FavoritesStrip.Children.Add(button);
        }

        FavoritesBar.Visibility = Visibility.Visible;
    }

    private async Task<string?> PromptFavoriteAsync(string targetPath, string initialName)
    {
        var box = new TextBox
        {
            Text = initialName,
            SelectionStart = 0,
            SelectionLength = initialName.Length,
        };
        var pathText = new TextBlock
        {
            Text = targetPath,
            FontSize = 12,
            Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
            TextWrapping = TextWrapping.Wrap,
        };
        var dialog = new ContentDialog
        {
            Title = "添加到常用路径",
            Content = new StackPanel
            {
                Spacing = 8,
                Children = { pathText, new TextBlock { Text = "名称" }, box },
            },
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
    }

    private async Task AddFavoriteAsync(FileTreeRow row)
    {
        if (string.IsNullOrEmpty(_serverId))
        {
            return;
        }

        var target = row.IsDirectory ? row.Path : SftpBrowser.ParentOf(row.Path);
        var list = GetOrCreateFavorites(_serverId);
        var existing = list.FirstOrDefault(item => string.Equals(item.Path, target, StringComparison.Ordinal));
        var initialName = existing?.Name ?? (target == "/" ? "/" : SftpBrowser.NameOf(target));
        var name = await PromptFavoriteAsync(target, initialName);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        name = name.Trim();
        if (existing is not null)
        {
            existing.Name = name;
        }
        else
        {
            list.Add(new FavoritePath { Name = name, Path = target });
        }

        await AppState.Instance.SaveSettingsAsync();
        UpdateFavoritesBar();
    }

    private async void OnMenuUploadClick(object sender, RoutedEventArgs e)
    {
        if (_contextRow is { } row)
        {
            var directory = row.IsDirectory ? row.Path : SftpBrowser.ParentOf(row.Path);
            await UploadToDirectoryAsync(directory);
        }
    }

    private async Task UploadToDirectoryAsync(string directory)
    {
        if (_browser is null)
        {
            return;
        }

        IReadOnlyList<string> files;
        try
        {
            files = await Pickers.PickFilesAsync();
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Files", $"选择上传文件失败：{ex}");
            await MessageAsync("无法打开文件选择对话框", ex.Message);
            return;
        }

        if (files.Count == 0)
        {
            return;
        }

        await StartUploadAsync(directory, files);
    }

    /// <summary>开始一次上传（系统选择器或拖放进来的本地文件/文件夹）。</summary>
    private async Task StartUploadAsync(string directory, IReadOnlyList<string> localPaths)
    {
        if (_browser is null || localPaths.Count == 0)
        {
            return;
        }

        var browser = _browser;
        UploadPlan plan;
        try
        {
            plan = await Task.Run(() => BuildUploadPlan(directory, localPaths));
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Files", $"准备上传失败：{ex}");
            await MessageAsync("无法准备上传", ex.Message);
            return;
        }

        if (plan.Files.Count == 0 && plan.RemoteDirectories.Count == 0)
        {
            return;
        }

        try
        {
            var existing = await browser.ListAsync(directory);
            var existingNames = existing.Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
            var conflicts = plan.TopLevelNames
                .Where(existingNames.Contains)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (conflicts.Count > 0)
            {
                var list = string.Join(Environment.NewLine, conflicts.Take(10));
                var more = conflicts.Count > 10
                    ? Environment.NewLine + $"… 等 {conflicts.Count} 项"
                    : string.Empty;
                var confirm = new ContentDialog
                {
                    Title = $"上传将覆盖/合并 {conflicts.Count} 项",
                    Content = $"以下项目在远端已存在：{Environment.NewLine}{list}{more}",
                    PrimaryButtonText = "继续",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot,
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary)
                {
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            await MessageAsync("上传失败", ex.Message);
            return;
        }

        if (!_uploadWorkerRunning)
        {
            _uploadItems.Clear();
            _uploadPaused = false;
            _uploadPause.Resume();
            _uploadCts?.Dispose();
            _uploadCts = new CancellationTokenSource();
        }

        var items = plan.Files
            .Select(file => new UploadItem
            {
                FileName = Path.GetFileName(file.LocalPath),
                LocalPath = file.LocalPath,
                RemotePath = file.RemotePath,
                Status = "等待",
            })
            .ToList();
        foreach (var item in items)
        {
            _uploadItems.Add(item);
        }

        _pendingUploadBatches.Enqueue(new UploadBatch
        {
            Browser = browser,
            Directories = plan.RemoteDirectories,
            Items = items,
        });

        ShowUploadCapsule();
        UpdateUploadCapsule();
        StatusText.Text = $"已加入上传队列：{items.Count} 个文件";

        if (!_uploadWorkerRunning)
        {
            _uploadWorkerRunning = true;
            _ = ProcessUploadQueueAsync(_uploadCts!.Token);
        }
    }

    private static UploadPlan BuildUploadPlan(string targetDirectory, IReadOnlyList<string> localPaths)
    {
        var plan = new UploadPlan();
        foreach (var localPath in localPaths)
        {
            if (File.Exists(localPath))
            {
                var name = Path.GetFileName(localPath);
                plan.TopLevelNames.Add(name);
                plan.Files.Add((localPath, SftpBrowser.Join(targetDirectory, name)));
                continue;
            }

            if (!Directory.Exists(localPath))
            {
                continue;
            }

            var root = Path.GetFullPath(localPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootName = Path.GetFileName(root);
            var remoteRoot = SftpBrowser.Join(targetDirectory, rootName);
            plan.TopLevelNames.Add(rootName);
            plan.RemoteDirectories.Add(remoteRoot);

            foreach (var sub in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, sub).Replace(Path.DirectorySeparatorChar, '/');
                plan.RemoteDirectories.Add(SftpBrowser.Join(remoteRoot, relative));
            }

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
                plan.Files.Add((file, SftpBrowser.Join(remoteRoot, relative)));
            }
        }

        return plan;
    }

    private async Task ProcessUploadQueueAsync(CancellationToken ct)
    {
        try
        {
            while (_pendingUploadBatches.Count > 0)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                var batch = _pendingUploadBatches.Dequeue();

                foreach (var directory in batch.Directories)
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    try
                    {
                        await batch.Browser.EnsureDirectoryAsync(directory, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        LogBus.Instance.Warn("Files", $"创建远端目录失败 {directory}: {ex.Message}");
                    }
                }

                foreach (var item in batch.Items)
                {
                    if (ct.IsCancellationRequested)
                    {
                        if (item.Status == "等待")
                        {
                            item.Status = "已取消";
                        }

                        continue;
                    }

                    item.Status = "上传中";
                    item.Progress = 0;
                    UpdateUploadCapsule();

                    var progress = new Progress<(long Sent, long Total)>(pair =>
                    {
                        if (pair.Total > 0)
                        {
                            item.Progress = (double)pair.Sent / pair.Total;
                            item.Detail = $"{pair.Sent / 1048576.0:0.0} / {pair.Total / 1048576.0:0.0} MB";
                        }

                        UpdateUploadCapsule();
                    });

                    try
                    {
                        await batch.Browser.UploadAsync(
                            item.LocalPath,
                            item.RemotePath,
                            progress,
                            canOverride: true,
                            ct: ct,
                            pause: _uploadPause);
                        item.Progress = 1;
                        item.Status = "完成";
                        item.Detail = string.Empty;
                    }
                    catch (OperationCanceledException)
                    {
                        item.Status = "已取消";
                        item.Detail = string.Empty;
                    }
                    catch (Exception ex)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            item.Status = "已取消";
                            item.Detail = string.Empty;
                        }
                        else
                        {
                            item.Status = "失败";
                            item.Detail = ex.Message;
                            LogBus.Instance.Error("Files", $"上传失败 {item.LocalPath} → {item.RemotePath}: {ex.Message}");
                        }
                    }

                    UpdateUploadCapsule();
                }
            }
        }
        finally
        {
            if (ct.IsCancellationRequested)
            {
                foreach (var item in _uploadItems)
                {
                    if (item.Status is "等待" or "上传中")
                    {
                        item.Status = "已取消";
                    }
                }
            }

            _uploadWorkerRunning = false;
            _uploadPaused = false;
            _uploadPause.Resume();
            UpdateUploadCapsule();

            if (_pendingUploadBatches.Count > 0 && !ct.IsCancellationRequested)
            {
                _uploadCts?.Dispose();
                _uploadCts = new CancellationTokenSource();
                _uploadWorkerRunning = true;
                _ = ProcessUploadQueueAsync(_uploadCts.Token);
            }
            else
            {
                ScheduleCapsuleHide();
            }
        }
    }

    private void ShowUploadCapsule()
    {
        _capsuleHideCts?.Cancel();
        _capsuleHideCts?.Dispose();
        _capsuleHideCts = null;
        _capsuleStoryboard?.Stop();
        _capsuleStoryboard = null;
        UploadCapsule.Opacity = 1;
        UploadCapsule.Visibility = Visibility.Visible;
    }

    private void UpdateUploadCapsule()
    {
        var total = _uploadItems.Count;
        var finished = _uploadItems.Count(item => item.Status is "完成" or "失败" or "已取消");
        var failed = _uploadItems.Count(item => item.Status == "失败");
        var cancelled = _uploadItems.Count(item => item.Status == "已取消");
        var current = _uploadItems.FirstOrDefault(item => item.Status == "上传中");
        var uploading = _uploadWorkerRunning;
        var paused = uploading && _uploadPaused;

        UploadCapsuleRing.IsActive = uploading && !paused;
        UploadCapsuleRing.Visibility = uploading && !paused ? Visibility.Visible : Visibility.Collapsed;
        UploadCapsuleIcon.Visibility = uploading && !paused ? Visibility.Collapsed : Visibility.Visible;

        if (uploading)
        {
            if (paused)
            {
                UploadCapsuleIcon.Glyph = "\uE769";
                var percent = current is not null && current.Progress > 0
                    ? $" {current.Progress * 100:0}%"
                    : string.Empty;
                UploadCapsuleText.Text = current is not null
                    ? $"已暂停 · {current.FileName}{percent}"
                    : "已暂停";
            }
            else if (current is not null)
            {
                var percent = current.Progress > 0 ? $" {current.Progress * 100:0}%" : string.Empty;
                UploadCapsuleText.Text = $"正在上传 {finished + 1}/{total} · {current.FileName}{percent}";
            }
            else
            {
                UploadCapsuleText.Text = total > 0 ? $"正在上传 {finished}/{total}…" : "正在上传…";
            }
        }
        else if (cancelled > 0)
        {
            UploadCapsuleIcon.Glyph = "\uE711";
            UploadCapsuleText.Text = $"上传已取消：完成 {total - cancelled - failed}，取消 {cancelled}" +
                                     (failed > 0 ? $"，失败 {failed}" : string.Empty);
        }
        else
        {
            UploadCapsuleIcon.Glyph = failed > 0 ? "\uE7BA" : "\uE73E";
            UploadCapsuleText.Text = failed > 0
                ? $"上传完成：{finished - failed}/{total} 成功，{failed} 个失败"
                : $"上传完成：{total} 个文件";
        }

        UpdateUploadDetailsControls();
    }

    private void ToggleUploadPause()
    {
        if (!_uploadWorkerRunning)
        {
            return;
        }

        _uploadPaused = !_uploadPaused;
        if (_uploadPaused)
        {
            _uploadPause.Pause();
        }
        else
        {
            _uploadPause.Resume();
        }

        UpdateUploadCapsule();
    }

    private void CancelUploads()
    {
        if (!_uploadWorkerRunning)
        {
            return;
        }

        _uploadCts?.Cancel();
        _pendingUploadBatches.Clear();
        foreach (var item in _uploadItems)
        {
            if (item.Status is "等待" or "上传中")
            {
                item.Status = "已取消";
            }
        }

        _uploadPaused = false;
        _uploadPause.Resume();
        UpdateUploadCapsule();
    }

    private void UpdateUploadDetailsControls()
    {
        if (_uploadPauseButton is not null)
        {
            _uploadPauseButton.IsEnabled = _uploadWorkerRunning;
            _uploadPauseButton.Content = _uploadPaused ? "继续" : "暂停";
        }

        if (_uploadCancelButton is not null)
        {
            _uploadCancelButton.IsEnabled = _uploadWorkerRunning;
        }

        if (_uploadSummaryText is not null)
        {
            var total = _uploadItems.Count;
            var finished = _uploadItems.Count(item => item.Status is "完成" or "失败" or "已取消");
            var failed = _uploadItems.Count(item => item.Status == "失败");
            _uploadSummaryText.Text = _uploadWorkerRunning
                ? (_uploadPaused ? $"已暂停 · 共 {total} 个文件，已完成 {finished}" : $"共 {total} 个文件，已完成 {finished}")
                : $"共 {total} 个文件" + (failed > 0 ? $"，{failed} 个失败" : string.Empty);
        }
    }

    private void ScheduleCapsuleHide()
    {
        _capsuleHideCts?.Cancel();
        _capsuleHideCts?.Dispose();
        var cts = new CancellationTokenSource();
        _capsuleHideCts = cts;
        _ = HideCapsuleAfterDelayAsync(cts);
    }

    private async Task HideCapsuleAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested)
        {
            return;
        }

        var animation = new DoubleAnimation
        {
            From = 1,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(350),
        };
        Storyboard.SetTarget(animation, UploadCapsule);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        _capsuleStoryboard = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }

            UploadCapsule.Visibility = Visibility.Collapsed;
            UploadCapsule.Opacity = 1;
            if (ReferenceEquals(_capsuleStoryboard, storyboard))
            {
                _capsuleStoryboard = null;
            }
        };
        storyboard.Begin();
    }

    private async void OnUploadCapsuleClick(object sender, RoutedEventArgs e)
    {
        if (_uploadDetailsOpen || _uploadItems.Count == 0)
        {
            return;
        }

        _uploadDetailsOpen = true;
        try
        {
            var list = new ListView
            {
                ItemsSource = _uploadItems,
                ItemTemplate = (DataTemplate)Resources["UploadItemTemplate"],
                SelectionMode = ListViewSelectionMode.None,
                MaxHeight = 360,
            };
            var summary = new TextBlock
            {
                Text = $"共 {_uploadItems.Count} 个文件",
                FontSize = 12,
                Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
            };
            var pauseButton = new Button
            {
                Content = _uploadPaused ? "继续" : "暂停",
                MinWidth = 88,
            };
            pauseButton.Click += (_, _) => ToggleUploadPause();
            var cancelButton = new Button
            {
                Content = "取消上传",
                MinWidth = 88,
            };
            cancelButton.Click += (_, _) => CancelUploads();
            _uploadPauseButton = pauseButton;
            _uploadCancelButton = cancelButton;
            _uploadSummaryText = summary;
            UpdateUploadDetailsControls();

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { pauseButton, cancelButton },
            };
            var dialog = new ContentDialog
            {
                Title = "上传详情",
                Content = new StackPanel { Spacing = 8, Children = { summary, list, buttons } },
                CloseButtonText = "关闭",
                XamlRoot = XamlRoot,
            };
            await dialog.ShowAsync();
        }
        finally
        {
            _uploadPauseButton = null;
            _uploadCancelButton = null;
            _uploadSummaryText = null;
            _uploadDetailsOpen = false;
        }
    }

    private void OnTreeRowDragOver(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FileTreeRow { IsDirectory: true } row } &&
            _browser is not null &&
            e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = $"上传到 {row.Name}";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsContentVisible = true;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }

        e.Handled = true;
    }

    private async void OnTreeRowDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: FileTreeRow { IsDirectory: true } row } ||
            _browser is null ||
            !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var targetDirectory = row.Path;
        var deferral = e.GetDeferral();
        IReadOnlyList<string>? paths = null;
        string? error = null;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            paths = items
                .Select(item => item.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList();
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            deferral.Complete();
        }

        if (error is not null)
        {
            LogBus.Instance.Warn("Files", $"读取拖入文件失败：{error}");
            await MessageAsync("无法读取拖入的文件", error);
            return;
        }

        if (paths is { Count: > 0 })
        {
            await StartUploadAsync(targetDirectory, paths);
        }
    }

    private static FileTreeRow? FindRow(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: FileTreeRow row })
            {
                return row;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private async Task DownloadRowAsync(FileTreeRow row)
    {
        LogBus.Instance.Debug("Files", $"下载请求：{row.Path}（目录={row.IsDirectory}）");
        if (_browser is null)
        {
            return;
        }

        if (row.IsDirectory)
        {
            await DownloadDirectoryAsync(row);
        }
        else
        {
            await DownloadFileAsync(row);
        }
    }

    private async Task DownloadFileAsync(FileTreeRow row)
    {
        string? target;
        try
        {
            target = await Pickers.PickSaveFileAsync(
                row.Name,
                AppState.Instance.Preferences.DownloadDirectory);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Files", $"另存为对话框失败：{ex}");
            await MessageAsync("无法打开另存为对话框", ex.Message);
            return;
        }

        if (string.IsNullOrEmpty(target))
        {
            return;
        }

        if (!string.IsNullOrEmpty(Path.GetDirectoryName(target)))
        {
            RememberDownloadLocation(Path.GetDirectoryName(target));
        }

        await RunFileDownloadAsync(row, target);
    }

    private async Task RunFileDownloadAsync(FileTreeRow row, string target)
    {
        if (_browser is null)
        {
            return;
        }

        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Width = 340 };
        var label = new TextBlock { Text = "准备下载…" };
        var dialog = new ContentDialog
        {
            Title = $"下载 {row.Name}",
            Content = new StackPanel { Spacing = 8, Children = { bar, label } },
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };

        using var cts = new CancellationTokenSource();
        dialog.CloseButtonClick += (_, _) => cts.Cancel();
        var showing = dialog.ShowAsync();

        try
        {
            var progress = new Progress<(long Received, long? Total)>(pair =>
            {
                if (pair.Total is > 0)
                {
                    bar.Value = (double)pair.Received / pair.Total.Value;
                    label.Text = $"{pair.Received / 1048576.0:0.0} / {pair.Total.Value / 1048576.0:0.0} MB";
                }
                else
                {
                    label.Text = $"{pair.Received / 1048576.0:0.0} MB";
                }
            });

            await _browser.DownloadAsync(row.Path, target, progress, cts.Token);
            dialog.Hide();
            await MessageAsync("下载完成", target);
        }
        catch (OperationCanceledException)
        {
            dialog.Hide();
        }
        catch (Exception ex)
        {
            dialog.Hide();
            await MessageAsync("下载失败", ex.Message);
        }
        finally
        {
            await showing;
        }
    }

    private async Task DownloadDirectoryAsync(FileTreeRow row)
    {
        string? root;
        try
        {
            root = await Pickers.PickFolderAsync(AppState.Instance.Preferences.DownloadDirectory);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Files", $"选择文件夹失败：{ex}");
            await MessageAsync("无法打开文件夹对话框", ex.Message);
            return;
        }

        if (string.IsNullOrEmpty(root))
        {
            return;
        }

        RememberDownloadLocation(root);
        var target = Path.Combine(root, row.Name);
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Width = 340, IsIndeterminate = true };
        var label = new TextBlock { Text = "正在扫描目录…" };
        var dialog = new ContentDialog
        {
            Title = $"下载文件夹 {row.Name}",
            Content = new StackPanel { Spacing = 8, Children = { bar, label } },
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };

        using var cts = new CancellationTokenSource();
        dialog.CloseButtonClick += (_, _) => cts.Cancel();
        var showing = dialog.ShowAsync();

        try
        {
            var progress = new Progress<(int Done, int Total, string Current)>(pair =>
            {
                bar.IsIndeterminate = false;
                bar.Maximum = Math.Max(1, pair.Total);
                bar.Value = pair.Done;
                label.Text = $"{pair.Done}/{pair.Total}  {pair.Current}";
            });

            await _browser!.DownloadDirectoryAsync(row.Path, target, progress, cts.Token);
            dialog.Hide();
            await MessageAsync("下载完成", target);
        }
        catch (OperationCanceledException)
        {
            dialog.Hide();
        }
        catch (Exception ex)
        {
            dialog.Hide();
            await MessageAsync("下载失败", ex.Message);
        }
        finally
        {
            await showing;
        }
    }

    private void RememberDownloadLocation(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        AppState.Instance.Preferences.DownloadDirectory = directory;
        _ = AppState.Instance.SaveSettingsAsync();
    }

    private void OnTerminalClick(object sender, RoutedEventArgs e)
    {
        NavigationService.Instance.OpenTerminal(_serverId, CurrentDirectory());
        NavigationService.Instance.GoToPage("terminal");
    }

    private void RefreshPath(string directoryPath)
    {
        if (_nodesByPath.TryGetValue(directoryPath, out var node) && node.IsDirectory)
        {
            _ = RefreshNodeAsync(node);
        }
    }

    /// <summary>
    /// 刷新目录但保留当前路径：保留已展开子树、选中项和滚动位置；
    /// 只对目标节点做列表对账，不重建上层树。
    /// </summary>
    private async Task RefreshNodeAsync(Node node)
    {
        if (_browser is null || !node.IsDirectory)
        {
            return;
        }

        StatusText.Text = "刷新中…";
        try
        {
            var entries = await _browser.ListAsync(node.Path);
            await RunOnUiAsync(() =>
            {
                var selectedPath = _selectedPath;
                ScrollViewer? scroll = null;
                var verticalOffset = 0.0;
                var horizontalOffset = 0.0;
                if (node.Expanded)
                {
                    scroll = FindDescendant<ScrollViewer>(TreeList);
                    verticalOffset = scroll?.VerticalOffset ?? 0;
                    horizontalOffset = scroll?.HorizontalOffset ?? 0;
                }

                ReconcileChildren(node, entries);
                node.Loaded = true;

                if (node.Expanded)
                {
                    RemoveChildRows(node);
                    InsertChildRows(node);
                }

                var selectedStillExists = !string.IsNullOrEmpty(selectedPath) &&
                    _rowByPath.ContainsKey(selectedPath);
                if (!selectedStillExists && !string.IsNullOrEmpty(selectedPath))
                {
                    var fallback = FindVisibleAncestor(SftpBrowser.ParentOf(selectedPath));
                    _selectedPath = fallback;
                    if (fallback is not null)
                    {
                        UpdateBreadcrumb(fallback);
                    }
                }

                if (!string.IsNullOrEmpty(_selectedPath) &&
                    _rowByPath.TryGetValue(_selectedPath, out var selectedRow))
                {
                    _suppressSelection = true;
                    try
                    {
                        TreeList.SelectedItem = selectedRow;
                    }
                    finally
                    {
                        _suppressSelection = false;
                    }
                }

                StatusText.Text = $"{entries.Count} 项";

                if (node.Expanded && scroll is not null)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        TreeList.UpdateLayout();
                        scroll.ChangeView(horizontalOffset, verticalOffset, null, disableAnimation: true);
                    });
                }
                else if (!selectedStillExists && _selectedPath is { } fallbackPath &&
                    _rowByPath.TryGetValue(fallbackPath, out var fallbackRow))
                {
                    TreeList.ScrollIntoView(fallbackRow);
                }
            });
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Files", $"刷新目录失败 {node.Path}: {ex.Message}");
            await RunOnUiAsync(() => StatusText.Text = $"刷新失败：{ex.Message}");
        }
    }

    private void ReconcileChildren(Node node, IReadOnlyList<RemoteEntry> entries)
    {
        var existing = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var child in node.Children)
        {
            existing[child.Path] = child;
        }

        var children = new List<Node>(entries.Count);
        foreach (var entry in entries)
        {
            var child = existing.Remove(entry.FullPath, out var found) ? found : null;
            if (child is not null && child.IsDirectory == entry.IsDirectory)
            {
                children.Add(child);
                _nodesByPath[entry.FullPath] = child;
                continue;
            }

            if (child is not null)
            {
                RemoveNodeSubtree(child);
            }

            var fresh = new Node
            {
                Path = entry.FullPath,
                Name = entry.Name,
                IsDirectory = entry.IsDirectory,
                Depth = node.Depth + 1,
                Parent = node,
            };
            children.Add(fresh);
            _nodesByPath[fresh.Path] = fresh;
        }

        foreach (var removed in existing.Values)
        {
            RemoveNodeSubtree(removed);
        }

        node.Children.Clear();
        node.Children.AddRange(children);
    }

    private void RemoveNodeSubtree(Node node)
    {
        _nodesByPath.Remove(node.Path);
        foreach (var child in node.Children)
        {
            RemoveNodeSubtree(child);
        }
    }

    private string? FindVisibleAncestor(string path)
    {
        var current = path;
        while (!string.IsNullOrEmpty(current))
        {
            if (_rowByPath.ContainsKey(current))
            {
                return current;
            }

            if (current == "/")
            {
                break;
            }

            current = SftpBrowser.ParentOf(current);
        }

        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    // ---------------------------------------------------------------------

    private void InitializeViewerSettings()
    {
        _suppressViewerSettings = true;
        try
        {
            var preferences = AppState.Instance.Preferences;
            FontCombo.ItemsSource = ViewerFonts.ToList();
            var selected = ViewerFonts.FirstOrDefault(f =>
                preferences.ViewerFontFamily.Contains(f, StringComparison.OrdinalIgnoreCase));
            FontCombo.SelectedItem = selected ?? ViewerFonts[0];
            FontSizeBox.Value = preferences.ViewerFontSize;
            LineHeightBox.Value = preferences.ViewerLineHeight;
            SpacingBox.Value = preferences.ViewerCharacterSpacing;
            WrapSwitch.IsOn = preferences.ViewerWordWrap;
        }
        finally
        {
            _suppressViewerSettings = false;
        }
    }

    private void OnViewerSettingChanged(object sender, SelectionChangedEventArgs e) => ApplyViewerSettings(sender);

    private void OnViewerNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => ApplyViewerSettings(sender);

    private void OnViewerWrapToggled(object sender, RoutedEventArgs e)
    {
        ApplyViewerSettings(sender);
    }

    private void ApplyViewerSettings(object? sender = null)
    {
        if (_suppressViewerSettings)
        {
            return;
        }

        var font = FontCombo.SelectedItem as string ?? ViewerFonts[0];
        var fontSize = double.IsNaN(FontSizeBox.Value) ? 13 : FontSizeBox.Value;
        var lineHeight = double.IsNaN(LineHeightBox.Value) ? 20 : LineHeightBox.Value;
        var spacing = double.IsNaN(SpacingBox.Value) ? 0 : (int)SpacingBox.Value;
        var wrap = WrapSwitch.IsOn;

        var preferences = AppState.Instance.Preferences;
        preferences.ViewerFontFamily = font;
        preferences.ViewerFontSize = fontSize;
        preferences.ViewerLineHeight = lineHeight;
        preferences.ViewerCharacterSpacing = spacing;
        preferences.ViewerWordWrap = wrap;

        foreach (var tab in _tabs)
        {
            switch (tab.Content)
            {
                case TextViewer textViewer:
                    textViewer.ApplySettings(font, fontSize, lineHeight, spacing, wrap);
                    break;
                case NativeCodeViewer codeViewer:
                    codeViewer.ApplySettings(font, fontSize, lineHeight, spacing, wrap);
                    break;
            }
        }
    }

    private async void OnViewerSettingsClosed(object sender, object e)
    {
        try
        {
            await AppState.Instance.SaveSettingsAsync();
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Files", $"保存预览设置失败：{ex.Message}");
        }
    }

    private Task RunOnUiAsync(Action action)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource();
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                action();
            }
            finally
            {
                completion.SetResult();
            }
        });
        return completion.Task;
    }

    private async Task<string?> PromptAsync(string title, string label, string initial)
    {
        var box = new TextBox { Text = initial, SelectionStart = 0, SelectionLength = initial.Length };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = label }, box } },
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
    }

    private async Task MessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "关闭",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private static bool IsDarkTheme()
    {
        try
        {
            // 不依赖 UserControl.ActualTheme（页面在可视树外构造时可能拿不到正确值），
            // 直接读系统背景色亮度判断深浅色
            var background = new Windows.UI.ViewManagement.UISettings()
                .GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return background.R < 128;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsImage(string extension) =>
        extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico";

    private static (string Glyph, Color Color) IconFor(string name, bool isDirectory)
    {
        if (isDirectory)
        {
            return ("\uE8B7", Color.FromArgb(255, 220, 182, 122));
        }

        var extension = Path.GetExtension(name).ToLowerInvariant();
        return extension switch
        {
            ".md" or ".markdown" or ".mdx"
                => ("\uE8A5", Color.FromArgb(255, 81, 154, 186)),
            ".cs" or ".csx" or ".dart" or ".py" or ".pyw" or ".js" or ".mjs" or ".cjs" or ".jsx"
                or ".ts" or ".tsx" or ".go" or ".rs" or ".c" or ".h" or ".cpp" or ".cc" or ".cxx"
                or ".hpp" or ".java" or ".kt" or ".kts" or ".swift" or ".php" or ".rb" or ".lua"
                or ".r" or ".pl" or ".sh" or ".bash" or ".zsh" or ".ps1" or ".psm1" or ".bat"
                or ".cmd" or ".sql" or ".html" or ".htm" or ".css" or ".scss" or ".less" or ".vue"
                or ".svelte"
                => ("\uE943", Color.FromArgb(255, 86, 156, 214)),
            ".json" or ".jsonc" or ".yaml" or ".yml" or ".toml" or ".xml" or ".ini" or ".cfg"
                or ".conf" or ".properties" or ".env" or ".csv" or ".tsv" or ".lock"
                => ("\uE7C3", Color.FromArgb(255, 203, 203, 65)),
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico" or ".svg"
                or ".tif" or ".tiff" or ".psd" or ".ai" or ".eps"
                => ("\uEB9F", Color.FromArgb(255, 160, 116, 196)),
            ".zip" or ".tar" or ".gz" or ".tgz" or ".bz2" or ".xz" or ".7z" or ".rar" or ".jar"
                or ".war" or ".apk" or ".ipa" or ".deb" or ".rpm"
                => ("\uE7B8", Color.FromArgb(255, 204, 120, 50)),
            ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" or ".wma"
                => ("\uE8D6", Color.FromArgb(255, 160, 116, 196)),
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" or ".m4v"
                => ("\uE714", Color.FromArgb(255, 214, 110, 110)),
            ".pdf"
                => ("\uE8A5", Color.FromArgb(255, 214, 90, 90)),
            ".txt" or ".log" or ".out" or ".err" or ".rst" or ".tex" or ".nfo" or ".readme"
                => ("\uE8A5", Color.FromArgb(255, 158, 158, 158)),
            ".exe" or ".msi" or ".dll" or ".so" or ".dylib" or ".bin" or ".o" or ".a" or ".lib"
                or ".class" or ".pyc"
                => ("\uE756", Color.FromArgb(255, 130, 130, 130)),
            ".db" or ".sqlite" or ".sqlite3" or ".mdb" or ".parquet" or ".arrow"
                => ("\uE8A5", Color.FromArgb(255, 120, 170, 120)),
            _ => ("\uE7C3", Color.FromArgb(255, 197, 197, 197)),
        };
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path) ?? ".";
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(directory, $"{name} ({i}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return path;
    }

    private static Brush GetBrush(string key, Color fallback) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}
