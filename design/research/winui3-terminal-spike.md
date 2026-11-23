# P0.5 技术验证报告（WinUI 3 / WebView2 / SSH.NET）

> 日期：2026-11-23　对应门禁 **G0.5**（`design/plans/winui3-acceptance-plan.md`）
> 结论：**终端方案 A 成立，按计划推进 P1**；SSH.NET 全部关键能力在本机验证通过。
> 遗留项都需要"用户自己的服务器"才能验（见第 5 节）。

---

## 1. 环境结论（与调研阶段的假设有出入，已修正）

| 项 | 调研时假设 | 实测 | 处理 |
|---|---|---|---|
| .NET SDK | 需安装 .NET 10 | 已用 `dotnet-install.ps1` 装到 `C:\Users\Administrator\.dotnet`（10.0.404，免管理员） | 构建脚本里显式用该路径的 `dotnet` |
| Windows SDK | 认为必需，且本机缺失 | **不需要**：本机 `C:\Program Files (x86)\Windows Kits` 只有 8.1/NETFX，但 C# WinUI 3 用 `dotnet build` 一次通过 | Windows SDK 仅 C++/MSIX 打包需要，本项目不涉及 |
| Visual Studio | 可选 | 未参与构建 | 只用命令行 |
| 自包含体积 | 预计 120~180MB | 元包 234MB；**改用组件包后 174MB**（Debug/Release 同量级，PDB 已在 Release 排除） | 见第 6 节 |
| WebView2 运行时 | Win11 自带 | 本机可用（已在 `EBWebView` 建目录并正常加载页面） | 发布时检测并提示 |

安装/构建命令（已跑通，供构建脚本复用）：

```powershell
# 一次性的 SDK 安装（免管理员）
curl -sSL https://dot.net/v1/dotnet-install.ps1 -o $env:TEMP\dotnet-install.ps1
powershell -ExecutionPolicy Bypass -File $env:TEMP\dotnet-install.ps1 -Channel 10.0 -InstallDir "$env:USERPROFILE\.dotnet"

# 构建
& "$env:USERPROFILE\.dotnet\dotnet.exe" build winui\SSHive.sln -c Debug
& "$env:USERPROFILE\.dotnet\dotnet.exe" test  winui\SSHive.sln -c Debug
```

---

## 2. 应用骨架（P0）

- `MainWindow`：自定义标题栏（40px 拖拽区）+ Mica + `NavigationView`（服务器/隧道/网页/终端/文件/日志）+ 底部状态条（版本、服务器数、隧道数）。
- 页面实例常驻 `Dictionary<tag, UIElement>`，切换导航不重建（等价 Flutter 版 `IndexedStack`）；这一点是"网页/终端/文件会话不被切走销毁"的前提。
- 日志页已可用：级别/标签过滤、诊断模式、复制（含环境头）、保存到 `%LOCALAPPDATA%\SSHive\logs`、跟随最新、计数。
- 启动页可用环境变量 `SSHIVE_START_PAGE=terminal` 指定（自动化/排障用）。
- **崩溃兜底**：`UnhandledException`/`AppDomain`/`UnobservedTask` 写入 `%LOCALAPPDATA%\SSHive\logs\crash.log`（GUI 无控制台，必须落盘）。

---

## 3. 终端宿主（WebView2 + xterm.js）

实现：`winui/src/SSHive.App/Terminal/`（`terminal.html` / `terminal.js` / `TerminalHost.xaml` / `TerminalMessages.cs`），
静态资源走虚拟主机 `https://terminal.sshive.local/`，仓库根目录的 `assets/xterm/*` 原样复用。

### 3.1 已验证（自检页 + UI 自动化 + 截图取证）

| # | 项目 | 证据 |
|---|---|---|
| 1 | xterm.js 渲染 | 页面出现彩色横幅、中文、宽字符、行号对齐 |
| 2 | 原生 → JS 字节 | 写入 398 字节后 `JS 已确认 1 批 / 398 字节`；写入 500 行 = **21633 字节 / 2 批**，ack 与总量一致 |
| 3 | JS → 原生输入 | 键盘输入逐字回显；`echo hi` 经 Input 事件回写显示 |
| 4 | **中文输入法** | 在终端内用拼音输入，IED 组合被 xterm 接收并上屏（实测把 `echo` 输入法组词成"恶臭"，即 IME 通路正常） |
| 5 | 滚轮 | 6 格滚动 → 内容从 478~500 行移到 464~487 行（约 13 行），方向正确、可调 `scrollSensitivity` |
| 6 | 尺寸同步 | `diag` 实测 `cols/rows`：96×24 → 117×28 → **127×32**；C# 侧收到 `PTY 尺寸 127×32` |
| 7 | 粘贴 | 系统剪贴板 → `base64` → `term.paste()`（bracketed paste 由 JS 侧决定）→ Input 事件 → 回显 |
| 8 | 焦点 | 点「聚焦终端」后 `document.activeElement = TEXTAREA.xterm-helper-textarea`，可直接打字 |
| 9 | 桥的可靠性 | 不再有任何"执行脚本"通道：Dart 时代的 `evaluateJavascript` 静默失效问题在架构上消失 |

### 3.2 发现并修复的问题

| 问题 | 现象 | 根因 | 修复 |
|---|---|---|---|
| `FitAddon` 取不到 | `cols/rows` 永远 80×24，窗口变化不重排 | xterm.js UMD 把插件挂在 `window.FitAddon.FitAddon`，移植时写成了 `window.FitAddon.Terminal` | `ctor(ns, name)` 兼容两种挂法；diag 增加 `fit:"ok"` |
| 启动后无法直接打字 | 首次进入终端，按键落到导航栏 | 页面 load 早于窗口激活完成，首个可聚焦控件（输入框）抢走焦点 | 窗口 `Activated` + load 后再要一次焦点（已加 `DispatcherQueue` 延迟重试） |
| `FocusManager.GetFocusedElement(XamlRoot)` 崩溃 | 启动即退出 | 页面尚未挂到 XAML 树时 `XamlRoot` 为 null | 判空 + try/catch；并加崩溃落盘 |
| `DispatcherQueueTimer` 二义性 | 编译失败 | `using Windows.System` 与 `Microsoft.UI.Dispatching` 同名类型 | 去掉 `using Windows.System`，`Launcher` 写全名 |
| `CoreWebView2EnvironmentOptions` 构造签名 | 编译失败 | WinRT 投影只有无参构造 + 属性 | 改为无参构造 + `AdditionalBrowserArguments` |

### 3.3 仍未验证（需真实 SSH 会话）

- vim/htop/tmux 等 TUI 的边框/撕裂/鼠标模式；
- 键盘快捷栏（Ctrl+C/D/L/Z）与终端内的 Ctrl 组合键冲突；
- 大流量（10MB+）下的背压与 UI 流畅度；
- **TextBox → 点击终端 → 中文输入**这条特定路径：已实现"不可见 IME 中转"绕法（`ImeRelay`），
  但目前只验证了"终端内输入法正常"，尚未验证"从输入框点过来"的场景（需要人工按验收矩阵 X 组确认）。

---

## 4. SSH.NET 2026.0.1 能力验证

测试目标：公共演示服务器 `test.rebex.net:22`（demo/password，仅用于协议验证）。

| 能力 | 结果 | 备注 |
|---|---|---|
| 连接 + 密码认证 | ✅ 6.9s（跨国/演示服务器，正常） | `SshClient.Connect()` |
| keyboard-interactive | ✅ 事件式 `AuthenticationPrompt` 回填 | 2026 版没有 `AutomaticPromptAnswer`，用事件 |
| 主机密钥 SHA256 | ✅ `SHA256:d7Te2DHmvBNSWJNBWik2KbDTjmWtYHe2bvXTMM9lVg4` | `HostKeyReceived.FingerPrintSHA256`，可直接存 TOFU |
| 执行命令 | ✅ `RunCommand` 返回 stdout/exit | 用于 dsh 发现 |
| SFTP | ✅ 列 `/`、`/pub`、`readme.txt` | `SftpClient.ListDirectory` |
| Shell + PTY | ✅ `CreateShellStream("xterm-256color",120,40,...)` | 拿到提示符、可执行命令 |
| **运行中改窗口尺寸** | ✅ `ChangeWindowSize(100,30,...)` 成功，随后命令输出正常 | 对应终端的 PTY 尺寸同步 |
| SOCKS5 动态转发 | ✅ 监听 + 握手成功（方法 5,0）；`CONNECT 127.0.0.1:22` 被演示服务器拒绝（rep=1） | 协议实现没问题，**是否有权限取决于服务器** |
| 本地端口转发 | ✅ 监听成功；连接后 banner 为空（演示服务器拒开 direct-tcpip） | 同上 |

### 4.1 用真实配置/真实服务器做的端到端验证（2026-11-23）

从旧版应用导入了真实配置（1 台服务器 + 3 条隧道 + 1 个网页标签），用导入后的
服务器与密码直连验证（不打印任何凭据）：

| 项 | 结果 |
|---|---|
| 连接耗时 | **298ms**（同一内网段） |
| 主机指纹 | 与旧版记录的 `SHA256:Pzc/vYGz…` **完全一致**（TOFU 迁移正确） |
| 执行命令 | `echo SSHIVE_OK; uname -a` → Ubuntu 22.04 / `super-Rack-Server` |
| SFTP | 登录并列出 `/home/chenweining-26` 下目录与文件 |
| Shell + PTY | 拿到提示符；`ChangeWindowSize(100,30)` 后 `stty size` 返回 **`30 100`**（尺寸同步端到端成立） |
| 本地隧道 | 目标端口被**正在运行的旧版应用**占用（同一本地端口），本轮未验证；切换后复测 |

> 结论：库能力齐全，剩下的都是"服务器策略/真实网络"层面的验证，放到 P1 与用户真实服务器一起做。

---

## 5. 迁移实测与剩余项

### 5.1 旧版配置迁移（已完成并用真实数据验证）

旧版实际格式与最初调研的假设不同，已按源码与真实文件修正：

- 文件：`%APPDATA%\com.chenwnx\SSHive\flutter_secure_storage.dat`（单文件，约 1.6KB）；
- 格式：**DPAPI(CurrentUser，无附加熵)** 包裹的 UTF-8 JSON（`key → value` 字符串映射），
  来自 `flutter_secure_storage_windows` 4.2.2 的 `DpapiJsonFileMapStorage`；
- 服务器 JSON 里带着 `password/privateKey/passphrase`，导入后立即拆到 `secrets.dat`，
  `settings.json` 中不出现任何凭据；
- 旧文件**只读不改**，导入幂等（按 id 去重）。

真实数据导入结果：**1 台服务器、3 条隧道（15096→4096、25808→25808、3080→dsh-web）、
1 个网页标签、4 项偏好**；`secrets.dat` 310 字节（DPAPI）。

### 5.2 仍需验证（不阻塞 P1）

1. **隧道/SOCKS5 到内网目标**：本轮因旧版应用正占用同一本地端口（15096/25808/3080）未能绑定；
   关闭旧版或改用其他本地端口后复测；
2. **TUI**（vim/htop/tmux）在真实 PTY 下的渲染与鼠标模式；
3. 原生 `TermControl`（方案 B）时间盒评估——A 已满足需求，暂缓。

## 6. 包体积与依赖

- 只引用组件包（`Microsoft.WindowsAppSDK.Base/Foundation/InteractiveExperiences/WinUI/DWrite/Runtime`），
  不用元包（元包会带 AI/ML/Search/Widgets，234MB → 174MB）。
- 174MB 是 win-x64 自包含全量（.NET 运行时 + WinAppSDK 运行时 + WebView2Loader + 语言资源）。
  后续可做的裁剪（记录为优化项，不阻塞）：
  - 删除未用语言的卫星资源目录（约 4~5MB）；
  - 评估 `PublishSingleFile`（首次启动解压，不减体积）；
  - 评估裁剪 WinAppSDK 中未用组件（风险高，收益有限）。

---

## 7. 结论与下一步

**G0.5（WebView/终端/SSH 库）判定：通过（受限于公共测试服务器）。**
按计划进入 **P1：SSH 核心 + 服务器/隧道/导入页**，同时把构建脚本与 README 补齐。
P3 实现终端时，把自检页替换为真实会话页，`TerminalHost` 保持不变。
