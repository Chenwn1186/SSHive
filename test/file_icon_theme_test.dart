import 'package:flutter_test/flutter_test.dart';
import 'package:sshive/services/file_icon_theme.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  setUpAll(() async {
    await FileIconTheme.load();
  });

  test('按扩展名解析图标（含复合扩展名）', () {
    expect(FileIconTheme.iconAsset('main.dart', false, false),
        'assets/icons/dart.svg');
    expect(FileIconTheme.iconAsset('notes.md', false, false),
        'assets/icons/markdown.svg');
    expect(FileIconTheme.iconAsset('app.freezed.dart', false, false),
        'assets/icons/dart_generated.svg');
  });

  test('按文件名与文件夹名解析图标', () {
    expect(FileIconTheme.iconAsset('package.json', false, false),
        'assets/icons/nodejs.svg');
    expect(FileIconTheme.iconAsset('lib', true, false),
        'assets/icons/folder-lib.svg');
    expect(FileIconTheme.iconAsset('lib', true, true),
        'assets/icons/folder-lib-open.svg');
    expect(FileIconTheme.iconAsset('unknown.zzz', false, false), isNotNull);
  });
}
