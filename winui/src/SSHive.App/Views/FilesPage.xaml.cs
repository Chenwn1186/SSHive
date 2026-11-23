using Microsoft.UI;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SSHive.App.Services;
using SSHive.App.Views.Preview;
using SSHive.Core.Files;
using SSHive.Core.Logging;
using SSHive.Core.Models;
using SSHive.Core.Ssh;
using SSHive.Core.Text;

namespace SSHive.App.Views;

/// <summary>文件页：SFTP 目录树 + 预览标签 + 下载/新建/重命名/删除/属性/在此打开终端。</summary>
public sealed partial class FilesPage : UserControl
{
    private const int TextPreviewLimit = 2 * 1024 * 1024;
    private const int ImagePreviewLimit = 32 * 1024 * 1024;

    private sealed class NodeInfo
    {
        public required string Path { get; init; }

        public required string Name { get; init; }

        public bool IsDirectory { get; init; }

        public long Size { get; init; }
    }

    private sealed class PreviewTab
    {
        public required string Path { get; init; }

        public required string Title { get; init; }

        public required UIElement Content { get; init; }
    }

    private readonly Dictionary<TreeViewNode, NodeInfo> _nodes = new();
    private readonly List<PreviewTab> _tabs = new();
    private SftpBrowser? _browser;
    private string _serverId = string.Empty;
    private string _builtServerId = string.Empty;
    private int _activeTab = -1;
    private string? _pendingServerId;

    public FilesPage()
    {
        InitializeComponent();
        Tree.Expanding += OnTreeExpanding;
        Tree.ItemInvoked += OnTreeItemInvoked;
        Tree.SelectionChanged += OnTreeSelectionChanged;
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

        if (ServerCombo.Items.Count > 0)
        {
            var index = 0;
            var wanted = _pendingServerId ?? AppState.Instance.Preferences.ActiveServerId;
            if (!string.IsNullOrEmpty(wanted))
            {
                var servers = AppState.Instance.Servers.ToList();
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
                SelectServer((ServerCombo.SelectedItem as ServerConfig)?.Id);
            }
        }
        else
        {
            ShowTreeHint("还没有服务器，请先在「服务器」页添加");
        }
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

        // 只在服务器列表数量变化时重建下拉，避免连接状态刷新导致选择被重置
        if (ServerCombo.Items.Count != AppState.Instance.Servers.Count)
        {
            BuildServerList();
        }

        // 启动时文件页可能先于自动连接就绪：连接成功后补建目录树
        if (_browser is null && !string.IsNullOrEmpty(_serverId))
        {
            var ssh = AppState.Instance.SessionOf(_serverId);
            if (ssh?.IsConnected == true)
            {
                SelectServer(_serverId);
            }
        }
    }

    private void BuildServerList()
    {
        var servers = AppState.Instance.Servers.ToList();
        ServerCombo.ItemsSource = servers;
        ServerCombo.DisplayMemberPath = nameof(ServerConfig.DisplayName);
        ServerCombo.SelectedIndex = servers.Count > 0 ? Math.Min(ServerCombo.SelectedIndex < 0 ? 0 : ServerCombo.SelectedIndex, servers.Count - 1) : -1;
    }

    private void OnServerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ServerCombo.SelectedItem is ServerConfig server)
        {
            SelectServer(server.Id);
        }
    }

    private void SelectServer(string? serverId)
    {
        if (string.IsNullOrEmpty(serverId))
        {
            return;
        }

        _serverId = serverId;
        AppState.Instance.Preferences.ActiveServerId = serverId;

        // 同一台服务器且已经建过树就不重建（OnLoaded/SelectionChanged/连接事件会重复触发）
        if (string.Equals(serverId, _builtServerId, StringComparison.Ordinal) &&
            _browser is not null &&
            Tree.RootNodes.Count > 0)
        {
            return;
        }

        var ssh = AppState.Instance.SessionOf(serverId);
        if (ssh is null || !ssh.IsConnected)
        {
            _browser = null;
            ShowTreeHint("服务器未连接，请先在「服务器」页连接");
            PathText.Text = string.Empty;
            return;
        }

        _browser = new SftpBrowser(ssh);
        _builtServerId = serverId;
        BuildTree();
    }

    private void ShowTreeHint(string text)
    {
        Tree.RootNodes.Clear();
        _nodes.Clear();
        var node = new TreeViewNode { Content = text };
        Tree.RootNodes.Add(node);
    }

    private void BuildTree()
    {
        Tree.RootNodes.Clear();
        _nodes.Clear();

        if (_browser is null)
        {
            return;
        }

        var root = new TreeViewNode
        {
            Content = "根目录 /",
            HasUnrealizedChildren = true,
        };
        _nodes[root] = new NodeInfo { Path = "/", Name = "/", IsDirectory = true };
        Tree.RootNodes.Add(root);

        // 先加载子项再用 TreeView.Expand 展开：IsExpanded=true 在节点刚加入时会被忽略
        _ = LoadAndExpandAsync(root, "/");
    }

    private async void OnTreeExpanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        var node = args.Node;
        var info = _nodes.GetValueOrDefault(node);
        LogBus.Instance.Debug("Files", $"展开事件：{info?.Path ?? "(未知节点)"} children={node.Children.Count}");
        if (info is null || !info.IsDirectory || node.Children.Count > 0 || _browser is null)
        {
            return;
        }

        try
        {
            await LoadChildrenSafeAsync(node, info.Path);

            // 子项就绪后再确认一次展开状态：加载期间 TreeView 可能把"暂时没有子项"的节点收回
            if (DispatcherQueue.HasThreadAccess)
            {
                node.IsExpanded = true;
                Tree.Expand(node);
            }
            else
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    node.IsExpanded = true;
                    Tree.Expand(node);
                });
            }
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Files", $"展开目录失败 {info.Path}: {ex.Message}");
        }
    }

    private async Task LoadAndExpandAsync(TreeViewNode node, string path)
    {
        await LoadChildrenSafeAsync(node, path);
        if (DispatcherQueue.HasThreadAccess)
        {
            Tree.Expand(node);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => Tree.Expand(node));
        }
    }

    private async Task LoadChildrenSafeAsync(TreeViewNode parent, string path)
    {
        try
        {
            await LoadChildrenAsync(parent, path);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Files", $"加载目录失败 {path}: {ex}");
            parent.HasUnrealizedChildren = false;
            parent.Children.Add(new TreeViewNode { Content = "（加载失败）" });
        }
    }

    private readonly HashSet<TreeViewNode> _loadingNodes = new();

    private async Task LoadChildrenAsync(TreeViewNode parent, string path)
    {
        if (_browser is null || !_loadingNodes.Add(parent))
        {
            return;
        }

        try
        {
            // Core 里 ConfigureAwait(false)：回到 UI 线程再改 TreeView，否则会抛跨线程异常
            var entries = await _browser.ListAsync(path);

            if (DispatcherQueue.HasThreadAccess)
            {
                ApplyChildren(parent, entries);
                return;
            }

            var completion = new TaskCompletionSource();
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    ApplyChildren(parent, entries);
                }
                catch (Exception ex)
                {
                    LogBus.Instance.Error("Files", $"填充目录失败 {path}: {ex}");
                }
                finally
                {
                    completion.SetResult();
                }
            });
            await completion.Task;
        }
        finally
        {
            _loadingNodes.Remove(parent);
        }
    }

    private void ApplyChildren(TreeViewNode parent, IReadOnlyList<RemoteEntry> entries)
    {
        parent.Children.Clear();
        foreach (var entry in entries)
        {
            var node = new TreeViewNode
            {
                Content = entry.Name,
                HasUnrealizedChildren = entry.IsDirectory,
            };
            _nodes[node] = new NodeInfo
            {
                Path = entry.FullPath,
                Name = entry.Name,
                IsDirectory = entry.IsDirectory,
                Size = entry.Length,
            };
            parent.Children.Add(node);
        }

        parent.HasUnrealizedChildren = false;
        LogBus.Instance.Debug("Files", $"已填充 {entries.Count} 项（父节点子项 {parent.Children.Count}）");
        if (entries.Count == 0)
        {
            parent.Children.Add(new TreeViewNode { Content = "（空目录）" });
        }
    }

    private async void OnTreeItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not TreeViewNode node || !_nodes.TryGetValue(node, out var info))
        {
            return;
        }

        PathText.Text = info.Path;

        if (info.IsDirectory)
        {
            node.IsExpanded = !node.IsExpanded;
            return;
        }

        await OpenPreviewAsync(info);
    }

    private async void OnTreeSelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        UpdatePathText();

        // 与 Flutter 版一致：点选文件即打开预览（目录只更新路径）
        if (SelectedInfo is { IsDirectory: false } info)
        {
            await OpenPreviewAsync(info);
        }
    }

    private void UpdatePathText()
    {
        if (Tree.SelectedNode is { } node && _nodes.TryGetValue(node, out var info))
        {
            PathText.Text = info.Path;
        }
    }

    private NodeInfo? SelectedInfo =>
        Tree.SelectedNode is { } node ? _nodes.GetValueOrDefault(node) : null;

    private async Task OpenPreviewAsync(NodeInfo info)
    {
        if (_browser is null)
        {
            return;
        }

        var existing = _tabs.FindIndex(t => string.Equals(t.Path, info.Path, StringComparison.Ordinal));
        if (existing >= 0)
        {
            ActivateTab(existing);
            return;
        }

        var extension = Path.GetExtension(info.Name).ToLowerInvariant();
        try
        {
            UIElement content;
            if (extension is ".md" or ".markdown")
            {
                var (bytes, truncated) = await _browser.ReadAsync(info.Path, TextPreviewLimit);
                var text = TextDecoder.Decode(bytes) + (truncated ? "\n\n…（文件过大，已截断）" : string.Empty);
                var viewer = new MarkdownViewer();
                await viewer.LoadAsync(text, IsDarkTheme());
                content = viewer;
            }
            else if (IsImage(extension))
            {
                var (bytes, _) = await _browser.ReadAsync(info.Path, ImagePreviewLimit);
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
                var (bytes, truncated) = await _browser.ReadAsync(info.Path, TextPreviewLimit);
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
                    var box = new TextBox
                    {
                        Text = text + (truncated ? "\n\n…（文件过大，已截断）" : string.Empty),
                        IsReadOnly = true,
                        AcceptsReturn = true,
                        TextWrapping = TextWrapping.NoWrap,
                        FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                        FontSize = 12.5,
                        BorderThickness = new Thickness(0),
                    };
                    ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                    ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                    AutomationProperties.SetAutomationId(box, "FilePreviewText");
                    content = box;
                }
            }

            content.Visibility = Visibility.Collapsed;
            PreviewArea.Children.Add(content);
            _tabs.Add(new PreviewTab { Path = info.Path, Title = info.Name, Content = content });
            _activeTab = _tabs.Count - 1;
            UpdateTabStrip();
            SyncPreviewVisibility();
            EmptyHint.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Files", $"预览失败 {info.Path}: {ex.Message}");
            PathText.Text = $"预览失败：{ex.Message}";
        }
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
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4, 4, 4),
                Background = active
                    ? GetBrush("AccentFillColorDefaultBrush", Colors.SteelBlue)
                    : GetBrush("CardBackgroundFillColorDefaultBrush", Colors.Transparent),
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock
            {
                Text = tab.Title,
                MaxWidth = 200,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = active
                    ? GetBrush("TextOnAccentFillColorPrimaryBrush", Colors.White)
                    : GetBrush("TextFillColorPrimaryBrush", Colors.White),
            });

            var close = new Button
            {
                Content = "✕",
                FontSize = 10,
                Padding = new Thickness(6, 0, 6, 0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            close.Click += (_, _) => CloseTab(index);
            row.Children.Add(close);

            chip.Child = row;
            chip.PointerPressed += (_, _) => ActivateTab(index);
            TabStrip.Children.Add(chip);
        }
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

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Tree.SelectedNode is not { } node || !_nodes.TryGetValue(node, out var info) || _browser is null)
        {
            BuildTree();
            return;
        }

        node.Children.Clear();
        node.HasUnrealizedChildren = info.IsDirectory;
        if (info.IsDirectory)
        {
            node.IsExpanded = true;
            _ = LoadChildrenAsync(node, info.Path);
        }
    }

    private async void OnMkdirClick(object sender, RoutedEventArgs e)
    {
        var directory = CurrentDirectory();
        if (_browser is null || directory is null)
        {
            return;
        }

        var name = await PromptAsync("新建文件夹", "文件夹名称", "新建文件夹");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            await _browser.CreateDirectoryAsync(SftpBrowser.Join(directory, name.Trim()));
            RefreshCurrent();
        }
        catch (Exception ex)
        {
            await MessageAsync("新建失败", ex.Message);
        }
    }

    private async void OnRenameClick(object sender, RoutedEventArgs e)
    {
        var info = SelectedInfo;
        if (_browser is null || info is null)
        {
            return;
        }

        var name = await PromptAsync("重命名", "新名称", info.Name);
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == info.Name)
        {
            return;
        }

        try
        {
            await _browser.RenameAsync(info.Path, SftpBrowser.Join(SftpBrowser.ParentOf(info.Path), name.Trim()));
            _nodes.Clear();
            BuildTree();
        }
        catch (Exception ex)
        {
            await MessageAsync("重命名失败", ex.Message);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var info = SelectedInfo;
        if (_browser is null || info is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "删除",
            Content = $"确定删除「{info.Name}」？" + (info.IsDirectory ? "\n目录必须为空。" : string.Empty),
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
            await _browser.DeleteAsync(info.Path, info.IsDirectory);
            _nodes.Clear();
            BuildTree();
        }
        catch (Exception ex)
        {
            await MessageAsync("删除失败", ex.Message);
        }
    }

    private async void OnPropsClick(object sender, RoutedEventArgs e)
    {
        var info = SelectedInfo;
        if (_browser is null || info is null)
        {
            return;
        }

        try
        {
            var entry = await _browser.GetAttributesAsync(info.Path);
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
        var info = SelectedInfo;
        if (_browser is null || info is null || info.IsDirectory)
        {
            await MessageAsync("下载", "请选择一个文件（目录下载暂不支持）");
            return;
        }

        var directory = AppState.Instance.Preferences.DownloadDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Core.Storage.AppPaths.DefaultDownloadDirectory;
        }

        Directory.CreateDirectory(directory);
        var target = UniquePath(System.IO.Path.Combine(directory, info.Name));

        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Width = 320 };
        var label = new TextBlock { Text = "准备下载…" };
        var dialog = new ContentDialog
        {
            Title = $"下载 {info.Name}",
            Content = new StackPanel { Spacing = 8, Children = { bar, label } },
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };

        var cts = new CancellationTokenSource();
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

            await _browser.DownloadAsync(info.Path, target, progress, cts.Token);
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
            cts.Dispose();
        }
    }

    private void OnTerminalClick(object sender, RoutedEventArgs e)
    {
        var info = SelectedInfo;
        var directory = info is null
            ? "/"
            : info.IsDirectory
                ? info.Path
                : SftpBrowser.ParentOf(info.Path);

        NavigationService.Instance.OpenTerminal(_serverId, directory);
        NavigationService.Instance.GoToPage("terminal");
    }

    private string? CurrentDirectory()
    {
        var info = SelectedInfo;
        return info is null ? "/" : info.IsDirectory ? info.Path : SftpBrowser.ParentOf(info.Path);
    }

    private void RefreshCurrent()
    {
        if (Tree.SelectedNode is { } node &&
            _nodes.TryGetValue(node, out var info) &&
            info.IsDirectory &&
            _browser is not null)
        {
            node.Children.Clear();
            node.HasUnrealizedChildren = true;
            if (node.IsExpanded)
            {
                _ = LoadChildrenAsync(node, info.Path);
            }
            else
            {
                node.IsExpanded = true;
            }
        }
        else
        {
            BuildTree();
        }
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

    private bool IsDarkTheme() =>
        ActualTheme == ElementTheme.Dark;

    private static bool IsImage(string extension) =>
        extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico";

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = System.IO.Path.GetDirectoryName(path) ?? ".";
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var extension = System.IO.Path.GetExtension(path);
        for (var i = 1; i < 1000; i++)
        {
            var candidate = System.IO.Path.Combine(directory, $"{name} ({i}){extension}");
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
