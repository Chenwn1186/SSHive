import 'dart:async';
import 'dart:io';

import '../models/dsh_url_cache.dart';
import '../models/tunnel_config.dart';
import 'app_state.dart';
import 'log_bus.dart';
import 'secure_store.dart';

/// 服务器上的 deepseek harness（dsh-web）访问地址。
///
/// 地址从服务器 journald 日志中提取（最后一条带 token 的地址），
/// 再尝试映射为经本地隧道访问的地址。
class DshEndpoint {
  DshEndpoint({
    required this.serverId,
    required this.serverName,
    required this.rawUrl,
  });

  final String serverId;
  final String serverName;

  /// 服务器日志中取到的原始地址（自带 token 参数）
  final Uri rawUrl;

  /// 经本地隧道映射后的可用地址（尚无隧道时为 null）
  String? localUrl;

  /// 复用的/新建的隧道本地端口
  int? localPort;

  /// 匹配/新建的隧道 id（用于确认隧道确实在跑）
  String? tunnelId;

  /// dsh-web 本次启动时间（journal 轮转时用于判断缓存 token 是否仍有效）。
  String? serviceStartedAt;

  /// 地址来自本地缓存（journal 里已取不到）。
  bool fromCache = false;

  /// 本地隧道是否已就绪（仅表示地址可拼出来，不代表隧道正在监听，
  /// 真正可用性由 [DshDiscovery.ensureLocalUrl] 保证）
  bool get tunnelReady => localUrl != null;

  /// 服务器上 dsh-web 的监听端口
  int get port => rawUrl.hasPort
      ? rawUrl.port
      : (rawUrl.scheme == 'https' ? 443 : 80);
}

/// 自动发现 dsh-web（DeepSeek Harness Web）最新访问地址。
///
/// 依赖服务器上以 user 服务方式运行的 `dsh-web`（journalctl --user -u dsh-web）。
class DshDiscovery {
  DshDiscovery._();

  /// 从 journald 日志中取最后一条带 token 的 http 地址。
  static const String journalCommand =
      "journalctl --user -u dsh-web --no-pager 2>/dev/null | "
      "grep -oE 'http://[^ ]*token=[A-Za-z0-9_-]+' | tail -1";

  /// dsh-web 是否正在运行。
  ///
  /// journal 里永远留着**上一次**启动的地址，服务停了也照样能 grep 到，
  /// 不检查就会把一个连不上的地址交给调用方。`systemctl --user` 依赖
  /// XDG_RUNTIME_DIR，而 app 发起的是非交互 SSH（没有这个变量，会直接
  /// 报 "Failed to connect to bus"），所以这里按 uid 现补。
  static const String activeCommand =
      'XDG_RUNTIME_DIR=/run/user/\$(id -u) systemctl --user is-active dsh-web';

  /// 只查本次启动之后的日志（ActiveEnterTimestamp 起点）。
  ///
  /// dsh-web 长期不重启时，启动时打印的 token 地址会被 journal 轮转掉；
  /// 按启动时间取范围更稳。
  static const String journalSinceStartCommand =
      'journalctl --user -u dsh-web --no-pager --since '
      '"\$(XDG_RUNTIME_DIR=/run/user/\$(id -u) systemctl --user show dsh-web -p ActiveEnterTimestamp --value)" '
      '2>/dev/null | grep -oE \'http://[^ ]*token=[A-Za-z0-9_-]+\' | tail -1';

  /// dsh-web 本次启动时间（systemd 输出原样字符串）。
  static const String startTimeCommand =
      'XDG_RUNTIME_DIR=/run/user/\$(id -u) systemctl --user show dsh-web -p ActiveEnterTimestamp --value 2>/dev/null';

  /// 在指定服务器上查询 dsh-web 地址；查不到返回 null（不抛异常）。
  static Future<DshEndpoint?> fetch(
    String serverId,
    String serverName,
  ) async {
    final session = AppState.instance.sessionOf(serverId);
    if (session == null || !session.isConnected) return null;
    try {
      final active = (await session.runCommand(activeCommand)).trim();
      if (active != 'active') {
        LogBus.instance.warn(
          'DSH',
          '$serverName: dsh-web 未运行（当前状态「$active」），'
          '日志里的地址是上次启动留下的，不可用',
        );
        return null;
      }
      final startedAt = (await session.runCommand(startTimeCommand)).trim();

      // 先按服务启动时间取（避免全量日志被轮转），取不到再退回全量
      var out = await session.runCommand(journalSinceStartCommand);
      var url = extractUrl(out);
      if (url == null) {
        out = await session.runCommand(journalCommand);
        url = extractUrl(out);
      }
      if (url == null) {
        LogBus.instance.warn(
          'DSH',
          '$serverName: dsh-web 正在运行，但 journal 中找不到带 token 的地址'
          '（启动日志可能已被轮转）。在服务器上重启 dsh-web 后会重新打印一条。',
        );
        return null;
      }
      final ep = DshEndpoint(
        serverId: serverId,
        serverName: serverName,
        rawUrl: url,
      )..serviceStartedAt = startedAt.isEmpty ? null : startedAt;
      matchExistingTunnel(ep);
      LogBus.instance.info(
        'DSH',
        '$serverName: 发现 dsh-web 地址 ${url.host}:${url.port}'
        '${ep.tunnelReady ? '（隧道就绪 127.0.0.1:${ep.localPort}）' : ''}',
      );
      return ep;
    } catch (e) {
      LogBus.instance.warn('DSH', '$serverName: 获取 dsh-web 地址失败: $e');
      return null;
    }
  }

  /// 从命令输出中解析出带 token 的地址（取最后一条，即最新启动的实例）。
  static Uri? extractUrl(String output) {
    final matches =
        RegExp(r'http://\S*token=[A-Za-z0-9_-]+').allMatches(output);
    if (matches.isEmpty) return null;
    return Uri.tryParse(matches.last.group(0)!);
  }

  /// 获取 dsh-web 地址：优先从 journal 读；读不到（启动日志被轮转）时，
  /// 只有在服务启动时间未变的情况下才复用上次缓存（token 不会变）。
  static Future<DshEndpoint?> fetchWithCache(
    String serverId,
    String serverName,
  ) async {
    final endpoint = await fetch(serverId, serverName);
    if (endpoint != null) {
      await _remember(endpoint);
      return endpoint;
    }

    final session = AppState.instance.sessionOf(serverId);
    if (session == null || !session.isConnected) return null;
    final cache = await SecureStore.instance.loadDshUrlCache();
    final cached = cache[serverId];
    if (cached == null) return null;

    final raw = Uri.tryParse(cached.url);
    if (raw == null) {
      cache.remove(serverId);
      await SecureStore.instance.saveDshUrlCache(cache);
      return null;
    }

    try {
      final currentStart = (await session.runCommand(startTimeCommand)).trim();
      if (!cacheMatches(cached.serviceStartedAt, currentStart)) {
        cache.remove(serverId);
        await SecureStore.instance.saveDshUrlCache(cache);
        LogBus.instance.info('DSH', '$serverName: 缓存地址已失效（服务重启过），已丢弃');
        return null;
      }
      final ep = DshEndpoint(
        serverId: serverId,
        serverName: serverName,
        rawUrl: raw,
      )
        ..serviceStartedAt = cached.serviceStartedAt
        ..fromCache = true;
      matchExistingTunnel(ep);
      LogBus.instance.info(
        'DSH',
        '$serverName: journal 中取不到 token，改用缓存地址 ${raw.host}:${raw.port}（服务未重启）',
      );
      return ep;
    } catch (e) {
      LogBus.instance.warn('DSH', '$serverName: 读取缓存地址校验失败: $e');
      return null;
    }
  }

  /// 缓存的 token 是否仍有效：只有服务启动时间完全一致才成立。
  static bool cacheMatches(String? cachedStart, String? currentStart) =>
      cachedStart != null &&
      cachedStart.trim().isNotEmpty &&
      currentStart != null &&
      currentStart.trim().isNotEmpty &&
      cachedStart.trim() == currentStart.trim();

  static Future<void> _remember(DshEndpoint endpoint) async {
    final startedAt = endpoint.serviceStartedAt;
    if (startedAt == null || startedAt.isEmpty) return;
    try {
      final cache = await SecureStore.instance.loadDshUrlCache();
      cache[endpoint.serverId] = DshUrlCacheEntry(
        url: endpoint.rawUrl.toString(),
        serviceStartedAt: startedAt,
      );
      await SecureStore.instance.saveDshUrlCache(cache);
    } catch (e) {
      LogBus.instance.debug('DSH', '写入 dsh-web 地址缓存失败: $e');
    }
  }

  /// 若已有端口匹配的隧道，直接映射为本机地址（无需新建）。
  ///
  /// 只认目标为回环地址的隧道：dsh-web 只监听服务器的 127.0.0.1，
  /// 目标写成服务器内网 IP（如 172.18.168.30）的隧道必然连不上。
  static void matchExistingTunnel(DshEndpoint ep) {
    for (final t in AppState.instance.tunnels.where((t) =>
        t.serverId == ep.serverId &&
        t.remotePort == ep.port &&
        isLoopbackHost(t.remoteHost))) {
      ep.tunnelId = t.id;
      ep.localPort = t.localPort;
      ep.localUrl = buildLocalUrl(ep.rawUrl, t.localPort);
      return;
    }
  }

  /// 主机名是否为回环地址。
  static bool isLoopbackHost(String host) {
    final h = host.trim().toLowerCase();
    return h == '127.0.0.1' || h == 'localhost' || h == '::1' || h == '[::1]';
  }

  /// 构造本机访问地址（保留原 path 与 query，token 不丢）。
  static String buildLocalUrl(Uri raw, int localPort) {
    final scheme = raw.scheme.isEmpty ? 'http' : raw.scheme;
    final path = raw.path.isEmpty ? '/' : raw.path;
    final query = raw.hasQuery ? '?${raw.query}' : '';
    return '$scheme://127.0.0.1:$localPort$path$query';
  }

  /// 确保该地址可在本机访问：复用已有隧道（没在跑就先启动），
  /// 否则按需新建并启动一条；隧道没有真正监听时抛异常，
  /// 而不是把一个打不开的地址返回给调用方。
  static Future<String> ensureLocalUrl(DshEndpoint ep) async {
    final app = AppState.instance;
    var tunnelId = ep.tunnelId;
    var localPort = ep.localPort;

    if (tunnelId == null || localPort == null) {
      final port = await _pickFreeLocalPort(ep.port);
      if (port == null) {
        throw StateError(
            '${ep.port} 起始的 60 个本地端口均已占用，无法建立隧道');
      }
      final tunnel = TunnelConfig(
        serverId: ep.serverId,
        name: 'dsh-web (${ep.serverName})',
        localPort: port,
        remoteHost: '127.0.0.1',
        remotePort: ep.port,
        autoStart: true,
        openOnStart: false,
      );
      await app.addTunnel(tunnel);
      tunnelId = tunnel.id;
      localPort = port;
      ep.tunnelId = tunnelId;
      ep.localPort = localPort;
      LogBus.instance.info(
        'DSH',
        '已为 dsh-web 建立隧道 127.0.0.1:$localPort → 127.0.0.1:${ep.port}',
      );
    }

    // SSH 断开时隧道会被整体停掉（AppState._stopTunnelsOf），
    // 但配置仍然存在——不启动就直接开地址，页面只会卡在加载中。
    if (!(app.runtimeOf(tunnelId)?.isRunning ?? false)) {
      await app.startTunnel(tunnelId);
      LogBus.instance.info('DSH', '隧道 127.0.0.1:$localPort 未运行，已尝试启动');
    }
    await _waitListening(localPort);
    if (!await _isListening(localPort)) {
      throw StateError(
          '隧道 127.0.0.1:$localPort 未监听（服务器未连接或启动失败）');
    }

    ep.localUrl = buildLocalUrl(ep.rawUrl, localPort);
    return ep.localUrl!;
  }

  /// 选一个空闲的本地端口（从首选端口向后探测）；全都占用返回 null。
  static Future<int?> _pickFreeLocalPort(int preferred) async {
    for (var p = preferred; p < preferred + 60 && p < 65535; p++) {
      try {
        final s = await ServerSocket.bind(InternetAddress.loopbackIPv4, p);
        await s.close();
        return p;
      } catch (_) {
        // 端口被占用，继续探测下一个
      }
    }
    return null;
  }

  /// 等待本地端口开始监听（最多约 4 秒）。
  static Future<void> _waitListening(int port) async {
    for (var i = 0; i < 20; i++) {
      if (await _isListening(port)) return;
      await Future<void>.delayed(const Duration(milliseconds: 200));
    }
  }

  static Future<bool> _isListening(int port) async {
    try {
      final s = await Socket.connect(
        '127.0.0.1',
        port,
        timeout: const Duration(milliseconds: 300),
      );
      s.destroy();
      return true;
    } catch (_) {
      return false;
    }
  }
}
