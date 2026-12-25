/// 字体配置：中文字体优化 + 文本浏览器字体偏好。
///
/// 中文回退链直接复用 chinese_font_library 的 SystemChineseFont
/// （按平台自动包含 微软雅黑/PingFang SC/miui 等），保证终端、
/// 代码编辑器等非 TextStyle 场景的中文渲染与全局 UI 一致。
library;

import 'package:chinese_font_library/chinese_font_library.dart';

/// 中文字体回退链（来自 chinese_font_library，跨平台自动适配）。
final List<String> kCjkFallback = SystemChineseFont.fontFamilyFallback;

/// 文本浏览器（re_editor）的字体偏好。
enum ViewerFontPref {
  /// 跟随系统默认字体
  system('system'),

  /// 等宽字体（代码查看默认）
  mono('mono'),

  /// 无衬线字体
  sans('sans');

  const ViewerFontPref(this.key);
  final String key;

  static ViewerFontPref fromKey(String? key) => ViewerFontPref.values
      .firstWhere((p) => p.key == key, orElse: () => ViewerFontPref.mono);
}

/// 根据偏好返回字体系列配置（fontFamily + fontFamilyFallback）。
({String? fontFamily, List<String> fallback}) viewerFonts(
  ViewerFontPref pref,
) {
  switch (pref) {
    case ViewerFontPref.system:
      return (fontFamily: null, fallback: kCjkFallback);
    case ViewerFontPref.mono:
      return (fontFamily: 'monospace', fallback: kCjkFallback);
    case ViewerFontPref.sans:
      return (fontFamily: 'sans-serif', fallback: kCjkFallback);
  }
}

/// 文本/代码预览设置（与 PC 版对齐：字体、字号、行高、字符间距、自动换行）。
class ViewerSettings {
  const ViewerSettings({
    this.fontPref = ViewerFontPref.mono,
    this.fontSize = 13,
    this.lineHeight = 20,
    this.letterSpacing = 0,
    this.wordWrap = false,
  });

  final ViewerFontPref fontPref;

  /// 字号（DIP）。
  final double fontSize;

  /// 行高（DIP）。re_editor 需要的是行高相对字号的倍数。
  final double lineHeight;

  /// 字符间距（1/1000 em，0 = 默认）。
  final int letterSpacing;

  /// 是否自动换行。
  final bool wordWrap;

  /// re_editor 的 fontHeight（必须 >= 1.0）。
  double get fontHeight =>
      fontSize > 0 ? (lineHeight / fontSize).clamp(1.0, 4.0) : 1.0;

  /// 字符间距换算为 Flutter 的 letterSpacing（逻辑像素）。
  double get letterSpacingPx => fontSize * letterSpacing / 1000.0;

  ViewerSettings copyWith({
    ViewerFontPref? fontPref,
    double? fontSize,
    double? lineHeight,
    int? letterSpacing,
    bool? wordWrap,
  }) =>
      ViewerSettings(
        fontPref: fontPref ?? this.fontPref,
        fontSize: fontSize ?? this.fontSize,
        lineHeight: lineHeight ?? this.lineHeight,
        letterSpacing: letterSpacing ?? this.letterSpacing,
        wordWrap: wordWrap ?? this.wordWrap,
      );

  /// 只序列化字体偏好之外的字段（字偏好的存储键沿用历史 key）。
  Map<String, dynamic> toJson() => {
        'fontSize': fontSize,
        'lineHeight': lineHeight,
        'letterSpacing': letterSpacing,
        'wordWrap': wordWrap,
      };

  factory ViewerSettings.fromJson(
    Map<String, dynamic> json, {
    ViewerFontPref? fontPref,
  }) {
    double readDouble(String key, double fallback) {
      final v = json[key];
      if (v is num) return v.toDouble();
      return fallback;
    }

    return ViewerSettings(
      fontPref: fontPref ?? ViewerFontPref.mono,
      fontSize: readDouble('fontSize', 13).clamp(9, 28).toDouble(),
      lineHeight: readDouble('lineHeight', 20).clamp(12, 48).toDouble(),
      letterSpacing:
          (json['letterSpacing'] is num ? (json['letterSpacing'] as num).toInt() : 0)
              .clamp(-100, 400),
      wordWrap: json['wordWrap'] == true,
    );
  }
}
