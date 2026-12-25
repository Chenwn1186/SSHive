import 'dart:convert';

import 'package:flutter/services.dart' show rootBundle;

/// VS Code Material Icon Theme 图标解析（与 PC 版共用同一套资源）。
///
/// 资源位于 `assets/icons/`：`material-icons.json` 描述映射，
/// 其余为 SVG 图标文件。应用启动时调用 [load] 一次，之后可同步解析。
class FileIconTheme {
  FileIconTheme._();

  static _Manifest _manifest = const _Manifest.empty();
  static Future<void>? _loading;
  static final Map<String, String> _cache = {};

  /// 读取并解析图标清单；失败时退化为空清单（调用方用通用图标兜底）。
  static Future<void> load() {
    return _loading ??= _load();
  }

  static Future<void> _load() async {
    try {
      final raw = await rootBundle.loadString('assets/icons/material-icons.json');
      final map = jsonDecode(raw);
      if (map is Map<String, dynamic>) {
        _manifest = _Manifest.fromJson(map);
      }
    } catch (_) {
      _manifest = const _Manifest.empty();
    }
    _cache.clear();
  }

  /// 返回图标资源路径（如 `assets/icons/typescript.svg`），找不到返回 null。
  static String? iconAsset(String name, bool isDirectory, bool expanded) {
    final file = _resolveIconFile(name, isDirectory, expanded);
    if (file.isEmpty) return null;
    return _cache.putIfAbsent(file, () => 'assets/icons/$file');
  }

  static String _resolveIconFile(String name, bool isDirectory, bool expanded) {
    final lower = name.toLowerCase();
    String? id;

    if (isDirectory) {
      final map = expanded
          ? _manifest.folderNamesExpanded
          : _manifest.folderNames;
      id = map[lower] ?? (expanded ? _manifest.folderExpanded : _manifest.folder);
    } else {
      id = _manifest.fileNames[lower];
      if (id == null) {
        var bestLength = -1;
        for (var i = 0; i < lower.length; i++) {
          if (i > 0 && lower[i - 1] != '.') continue;
          final suffix = lower.substring(i);
          final extensionId = _manifest.fileExtensions[suffix];
          if (extensionId != null && suffix.length > bestLength) {
            bestLength = suffix.length;
            id = extensionId;
          }
        }
        id ??= _manifest.file;
      }
    }

    final definition = _manifest.iconDefinitions[id];
    if (definition != null && definition.isNotEmpty) {
      return definition;
    }

    final fallbackId = isDirectory
        ? (expanded ? _manifest.folderExpanded : _manifest.folder)
        : _manifest.file;
    final fallback = _manifest.iconDefinitions[fallbackId];
    if (fallback != null && fallback.isNotEmpty) return fallback;
    return isDirectory
        ? (expanded ? 'folder-open.svg' : 'folder.svg')
        : 'file.svg';
  }
}

class _Manifest {
  const _Manifest({
    required this.iconDefinitions,
    required this.fileExtensions,
    required this.fileNames,
    required this.folderNames,
    required this.folderNamesExpanded,
    required this.file,
    required this.folder,
    required this.folderExpanded,
  });

  const _Manifest.empty()
      : iconDefinitions = const {},
        fileExtensions = const {},
        fileNames = const {},
        folderNames = const {},
        folderNamesExpanded = const {},
        file = 'file',
        folder = 'folder',
        folderExpanded = 'folder-open';

  final Map<String, String> iconDefinitions;
  final Map<String, String> fileExtensions;
  final Map<String, String> fileNames;
  final Map<String, String> folderNames;
  final Map<String, String> folderNamesExpanded;
  final String file;
  final String folder;
  final String folderExpanded;

  static Map<String, String> _stringMap(Object? raw) {
    if (raw is! Map) return const {};
    final result = <String, String>{};
    raw.forEach((key, value) {
      if (key is String && value is String) result[key] = value;
    });
    return result;
  }

  static Map<String, String> _icons(Object? raw) {
    if (raw is! Map) return const {};
    final result = <String, String>{};
    raw.forEach((key, value) {
      if (key is! String || value is! Map) return;
      final iconPath = value['iconPath'];
      if (iconPath is String && iconPath.isNotEmpty) {
        // 清单里写的是 "./../icons/xxx.svg"，只取文件名（资源在 assets/icons/）。
        final fileName = iconPath.split('/').last.split('\\').last;
        if (fileName.isNotEmpty) result[key] = fileName;
      }
    });
    return result;
  }

  factory _Manifest.fromJson(Map<String, dynamic> json) => _Manifest(
        iconDefinitions: _icons(json['iconDefinitions']),
        fileExtensions: _stringMap(json['fileExtensions']),
        fileNames: _stringMap(json['fileNames']),
        folderNames: _stringMap(json['folderNames']),
        folderNamesExpanded: _stringMap(json['folderNamesExpanded']),
        file: json['file'] is String ? json['file'] as String : 'file',
        folder:
            json['folder'] is String ? json['folder'] as String : 'folder',
        folderExpanded: json['folderExpanded'] is String
            ? json['folderExpanded'] as String
            : 'folder-open',
      );
}
