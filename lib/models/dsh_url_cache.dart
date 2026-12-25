/// dsh-web 地址缓存：只有服务启动时间没变，token 才仍然有效。
class DshUrlCacheEntry {
  DshUrlCacheEntry({
    required this.url,
    required this.serviceStartedAt,
  });

  final String url;
  final String serviceStartedAt;

  Map<String, dynamic> toJson() => {
        'url': url,
        'serviceStartedAt': serviceStartedAt,
      };

  factory DshUrlCacheEntry.fromJson(Map<String, dynamic> json) =>
      DshUrlCacheEntry(
        url: (json['url'] ?? '').toString(),
        serviceStartedAt: (json['serviceStartedAt'] ?? '').toString(),
      );
}
