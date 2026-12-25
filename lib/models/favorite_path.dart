/// 文件管理器里按服务器保存的一个常用路径。
class FavoritePath {
  FavoritePath({required this.name, required this.path});

  String name;
  final String path;

  Map<String, dynamic> toJson() => {'name': name, 'path': path};

  factory FavoritePath.fromJson(Map<String, dynamic> json) => FavoritePath(
        name: (json['name'] ?? '').toString(),
        path: (json['path'] ?? '').toString(),
      );
}
