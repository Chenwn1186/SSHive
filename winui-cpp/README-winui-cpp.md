# SSHive · C++/WinRT 版（体积优化重写，**已搁置**）

目标：用 C++/WinRT 重写 PC 端，去掉 .NET 的 WinRT 投影（`Microsoft.Windows.SDK.NET.dll`，23.7 MB）。

> 2026-11-24：按用户决定暂时搁置，先完善 C# 版。工程保留在 `winui-cpp/`，可随时继续。

## 现状（P0 骨架已跑通）

- 工程：`SSHive.Cpp/SSHive.Cpp.vcxproj`（`WindowsPackageType=None`，框架依赖 WinAppSDK）
- 产物：`sshive.exe` **57 KB**，加运行期 DLL 约 1.5 MB（不含 pdb）
- 依赖：Windows App SDK 2.7.0、Microsoft.Windows.CppWinRT 2.0.250303.1
- 已验证：可编译、可启动（WinUI 3 窗口正常显示）

对照：C#/WinUI 版框架依赖 51 MB（zip 14 MB），其中 23.7 MB 是 .NET 投影。

## 构建

需要 VS2022（Desktop development with C++）+ Windows SDK 10.0.26100。

```powershell
$msbuild = "D:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
& $msbuild SSHive.Cpp\SSHive.Cpp.vcxproj -p:Configuration=Release -p:Platform=x64 -restore
```

## 关键约束：UI 目前是纯代码（无 XAML）

本机 VS 未安装「Windows application development / C++ WinUI」工作负载，缺少
`Microsoft.Windows.UI.Xaml.Cpp.targets`（C++ XAML 编译器规则），因此 `.xaml` 无法参与构建。

当前做法：UI 全部用 C++ 代码创建（`main.cpp`）。

两个选项：
1. 安装该 VS 工作负载后恢复 XAML（维护成本低，接近现有 C# 版写法）；
2. 继续纯代码 UI（无需安装任何东西，但界面代码量大）。

## 路线

- P0 骨架 + 体积验证（已完成）
- P1 存储与配置：settings.json / secrets.dat（DPAPI）/ 旧版 Flutter 配置导入
- P2 SSH 会话：libssh2（密码/密钥/键盘交互、PTY、SFTP、本地/动态转发）
- P3 界面：服务器/隧道/文件/日志/设置
- P4 终端与网页：WebView2 + xterm.js / 内嵌 Web
- P5 更新与打包
