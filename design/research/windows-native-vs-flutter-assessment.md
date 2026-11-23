# 评估：桌面端改为 Windows 原生（Android 保留 Flutter）

> 结论先说：**能解决，但不是"小改"，而是一次 8~14 周量级的重写 + 永久双栈维护**。
> 不过在动手之前，有一个更便宜的判断：**你的痛点大概率集中在 WebView2/插件层，而不是 Flutter 核心**。
> 如果归因成立，只换那一层的代价是 **2~4 周**，而不是 8~14 周。

---

## 1. 现状量化（真实数字，2026-10 实测）

自有代码（`lib/`）：**32 个文件 / 10,417 行**

| 模块 | 行数 | 迁移性质 |
|---|---|---|
| `lib/ui/` 全部 9 个页面 | **5,740** | 原生必须**重写**（XAML/Composition）；机械量大，难点集中在文件浏览器 |
| ├ `remote_file_tabs_page.dart` | 1,671 | 最难：目录树 + 多标签 + 文本/图片预览 + 上传下载 + 权限/属性 |
| ├ `home_page.dart` | 1,363 | 壳、设置、日志页、更新入口 |
| ├ `web_tabs_page.dart` | 788 | WebView2 标签（含 DSH 集成、token 刷新） |
| └ `terminal_tabs_page.dart` + 其余 | 1,918 | 终端 UI、服务器编辑、导入、隧道、Markdown/文本查看 |
| `lib/services/` 20 个文件 | **4,397** | 业务逻辑：**思路可复用，代码不能**（Dart → C#） |
| ├ `update_service.dart` | 712 | 原生重写更简单（WIN32 自更新反而好做） |
| ├ `terminal_manager.dart` + `xterm_page.dart` | 1,249 | 与"WebView 里跑 xterm.js"强绑定；原生版会换成 ConPTY + 终端控件，形态完全不同 |
| ├ `ssh_session.dart`（dartssh2 封装） | 293 | 必须换成 SSH.NET / libssh2 一类实现 |
| ├ `secure_store.dart` | 219 | 换成 DPAPI / Credential Manager |
| ├ `ssh_command_parser.dart` + `models/` | 425 | **纯逻辑，最容易平移**（甚至可原样照抄算法） |
| └ 其余（app_state/tunnel_runtime/log_bus/window_metrics…） | 1,499 | 逻辑重写 |
| `lib/main.dart` | 126 | 重写 |
| **第三方 vendored** | | |
| `third_party/flutter_inappwebview_windows` | 26,523（含 C++） | 原生版**不再需要**（直接调 WebView2 API） |
| `third_party/kterm` | 16,999 | 已废弃（迁 xterm.js 后待删） |
| `third_party/re_editor` | 14,513 | 原生需换 AvaloniaEdit / TextBox 方案 |

**要点**：自有代码只有 1 万行，但其中约 **40% 是平台胶水与 WebView 相关**——它们在原生版里不是"消失"，而是**换一种形态重写**（ConPTY、WebView2 宿主、窗口/焦点/DP I 处理）。

---

## 2. 先归因：你痛的是 Flutter 还是 WebView2/插件？

这一步决定要不要重写，成本只有半天。

| 症状 | 归属层 | 换成原生能解决吗 |
|---|---|---|
| 输入丢失、中文 IME 不工作、焦点乱跳 | `flutter_inappwebview_windows`（0.7.0-beta.3，上游 23 个月未更新）+ WebView2 宿主模式 | ✅ 能（原生直接控制 `CoreWebView2Controller` 与窗口） |
| 滚轮"一格滚十几格" | 插件 `sendScroll` 量纲 bug（我们已 patch 过） | ✅ 能 |
| 终端 TUI 兼容、emoji/字体、滚动性能 | xterm.js 跑在 WebView 里 | ✅ 能（原生 ConPTY + 终端控件） |
| 启动慢、内存高 | Flutter 桌面引擎 + 每个标签一个 WebView | ✅ 能 |
| 小窗/DPI/多屏/贴靠异常 | Flutter Windows embedder + 我们打的补丁 | ✅ 能（直接 Win32 消息循环） |
| C++ 构建几分钟 | vendored 插件 2.6 万行 C++ | ⚠️ 原生项目构建也不快，但可控 |
| UI 观感不像桌面应用 | Flutter/Material 本身 | ✅ 能，但要接受 XAML 生态没有 Flutter 的组件与热重载速度 |

**观察**：这些点里没有一项是"Flutter 语言/框架做不到"，绝大多数是**桌面 WebView 插件**与**宿主集成**的老账。
换句话说：**你现在花在插件的 C++ 补丁上的痛，正好是原生重写能一笔勾销的部分；但代价是把 5,740 行 UI + 4,397 行业务逻辑重写一遍。**

---

## 3. 三条路线与工时（单人、熟练、含联调；区间代表不确定度）

### 路线 A：桌面端全原生（WinUI 3 / WPF / Avalonia）+ Android 保留 Flutter

| 工作项 | 人日 |
|---|---|
| 基础设施：窗口/DPI/主题/导航/设置持久化 | 5~8 |
| SSH/SFTP 核心（SSH.NET + 连接管理 + DPAPI 凭据） | 5~8 |
| **终端（ConPTY + VT 解析 + 选择/回滚/宽字符/超链接）** | **8~15** ← 最大不确定项 |
| SFTP 文件浏览器（树/标签/预览/上传下载/权限/属性） | 8~12 |
| WebView2 标签（含 DSH/隧道集成、token 刷新） | 4~6 |
| 隧道/端口转发 | 3~5 |
| 日志与诊断 | 2~3 |
| 自更新/打包/部署 | 2~3 |
| 联调与打磨 | 5~10 |
| **合计** | **42~70 人日 ≈ 8~14 周** |

**长期成本（最容易被低估）**：双栈 = 每个新功能写两遍、每个 bug 修两处、两条发布/更新链路、两套测试。Android 与 Windows 会逐渐行为漂移，用户会看到两套产品。

### 路线 B：保留 Flutter，只换掉"问题层"（建议先验证）

| 方案 | 人日 |
|---|---|
| B1 终端改原生：ConPTY + 原生终端控件（或把 conhost 嵌进原生子窗口） | 4~10 |
| B2 WebView 换成 `webview_cef`（活跃维护、GPU 零拷贝、明确支持中文 IME 实时预编辑） | 3~6 |
| B3 自己写一个更薄的 Win32 + WebView2 插件（直接掌握宿主模式/输入/焦点） | 5~10 |
| **合计** | **9~25 人日（2~5 周）** |

保留单一代码库；代价是继续用 Flutter 的桌面 UI 观感与 Flutter 桌面 embedder。

### 路线 C：折中（我倾向的顺序）

**形态接近 A、成本接近 B**：桌面端先把"**窗口 + 终端 + WebView**"三块下移到原生（Win32/C++/WinRT 插件或原生控件），UI 壳继续 Flutter。
这三块正是你现在所有"解决不了的兼容性问题"的所在地。等这三块稳定后，再决定要不要把整个桌面端原生化——那时你会拿真实手感做决定，而不是现在猜。

---

## 4. 风险清单

1. **终端是真正的坑**：VT 解析器/宽字符/emoji/回滚/选区/同步输出（DEC 2026）——我们在 xterm.js 上已经踩过一轮；原生自研很容易吃掉 2~3 周且质量未必更好。若最终仍选择"WebView 里跑 xterm.js"，那这次重写就没有解决根本问题。
2. **功能漂移与双倍心智**：单人项目里最贵的是这个，不是首版开发。
3. **数据兼容**：服务器配置、凭据、会话/网页登录态（`sshive.exe.WebView2`）需要迁移方案，否则用户升级即丢配置。
4. **开发速度下降**：XAML/Avalonia 没有 Flutter 的组件生态与热重载节奏，日常迭代会变慢。
5. **不可逆性**：重写期间 Android 侧基本停滞；若中途发现不值，回到 Flutter 的代价很大。

---

## 5. 建议的决策路径（含不确定度）

1. **先做半天到一天的"痛点归因清单"**：把你所有不满写成「症状 → 最小复现 → 归属层（Flutter 核心 / 桌面 embedder / WebView 插件 / WebView2 / 自研代码）」。
   这份清单是唯一能替代猜测的输入，我可以直接帮你逐项归因（需要你描述症状或给截图/日志）。
2. 若清单中 **≥60% 落在 WebView 插件/WebView2** → 走 **路线 B**：2~4 周解决大部分，性价比最高。
3. 若还有 **≥3 项落在 Flutter 引擎/桌面 embedder**（例如非 WebView 控件上的输入法、多窗口、DPI、渲染性能也不达标）→ **路线 A** 才值得，预算 8~14 周并接受双栈。
4. 无论走哪条，**先不要动 Android**：把桌面端当作可替换的"外壳"，业务语义（命令解析、隧道规则、日志格式、更新策略）保持两边一致。

## 附：可直接复用/继承的资产

- **可平移的纯逻辑**：`ssh_command_parser.dart`(271)、`models/`(154)——算法与数据结构可照抄
- **行为契约**：现有 17 条测试（`window_metrics_test.dart`、`update_service_test.dart`）可作为原生版的验收标准
- **设计资产**：中文文案、交互流程、日志格式（LogBus 语义）、更新策略（API → github.com 降级）
- **必须重写**：全部 UI、dartssh2 封装、WebView 生命周期管理、更新器实现
