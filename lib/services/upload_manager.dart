import 'dart:async';
import 'dart:collection';
import 'dart:io';

import 'package:dartssh2/dartssh2.dart';
import 'package:flutter/foundation.dart';

import 'log_bus.dart';

/// 上传任务状态。
enum UploadItemStatus { waiting, uploading, paused, done, failed, cancelled }

/// 上传队列里的一个文件。
class UploadItem {
  UploadItem({
    required this.fileName,
    required this.localPath,
    required this.remotePath,
    required this.size,
  });

  final String fileName;
  final String localPath;
  final String remotePath;
  final int size;

  int sent = 0;
  UploadItemStatus status = UploadItemStatus.waiting;
  String? error;

  double get progress {
    if (size > 0) return (sent / size).clamp(0.0, 1.0).toDouble();
    return status == UploadItemStatus.done ? 1 : 0;
  }

  String get statusText => switch (status) {
        UploadItemStatus.waiting => '等待',
        UploadItemStatus.uploading => '上传中',
        UploadItemStatus.paused => '已暂停',
        UploadItemStatus.done => '完成',
        UploadItemStatus.failed => '失败',
        UploadItemStatus.cancelled => '已取消',
      };
}

/// 本地待上传文件（由文件选择器或目录枚举得到）。
class LocalUploadFile {
  const LocalUploadFile({
    required this.localPath,
    required this.fileName,
    required this.size,
    this.remoteRelativePath,
  });

  final String localPath;
  final String fileName;
  final int size;

  /// 相对上传目标目录的远端路径（用于文件夹上传，如 `dir/sub/a.txt`）。
  final String? remoteRelativePath;
}

class _UploadBatch {
  _UploadBatch({
    required this.getSftp,
    required this.targetDirectory,
    required this.remoteDirectories,
    required this.items,
  });

  final Future<SftpClient> Function() getSftp;
  final String targetDirectory;
  final List<String> remoteDirectories;
  final List<UploadItem> items;
}

class _UploadCancelled implements Exception {
  const _UploadCancelled();
}

/// 文件上传队列：支持批量、进度、暂停/继续、取消。
///
/// 与 PC 版一致：一次只处理一个文件；暂停在分片边界生效；
/// 取消当前批次与后续排队批次，未开始的任务直接标记为已取消。
class UploadManager extends ChangeNotifier {
  UploadManager._();

  static final UploadManager instance = UploadManager._();

  final List<UploadItem> items = [];
  final Queue<_UploadBatch> _batches = Queue();

  bool _running = false;
  bool _paused = false;
  bool _cancelRequested = false;
  Completer<void>? _resumeCompleter;

  bool get isRunning => _running;
  bool get isPaused => _paused;
  bool get hasItems => items.isNotEmpty;

  int get total => items.length;

  int get succeeded =>
      items.where((e) => e.status == UploadItemStatus.done).length;

  int get failed => items.where((e) => e.status == UploadItemStatus.failed).length;

  int get cancelled =>
      items.where((e) => e.status == UploadItemStatus.cancelled).length;

  int get finished => items
      .where((e) =>
          e.status == UploadItemStatus.done ||
          e.status == UploadItemStatus.failed ||
          e.status == UploadItemStatus.cancelled)
      .length;

  Iterable<UploadItem> get _active =>
      items.where((e) => e.status == UploadItemStatus.uploading || e.status == UploadItemStatus.paused);

  UploadItem? get current => _active.isEmpty ? null : _active.first;

  /// 当前正在处理或暂停的任务进度（0..1）；没有进行中的任务时为 0。
  double get overallProgress {
    final c = current;
    if (c != null) return c.progress;
    return total == 0 ? 0 : finished / total;
  }

  String get summaryText {
    if (_running) {
      final c = current;
      if (c != null) {
        final percent = '${(c.progress * 100).toStringAsFixed(0)}%';
        return '${_paused ? '已暂停' : '正在上传'} ${finished + 1}/$total · ${c.fileName} $percent';
      }
      final pending = (finished + 1).clamp(1, total == 0 ? 1 : total);
      return _paused ? '已暂停 · $finished/$total' : '正在上传 $pending/$total…';
    }
    if (cancelled > 0) {
      return '上传已取消：完成 $succeeded，取消 $cancelled';
    }
    if (failed > 0) {
      return '上传结束：完成 $succeeded，失败 $failed';
    }
    return '上传完成：$succeeded 个文件';
  }

  /// 加入一批上传任务（本地文件 → 远端目录）。
  ///
  /// [remoteDirectories] 为需要预先创建的远端目录（完整路径）；
  /// [files] 的 [LocalUploadFile.remoteRelativePath] 为空时放在目标目录下。
  void enqueue({
    required Future<SftpClient> Function() getSftp,
    required String targetDirectory,
    required List<LocalUploadFile> files,
    List<String> remoteDirectories = const [],
  }) {
    if (files.isEmpty) return;
    final startWorker = !_running;
    if (startWorker) {
      // 与 PC 版一致：新一轮上传开始时清空上一轮已完成/失败记录。
      items.clear();
      _batches.clear();
      _paused = false;
      _cancelRequested = false;
      _running = true;
    }
    final dir = _normalizeDir(targetDirectory);
    final batchItems = <UploadItem>[];
    for (final f in files) {
      final rel = (f.remoteRelativePath ?? f.fileName)
          .replaceAll('\\', '/')
          .replaceAll(RegExp(r'^/+'), '');
      final remotePath = dir == '/' ? '/$rel' : '$dir/$rel';
      batchItems.add(UploadItem(
        fileName: f.fileName,
        localPath: f.localPath,
        remotePath: remotePath,
        size: f.size,
      ));
    }
    items.addAll(batchItems);
    _batches.add(_UploadBatch(
      getSftp: getSftp,
      targetDirectory: dir,
      remoteDirectories: [
        for (final d in remoteDirectories) _normalizeDir(d),
      ],
      items: batchItems,
    ));
    if (startWorker) {
      unawaited(_run());
    }
    notifyListeners();
  }

  /// 暂停 / 继续。
  void togglePause() {
    if (!_running) return;
    _paused = !_paused;
    if (_paused) {
      _resumeCompleter = Completer<void>();
      for (final item in _active) {
        item.status = UploadItemStatus.paused;
      }
    } else {
      _resumeCompleter?.complete();
      _resumeCompleter = null;
      for (final item in items) {
        if (item.status == UploadItemStatus.paused) {
          item.status = UploadItemStatus.uploading;
        }
      }
    }
    notifyListeners();
  }

  /// 取消当前及后续上传。
  void cancelAll() {
    if (!_running) return;
    _cancelRequested = true;
    _paused = false;
    _resumeCompleter?.complete();
    _resumeCompleter = null;
    for (final batch in _batches) {
      for (final item in batch.items) {
        if (item.status == UploadItemStatus.waiting ||
            item.status == UploadItemStatus.paused) {
          item.status = UploadItemStatus.cancelled;
        }
      }
    }
    _batches.clear();
    for (final item in items) {
      if (item.status == UploadItemStatus.waiting) {
        item.status = UploadItemStatus.cancelled;
      }
    }
    notifyListeners();
  }

  /// 清空已完成的历史（仅在没有运行任务时允许）。
  void clearHistory() {
    if (_running) return;
    items.clear();
    notifyListeners();
  }

  Future<void> _waitIfPaused() async {
    while (_paused && !_cancelRequested) {
      final c = _resumeCompleter;
      if (c != null) {
        await c.future;
      } else {
        await Future<void>.delayed(const Duration(milliseconds: 50));
      }
    }
  }

  Future<void> _run() async {
    try {
      while (_batches.isNotEmpty) {
        final batch = _batches.removeFirst();
        if (_cancelRequested) {
          for (final item in batch.items) {
            if (item.status == UploadItemStatus.waiting) {
              item.status = UploadItemStatus.cancelled;
            }
          }
          notifyListeners();
          continue;
        }

        SftpClient? sftp;
        try {
          sftp = await batch.getSftp();
          for (final dir in batch.remoteDirectories) {
            await _ensureDirectory(sftp, dir);
          }
        } catch (e) {
          LogBus.instance.error('Upload', '准备上传目录失败: $e');
          for (final item in batch.items) {
            item.status = UploadItemStatus.failed;
            item.error = '$e';
          }
          notifyListeners();
          continue;
        }

        for (final item in batch.items) {
          if (_cancelRequested) {
            if (item.status == UploadItemStatus.waiting ||
                item.status == UploadItemStatus.uploading ||
                item.status == UploadItemStatus.paused) {
              item.status = UploadItemStatus.cancelled;
            }
            continue;
          }
          await _waitIfPaused();
          if (_cancelRequested) {
            item.status = UploadItemStatus.cancelled;
            notifyListeners();
            continue;
          }
          item.status = UploadItemStatus.uploading;
          item.error = null;
          notifyListeners();
          try {
            await _uploadOne(sftp, item);
            item.status = UploadItemStatus.done;
            item.sent = item.size > 0 ? item.size : item.sent;
            LogBus.instance.info('Upload', '已上传 ${item.localPath} → ${item.remotePath}');
          } on _UploadCancelled {
            item.status = UploadItemStatus.cancelled;
          } catch (e) {
            item.status = UploadItemStatus.failed;
            item.error = '$e';
            LogBus.instance.error('Upload', '上传失败 ${item.localPath}: $e');
          }
          notifyListeners();
        }
      }
    } finally {
      _running = false;
      _paused = false;
      _cancelRequested = false;
      _resumeCompleter?.complete();
      _resumeCompleter = null;
      notifyListeners();
    }
  }

  Future<void> _uploadOne(SftpClient sftp, UploadItem item) async {
    final local = File(item.localPath);
    final raf = await local.open(mode: FileMode.read);
    SftpFile? remote;
    try {
      remote = await sftp.open(
        item.remotePath,
        mode: SftpFileOpenMode.create |
            SftpFileOpenMode.write |
            SftpFileOpenMode.truncate,
      );
      var offset = 0;
      while (true) {
        if (_cancelRequested) throw const _UploadCancelled();
        await _waitIfPaused();
        if (_cancelRequested) throw const _UploadCancelled();
        final chunk = await raf.read(64 * 1024);
        if (chunk.isEmpty) break;
        await remote.writeBytes(chunk, offset: offset);
        offset += chunk.length;
        item.sent = offset;
        notifyListeners();
      }
    } finally {
      try {
        await raf.close();
      } catch (_) {}
      if (remote != null) {
        try {
          await remote.close();
        } catch (_) {}
      }
    }
  }

  Future<void> _ensureDirectory(SftpClient sftp, String path) async {
    if (path.isEmpty || path == '/' || path == '.') return;
    final parts = path.split('/').where((p) => p.isNotEmpty).toList();
    var cur = path.startsWith('/') ? '' : '.';
    for (final part in parts) {
      if (cur.isEmpty) {
        cur = '/$part';
      } else if (cur == '.') {
        cur = part;
      } else {
        cur = '$cur/$part';
      }
      try {
        await sftp.mkdir(cur);
      } catch (_) {
        // 已存在或无权限：继续尝试后续路径，真正失败会在打开文件时报错。
      }
    }
  }

  static String _normalizeDir(String dir) {
    var d = dir.replaceAll('\\', '/');
    if (d.isEmpty) return '/';
    while (d.length > 1 && d.endsWith('/')) {
      d = d.substring(0, d.length - 1);
    }
    if (!d.startsWith('/')) d = '/$d';
    return d;
  }
}
