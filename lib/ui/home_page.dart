import 'dart:async';
import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:path_provider/path_provider.dart';
import 'package:url_launcher/url_launcher.dart';

import '../models/server_config.dart';
import '../models/tunnel_config.dart';
import '../services/app_state.dart';
import '../services/file_browser_controller.dart';
import '../services/log_bus.dart';
import '../services/secure_store.dart';
import '../services/ssh_session.dart';
import '../services/terminal_manager.dart';
import '../services/tunnel_runtime.dart';
import '../services/update_service.dart';
import '../services/web_scroll_settings.dart';
import '../services/web_desktop_mode.dart';
import '../services/web_session_manager.dart';
import '../services/window_metrics.dart';
import 'import_ssh_page.dart';
import 'remote_file_tabs_page.dart';
import 'server_edit_page.dart';
import 'terminal_tabs_page.dart';
import 'tunnel_edit_page.dart';
import 'web_tabs_page.dart';

class HomePage extends StatefulWidget {
  const HomePage({super.key});

  @override
  State<HomePage> createState() => _HomePageState();
}

class _HomePageState extends State<HomePage>
    with SingleTickerProviderStateMixin {
  late final TabController _tabController;

  @override
  void initState() {
    super.initState();
    _tabController = TabController(length: 6, vsync: this);
    // IndexedStack 不会像 TabBarView 那样自动监听 controller，
    // 必须手动监听并在 index 变化时重建，否则点击 Tab 内容不切换
    _tabController.addListener(_onTabIndexChanged);
    // 监听网页会话管理器的"请求切到网页 Tab"（如从隧道点"打开"）
    WebSessionManager.instance.addListener(_onWebSessionsChanged);
    // 监听终端管理器的"请求切到终端 Tab"（如从文件管理器打开终端）
    TerminalManager.instance.addListener(_onTerminalSessionsChanged);
    // 监听文件浏览器的"请求切到文件 Tab"（如服务器卡片点"文件"）
    FileBrowserController.instance.addListener(_onFileBrowserChanged);
    _skippedVersionLoad =
        SecureStore.instance.loadSkippedVersion().then((v) {
      _skippedVersion = v;
    }).catchError((_) {});
    // 启动后静默检查一次更新（对应 PC 版启动检查 + 徽标，不打扰用户）
    WidgetsBinding.instance.addPostFrameCallback((_) => _silentCheckUpdate());
  }

  UpdateInfo? _availableUpdate;
  String? _skippedVersion;
  Future<void>? _skippedVersionLoad;

  /// 启动静默检查更新：发现新版本且未被忽略时，在设置菜单上显示角标。
  Future<void> _silentCheckUpdate() async {
    try {
      final info = await UpdateService.check();
      if (!mounted || info.status != UpdateStatus.available) return;
      try {
        await _skippedVersionLoad;
      } catch (_) {}
      if (!mounted || _skippedVersion == info.latestVersion) return;
      setState(() => _availableUpdate = info);
    } catch (_) {
      // 启动检查失败不影响使用
    }
  }

  /// 终端 Tab 在 TabBar 中的位置（"服务器/隧道/网页/终端/文件/日志"）
  static const int _terminalTabIndex = 3;
  int _lastTabIndex = 0;

  /// "检查更新"是否正在进行：菜单项据此把图标换成转圈圈
  final ValueNotifier<bool> _checkingUpdate = ValueNotifier(false);

  void _onTabIndexChanged() {
    if (!mounted) return;
    // 焦点归属：进入终端页 → 把键盘焦点交给终端；离开 → 主动放弃，
    // 避免在别的页面继续吃键盘输入（用户明确要求的行为）。
    final idx = _tabController.index;
    if (idx != _lastTabIndex) {
      final leaving = _lastTabIndex == _terminalTabIndex;
      final entering = idx == _terminalTabIndex;
      final session = TerminalManager.instance.active;
      if (entering) {
        WidgetsBinding.instance.addPostFrameCallback((_) {
          TerminalManager.instance.active?.focusTerminal();
        });
      } else if (leaving) {
        session?.blurTerminal();
        // 把 Flutter 侧焦点收回来（同时会让 WebView2 失去 Win32 焦点）
        FocusManager.instance.primaryFocus?.unfocus();
      }
      _lastTabIndex = idx;
    }
    setState(() {});
  }

  void _onWebSessionsChanged() {
    final idx = WebSessionManager.instance.takeRequestTab();
    if (idx != null && idx != _tabController.index && mounted) {
      _tabController.animateTo(idx);
    }
  }

  void _onTerminalSessionsChanged() {
    final idx = TerminalManager.instance.takeRequestTab();
    if (idx != null && idx != _tabController.index && mounted) {
      _tabController.animateTo(idx);
    }
  }

  void _onFileBrowserChanged() {
    final idx = FileBrowserController.instance.takeRequestTab();
    if (idx != null && idx != _tabController.index && mounted) {
      _tabController.animateTo(idx);
    }
  }

  /// 滚轮倍率设置（Windows）：**网页与终端各自独立**，1 = 标准手感。
  ///
  /// 两个倍率都走插件的每视图通道热更新，因此已打开的网页标签与终端立即生效，
  /// 无需重开标签。
  Future<void> _adjustWebScroll(BuildContext context) async {
    final settings = WebScrollSettings.instance;
    var web = settings.webMultiplier;
    var terminal = settings.terminalMultiplier;
    final saved = await showDialog<bool>(
      context: context,
      builder: (ctx) => StatefulBuilder(
        builder: (ctx, setState) => AlertDialog(
          title: const Text('滚轮倍率'),
          content: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                '1 = 标准（一格一下）；越大越快，最大 '
                '${WebScrollSettings.kMaxMultiplier} 倍。\n'
                '网页与终端分开配置，两者互不影响。',
                style: Theme.of(ctx).textTheme.bodySmall,
              ),
              const SizedBox(height: 8),
              Text('网页：$web 倍', style: Theme.of(ctx).textTheme.labelLarge),
              Slider(
                value: web.toDouble(),
                min: WebScrollSettings.kMinMultiplier.toDouble(),
                max: WebScrollSettings.kMaxMultiplier.toDouble(),
                divisions: WebScrollSettings.kMaxMultiplier -
                    WebScrollSettings.kMinMultiplier,
                label: '$web',
                onChanged: (v) => setState(() => web = v.round()),
              ),
              Text('终端：$terminal 倍', style: Theme.of(ctx).textTheme.labelLarge),
              Slider(
                value: terminal.toDouble(),
                min: WebScrollSettings.kMinMultiplier.toDouble(),
                max: WebScrollSettings.kMaxMultiplier.toDouble(),
                divisions: WebScrollSettings.kMaxMultiplier -
                    WebScrollSettings.kMinMultiplier,
                label: '$terminal',
                onChanged: (v) => setState(() => terminal = v.round()),
              ),
            ],
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(ctx, false),
              child: const Text('取消'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(ctx, true),
              child: const Text('应用'),
            ),
          ],
        ),
      ),
    );
    if (saved != true) return;
    await settings.setWebMultiplier(web);
    await settings.setTerminalMultiplier(terminal);
    // 对已打开的视图立即生效（每视图通道）
    await WebSessionManager.instance.applyScrollMultiplier(web);
    await TerminalManager.instance.applyScrollMultiplier(terminal);
    if (!context.mounted) return;
    ScaffoldMessenger.of(context)
      ..hideCurrentSnackBar()
      ..showSnackBar(
        SnackBar(
          content: Text('已生效：网页 $web 倍 / 终端 $terminal 倍'),
          duration: const Duration(seconds: 2),
        ),
      );
  }

  // ---------------------------------------------------------------------
  // 检查更新（GitHub Releases）
  // ---------------------------------------------------------------------

  /// 检查更新。[menuContext] 传入菜单项 context 时，检查完会先关掉菜单。
  Future<void> _checkUpdate({BuildContext? menuContext}) async {
    if (_checkingUpdate.value) return;
    _checkingUpdate.value = true;
    UpdateInfo info;
    try {
      info = await UpdateService.check();
    } finally {
      _checkingUpdate.value = false;
    }
    if (!mounted) return;

    // 关掉仍在显示的菜单；若用户已把菜单点掉，则不要误关页面路由
    if (menuContext != null && menuContext.mounted) {
      final route = ModalRoute.of(menuContext);
      if (route != null && route.isActive && route.isCurrent) {
        Navigator.of(menuContext).pop();
      }
    }
    if (!mounted) return;
    await _showUpdateResult(info);
  }

  Future<void> _showUpdateResult(UpdateInfo info) async {
    switch (info.status) {
      case UpdateStatus.failed:
        await showDialog<void>(
          context: context,
          builder: (ctx) => AlertDialog(
            title: const Text('检查更新失败'),
            content: Text('${info.error ?? '未知错误'}\n\n请检查网络后重试。'),
            actions: [
              TextButton(
                onPressed: () => Navigator.pop(ctx),
                child: const Text('关闭'),
              ),
              FilledButton(
                onPressed: () {
                  Navigator.pop(ctx);
                  _checkUpdate();
                },
                child: const Text('重试'),
              ),
            ],
          ),
        );
        return;

      case UpdateStatus.upToDate:
        await showDialog<void>(
          context: context,
          builder: (ctx) => AlertDialog(
            title: const Text('已是最新版本'),
            content: Text(
              '当前版本 v${info.currentVersion}'
              '${info.error != null ? '\n\n（${info.error}）' : ''}',
            ),
            actions: [
              FilledButton(
                onPressed: () => Navigator.pop(ctx),
                child: const Text('知道了'),
              ),
            ],
          ),
        );
        return;

      case UpdateStatus.available:
        final bytes = info.downloadBytes ?? info.apkBytes;
        final size = bytes != null
            ? '${(bytes / 1048576).toStringAsFixed(1)} MB'
            : null;
        // Android：下载 APK 并拉起安装器；Windows：下载绿色包并自更新
        final canAutoUpdate = info.downloadUrl != null;
        final actionLabel = !canAutoUpdate
            ? '打开发布页'
            : (Platform.isAndroid ? '下载并安装' : '下载并更新');
        final skipped = _skippedVersion == info.latestVersion;
        if (!mounted) return;
        await showDialog<void>(
          context: context,
          builder: (ctx) => AlertDialog(
            title: Text(skipped
                ? '已忽略版本 v${info.latestVersion}'
                : '发现新版本 v${info.latestVersion}'),
            content: SizedBox(
              width: 420,
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    '当前版本 v${info.currentVersion}'
                    '${size != null ? '　安装包 $size' : ''}',
                    style: Theme.of(ctx).textTheme.bodySmall,
                  ),
                  if ((info.notes ?? '').isNotEmpty) ...[
                    const SizedBox(height: 12),
                    const Text('更新说明',
                        style: TextStyle(fontWeight: FontWeight.w600)),
                    const SizedBox(height: 6),
                    Flexible(
                      child: SingleChildScrollView(child: Text(info.notes!)),
                    ),
                  ],
                ],
              ),
            ),
            actions: [
              if (!skipped)
                TextButton(
                  onPressed: () {
                    setState(() {
                      _skippedVersion = info.latestVersion;
                      _availableUpdate = null;
                    });
                    unawaited(SecureStore.instance
                        .saveSkippedVersion(info.latestVersion)
                        .catchError((_) {}));
                    if (ctx.mounted) Navigator.pop(ctx);
                  },
                  child: const Text('忽略此版本'),
                ),
              if (skipped && info.releaseUrl != null)
                TextButton(
                  onPressed: () {
                    launchUrl(Uri.parse(info.releaseUrl!),
                        mode: LaunchMode.externalApplication);
                  },
                  child: const Text('打开发布页'),
                ),
              TextButton(
                onPressed: () => Navigator.pop(ctx),
                child: const Text('稍后'),
              ),
              if (!skipped)
                FilledButton(
                  onPressed: () {
                    Navigator.pop(ctx);
                    if (canAutoUpdate) {
                      _downloadAndApply(info);
                    } else {
                      final url = info.releaseUrl;
                      if (url != null) {
                        launchUrl(Uri.parse(url),
                            mode: LaunchMode.externalApplication);
                      }
                    }
                  },
                  child: Text(actionLabel),
                ),
            ],
          ),
        );
        return;
    }
  }

  /// 下载更新包并应用：Android 拉起系统安装器；Windows 解包后由助手脚本覆盖并重启。
  /// 带进度条与取消。
  Future<void> _downloadAndApply(UpdateInfo info) async {
    var cancelled = false;
    final progress = ValueNotifier<double?>(null);
    try {
      // 进度对话框（不可点外部关闭；下载完成/失败/取消时由代码关闭）
      unawaited(showDialog<void>(
        context: context,
        barrierDismissible: false,
        builder: (ctx) => AlertDialog(
          title: const Text('正在下载更新'),
          content: ValueListenableBuilder<double?>(
            valueListenable: progress,
            builder: (c, p, _) => Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                LinearProgressIndicator(value: p),
                const SizedBox(height: 10),
                Text(p == null
                    ? '正在连接 GitHub…'
                    : '已完成 ${(p * 100).toStringAsFixed(0)}%'),
              ],
            ),
          ),
          actions: [
            TextButton(
              onPressed: () {
                cancelled = true;
                Navigator.pop(ctx);
              },
              child: const Text('取消'),
            ),
          ],
        ),
      ));

      final String path;
      try {
        path = await UpdateService.downloadUpdate(
          info,
          onProgress: (received, total) => progress.value =
              (total != null && total > 0) ? received / total : null,
          isCancelled: () => cancelled,
        );
      } catch (e) {
        if (mounted && Navigator.of(context, rootNavigator: true).canPop()) {
          Navigator.of(context, rootNavigator: true).pop();
        }
        if (!mounted || isDownloadCancelled(e)) return;
        await showDialog<void>(
          context: context,
          builder: (ctx) => AlertDialog(
            title: const Text('下载失败'),
            content: Text('$e'),
            actions: [
              TextButton(
                onPressed: () => Navigator.pop(ctx),
                child: const Text('关闭'),
              ),
            ],
          ),
        );
        return;
      }

      // 下载完成 → 关闭进度框 → 按平台应用更新
      if (mounted && Navigator.of(context, rootNavigator: true).canPop()) {
        Navigator.of(context, rootNavigator: true).pop();
      }
      if (!mounted) return;

      if (Platform.isWindows) {
        await _applyWindowsUpdate(path, info);
        return;
      }

      try {
        await UpdateService.installApk(path);
      } catch (e) {
        if (!mounted) return;
        await showDialog<void>(
          context: context,
          builder: (ctx) => AlertDialog(
            title: const Text('无法启动安装'),
            content: Text(
              '$e\n\n'
              '若系统提示未授权，请在「设置 → 应用 → SSHive → 安装未知应用」'
              '里允许后再试；APK 已下载到应用缓存目录。',
            ),
            actions: [
              TextButton(
                onPressed: () => Navigator.pop(ctx),
                child: const Text('知道了'),
              ),
            ],
          ),
        );
      }
    } finally {
      progress.dispose();
    }
  }

  /// Windows：解包新版本 → 用户确认 → 启动助手脚本覆盖安装目录并重启。
  Future<void> _applyWindowsUpdate(String zipPath, UpdateInfo info) async {
    final Directory staged;
    try {
      staged = await UpdateService.stageWindowsUpdate(zipPath, info);
    } catch (e) {
      if (!mounted) return;
      await showDialog<void>(
        context: context,
        builder: (ctx) => AlertDialog(
          title: const Text('更新包解压失败'),
          content: Text('$e\n\n更新包已下载，可稍后重试或到发布页手动下载。'),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(ctx),
              child: const Text('知道了'),
            ),
          ],
        ),
      );
      return;
    }

    if (!mounted) return;
    final go = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text('更新已就绪：v${info.latestVersion}'),
        content: const Text(
          '现在重启应用即可完成更新。\n\n'
          '助手会在应用退出后覆盖安装目录并重新启动，'
          '网页登录状态（WebView2 数据）会保留。',
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(ctx, false),
            child: const Text('稍后'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(ctx, true),
            child: const Text('立即重启并更新'),
          ),
        ],
      ),
    );
    if (go != true) {
      LogBus.instance.info('Update', '用户选择稍后更新，暂存目录：${staged.path}');
      return;
    }
    // 内部会启动助手脚本并 exit(0)
    await UpdateService.applyWindowsUpdate(staged, info);
  }

  /// 网页渲染宽度设置（Android 桌面模式）：滑杆自由调节视口宽度，
  /// 保存后新打开/重开的网页标签按新宽度渲染。
  Future<void> _adjustWebViewportWidth(BuildContext context) async {
    final mode = WebDesktopMode.instance;
    var width = mode.viewportWidth;
    final saved = await showDialog<bool>(
      context: context,
      builder: (ctx) => StatefulBuilder(
        builder: (ctx, setState) => AlertDialog(
          title: const Text('网页渲染宽度'),
          content: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                '以 ${width}px 宽度渲染网页\n'
                '（越大越接近电脑效果，内容整体越小）',
                style: Theme.of(ctx).textTheme.bodySmall,
              ),
              const SizedBox(height: 8),
              Slider(
                value: width.toDouble(),
                min: WebDesktopMode.kMinViewportWidth.toDouble(),
                max: WebDesktopMode.kMaxViewportWidth.toDouble(),
                label: '$width',
                onChanged: (v) => setState(() => width = v.round()),
              ),
            ],
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(ctx, false),
              child: const Text('取消'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(ctx, true),
              child: const Text('应用'),
            ),
          ],
        ),
      ),
    );
    if (saved == true) {
      await mode.setViewportWidth(width);
      if (!context.mounted) return;
      ScaffoldMessenger.of(context)
        ..hideCurrentSnackBar()
        ..showSnackBar(
          SnackBar(
            content: Text('已保存为 ${mode.viewportWidth}px；新打开或重开的网页标签生效'),
            duration: const Duration(seconds: 2),
          ),
        );
    }
  }

  @override
  void dispose() {
    _tabController.removeListener(_onTabIndexChanged);
    WebSessionManager.instance.removeListener(_onWebSessionsChanged);
    TerminalManager.instance.removeListener(_onTerminalSessionsChanged);
    FileBrowserController.instance.removeListener(_onFileBrowserChanged);
    _tabController.dispose();
    _checkingUpdate.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final app = AppState.instance;
    final scheme = Theme.of(context).colorScheme;
    return Scaffold(
      // Tab 栏吸收进 AppBar 单行（标题行即标签行），压缩顶部空间
      appBar: AppBar(
        toolbarHeight: 48,
        titleSpacing: 0,
        title: TabBar(
          controller: _tabController,
          isScrollable: true,
          dividerColor: Colors.transparent,
          labelPadding: const EdgeInsets.symmetric(horizontal: 12),
          labelStyle: const TextStyle(fontSize: 13.5, fontWeight: FontWeight.w600),
          unselectedLabelStyle:
              TextStyle(fontSize: 13.5, color: scheme.onSurfaceVariant),
          indicatorSize: TabBarIndicatorSize.label,
          indicatorWeight: 2,
          tabs: const [
            Tab(text: '服务器'),
            Tab(text: '隧道'),
            Tab(text: '网页'),
            Tab(text: '终端'),
            Tab(text: '文件'),
            Tab(text: '日志'),
          ],
        ),
        actions: [
          IconButton(
            tooltip: '从 ssh 命令导入配置',
            icon: const Icon(Icons.terminal),
            onPressed: () => Navigator.of(context).push(
              MaterialPageRoute(builder: (_) => const ImportSshPage()),
            ),
          ),
          PopupMenuButton<String>(
            tooltip: '设置',
            icon: Badge(
              isLabelVisible: _availableUpdate != null,
              smallSize: 8,
              child: const Icon(Icons.more_vert),
            ),
            onSelected: (value) async {
              if (value == 'keepalive') {
                await app.setBackgroundKeepAlive(!app.backgroundKeepAlive);
              } else if (value == 'clear_log') {
                LogBus.instance.clear();
              } else if (value == 'web_scroll') {
                await _adjustWebScroll(context);
              } else if (value == 'web_desktop') {
                final on = !WebDesktopMode.instance.enabled;
                await WebDesktopMode.instance.setEnabled(on);
                if (context.mounted) {
                  ScaffoldMessenger.of(context)
                    ..hideCurrentSnackBar()
                    ..showSnackBar(SnackBar(
                      content: Text(on
                          ? '桌面版网页已开启（新打开/重开的标签生效）'
                          : '桌面版网页已关闭（新打开/重开的标签生效）'),
                      duration: const Duration(seconds: 2),
                    ));
                }
              } else if (value == 'web_desktop_width') {
                await _adjustWebViewportWidth(context);
              }
            },
            itemBuilder: (context) => [
              // 前台保活仅 Android 支持
              if (Platform.isAndroid)
                CheckedPopupMenuItem(
                  value: 'keepalive',
                  checked: app.backgroundKeepAlive,
                  child: const Text('后台保活（前台服务）'),
                ),
              // 桌面版网页仅 Android 生效
              if (Platform.isAndroid)
                CheckedPopupMenuItem(
                  value: 'web_desktop',
                  checked: WebDesktopMode.instance.enabled,
                  child: const Text('桌面版网页'),
                ),
              if (Platform.isAndroid)
                const PopupMenuItem(
                  value: 'web_desktop_width',
                  child: Text('网页渲染宽度…'),
                ),
              // 滚轮倍率（网页 / 终端各自独立）仅 Windows WebView2 有效
              if (Platform.isWindows)
                const PopupMenuItem(
                  value: 'web_scroll',
                  child: Text('滚轮倍率（网页/终端）…'),
                ),
              if (Platform.isAndroid) const PopupMenuDivider(),
              // 「检查更新」：点击后**不关闭菜单**，菜单项内联显示转圈圈，
              // 检查结束再关掉菜单并弹结果（见 _checkUpdate）
              PopupMenuItem<String>(
                value: null,
                padding: EdgeInsets.zero,
                child: ValueListenableBuilder<bool>(
                  valueListenable: _checkingUpdate,
                  builder: (itemCtx, busy, _) => InkWell(
                    // 内层 InkWell 会在手势竞技场中胜出，从而不触发外层
                    // PopupMenuItem 的关闭逻辑 —— 菜单得以留在屏幕上显示进度。
                    // 万一外层仍然胜出（菜单关闭），检查照常进行、结果照样弹窗。
                    onTap: busy ? null : () => _checkUpdate(menuContext: itemCtx),
                    child: Padding(
                      padding: const EdgeInsets.symmetric(
                          horizontal: 16, vertical: 12),
                      child: Row(
                        children: [
                          SizedBox(
                            width: 18,
                            height: 18,
                            child: busy
                                ? const CircularProgressIndicator(strokeWidth: 2)
                                : const Icon(Icons.system_update_alt, size: 18),
                          ),
                          const SizedBox(width: 12),
                          Text(busy ? '正在检查更新…' : '检查更新'),
                        ],
                      ),
                    ),
                  ),
                ),
              ),
              const PopupMenuDivider(),
              const PopupMenuItem(
                value: 'clear_log',
                child: Text('清空日志'),
              ),
            ],
          ),
        ],
      ),
      // IndexedStack 保活：所有 Tab（含其中的 WebView/终端页面）常驻内存，
      // 切换不销毁，只有退出应用或用户手动销毁才结束页面
      //
      // LayoutBuilder 只做一件事：可用空间被压得过小（小窗/分屏/OEM 上报异常
      // Insets）时打一条 WARN，把窗口数值一并写进日志，便于定位
      // "页面组件消失、只剩 FAB"这类问题。
      body: LayoutBuilder(
        builder: (context, constraints) {
          WindowMetrics.logDegenerate(
            constraints: constraints,
            mq: MediaQuery.of(context),
          );
          return IndexedStack(
            index: _tabController.index,
            children: const [
              _ServersTab(),
              _TunnelsTab(),
              WebTabsTab(),
              TerminalTabsTab(),
              RemoteFileTabsTab(),
              _LogsTab(),
            ],
          );
        },
      ),
      floatingActionButton: AnimatedBuilder(
        // 同时监听 tab 切换、网页会话和终端会话（有会话时隐藏 FAB 避免遮挡）
        animation: Listenable.merge([
          _tabController,
          WebSessionManager.instance,
          TerminalManager.instance,
        ]),
        builder: (context, _) {
          final index = _tabController.index;
          if (index == 0) {
            return FloatingActionButton.extended(
              onPressed: () => Navigator.of(context).push(
                MaterialPageRoute(builder: (_) => const ServerEditPage()),
              ),
              icon: const Icon(Icons.add),
              label: const Text('添加服务器'),
            );
          }
          if (index == 1) {
            return FloatingActionButton.extended(
              onPressed: () => Navigator.of(context).push(
                MaterialPageRoute(builder: (_) => const TunnelEditPage()),
              ),
              icon: const Icon(Icons.add),
              label: const Text('添加隧道'),
            );
          }
          if (index == 2) {
            // 有网页时隐藏 FAB（标签栏已有"+"按钮），避免遮挡网页内容
            if (!WebSessionManager.instance.isEmpty) {
              return const SizedBox.shrink();
            }
            return FloatingActionButton.extended(
              onPressed: () => showNewTabDialog(context),
              icon: const Icon(Icons.add),
              label: const Text('新建网页标签'),
            );
          }
          if (index == 3) {
            // 有终端会话时隐藏 FAB（标签栏已有"+"按钮），避免遮挡终端内容
            if (!TerminalManager.instance.isEmpty) {
              return const SizedBox.shrink();
            }
            return FloatingActionButton.extended(
              onPressed: () => showNewTerminalDialog(context),
              icon: const Icon(Icons.terminal),
              label: const Text('新建终端'),
            );
          }
          if (index == 4) {
            // 文件页自带操作按钮，不需要 FAB
            return const SizedBox.shrink();
          }
          return FloatingActionButton.small(
            onPressed: () => LogBus.instance.clear(),
            tooltip: '清空日志',
            child: const Icon(Icons.delete_sweep),
          );
        },
      ),
    );
  }
}

// ---------------------------------------------------------------------------
// 服务器 Tab
// ---------------------------------------------------------------------------

class _ServersTab extends StatelessWidget {
  const _ServersTab();

  @override
  Widget build(BuildContext context) {
    final app = AppState.instance;
    return ListenableBuilder(
      listenable: app,
      builder: (context, _) {
        if (app.servers.isEmpty) {
          return _EmptyHint(
            icon: Icons.dns_outlined,
            text: '还没有服务器配置',
            actions: [
              FilledButton.tonalIcon(
                onPressed: () => Navigator.of(context).push(
                  MaterialPageRoute(builder: (_) => const ImportSshPage()),
                ),
                icon: const Icon(Icons.terminal),
                label: const Text('从 ssh 命令导入'),
              ),
              const SizedBox(height: 8),
              OutlinedButton.icon(
                onPressed: () => Navigator.of(context).push(
                  MaterialPageRoute(builder: (_) => const ServerEditPage()),
                ),
                icon: const Icon(Icons.add),
                label: const Text('手动添加服务器'),
              ),
            ],
          );
        }
        return ListView.builder(
          padding: const EdgeInsets.all(12),
          itemCount: app.servers.length,
          itemBuilder: (context, i) => _ServerCard(server: app.servers[i]),
        );
      },
    );
  }
}

class _ServerCard extends StatelessWidget {
  const _ServerCard({required this.server});

  final ServerConfig server;

  @override
  Widget build(BuildContext context) {
    final app = AppState.instance;
    final session = app.sessionOf(server.id);
    final status = session?.status ?? SshStatus.disconnected;

    final (Color color, String label) = switch (status) {
      SshStatus.connected => (Colors.green, '已连接'),
      SshStatus.connecting => (Colors.orange, '连接中…'),
      SshStatus.error => (Colors.red, '连接失败'),
      SshStatus.disconnected => (Colors.grey, '未连接'),
    };

    return Card(
      margin: const EdgeInsets.only(bottom: 8),
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 12, 8, 8),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                _StatusDot(status: status, color: color),
                const SizedBox(width: 12),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        server.name.isEmpty ? server.host : server.name,
                        style: Theme.of(context).textTheme.titleMedium,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                      ),
                      Text(
                        '${server.username}@${server.host}:${server.port}'
                        '${server.useKey ? ' · 密钥' : ' · 密码'}'
                        '${server.socksPort > 0 ? ' · SOCKS5:${server.socksPort}' : ''}',
                        style: Theme.of(context).textTheme.bodySmall,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                      ),
                    ],
                  ),
                ),
                PopupMenuButton<String>(
                  onSelected: (v) async {
                    if (v == 'edit') {
                      await Navigator.of(context).push(MaterialPageRoute(
                        builder: (_) => ServerEditPage(server: server),
                      ));
                    } else if (v == 'delete') {
                      final ok = await showDialog<bool>(
                        context: context,
                        builder: (ctx) => AlertDialog(
                          title: const Text('删除服务器'),
                          content: Text('确定删除"${server.name}"？\n相关隧道也会一并删除。'),
                          actions: [
                            TextButton(
                              onPressed: () => Navigator.pop(ctx, false),
                              child: const Text('取消'),
                            ),
                            FilledButton(
                              onPressed: () => Navigator.pop(ctx, true),
                              child: const Text('删除'),
                            ),
                          ],
                        ),
                      );
                      if (ok == true) await app.deleteServer(server.id);
                    }
                  },
                  itemBuilder: (context) => const [
                    PopupMenuItem(value: 'edit', child: Text('编辑')),
                    PopupMenuItem(value: 'delete', child: Text('删除')),
                  ],
                ),
              ],
            ),
            if ((status == SshStatus.error || status == SshStatus.connected) &&
                session != null)
              Padding(
                padding: const EdgeInsets.only(top: 4, right: 8),
                child: Text(
                  status == SshStatus.error
                      ? '${session.error}'
                      : '主机指纹 ${session.hostFingerprint}',
                  style: Theme.of(context).textTheme.bodySmall?.copyWith(
                        color: status == SshStatus.error
                            ? Theme.of(context).colorScheme.error
                            : null,
                      ),
                  maxLines: 2,
                  overflow: TextOverflow.ellipsis,
                ),
              ),
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Row(
                children: [
                  Text(label,
                      style: Theme.of(context)
                          .textTheme
                          .labelMedium
                          ?.copyWith(color: color)),
                  const Spacer(),
                  if (status != SshStatus.disconnected) ...[
                    TextButton.icon(
                      // 切到"文件"Tab 并选中该服务器（无论是否已连接，
                      // 文件页内会提示连接状态）
                      onPressed: () =>
                          FileBrowserController.instance.requestOpen(server.id),
                      icon: const Icon(Icons.folder_outlined, size: 18),
                      label: const Text('文件'),
                    ),
                    const SizedBox(width: 4),
                  ],
                  FilledButton.tonal(
                    onPressed: () => status == SshStatus.connected ||
                            status == SshStatus.connecting
                        ? app.disconnectServer(server.id)
                        : app.connectServer(server.id),
                    child: Text(status == SshStatus.connected ||
                            status == SshStatus.connecting
                        ? '断开'
                        : '连接'),
                  ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}

class _StatusDot extends StatelessWidget {
  const _StatusDot({required this.status, required this.color});

  final SshStatus status;
  final Color color;

  @override
  Widget build(BuildContext context) {
    if (status == SshStatus.connecting) {
      return const SizedBox(
        width: 14,
        height: 14,
        child: CircularProgressIndicator(strokeWidth: 2),
      );
    }
    return Container(
      width: 12,
      height: 12,
      decoration: BoxDecoration(color: color, shape: BoxShape.circle),
    );
  }
}

// ---------------------------------------------------------------------------
// 隧道 Tab
// ---------------------------------------------------------------------------

class _TunnelsTab extends StatelessWidget {
  const _TunnelsTab();

  @override
  Widget build(BuildContext context) {
    final app = AppState.instance;
    return ListenableBuilder(
      listenable: app,
      builder: (context, _) {
        if (app.tunnels.isEmpty) {
          return const _EmptyHint(
            icon: Icons.hub_outlined,
            text: '还没有隧道配置\n点击右下角"添加隧道"开始',
          );
        }
        return ListView.builder(
          padding: const EdgeInsets.all(12),
          itemCount: app.tunnels.length,
          itemBuilder: (context, i) =>
              _TunnelCard(tunnel: app.tunnels[i]),
        );
      },
    );
  }
}

class _TunnelCard extends StatelessWidget {
  const _TunnelCard({required this.tunnel});

  final TunnelConfig tunnel;

  @override
  Widget build(BuildContext context) {
    final app = AppState.instance;
    final runtime = app.runtimeOf(tunnel.id);
    final status = runtime?.status ?? TunnelStatus.stopped;
    final server = app.servers
        .where((s) => s.id == tunnel.serverId)
        .firstOrNull;
    final running = runtime?.isRunning ?? false;

    final (Color color, String label) = switch (status) {
      TunnelStatus.running => (Colors.green, '运行中'),
      TunnelStatus.starting => (Colors.orange, '启动中…'),
      TunnelStatus.error => (Colors.red, '错误'),
      TunnelStatus.stopped => (Colors.grey, '已停止'),
    };

    return Card(
      margin: const EdgeInsets.only(bottom: 8),
      child: Padding(
        padding: const EdgeInsets.fromLTRB(8, 4, 12, 8),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Switch(
                  value: running,
                  onChanged: (on) => on
                      ? app.startTunnel(tunnel.id)
                      : app.stopTunnel(tunnel.id),
                ),
                const SizedBox(width: 4),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        tunnel.name.isEmpty ? tunnel.summary : tunnel.name,
                        style: Theme.of(context).textTheme.titleSmall,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                      ),
                      Text(
                        tunnel.summary,
                        style: Theme.of(context).textTheme.bodySmall,
                      ),
                      Text(
                        server != null
                            ? '服务器: ${server.name.isEmpty ? server.host : server.name}'
                            : '服务器: 已删除',
                        style: Theme.of(context).textTheme.bodySmall?.copyWith(
                              color: Theme.of(context).colorScheme.outline,
                            ),
                      ),
                    ],
                  ),
                ),
              ],
            ),
            if (status == TunnelStatus.error && runtime?.error != null)
              Padding(
                padding: const EdgeInsets.only(bottom: 4),
                child: Text(
                  '${runtime!.error}',
                  style: Theme.of(context).textTheme.bodySmall?.copyWith(
                        color: Theme.of(context).colorScheme.error,
                      ),
                  maxLines: 2,
                  overflow: TextOverflow.ellipsis,
                ),
              ),
            Row(
              children: [
                Text(label,
                    style: Theme.of(context)
                        .textTheme
                        .labelMedium
                        ?.copyWith(color: color)),
                const Spacer(),
                TextButton(
                  onPressed: running
                      ? () {
                          // 在网页管理界面打开（保活），并切到"网页"Tab
                          WebSessionManager.instance.open(
                            url: Uri.parse(
                                'http://127.0.0.1:${tunnel.localPort}'),
                            title:
                                tunnel.name.isEmpty ? tunnel.summary : tunnel.name,
                            tunnelId: tunnel.id,
                          );
                          WebSessionManager.instance.requestTab(2);
                        }
                      : null,
                  child: const Text('打开'),
                ),
                PopupMenuButton<String>(
                  onSelected: (v) async {
                    if (v == 'edit') {
                      await Navigator.of(context).push(MaterialPageRoute(
                        builder: (_) => TunnelEditPage(tunnel: tunnel),
                      ));
                    } else if (v == 'delete') {
                      final ok = await showDialog<bool>(
                        context: context,
                        builder: (ctx) => AlertDialog(
                          title: const Text('删除隧道'),
                          content: Text('确定删除"${tunnel.name}"？'),
                          actions: [
                            TextButton(
                              onPressed: () => Navigator.pop(ctx, false),
                              child: const Text('取消'),
                            ),
                            FilledButton(
                              onPressed: () => Navigator.pop(ctx, true),
                              child: const Text('删除'),
                            ),
                          ],
                        ),
                      );
                      if (ok == true) await app.deleteTunnel(tunnel.id);
                    }
                  },
                  itemBuilder: (context) => const [
                    PopupMenuItem(value: 'edit', child: Text('编辑')),
                    PopupMenuItem(value: 'delete', child: Text('删除')),
                  ],
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}

// ---------------------------------------------------------------------------
// 日志 Tab
// ---------------------------------------------------------------------------

class _LogsTab extends StatefulWidget {
  const _LogsTab();

  @override
  State<_LogsTab> createState() => _LogsTabState();
}

class _LogsTabState extends State<_LogsTab> {
  LogLevel _minLevel = LogLevel.debug;
  String? _tag;
  bool _follow = true;

  Future<void> _copyFiltered() async {
    final text = LogBus.instance.exportText(minLevel: _minLevel, tag: _tag);
    await Clipboard.setData(ClipboardData(text: text));
    if (!mounted) return;
    ScaffoldMessenger.of(context)
      ..hideCurrentSnackBar()
      ..showSnackBar(SnackBar(
        content: Text('已复制 ${text.length} 字符日志（含环境头）'),
        duration: const Duration(seconds: 2),
      ));
  }

  Future<void> _saveToFile() async {
    final text = LogBus.instance.exportText(minLevel: _minLevel, tag: _tag);
    try {
      final dir = await getApplicationSupportDirectory();
      final ts = DateTime.now()
          .toIso8601String()
          .replaceAll(':', '')
          .replaceAll('.', '')
          .substring(0, 15);
      final file = File('${dir.path}${Platform.pathSeparator}sshive-log-$ts.txt');
      await file.writeAsString(text);
      if (!mounted) return;
      ScaffoldMessenger.of(context)
        ..hideCurrentSnackBar()
        ..showSnackBar(SnackBar(
          content: Text('已保存: ${file.path}'),
          duration: const Duration(seconds: 4),
        ));
    } catch (e) {
      if (!mounted) return;
      ScaffoldMessenger.of(context)
        ..hideCurrentSnackBar()
        ..showSnackBar(SnackBar(content: Text('保存失败: $e')));
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return ListenableBuilder(
      listenable: LogBus.instance,
      builder: (context, _) {
        final bus = LogBus.instance;
        final all = bus.entries;
        final tags = bus.tags;
        final entries = all
            .where((e) =>
                e.level.index >= _minLevel.index &&
                (_tag == null || e.tag == _tag))
            .toList();
        final sb = StringBuffer();
        for (final e in entries) {
          sb.writeln(e.format());
        }
        return Column(
          children: [
            // 过滤 / 诊断 / 导出工具条
            Container(
              color: theme.colorScheme.surfaceContainerHighest,
              padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
              child: Wrap(
                spacing: 8,
                runSpacing: 4,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  SizedBox(
                    width: 116,
                    child: DropdownButton<LogLevel>(
                      value: _minLevel,
                      isDense: true,
                      underline: const SizedBox.shrink(),
                      style: theme.textTheme.bodySmall,
                      items: const [
                        DropdownMenuItem(
                            value: LogLevel.trace, child: Text('全部级别')),
                        DropdownMenuItem(
                            value: LogLevel.debug, child: Text('DEBUG+')),
                        DropdownMenuItem(
                            value: LogLevel.info, child: Text('INFO+')),
                        DropdownMenuItem(
                            value: LogLevel.warn, child: Text('WARN+')),
                        DropdownMenuItem(
                            value: LogLevel.error, child: Text('仅 ERROR')),
                      ],
                      onChanged: (v) =>
                          setState(() => _minLevel = v ?? LogLevel.debug),
                    ),
                  ),
                  SizedBox(
                    width: 132,
                    child: DropdownButton<String?>(
                      value: _tag,
                      isDense: true,
                      underline: const SizedBox.shrink(),
                      style: theme.textTheme.bodySmall,
                      items: [
                        const DropdownMenuItem<String?>(
                            value: null, child: Text('全部标签')),
                        for (final t in tags)
                          DropdownMenuItem<String?>(
                              value: t, child: Text(t, overflow: TextOverflow.ellipsis)),
                      ],
                      onChanged: (v) => setState(() => _tag = v),
                    ),
                  ),
                  FilterChip(
                    label: const Text('诊断模式', style: TextStyle(fontSize: 11)),
                    visualDensity: VisualDensity.compact,
                    selected: bus.verbose,
                    onSelected: (v) => setState(() => bus.setVerbose(v)),
                  ),
                  IconButton(
                    tooltip: '复制当前过滤结果（含环境信息）',
                    visualDensity: VisualDensity.compact,
                    iconSize: 18,
                    icon: const Icon(Icons.copy_all_outlined),
                    onPressed: _copyFiltered,
                  ),
                  IconButton(
                    tooltip: '保存到文件',
                    visualDensity: VisualDensity.compact,
                    iconSize: 18,
                    icon: const Icon(Icons.save_alt_outlined),
                    onPressed: _saveToFile,
                  ),
                  IconButton(
                    tooltip: _follow ? '跟随最新（点击锁定）' : '已锁定（点击跟随）',
                    visualDensity: VisualDensity.compact,
                    iconSize: 18,
                    icon: Icon(_follow
                        ? Icons.vertical_align_bottom
                        : Icons.pause_circle_outline),
                    onPressed: () => setState(() => _follow = !_follow),
                  ),
                  Text(
                    '${entries.length}/${all.length}'
                    '${bus.droppedTrace > 0 ? '  （另有 ${bus.droppedTrace} 条 TRACE 未记录）' : ''}',
                    style: theme.textTheme.labelSmall,
                  ),
                ],
              ),
            ),
            Expanded(
              child: entries.isEmpty
                  ? const _EmptyHint(
                      icon: Icons.article_outlined,
                      text: '当前过滤条件下没有日志',
                    )
                  : SelectionArea(
                      // 自由选择复制：移动端长按/双击弹出选择手柄，
                      // 桌面端鼠标拖选；日志自动追加（随 LogBus 刷新）
                      child: SingleChildScrollView(
                        padding: const EdgeInsets.all(12),
                        child: Text(
                          sb.toString(),
                          style: const TextStyle(
                            fontSize: 12.5,
                            height: 1.5,
                            fontFamily: 'monospace',
                          ),
                        ),
                      ),
                    ),
            ),
          ],
        );
      },
    );
  }
}

class _EmptyHint extends StatelessWidget {
  const _EmptyHint({required this.icon, required this.text, this.actions});

  final IconData icon;
  final String text;
  final List<Widget>? actions;

  @override
  Widget build(BuildContext context) {
    return Center(
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          Icon(icon, size: 56, color: Theme.of(context).colorScheme.outline),
          const SizedBox(height: 12),
          Text(
            text,
            textAlign: TextAlign.center,
            style: Theme.of(context).textTheme.bodyMedium?.copyWith(
                  color: Theme.of(context).colorScheme.outline,
                ),
          ),
          if (actions != null) ...[
            const SizedBox(height: 16),
            ...actions!,
          ],
        ],
      ),
    );
  }
}
