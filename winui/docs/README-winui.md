# SSHive WinUI 3 版：构建与运行

> 这是 PC 端（Windows）的 WinUI 3 实现。Android 端仍用 Flutter（仓库根目录的 `lib/`）。
> 迁移路线见 `design/research/winui3-migration-research.md`，计划见 `design/plans/winui3-migration-plan.md`。

## 1. 环境

| 组件 | 要求 | 说明 |
|---|---|---|
| .NET SDK | **10.0**（LTS） | 本机已装在 `%USERPROFILE%\.dotnet`（免管理员）；也可用系统安装版 |
| Windows | 10 1809+ / 11 | Windows App SDK 2.x 的最低要求 |
| WebView2 运行时 | 系统自带或[单独安装](https://developer.microsoft.com/microsoft-edge/webview2/) | Win11 已内置；缺失时终端/网页不可用 |
| .NET 10 桌面运行时 | 框架依赖发布必需 | https://dotnet.microsoft.com/download/dotnet/10.0 |
| Windows App Runtime 2.7 | 框架依赖发布必需 | https://aka.ms/windowsappsdk/2.7/latest/windowsappruntimeinstall-x64.exe |
| Visual Studio | **不需要** | 命令行 `dotnet build` 即可；VS 里打开需 2022 17.14+ / 2026 |

> 不需要 Windows SDK 也能编译 C# WinUI 3（已实测）；只有 C++ 组件或 MSIX 打包才需要。

一次性的 .NET SDK 安装（免管理员）：

```powershell
curl -sSL https://dot.net/v1/dotnet-install.ps1 -o "$env:TEMP\dotnet-install.ps1"
powershell -ExecutionPolicy Bypass -File "$env:TEMP\dotnet-install.ps1" -Channel 10.0 -InstallDir "$env:USERPROFILE\.dotnet"
```

## 2. 构建 / 测试 / 运行

```powershell
$dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe"

& $dotnet build winui\SSHive.sln -c Debug
& $dotnet test  winui\SSHive.sln -c Debug

# 直接运行（输出目录即自包含可执行文件）
& $dotnet run --project winui\src\SSHive.App -c Debug
```

产物：`winui\src\SSHive.App\bin\<Config>\net10.0-windows10.0.19041.0\win-x64\sshive.exe`

文件下载：使用系统"另存为/选择文件夹"对话框（Windows App SDK 的 Storage.Pickers，按 WindowId 初始化），
记住上次使用的目录；旧的 Windows.Storage.Pickers 在 unpackaged 下会 combase E_INVALIDARG 闪退，已弃用。

发布与更新流程见 [`docs/RELEASE.md`](RELEASE.md)。

发布产物（仓库内，不提交）：

- `winui/artifacts/release/`：框架依赖 Release 目录（51MB）
- `winui/artifacts/release.zip`：分发包（14.0MB）

发布体积（实测）：

| 方式 | 目录 | zip | 说明 |
|---|---:|---:|---|
| 框架依赖（默认） | 44MB | 12.8MB | 需预装 .NET 10 桌面运行时 + Windows App Runtime 2.7 |
| 自包含（`-SelfContained` / `-p:SelfContained=true`） | 182MB | 69.7MB | 零依赖绿色包 |

排障开关：

- `SSHIVE_START_PAGE=terminal|files|web|tunnels|servers|logs|settings`：启动直接进入指定分区；
- `SSHIVE_OPEN_FILE=/远端/文件/路径`：文件页启动后直接打开该文件（验收/排障用）；
- `SSHIVE_DOWNLOAD_FILE=/远端/文件/路径`：启动后直接走一次下载流程（验收用，配合 `SSHIVE_OPEN_FILE`）；
- 文件页工具栏"Aa"：文本/代码预览的字体、字号、行高、字符间距、自动换行（立即生效并持久化）；
- `SSHIVE_TERMINAL_DEVTOOLS=1`：允许终端 WebView2 打开 DevTools（F12）；
- `SSHIVE_FAKE_VERSION=1.0.0`：让更新检查认为当前版本更旧（测更新流程用）。

## 3. 构建 → 部署 → 打包绿色包

```powershell
# 构建 + 部署到目标目录 + 打包 zip + 启动
.\winui\build\build_windows.ps1 -Target 'D:\exe dire\SSHive'

# 只部署上次产物 / 不启动 / 不打包
.\winui\build\build_windows.ps1 -Target 'D:\exe dire\SSHive' -SkipBuild
.\winui\build\build_windows.ps1 -Target 'D:\exe dire\SSHive' -NoStart
.\winui\build\build_windows.ps1 -Target 'D:\exe dire\SSHive' -SkipZip
```

行为要点（与 Flutter 版脚本一致）：

- 部署前校验目标目录（拒绝盘符根目录/系统目录），只结束**目标目录内**的 `sshive.exe`；
- 部署时**保留** `sshive.exe.WebView2` / `EBWebView`（网页登录态不丢）；
- 绿色包输出 `<Target>\SSHive-Windows-x64.zip`；
- exe 名保持 `sshive.exe`：旧版应用可以直接用自己的更新器升级到 WinUI 版。

## 4. 数据位置

| 数据 | 位置 |
|---|---|
| 配置（服务器/隧道/偏好） | `%LOCALAPPDATA%\SSHive\settings.json` |
| 凭据（DPAPI 加密） | `%LOCALAPPDATA%\SSHive\secrets.dat` |
| 日志导出 / 崩溃日志 / 运行日志 | `%LOCALAPPDATA%\SSHive\logs\`（`sshive.log`、`crash.log`） |
| WebView2 用户数据 | `<安装目录>\sshive.exe.WebView2`（存在旧版目录时沿用）或 `%LOCALAPPDATA%\SSHive\EBWebView` |

## 5. 目录结构

```
winui\
├─ SSHive.sln
├─ Directory.Build.props        # 版本号、Nullable、警告即错误
├─ Directory.Packages.props     # 依赖版本单一来源（WinAppSDK 用组件包，不用元包）
├─ src\
│  ├─ SSHive.Core\              # SSH/SFTP、隧道、配置与凭据、日志、更新（无 WinUI 依赖）
│  ├─ SSHive.App\               # WinUI 3 应用：壳 + 页面 + 终端宿主 + WebView2
│  └─ SSHive.Tests\             # xUnit（与 Flutter 版用例一一对应的行为契约）
├─ build\build_windows.ps1      # 构建/部署/打包/启动
└─ docs\README-winui.md         # 本文
```

## 6. 已知问题

| 现象 | 原因/处理 |
|---|---|
| 首次进入终端要点击一下才能打字 | WinUI 3 + WebView2 的焦点时序问题；已加"窗口激活后/页面加载后再次聚焦"的兜底，若仍出现请记录步骤 |
| 从输入框点进终端后输入法失效 | 已实现"不可见 IME 中转"（`TerminalHost.ImeRelay`）；仍复现请记录（微软 IME + WebView2 已知问题） |
| 自包含包 174MB | WinAppSDK 运行时 + .NET 运行时全量；可接受的绿色包体积，裁剪方案见 spike 报告第 6 节 |
| WebView2 缺失 | 启动时终端/网页页会给出提示；安装 Evergreen Runtime 后重启即可 |
| 标签条是自绘的（不是 WinUI TabView） | TabView 的内容区不会把 UserControl 撑满（实测高度只有 1px），终端/网页都改为"标签条 + 常驻内容网格" |
| 文本预览 | 普通文本用 TextBlock、代码用 TextMateSharp 原生高亮 + RichTextBlock（都是系统文本栈，ClearType 清晰）；字体/字号/行高/字符间距/自动换行可在文件页"Aa"里调 |
| 下载只支持单个文件 | 目录下载未实现（与 Flutter 版行为一致） |

## 7. 测试

```powershell
& $dotnet test winui\SSHive.sln -c Debug --logger "trx;LogFileName=gates.trx"
```

当前覆盖：ssh 命令解析（16 条，与 Dart 版逐条对应）、版本比较、LogBus 环形/过滤、配置与凭据存储往返、
旧数据路径与 WebView2 目录选择。新增功能的用例必须同步补到 `SSHive.Tests`。
