# Flutter 应用如何降低内存占用（调研 + SSHive 落地建议）

> 结论先行：Flutter 应用的内存**大头几乎从不是 Dart 对象**，而是 ① WebView/原生层 ② 图片解码缓存
> ③ 你主动保活（keep-alive）的页面与其持有的缓冲区。SSHive 三项全中，且第 ①③ 项就是它的主因。

---

## 一、先量再改（没有测量就没有优化）

| 工具 | 看什么 |
|---|---|
| `flutter run --profile` + **DevTools → Memory** | Dart 堆快照、**Retaining path**（谁在引用它）、GC 按钮、分配跟踪。[官方文档](https://docs.flutter.dev/tools/devtools/memory) |
| `adb shell dumpsys meminfo <包名>` | Java Heap / **Native Heap** / Graphics / Code / Stack 分项 —— WebView 花费会体现在 Native 与 Graphics |
| Windows：任务管理器「详细信息」+ VMMap | 进程私有字节、DLL 映射（WebView2 的子进程也要看） |
| 自建指标（推荐） | `ProcessInfo.currentRss`、`PaintingBinding.instance.imageCache.currentSizeBytes`、当前 WebView/终端数量 —— 打到日志里，随时可看 |

**关键判据（区分"占用"与"泄漏"）**：让应用空闲 3~5 分钟后手动 GC。**RSS 不回落** = 有人一直持有引用（reachable），GC 无能为力 —— 这时用 Retaining path 找持有者。DevTools 对"不可达但未释放"无能为力，**"可达但不再需要"是应用的责任**。

---

## 二、通用手段（按收益排序）

1. **图片缓存**：`ImageCache` 默认上限是 **1000 个条目 / 100 MiB**（`maximumSizeBytes`）。
   长列表/大图应用应下调，例如
   ```dart
   PaintingBinding.instance.imageCache.maximumSize = 200;
   PaintingBinding.instance.imageCache.maximumSizeBytes = 32 << 20; // 32 MiB
   ```
   `maximumSizeBytes` 设为 0 会**立即清空缓存**（用它可以做"进入重内存页面前先释放"）。[API 文档](https://api.flutter.dev/flutter/painting/ImageCache/maximumSizeBytes.html)
   让图片按目标尺寸解码：`Image.asset(..., cacheWidth: ...)` / `ResizeImage`，避免"4K 原图解码进 400px 缩略图"。
2. **不要无脑保活**：`IndexedStack` / `AutomaticKeepAliveClientMixin` / 常驻 `PageView` 会让所有页面与其状态、缓冲区一直可达。改为 **懒创建 + LRU 上限**（见第四节）。
3. **警惕"大 buffer 常驻"**：整文件读入（编辑器/预览）、下载缓存、日志环形缓冲、转码后的图片字节。原则：**用完即弃 + 设上限**，而不是"留着可能有用"。
4. **Isolate**：每个 isolate 有自己的堆；`Isolate.spawn` 传大对象是**拷贝**（`TransferableTypedData` 可零拷贝转移）。用完 `isolate.kill()`。
5. **细节**：`const` 构造与字符串驻留主要省 CPU/小对象；`RepaintBoundary` 是 CPU 问题不是内存问题；**debug 构建的内存明显高于 profile/release**，别在 debug 下判断内存。
6. **观察 GC 行为**：Dart 的 GC 是分代的，短命对象不会推高 RSS；RSS 增长多半来自**原生分配**与**长命对象**。

---

## 三、WebView 专项（SSHive 的主战场）

- 一个 Android WebView（Chromium）常驻就是 **数十 MB 级**（其渲染/JS 堆在 Native + Graphics 里，且往往有独立进程）。桌面 WebView2 同理，还会拉起子进程。
- `flutter_inappwebview` 有**实例不释放**的已知问题：[#1023 InAppWebView memory leak on Android](https://github.com/pichillilorenzo/flutter_inappwebview/issues/1023)（离开页面后 Dart 侧实例仍可达）；另有 headless 实例未全部关闭的报告。**所以"创建了就等 GC"是不可靠的，要显式销毁。**
- 可行手段：
  1. 不再需要时 `controller.dispose()`（插件 API），别只把 Widget 移出树；
  2. 页面不可见时暂停：Android 侧 `pauseTimers()`/`onPause()` 类接口（`flutter_inappwebview` 提供 `pause`/`resume` 系列；桌面端没有等价物，只能靠销毁）；
  3. 限制**同时存活的 WebView 数量**（见下）；
  4. 需要时 `clearCache(true)` 释放磁盘+内存缓存；
  5. 终端页的 WebView（xterm.js）与网页页的 WebView 是**两套大户**，都要纳入上限管理。

---

## 四、SSHive 的具体落地清单（按"收益/风险"排序）

| # | 改动 | 位置 | 预期收益 | 风险 |
|---|---|---|---|---|
| **1** | **启动时不要创建全部网页标签**：`restore()` 目前会为每个历史标签立刻建 WebView。改为**只恢复标签元数据（URL/标题），点开才创建** | `lib/main.dart:70`、`lib/services/web_session_manager.dart:224` | 冷启动 RSS 大幅下降（每个恢复的标签省数十 MB）；启动更快 | 低（切换标签时短暂加载） |
| **2** | **网页标签改为 LRU 上限**（如只保活最近 2~3 个 WebView，其余销毁、切回时重建），或"非活跃标签 30s 后销毁" | `lib/ui/web_tabs_page.dart:53` | 标签越多收益越大（线性） | 中（切回会重新加载页面，可能丢表单状态；需要用户可配置） |
| **3** | **终端标签同样设上限**：每个终端 = 一个 WebView + xterm.js（`scrollback` 现在 **10000 行**） | `lib/ui/terminal_tabs_page.dart:60`、`lib/services/xterm_page.dart:272` | 每个终端省数 MB（JS 堆）+ WebView 本体 | 低（把 `scrollback` 降到 2000~3000 几乎无感；终端数量上限可按需） |
| **4** | **下调 `LogBus` 上限**（4000 条，且 `[diag]` 行很长）或改为"按字节预算 + 只保留最近 N KB" | `lib/services/log_bus.dart:48` | 长会话下省几 MB | 低（诊断信息本来就只需最近一段） |
| **5** | **调 ImageCache**（当前无任何配置）+ 大图按尺寸解码 | `lib/main.dart`（启动时设一次） | 视图片使用量，最多省数十 MB | 低 |
| **6** | **文件管理器/文本查看器**：目录列表与大文件缓冲设上限，离开标签即释放 | `lib/ui/remote_file_tabs_page.dart:1459`、`lib/ui/remote_text_viewer_page.dart` | 中 | 中 |
| **7** | **Markdown 预览**：`md_viewer` 资产（~1MB）每次内联成 HTML 字符串交给 `loadData`；同一时刻只应保留一个预览 WebView | `lib/ui/remote_markdown_page.dart:79` | 少量 | 低 |
| **8** | **终端待发送缓冲**：每个终端最多可积压 512KB（背压阈值） | `lib/services/terminal_manager.dart:78` | 少量（通常瞬时） | 低 |

**建议的顺序**：先做 1（启动不建 WebView）+ 4/5（零风险、立刻见效），再评估 2/3（涉及交互语义，建议做成"每个标签页一个策略"并给用户开关）。

---

## 五、可持续的监控（建议加进 SSHive）

在日志里周期性输出一行内存画像（例如每 30s 或每次页面切换时）：

```
[Mem] rss=312.4MB imageCache=8.1MB/32MB webviews=3 terminals=2 fileTabs=1
```

- `ProcessInfo.currentRss`（Dart 可读）；
- `PaintingBinding.instance.imageCache.currentSizeBytes / maximumSizeBytes`；
- 各 Manager 的会话数（`WebSessionManager.sessions.length` 等）。

有了这行日志，**任何一次"内存变大"的投诉都能立刻定位到是哪个类别涨的**，而不用盲猜 —— 这与本项目现有的 LogBus 诊断体系天然契合。

---

## 六、明确不推荐的做法

- ❌ `android:largeHeap="true"`：只是把 OOM 阈值抬高，**不减少占用**，反而掩盖泄漏；
- ❌ 为了省内存把 `--release` 换成 `--debug` 观察（debug 占用虚高）；
- ❌ 用 `imageCache.clear()` 暴力清缓存当成常规手段（会频繁重解码，卡顿）；
- ❌ 试图用 `const`/微优化解决"WebView 太多"这类结构性问题。
