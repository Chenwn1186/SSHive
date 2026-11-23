# WinUI 3 迁移计划（PC 端）

> 配套文档：技术路线 `design/research/winui3-migration-research.md`，
> 放行标准 `design/plans/winui3-acceptance-plan.md`。
> 目标仓库：`D:\FlutterProjects\SSHive`（Android 继续用 Flutter，Windows 用 WinUI 3）。

---

## 1. 目标与非目标

**目标**

1. Windows 端用 WinUI 3（Windows App SDK 2.7.0）重写，功能与现有 Flutter 版 **1:1 对齐**；
2. 现有用户的**服务器/隧道配置、密码私钥、网页登录态**在升级后可继续使用；
3. 保持"绿色包 + 应用内自更新"的发布方式，且**旧版应用能用自己的更新器一键升到新版**；
4. Android 端代码与发布不受影响，两端共用同一套数据语义与版本号。

**非目标**（本阶段不做，见调研第 8 节）

- 不改 Android 功能、不重写 xterm.js / markdown-it 资产、不新增产品功能、不做 MSIX/Store、不自研终端内核。

---

## 2. 交付物与仓库布局

```
D:\FlutterProjects\SSHive\
├─ lib\ ...                      # Flutter（Android）；Windows 构建在切换完成后停用
├─ assets\
│  ├─ xterm\                     # 原样复用（终端）
│  └─ md_viewer\                 # 原样复用（Markdown）
├─ design\
│  ├─ research\winui3-migration-research.md
│  └─ plans\winui3-migration-plan.md / winui3-acceptance-plan.md
└─ winui\                        # 新增：PC 端 WinUI 3 解决方案
   ├─ SSHive.sln
   ├─ Directory.Build.props      # 语言版本 / Nullable / 警告即错误（Core 与 App）
   ├─ Directory.Packages.props   # 中央包版本（单一事实来源）
   ├─ src\
   │  ├─ SSHive.Core\            # 纯 .NET 库：模型/SSH/隧道/存储/日志/更新/SFTP（无 WinUI 依赖）
   │  ├─ SSHive.App\             # WinUI 3 应用：壳 + 页面 + 控件 + ViewModel
   │  └─ SSHive.Tests\           # xUnit：逻辑回归 + 契约测试
   ├─ build\
   │  ├─ build_windows.ps1       # 构建 → 部署 → 打包 → 启动（对齐现有脚本行为）
   │  └─ deploy_local.ps1        # 仅部署（调试用）
   └─ docs\README-winui.md       # 构建/调试/发布说明（中文）
```

关键工程属性（`SSHive.App.csproj`）：

```xml
<TargetFramework>net10.0-windows10.0.26100.0</TargetFramework>
<SupportedOSPlatformVersion>10.0.19041.0</SupportedOSPlatformVersion>
<OutputType>WinExe</OutputType>
<AssemblyName>sshive</AssemblyName>      <!-- 产出 sshive.exe：沿用旧名，保证更新器/部署脚本兼容 -->
<RootNamespace>SSHive.App</RootNamespace>
<WindowsPackageType>None</WindowsPackageType>
<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>
<SelfContained>true</SelfContained>
<RuntimeIdentifier>win-x64</RuntimeIdentifier>
<ApplicationManifest>app.manifest</ApplicationManifest>  <!-- PerMonitorV2 DPI + longPathAware -->
<Nullable>enable</Nullable>
<Version>2.0.0</Version>
```

依赖（`Directory.Packages.props` 统一版本）：

| 包 | 版本基线 | 用途 |
|---|---|---|
| `Microsoft.WindowsAppSDK` | 2.7.0 | WinUI 3 / 窗口 / 控件 / WebView2 |
| `Microsoft.Windows.SDK.BuildTools` | 10.0.26100.x | 构建工具（避免依赖 VS 组件） |
| `CommunityToolkit.Mvvm` | 8.x | `ObservableObject` / `RelayCommand` |
| `SSH.NET` | 2026.0.1 | SSH / SFTP / 端口转发 / SOCKS5 |
| `TextMateSharp` + `TextMateSharp.Grammars` | 最新稳定 | 代码高亮分词 |
| `System.Text.Encoding.CodePages` | 10.x | GBK/GB18030 解码 |
| `Markdig` | 0.3x | 仅在启用原生 Markdown 时需要（默认走 WebView2，不引） |
| `xunit` + `xunit.runner.visualstudio` + `Microsoft.NET.Test.Sdk` | 最新稳定 | 测试 |

---

## 3. 目标架构

```
┌──────────────────────────── SSHive.App (WinUI 3) ────────────────────────────┐
│ MainWindow（自定义标题栏 + Mica + NavigationView 6 区 + 底部状态条）          │
│  ├ ServersPage   ├ TunnelsPage   ├ WebTabsPage   ├ TerminalTabsPage           │
│  ├ FilesPage     └ LogsPage      （页面实例常驻，切换不销毁 = 现网 IndexedStack）│
│  └ Controls: WebTabHost / TerminalHost(xterm.js) / CodeViewer / MarkdownView  │
└───────────────┬───────────────────────────────────────────┬──────────────────┘
                │ ViewModel (CommunityToolkit.Mvvm)          │ WebView2 (CoreWebView2)
┌───────────────▼───────────────────────────────────────────▼──────────────────┐
│ SSHive.Core                                                                  │
│  AppState ─ SshSession(ISshClient) ─ TunnelRuntime ─ DshDiscovery             │
│  SftpBrowser ─ ConfigStore/SecretStore/LegacyFlutterStore ─ LogBus           │
│  UpdateService/UpdateScript ─ SshCommandParser ─ TextDecoder ─ VersionCompare │
└──────────────────────────────────────────────────────────────────────────────┘
```

线程模型（硬约束）：

- **所有 SSH/SFTP/网络/磁盘 I/O 不得在 UI 线程同步等待**：`SshSession` 内部用 `Task.Run` +
  `CancellationToken`，对外暴露 `async Task`；
- 事件回调（`HostKeyReceived`、端口转发回调、`ShellStream` 读到数据）一律
  `DispatcherQueue.TryEnqueue` 回 UI 线程后再触碰绑定属性；
- 终端字节流：读线程攒批（8KB 或 8ms）→ 一次 `postWebMessageAsJson`，积压 >512KB 暂停读、<64KB 恢复。

---

## 4. 模块映射与实现要点

| # | 模块 | 关键实现 | 一致性要求 |
|---|---|---|---|
| 1 | 模型 | `ServerConfig`/`TunnelConfig` JSON 字段名与旧版完全一致（`authType`、`hostFingerprint`、`socksPort`、`autoStart`…） | 迁移后可直接被旧版读回 |
| 2 | 命令解析 | `SshCommandParser` 逐行翻译 `lib/services/ssh_command_parser.dart` | 16 个既有用例逐条通过 |
| 3 | SSH 会话 | 状态机 `disconnected/connecting/connected/error`；TOFU 用 `FingerPrintSHA256`；keepalive 定时器；2/5/10/30s 退避重连；`ForwardedPortDynamic` 做 SOCKS5 | 日志文案与现网同义（`已连接 host:port`、`指纹不匹配…已拒绝连接`） |
| 4 | 隧道 | `ForwardedPortLocal("127.0.0.1", local, remoteHost, remotePort)`，连接计数、SSH 断开即停 | 只监听 127.0.0.1 |
| 5 | AppState | 服务器/隧道 CRUD、连接编排、自动连接、重连后恢复 autoStart 隧道、配置变更断开旧会话 | 与 `app_state.dart` 行为一致 |
| 6 | 日志 | 4000 条环形、`trace/debug/info/warn/error`、`verbose`、`droppedTrace`、120ms 合并刷新、`environmentHeader()` | 日志页过滤/复制/保存/跟随行为一致 |
| 7 | 存储 | `settings.json`（非敏感）+ `secrets.dat`（DPAPI） | 见第 5 节 |
| 8 | dsh 发现 | 两条远端命令（`systemctl --user is-active` + journalctl grep）与正则/端口探测照搬；隧道复用规则（同端口 + 回环目标）不变 | `dsh_discovery_test.dart` 的 8 个用例翻译 |
| 9 | 网页 | 多标签保活、Cookie 持久、`HttpsUpgrades` 关闭、标题/进度/错误横幅、外部浏览器打开时补回 token、dsh token 刷新 | 行为与 `web_tabs_page.dart` + `web_session_manager.dart` 一致 |
| 10 | 终端 | 每标签一个 WebView2；`ITerminalSurface` 抽象（写入/尺寸/焦点/粘贴/主题）；Ctrl 快捷栏 | 见调研 5.3 |
| 11 | 文件 | SFTP 懒加载树 + 多标签 + 下载（进度/取消/45s 停滞超时）+ 新建/改名/删除/属性 + 在此打开终端 | 与 `remote_file_tabs_page.dart` 一致 |
| 12 | 预览 | `CodeViewer`（可视行分词）、Markdown（WebView2 复用 `md_viewer`）、图片（缩放/平移） | 大文件/GBK/宽字符 |
| 13 | 更新 | 版本比较、API→网页降级、下载重试 3 次、`tar`→`Expand-Archive` 回退、`apply_update.cmd`（纯 ASCII） | 与 `update_service.dart` 一致 |
| 14 | 设置 | 网页/终端滚轮、文本预览滚轮、下载目录、诊断模式 | 终端滚轮改为 xterm.js 内 `scrollLines` 倍率；网页用系统手感应为 1（原生） |

---

## 5. 数据迁移（一次性，可重复执行，失败不阻断）

**旧版落盘位置（已核对源码与真实数据）**

- 文件：`%APPDATA%\com.chenwnx\SSHive\flutter_secure_storage.dat`（1.6KB 左右，单文件）
- 格式：**DPAPI(CurrentUser，无附加熵)** 包裹的 UTF-8 JSON，内容为 `key → value` 字符串映射
  （来源：`flutter_secure_storage_windows` 4.2.2 的 `DpapiJsonFileMapStorage`）
- 键：`sshagent_servers` / `sshagent_tunnels` / `sshagent_web_sessions` /
  `sshagent_viewer_font` / `sshagent_viewer_scroll_factor` / `sshagent_web_scroll_multiplier` /
  `sshagent_terminal_scroll_multiplier` / `sshagent_download_dir` 等
- 注意：**服务器的 password / privateKey / passphrase 就序列化在 `sshagent_servers` 的 JSON 里**，
  导入后必须立即拆到 `secrets.dat`，不能留在 `settings.json`

**迁移流程（`LegacyFlutterStore.ImportAsync`，首次启动、仅当 settings.json 不存在时执行）**

1. 读取并 `ProtectedData.Unprotect(..., null, CurrentUser)`；
2. 解析服务器/隧道/网页标签/偏好；
3. 敏感字段写入 `SecretStore`（DPAPI，附加熵 `SSHive.Secrets.v1`）；
4. 写 `settings.json` 与 `secrets.dat`（原子写）；
5. 旧文件**只读不改**（用户可能回退旧版）；解密失败只记 WARN，不阻断启动；
6. 幂等：按 id 去重，重复导入不产生重复条目。

**WebView2 登录态**：新应用启动时按优先级选择 `UserDataFolder`：

1. `<安装目录>\sshive.exe.WebView2`（旧版目录，存在即用 → 登录态零丢失）；
2. `%LOCALAPPDATA%\SSHive\EBWebView`（新建）。

---

## 6. 阶段计划（含依赖、交付物、门禁）

> 估算为"单人熟练"人日，不含评审等待。门禁编号对应验收计划文档。

### P0 工具链与骨架（1–2 人日）

| 任务 | 交付 |
|---|---|
| P0-1 安装 .NET 10 SDK（用户目录，免管理员）；`dotnet --info` 存档。Windows SDK 实测不需要，跳过 | 环境记录（已写入 `winui/docs/README-winui.md`） |
| P0-2 创建 `winui/` 解决方案（Core/App/Tests），配 `Directory.Build.props`/`Packages.props`/`nuget.config` | `dotnet build` 通过 |
| P0-3 `MainWindow` 壳：自定义标题栏、Mica、NavigationView 6 区、底部状态条、页面常驻切换 | 空壳可启动/可截图 |
| P0-4 `LogBus` + 日志页（级别/标签过滤、复制、保存、跟随） | 日志页可用 |
| P0-5 `.gitignore` 增补（`winui/**/bin`、`obj`、`.vs`、`*.user`、`dist-winui/`） | 提交干净 |

**门禁 G0**：`dotnet build winui\SSHive.sln -c Debug` 0 警告 0 错误；`dotnet test` 通过；应用启动可见空壳且能导出日志。

### P0.5 技术验证（1–1.5 人日）— 高风险先证伪

| 任务 | 验证点 |
|---|---|
| P0.5-1 WebView2 + xterm.js 宿主（假数据） | 键盘直输、中文输入法候选框位置、滚轮一格一行、复制/粘贴、`focus` 后可直打字 |
| P0.5-2 SSH.NET 连真实服务器（用户提供一台） | 密码/密钥登录、TOFU 指纹、`CreateShellStream` 出横幅、`ChangeWindowSize` 生效（`stty size`）、SFTP 列目录、`ForwardedPortLocal` 打开远程 WebUI、`ForwardedPortDynamic` SOCKS5 |
| P0.5-3 时间盒评估 `XamlToolkit.WinUI.Terminal`（≤0.5 天，只出结论，不并入代码） | 能否在 WinAppSDK 2.7 下编译/运行/输入中文 |

**门禁 G0.5**：P0.5-1 五项全过（含 IME）；P0.5-2 全部通过；输出一页《terminal-spike.md》记录结论与实测截图/日志。
**若 IME 彻底不可用** → 暂停 P2/P3，重估方案 B，并在当天给出新工期。

### P1 SSH 核心 + 服务器/隧道/日志（4–6 人日）

| 任务 | 说明 |
|---|---|
| P1-1 `SshCommandParser` + 16 用例 | 与 Dart 版逐条等价 |
| P1-2 `SshSession`（认证/TOFU/keepalive/重连/SOCKS5/断线事件） | 状态与日志语义对齐 |
| P1-3 `TunnelRuntime` + `AppState` 编排 | 自动连接、autoStart、配置变更断开 |
| P1-4 服务器页（卡片/连接/断开/编辑/删除/文件入口） | 含主机指纹展示 |
| P1-5 隧道页（开关/打开网页/编辑/删除/错误展示） | 打开网页跳转网页区 |
| P1-6 服务器编辑页（密码/私钥/口令/测试连接）+ 隧道编辑页 | 私钥粘贴、口令可选 |
| P1-7 ssh 命令导入页（解析结果预览 + 警告） | 支持多 `-L`/`-D`/`-o Port` |

**门禁 G1**：验收矩阵"服务器/隧道/导入"全部通过；断网重连与退避日志正确；UI 无 100ms+ 卡顿。

### P2 网页（2–3 人日）

| 任务 | 说明 |
|---|---|
| P2-1 WebView2 环境（`AdditionalBrowserArguments`、`UserDataFolder`、虚拟主机映射预留） | 登录态保留 |
| P2-2 `WebTabHost`：多标签、保活、标题/进度/错误、后退/前进/刷新/外部打开 | 关闭标签可选择性清 Cookie |
| P2-3 新建标签对话框（手输/运行中隧道/dsh 自动发现） | 含"需要端口转发"确认 |
| P2-4 dsh token 刷新 + 隧道自动拉起 | 401/加载失败时自动修复 |
| P2-5 会话持久化（退出还原标签） | 与 `sshagent_web_sessions` 对齐 |

**门禁 G2**：矩阵"网页"全过；重启后标签与登录态恢复；隧道断开-重连后刷新可用。

### P3 终端（3–4 人日）

| 任务 | 说明 |
|---|---|
| P3-1 `ITerminalSurface` + `TerminalHost`（WebView2，虚拟主机加载本地资产） | 桥协议沿用信封 |
| P3-2 `TerminalSession`（PTY、字节批处理、背压、尺寸同步、标题/响铃/选链） | 断线提示 |
| P3-3 终端页（TabView、Ctrl 快捷栏、复制/粘贴、清屏、重连） | 标签切换即打字 |
| P3-4 文件页联动（在此打开终端 → 自动 `cd`） | 与现网一致 |

**门禁 G3**：终端验收清单（TUI、宽字符、滚动、粘贴、多标签、中文输入）全过；连续输出 10MB 不卡死。

### P4 文件与预览（5–7 人日）

| 任务 | 说明 |
|---|---|
| P4-1 `SftpBrowser`（列表/属性/下载/新建/改名/删除） | 45s 停滞超时、可取消 |
| P4-2 文件页：服务器选择 + 左树右标签 + 面包屑 + 懒加载展开 | 树选中高亮/精准刷新 |
| P4-3 `CodeViewer`（虚拟化 + TextMate 高亮 + 编码探测） | 1MB 文件滚动流畅 |
| P4-4 Markdown 预览（WebView2 + `md_viewer`，公式/表格） | 与现网渲染一致 |
| P4-5 图片预览（缩放/平移）+ 字体/滚轮设置 | 记住字体偏好 |

**门禁 G4**：矩阵"文件/预览"全过；含中文名、超过 500 项的目录、二进制文件不崩。

### P5 更新、打包、迁移（2–3 人日）

| 任务 | 说明 |
|---|---|
| P5-1 `UpdateService`（检查/降级/下载重试）+ `UpdateScript`（纯 ASCII 助手） | 与 Dart 逻辑等价 |
| P5-2 `LegacyFlutterStore` 迁移 + 首次启动引导 | 真实旧数据演练 |
| P5-3 `winui/build/build_windows.ps1`（构建/部署/保留 WebView2 目录/打包/启动） | 复用现有安全校验 |
| P5-4 发布流程文档 + README 更新 | 双端版本 2.0.0 |

**门禁 G5**：在干净目录部署可启动；旧版数据导入成功；更新器完整走通一次（用 `SSHIVE_FAKE_VERSION=2.0.0` 等价开关）。

### P6 回归与切换（2–4 人日）

| 任务 | 说明 |
|---|---|
| P6-1 全量功能矩阵回归 + 缺陷修复 | 对照验收矩阵 |
| P6-2 性能/资源对比（启动、内存、CPU、包体积） | 记录基线，不得显著劣于 Flutter 版 |
| P6-3 异常路径（无网络/错误密码/端口占用/隧道冲突/大文件） | 不崩溃、有明确提示 |
| P6-4 Android 回归（`flutter analyze` / `flutter test` / 打 APK） | 不受影响 |
| P6-5 切换：README/构建脚本指向 WinUI；`windows/` Flutter runner 标记 deprecated（不立即删） | 发布 v2.0.0 |

**门禁 G6**：发布候选（RC）在用户真机跑满 3 天无 P0/P1；验收清单签字。

---

## 7. 发布与版本策略

| 项 | 决策 |
|---|---|
| 版本号 | 从 **2.0.0** 起，Android 与 Windows 同步（`pubspec.yaml` 与 WinUI csproj 同值） |
| 产物 | `SSHive-Windows-x64.zip`（WinUI 自包含）+ `SSHive-2.0.0.apk`（Flutter Android） |
| exe 名 | `sshive.exe`（不变，保证旧版更新器/部署脚本兼容） |
| 安装方式 | 绿色包解压到任意目录，与旧版相同；保留 `sshive.exe.WebView2` 数据目录 |
| 旧版升级 | 旧版"检查更新" → 下载 WinUI zip → 助手 `robocopy /MIR` 覆盖 → 启动 `sshive.exe` → 首次运行自动迁移配置 |
| 回退 | 旧版 Windows zip 不再随新 Release 发布；需要回退时手动下载 1.0.x 历史 Release（文档说明） |
| 资产命名注意 | **同一 Release 只放一个 Windows zip**，否则旧版"取第一个 zip"可能装错版本 |

---

## 8. 风险与回退（执行层面）

| 风险 | 触发信号 | 回退动作 |
|---|---|---|
| 构建链不可用 | G0 不过 | 先修环境（装 SDK/SDK BuildTools），不写业务代码 |
| 终端 IME 不可用 | G0.5 不过 | 切方案 B（TermControl 封装）；或"终端仅英文输入 + 明确提示"作为过渡（需用户确认） |
| WinAppSDK 2.7 出现阻断性 bug | 编译/启动/渲染异常且官方 issue 未修 | 降到 2.0.x 或 1.8.x（API 差异小），记录版本锁定原因 |
| 某页面工期超 1.5 倍 | P4 中段评估 | 拆分为"只读预览 + 下载"最小可用版先交付，上传/属性等后补 |
| 双栈漂移 | 同一 bug 两端表现不同 | 建"行为契约"表（数据字段/日志文案/交互步骤），新需求先改契约再改两端 |

---

## 9. 工期汇总

| 阶段 | 人日 | 累计 |
|---|---:|---:|
| P0 工具链与骨架 | 1–2 | 2 |
| P0.5 技术验证 | 1–1.5 | 3.5 |
| P1 SSH 核心 + 服务器/隧道 | 4–6 | 9.5 |
| P2 网页 | 2–3 | 12.5 |
| P3 终端 | 3–4 | 16.5 |
| P4 文件与预览 | 5–7 | 23.5 |
| P5 更新/打包/迁移 | 2–3 | 26.5 |
| P6 回归与切换 | 2–4 | **30.5** |

**首版可用（P0–P5）约 20–27 人日；到"可发布、可回归"约 23–31 人日。**
不确定性主要来自 P4（自研 CodeViewer）与 P0.5（IME）——两者都在计划内被前置验证。

---

## 10. 工作方式

- 分支：从 `main` 切 `feat/winui3`；每个任务一个提交（中文提交信息，写清"做了什么/为什么"）；每阶段结束合回 `main`（双端共存，互不影响）。
- 每阶段结束提交一份"阶段报告"：门禁结果、偏差、下阶段调整。
- 所有新增文档、脚本、代码注释用中文；代码标识符用英文。
- 不修改 `lib/` 与 `assets/` 内容（只读复用）；Flutter 侧仅在第 7 节切换时改 `pubspec.yaml` 版本与 README。
