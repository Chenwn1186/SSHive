# PC 端迁移到 WinUI 3：技术路线调研

> 日期：2026-11-23　范围：`D:\FlutterProjects\SSHive`（Android 保留 Flutter，Windows 改为 WinUI 3）
> 本文只回答"用什么、为什么、风险在哪"；执行步骤见 `design/plans/winui3-migration-plan.md`，
> 放行标准见 `design/plans/winui3-acceptance-plan.md`。

---

## 0. 结论（先看这一页）

| 决策项 | 选择 | 依据 | 主要风险 |
|---|---|---|---|
| UI 框架 | **WinUI 3（Windows App SDK 2.7.0 stable）** | 2026-11-17 最新稳定版；WinUI 主干已于 2026-08 在 GitHub 开源；Fluent/Mica/原生窗口能力最完整 | 2.x 大版本较新（2026-04 起），踩到框架 bug 时只能等官方修复 |
| 语言/运行时 | **C# / .NET 10（LTS）** | 本机现有 .NET 9 SDK 已于 2026-05 停止支持；WinAppSDK 2.x 明确支持 .NET 8/9/10 | 需安装 .NET 10 SDK（本机当前只有 9.0.312） |
| 打包形态 | **Unpackaged + self-contained + 绿色包** | 与现有发布方式（zip + 覆盖助手）完全一致，代价只是体积增加；支持 `PublishSingleFile` | 首次启动解压/体积增大；无包标识（不需要） |
| 进程内架构 | **WinUI 3 + CommunityToolkit.Mvvm**（Repository/Service 分层，无第三方 DI 框架） | 单人项目，减少黑盒；`ObservableObject`/`RelayCommand` 足够 | 无明显风险 |
| SSH / SFTP | **SSH.NET 2026.0.1** | 唯一同时具备：SFTP、keyboard-interactive、私钥（含口令）、`ForwardedPortLocal`、**`ForwardedPortDynamic`（SOCKS4/5）**、`ShellStream.ChangeWindowSize()`、`HostKeyReceived.FingerPrintSHA256` | 同步式 API 需用 `Task.Run`/`IAsyncResult` 包装，不能阻塞 UI 线程 |
| 终端 | **SSH PTY → xterm.js（WebView2 承载）**，接口预留可替换 | 现有 xterm.js 资产/桥协议/踩坑结论可直接复用；WebView2 本来就为"网页"功能必须内置，不引入新依赖 | WebView2 的 IME/焦点在 WinUI 3 下仍有已知问题，需早期验证 + 已公开的绕法 |
| 终端备选 | 原生 `TermControl`（社区封装 `XamlToolkit.WinUI.Terminal`） | Windows Terminal 官方渲染内核，真正原生、无 Chromium | 2026-08 才发布、0 star、需自行实现 `IControlSettings` 等接口；只作为 P0.5 时间盒评估 |
| 内嵌网页 | **WebView2（`Microsoft.UI.Xaml.Controls.WebView2`）** | 与现网 WebView2 行为一致；可直接设置 `--disable-features=HttpsUpgrades`、共享 UserDataFolder 保留登录态 | TextBox→WebView2 点击后中文输入法失效（有官方 issue，绕法已知） |
| 代码/文本预览 | **原生虚拟化只读 CodeViewer + TextMateSharp 语法高亮** | 避免"每个预览都开一个 Chromium"；大文件可控 | 需自研渲染（约 2~4 人日），超长行/超宽字符要单独处理 |
| Markdown 预览 | **复用 `assets/md_viewer`（markdown-it + KaTeX）走 WebView2**（默认）；原生 `Anan.Controls.MarkdownTextBlock` 作为候补 | 公式/表格/脚注与现网 100% 一致，零重写；原生控件 2026-11-20 才发布，过新 | 预览页多一个 WebView 实例（可复用单实例） |
| 配置与凭据 | **JSON（`%LOCALAPPDATA%\SSHive\`）+ DPAPI(CurrentUser) 加密的 `secrets.dat`** | DPAPI 无额外依赖、无需管理员权限；与旧版 AES-GCM 文件一一对应，便于一次性迁移 | DPAPI 绑定用户账户：换用户/重装系统后密文不可解（与旧版 Credential Manager 同级） |
| 更新 | **沿用 GitHub Releases + robocopy 助手脚本** | 逻辑已在 `update_service.dart` 验证过；WinUI 版继续用 `sshive.exe`/同名 zip，旧版可原地升级 | 更新失败无回滚（现有版本同样没有） |
| 版本号 | **从 2.0.0 起与 Android 同步** | 避免 `/releases/latest` 的 tag 对两端产生歧义 | 需要一次 Android 端版本跳号 |

**一句话结论**：路线可行，工作量集中在"6 个页面 + 1 个终端宿主 + 1 个文件浏览器"，
不必重写 SSH 协议栈，也不必重写终端模拟器；**最大的两个不确定性是 WebView2 在 WinUI 3 下的输入法/焦点
行为，以及本机构建链是否齐备**，因此计划把这两件事放在 P0/P0.5 先证伪。

---

## 1. 现状盘点（决定成本的事实）

自有代码（`lib/`，32 个文件 / 约 10.4k 行，2026-10 审计口径）中与 WinUI 迁移直接相关的实测行数：

| 文件 | 行数 | 迁移性质 |
|---|---:|---|
| `lib/ui/remote_file_tabs_page.dart` | 1,671 | 重写；SFTP 树/多标签/预览/下载/属性，工作量最大 |
| `lib/ui/home_page.dart` | 1,363 | 重写为 NavigationView 壳 + 6 个页面 + 日志页 |
| `lib/ui/web_tabs_page.dart` | 788 | 重写；WebView2 多标签 + dsh 发现弹窗 |
| `lib/services/update_service.dart` | 712 | 逻辑平移（C# 更简单） |
| `lib/services/terminal_manager.dart` | 676 | 重写为"PTY 字节搬运 + 桥"，公开行为不变 |
| `lib/services/web_session_manager.dart` | 302 | 平移 |
| `lib/services/ssh_session.dart` | 293 | 换 SSH.NET 重写，状态机语义保留 |
| `lib/services/ssh_command_parser.dart` | 271 | **纯逻辑，逐行平移**（16 个用例已就绪） |
| `lib/services/dsh_discovery.dart` | 228 | 平移（正则/端口探测/隧道拉起） |
| `lib/services/secure_store.dart` | 219 | 平移 + 换加密实现 + 兼容旧文件 |
| `lib/services/app_state.dart` | 232 | 平移为 `ConnectionCoordinator` |
| `lib/services/tunnel_runtime.dart` | 178 | 平移（SSH.NET `ForwardedPortLocal`） |
| `lib/services/log_bus.dart` | 159 | 平移（环形 4000 条、120ms 合并刷新） |
| `lib/models/*` + `lib/main.dart` | 280 | 平移 |

**可以继承的资产**（比代码更值钱）：

1. **`assets/xterm/` 的 xterm.js 6.0.0 + addons**（离线、MIT、已核对过 sha256）；
2. **桥协议与踩坑结论**：`design/research/xterm-terminal-migration.md` 里那条"不要再走 `evaluateJavascript`，
   Dart→JS 用原生 web message"的结论，在 WinUI 下**天然成立**（`postWebMessageAsJson` 是 CoreWebView2 的一等 API）；
3. **`assets/md_viewer/`（markdown-it + KaTeX + highlight.js）**：Markdown 预览可原样用；
4. **测试契约**：`test/` 下 5 个文件约 40 个用例（parser 16、dsh 8、解码 7、更新 9、窗口度量 1），
   其中 parser/dsh/更新/解码可直接翻译成 xUnit 作为回归门禁；
5. **发布流程**：`build_windows.ps1`（部署/打包/保留 WebView2 数据目录）与更新助手脚本；
6. **文案与交互**：全部中文文案、错误提示、日志格式、dsh token 刷新规则。

**必须放弃的**：`third_party/flutter_inappwebview_windows`（26.5k 行 C++）、`re_editor`（14.5k 行）、
`kterm`（已不在依赖图）、以及 `windows/runner/main.cpp` 里那条 `COREWEBVIEW2_FORCED_HOSTING_MODE` 补丁——
在原生宿主里，输入由系统直接投递给 WebView2，不再需要这套补丁。

---

## 2. 为什么是 WinUI 3（而不是 WPF / Avalonia / MAUI）

| 维度 | WinUI 3 | WPF | Avalonia | MAUI |
|---|---|---|---|---|
| 是否"最新 Windows 原生" | ✅ 官方主推，Fluent/Mica/新控件首发 | ⚠️ 仍在维护但不再演进 UI | ⚠️ 跨平台，Windows 上是自绘 | ⚠️ Windows 后端也是 WinUI 3，但多一层抽象 |
| 与 Windows 集成（WebView2/AppWindow/DPI/输入法） | 最好，问题最少 | 需 XAML Islands，反而更绕 | 自绘输入法/IME 路径自有坑 | 依赖 WinUI 3，且移动端语义干扰 |
| 终端/网页的 WebView2 宿主 | 官方 `WebView2` 控件，输入法问题有公开绕法 | 官方控件成熟 | 有 WebView 但非 WebView2 原生 | 支持但间接 |
| 生态与文档（2026） | 强，且已开源 | 稳定但停滞 | 中 | 弱于 WinUI |
| 迁移收益（相对 Flutter） | 原生窗口/DPI/IME/多屏/滚轮全部归位 | 同类收益 | 同类收益 | 收益最小 |

结论：既然目标是"PC 端用 Windows 原生"，就一步到 WinUI 3；WPF 只是"另一个自绘框架"，
Avalonia/MAUI 会把跨平台抽象再带回来（而我们 Android 已用 Flutter，不需要第三套跨平台）。

---

## 3. 平台与工具链现状

| 项 | 现状（本机实测/查证） | 结论 |
|---|---|---|
| Windows App SDK | 最新稳定 **2.7.0**（2026-11-17）；2.x 从 2.0（2026-04-29）起用语义化版本；最低支持 **Win10 1809（17763）** | 用 2.7.0 |
| WinUI 开源状态 | 2026-08 起主干开发已在 GitHub 公开（PR 仍以微软为主） | 可跟踪 issue/源码定位问题 |
| .NET SDK | 系统只有 9.0.312（已过支持期）；已补装 **10.0.404** 到 `%USERPROFILE%\.dotnet`（免管理员） | 用 10.0（LTS） |
| Visual Studio | `D:\Program Files\Microsoft Visual Studio\2022\Community`（MSVC 14.44，Flutter Windows 构建在用） | 可作为备选 IDE；命令行 `dotnet build` 即可，不必装 VS 模板 |
| Windows SDK | 默认位置 `C:\Program Files (x86)\Windows Kits\10` **未发现**（需 shell 复核） | 缺失则安装 Windows SDK 10.0.26100+（WinAppSDK 需要 Windows SDK 才能编译） |
| 构建方式 | 官方 FAQ：WinUI 3 **不需要 Visual Studio**，`dotnet build` 即可；模板可用 `winapp new` 或手写 csproj | 采用命令行构建 + 一个 ps1 一键脚本 |
| 运行依赖 | unpackaged + `WindowsAppSDKSelfContained=true` 可免装 Windows App Runtime | 与绿色包一致 |
| 发布 | unpackaged + self-contained 支持 `PublishSingleFile`（1.5+） | 首版仍用文件夹 + zip（便于增量替换），不启用单文件 |

> 注：WinAppSDK 2.x 与 Windows SDK 相互独立，"用 2.7 的 SDK"不代表要装 Windows 11 的 SDK 才能跑 Win10；
> 但**编译**需要本机有 Windows SDK 头/库/工具。

---

## 4. 关键组件选型

### 4.1 SSH / SFTP：SSH.NET 2026.0.1

需要覆盖现网 `dartssh2` 的全部能力，逐项对照：

| 现网能力 | SSH.NET 对应 | 状态 |
|---|---|---|
| 密码认证 | `PasswordAuthenticationMethod` | ✅ |
| keyboard-interactive（部分服务器只支持） | `KeyboardInteractiveAuthenticationMethod` | ✅ |
| 私钥（PEM，含口令） | `PrivateKeyFile(stream, passphrase)` | ✅ |
| 主机密钥 TOFU（`SHA256:` 指纹） | `HostKeyReceived` + `FingerPrintSHA256` | ✅ 字段同名，可直接存 |
| keepalive | `ConnectionInfo.Timeout` + 自建定时 `SendKeepAlive()` | ✅（需自己起 Timer，与现网语义一致） |
| 断线自动重连（2/5/10/30s 退避） | 自建状态机（现网逻辑照搬） | ✅ |
| 本地端口转发 | `ForwardedPortLocal("127.0.0.1", localPort, host, port)` | ✅ |
| SOCKS5 动态代理 | `ForwardedPortDynamic(port)`（内置 SOCKS4/5） | ✅ |
| SFTP 列目录/下载/上传/改名/删除/属性 | `SftpClient`（`ListDirectory`/`DownloadFile`/`RenameFile`/`Delete`/`GetAttributes`） | ✅ |
| 执行远端命令（dsh 发现） | `SshClient.RunCommand` | ✅ |
| 交互式 shell + PTY + 改窗口尺寸 | `CreateShellStream(...)` + **`ShellStream.ChangeWindowSize()`** | ✅（早期版本缺此 API，2026 版已有） |

备选 `Tmds.Ssh`（异步更优雅、`StartSocksForwardAsync`/`OpenTcpConnectionAsync`/`SetTerminalSize` 齐全），
但 SSH.NET 的 SFTP 与文档生态更成熟，且**同步 API 用 `Task.Run` 包装的成本极低**，故选 SSH.NET。
（若实现中发现 SSH.NET 的 keepalive/重连语义不好控，可在 `ISshConnection` 接口后替换成 `Tmds.Ssh`，不影响 UI。）

### 4.2 终端（本次最大的技术分叉，单独在第 5 节展开）

### 4.3 网页：CoreWebView2

现网为了"隧道里跑明文 http"做了两件事，在 WinUI 下等价实现：

1. 全局环境参数 `--disable-features=HttpsUpgrades`（`CoreWebView2EnvironmentOptions.AdditionalBrowserArguments`）；
2. 固定 `UserDataFolder`，Cookie 才能跨启动保留 —— **并直接指向旧版目录**以继承登录态：
   `<安装目录>\sshive.exe.WebView2`（存在则用，不存在则用 `%LOCALAPPDATA%\SSHive\EBWebView`）。

已知问题与绕法（必须写进实现）：

- **TextBox → WebView2 鼠标点击后中文输入法失效**（WinUI 3 + WebView2，2026-11 仍有报告）。
  绕法：在 WebView2 同层放一个 1×1 不可见 `ContentControl`，`GettingFocus` 时先过一次它再 `Focus()` WebView2。
- **同一进程两个顶层窗口共享 UserDataFolder 时 IME 候选框跑到屏幕左上角**（WebView2Feedback #5799，2026-11 仍 open）。
  我们的形态是**单窗口多控件**，预期不触发；P0.5 必须实测。
- 不设置 `COREWEBVIEW2_FORCED_HOSTING_MODE`：WinUI 的 WebView2 控件自带窗口/合成宿主，输入由系统投递。

### 4.4 文件与预览

- **文件树/标签/操作**：`TreeView`（懒加载）+ `TabView`；`ContentDialog` 做新建/改名/删除确认/属性。
- **代码/文本预览**：自研 `CodeViewer`（`ItemsRepeater` + 逐行 `TextBlock`/`RichTextBlock`，
  只对可视行做 `TextMateSharp` 分词），>2MB 或超长行自动降级为纯文本；编码用
  `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` + 现有 UTF-8/GBK/BOM 探测规则。
- **图片预览**：`Image` + `ScrollViewer`（缩放/平移），远端字节流直接 `BitmapImage.SetSource`。
- **Markdown**：默认复用 `assets/md_viewer`（markdown-it + KaTeX + highlight.js）在 WebView2 中渲染，
  与现网像素级一致；原生 `Anan.Controls.MarkdownTextBlock`（Markdig + 公式）作为后续替换项。

### 4.5 配置与凭据

| 数据 | 位置 | 保护 |
|---|---|---|
| 服务器/隧道/设置 | `%LOCALAPPDATA%\SSHive\settings.json` | 明文（与现网"整包加密"不同，敏感字段已拆出） |
| 密码/私钥/口令 | `%LOCALAPPDATA%\SSHive\secrets.dat` | **DPAPI(CurrentUser)** 包裹的 JSON：`{serverId: {password, privateKey, passphrase}}` |
| 旧版数据 | `%APPDATA%\com.chenwnx\SSHive\sshive_VGhpcyBpcyB0aGUgcHJlZml4IGZv_*.secure` | **AES-128-GCM**（16 字节密钥、12 字节 nonce、16 字节 tag），密钥在 Windows 凭据管理器 `key_sshive_VGhpcyBpcyB0aGUgcHJlZml4IGZv_` |

**旧数据迁移**（一次性、可重复执行、失败不阻断启动）：
读取旧 `.secure` 文件 → `CredReadW` 取 AES 密钥 → GCM 解密（nonce 12B + tag 16B + ciphertext，尾部含 `\0`）
→ 解析 `sshagent_servers` / `sshagent_tunnels` / 各设置键 → 写入新格式 → 旧文件改名 `.migrated`（不删除，
便于回退）。密钥缺失/解密失败只记日志，仍可手动重新添加服务器。

### 4.6 更新与分发

- 版本来源：程序集 `FileVersion`（不再需要 Flutter 的 `fallbackVersion` 常量）。
- 检查：`api.github.com/releases/latest` → 失败降级到 `github.com` 302 + `expanded_assets` 解析（逻辑照搬）。
- 应用：下载 zip → `tar -xf`（失败退 `Expand-Archive`）→ 校验 `sshive.exe` 存在 → 写 `apply_update.cmd`
  （等 PID 退出 → `robocopy /MIR` 排除 WebView2 数据目录 → 重启 → 清理）→ `exit`。
- **关键兼容结论**：新版本继续叫 `sshive.exe`、绿包继续叫 `SSHive-Windows-x64.zip`、解包根目录继续有
  `sshive.exe`，则**现有 Flutter 版可以用自己的更新器直接升级到 WinUI 版**（一次性迁移通道），
  之后由 WinUI 版的同一套逻辑继续更新。

---

## 5. 终端：两条路线与取舍

### 5.1 可选项（2026-11 实测存在的库）

| 方案 | 形态 | 成熟度 | 评价 |
|---|---|---|---|
| **A. xterm.js in WebView2** | SSH PTY 字节 → `postWebMessageAsJson` → xterm.js 渲染 | 生产级（xterm.js 6.0、现网已跑） | 复用现有资产与协议；WebView2 本来就是运行依赖；问题集中在 IME/焦点（有绕法） |
| B. `XamlToolkit.WinUI.Terminal` | 封装 Windows Terminal 官方 `TermControl`（基于 v1.25 源码），MIT，预编译 x64/x86/ARM64 | 2026-08 首发，0 star，需自行实现 `IControlSettings`/`ICoreSettings`/配色接口，且以 WinAppSDK 1.8 为基线 | 真正的原生终端内核（与 Windows Terminal 同款渲染/宽字符/性能）；不确定性高 |
| C. `LoomTerminal.WinUI` | C# 逐行移植 xterm.js + Win2D 渲染 | `0.1.0-alpha`，目标 .NET 11 | 现在不可用，作为 6~12 个月后的观察项 |
| D. `EasyWindowsTerminalControl.WinUI` | 用 HwndHost 把 Terminal 的 WPF/UWP 控件塞进 WinUI | alpha，自述"非常不官方" | airspace 限制明显，不选 |

### 5.2 推荐：A 落地，B 作为时间盒评估

理由（按权重）：

1. **输入法/滚轮/焦点的真正病根在 Flutter 插件的转发层**。原生宿主里 `WebView2` 直接吃 Windows 输入，
   现网那套"倍率换算 + `SendScroll` + `callHandler('__focus')`"的补丁全部不需要；
   剩下的 IME 问题有公开绕法且可自动化回归。
2. **WebView2 不是新增依赖**——"网页"功能必须内置 WebView2；终端复用它，边际成本只有内存。
3. **风险对称性**：B 的失败模式是"第三方原生包在 WinAppSDK 2.7 下编不过/崩溃/IME 更差"，一旦踩到，
   排查成本是整个 C++ 终端内核；A 的失败模式是已知的少数输入法边角，且有确定绕法。
4. **可替换**：`ITerminalSurface`（写入字节/尺寸变化/焦点/粘贴/主题）抽出后，B 只是另一个实现，
   P6 想换随时换，不影响 SSH 侧。

**P0.5 时间盒**：用半天在 WinUI 壳里跑通"假 PTY → xterm.js"，实测
① 键盘直输 ② 中文输入法（微软拼音）候选框位置 ③ 滚轮一格一行 ④ 复制/粘贴（含 bracketed paste）
⑤ 标签切换后直接打字。①~⑤ 全过 = 按 A 推进；③/⑤ 挂 = 同一天补绕法；IME 彻底不可用才启用 B。

### 5.3 A 的工程形态

- 每个终端标签一个 `WebView2`（与现网 1:1，行为最接近），`GetAvailableBrowserVersionString` 缺失时给出明确提示；
- 页面从本地资产加载：`SetVirtualHostNameToFolderMapping("sshive.local", <assets>/terminal, DenyCors)`
  → `https://sshive.local/terminal.html`（无需网络、可加 CSP）；
- 协议**沿用现有信封**：`{"t":"d","v":"<base64>"}` / `{"t":"p",...}` / `{"t":"c","v":"focus|fit|...|ping|diag"}`，
  JS→原生仍走 `window.chrome.webview.postMessage`；
- 背压：待发送 >512KB 暂停 SSH 流，<64KB 恢复（现网阈值直接沿用）；
- PTY 尺寸：JS `fit` 后回报 cols/rows → `ShellStream.ChangeWindowSize(cols, rows, pxW, pxH)`。

---

## 6. 代码映射（Dart → C#）

| 现网模块 | WinUI 侧 | 说明 |
|---|---|---|
| `models/server_config.dart` | `SSHive.Core/Models/ServerConfig.cs` | JSON 字段名保持一致（`authType`/`hostFingerprint`/`socksPort`…） |
| `models/tunnel_config.dart` | `Models/TunnelConfig.cs` | 同上；`summary` 保留 |
| `ssh_command_parser.dart` | `Ssh/SshCommandParser.cs` | 逐行翻译，16 个用例做 xUnit 等价断言 |
| `ssh_session.dart` | `Ssh/SshSession.cs` | `ISshSession` 接口；TOFU/keepalive/重连/SOCKS5 |
| `tunnel_runtime.dart` | `Tunnels/TunnelRuntime.cs` | `ForwardedPortLocal` + 连接计数 |
| `app_state.dart` | `AppState.cs` | 事件改为 `PropertyChanged`/`event` |
| `log_bus.dart` | `Logging/LogBus.cs` | 4000 条环形 + 120ms 合并 + `verbose`/`droppedTrace` |
| `secure_store.dart` | `Storage/ConfigStore.cs` + `SecretStore.cs` + `LegacyFlutterStore.cs` | 见 4.5 |
| `dsh_discovery.dart` | `Dsh/DshDiscovery.cs` | 正则与端口探测逻辑不变 |
| `update_service.dart` | `Update/UpdateService.cs` + `UpdateScript.cs` | 版本比较/降级路径/助手脚本（纯 ASCII） |
| `terminal_manager.dart` | `Terminal/TerminalSession.cs` + `TerminalHost.cs` | 见 5.3 |
| `web_session_manager.dart` | `Web/WebSessionManager.cs` | 保活/持久化/token 刷新 |
| `file_browser_controller.dart` + `remote_file_tabs_page.dart` | `Files/SftpBrowser.cs` + `Views/FilesPage.xaml` | 树/标签/预览/操作 |
| `xterm_page.dart`（HTML 生成） | `Assets/terminal/*`（静态文件） | 去掉 Dart 模板拼接 |
| `assets/md_viewer/*` | 原样复用 | 通过虚拟主机映射加载 |

---

## 7. 风险清单

| # | 风险 | 可能性 | 影响 | 缓解 |
|---|---|---|---|---|
| 1 | 本机缺 .NET 10 / Windows SDK，构建链起不来 | 高（已确认 .NET 仅 9.0） | 阻塞全部工作 | P0 第一步装齐；本机 VS2022 已含 MSVC，Windows SDK 可用 VS Installer 勾"Windows SDK" |
| 2 | WinUI 3 + WebView2 输入法/焦点异常 | 中 | 终端体验 | P0.5 先验；文中两条已知绕法；终端作为独立 `ITerminalSurface` 可换 B |
| 3 | `XamlToolkit.WinUI.Terminal` 不可用/不兼容 | 中 | 只影响"可选升级" | 它就是可选路线；不影响 A |
| 4 | SSH.NET 同步 API 阻塞 UI | 中 | 卡顿/RPC | 所有网络操作 `Task.Run` + `CancellationToken`；每阶段做"UI 不卡"验收项 |
| 5 | 自包含包体积（预计 120~180MB） | 高 | 分发 | 与 Flutter 版（约 60~90MB）对比；可裁剪 PDB/未用商店组件；必要时转 `PublishSingleFile` |
| 6 | WinAppSDK 2.x 新 bug（2.6.5 才修掉"多显卡/多显示器下渲染损坏"，说明 2.x 早期存在此类问题） | 中 | 偶发 | 固定小版本号，升级需过 G6 回归；出问题可回退 2.0.x/1.8.x |
| 7 | 旧数据迁移失败导致配置/登录态丢失 | 中 | 用户信任 | 迁移只读旧文件、失败不阻断；提供"导出诊断日志"；发布前用真实旧数据演练 |
| 8 | 双栈长期漂移（Android 与 Windows 行为不一致） | 高 | 维护成本 | 共享"行为契约"文档 + 同一份 JSON 字段 + 同一套发布流程；新功能先定契约再双端实现 |
| 9 | 安装目录被旧版文件污染 | 中 | 启动失败 | 更新助手 `robocopy /MIR` + 首次启动清理旧 Flutter DLL（白名单外不删数据目录） |
| 10 | 单人项目工期失控 | 高 | 进度 | 阶段门禁 + 每阶段可运行交付；P0/P0.5 失败即停并重估 |

---

## 8. 本次明确不做

- 不改 Android 端功能、不删 Flutter 代码、不迁 iOS/macOS；
- 不新增产品功能（保持 README 功能集 1:1），只做"桌面化"必要的交互（快捷键、右键菜单、可调整分栏）；
- 不做 MSIX/Store/自动开机自启；
- 不接入第三方 DI/日志框架（`Microsoft.Extensions.*` 仅在必要时）；
- 不做原生 TermControl/C++ 终端内核的自研（有现成库才评估）；
- 不重写 `assets/xterm`、`assets/md_viewer` 的 JS（除终端宿主页面的桥接脚本）。

---

## 9. 参考（按引用顺序）

- Windows App SDK 2.0/2.7 release notes — https://learn.microsoft.com/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-2-0
- Windows App SDK 1.8 release notes（WebView2/焦点修复参考） — https://learn.microsoft.com/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-8
- 支持的 Windows 版本 — https://learn.microsoft.com/windows/apps/windows-app-sdk/support
- WinUI 3 in WinAppSDK 2.7.0 — https://github.com/microsoft/microsoft-ui-xaml/releases/tag/winui3%2Frelease%2F2.7.0
- WinUI 开源进度 — https://github.com/microsoft/microsoft-ui-xaml/discussions/10700
- 版本关系（Windows SDK / WinAppSDK / OS） — https://learn.microsoft.com/windows/apps/get-started/versioning-overview
- WinUI 3 命令行构建（无需 VS） — https://learn.microsoft.com/windows/apps/get-started/windows-developer-faq
- Unpackaged 分发与 self-contained/单文件 — https://learn.microsoft.com/windows/apps/package-and-deploy/unpackage-winui-app
- SSH.NET（端口转发/SFTP/指纹） — https://github.com/sshnet/SSH.NET/ ；`ShellStream.ChangeWindowSize` — https://sshnet.github.io/SSH.NET/api/Renci.SshNet.ShellStream.html
- SSH.NET 动态转发实现（SOCKS4/5） — https://deepwiki.com/sshnet/SSH.NET/5.1-port-forwarding
- Tmds.Ssh（备选，TerminalSize/SetTerminalSize） — https://tmds.github.io/Tmds.Ssh/api/Tmds.Ssh.RemoteProcess.html
- Windows Terminal 控件现状（WPF/UWP 封装、WinUI3 缺口） — https://github.com/microsoft/terminal/issues/6999
- `XamlToolkit.WinUI.Terminal`（TermControl 的 WinUI 3 封装） — https://github.com/lgztx96/XamlToolkit.WinUI.Terminal
- `LoomTerminal`（原生 xterm.js 移植，alpha） — https://github.com/adgranger/LoomTerminal
- `LoomEditor`（Monaco 移植，pre-alpha） — https://github.com/adgranger/LoomEditor
- `Anan.Controls.MarkdownTextBlock`（Markdig + 公式，2026-11） — https://github.com/Ansherly/Anan.Controls.MarkdownTextBlock
- WebView2 宿主模式（Windowed / Window-to-Visual / Visual） — https://github.com/MicrosoftDocs/edge-developer/blob/main/microsoft-edge/webview2/concepts/windowed-vs-visual-hosting.md
- WinUI 3 WebView2 中文输入法失效的绕法（2026-11） — https://qiita.com/Mimumumimu/items/525090b30f267262b1b9
- WebView2 双窗口 IME 候选框错位（open） — https://github.com/MicrosoftEdge/WebView2Feedback/issues/5799
