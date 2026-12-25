import 'package:flutter_test/flutter_test.dart';
import 'package:sshive/services/font_config.dart';

void main() {
  group('ViewerSettings', () {
    test('默认值与 PC 版一致', () {
      const s = ViewerSettings();
      expect(s.fontSize, 13);
      expect(s.lineHeight, 20);
      expect(s.letterSpacing, 0);
      expect(s.wordWrap, false);
      expect(s.fontHeight, closeTo(20 / 13, 1e-9));
      expect(s.letterSpacingPx, 0);
    });

    test('JSON 往返与范围钳制', () {
      const s = ViewerSettings(
        fontSize: 18,
        lineHeight: 26,
        letterSpacing: 120,
        wordWrap: true,
      );
      final restored = ViewerSettings.fromJson(s.toJson());
      expect(restored.fontSize, 18);
      expect(restored.lineHeight, 26);
      expect(restored.letterSpacing, 120);
      expect(restored.wordWrap, true);

      final clamped = ViewerSettings.fromJson({
        'fontSize': 100,
        'lineHeight': 1,
        'letterSpacing': 9999,
      });
      expect(clamped.fontSize, 28);
      expect(clamped.lineHeight, 12);
      expect(clamped.letterSpacing, 400);
      expect(clamped.wordWrap, false);
    });

    test('字符间距按 1/1000 em 换算为逻辑像素', () {
      const s = ViewerSettings(fontSize: 20, letterSpacing: 100);
      expect(s.letterSpacingPx, closeTo(2.0, 1e-9));
    });
  });
}
