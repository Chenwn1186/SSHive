# 发布与更新

## 版本号

唯一来源：`winui/Directory.Build.props` 的 `<Version>`（同时用于 exe 版本号、更新比较、绿色包命名）。

## 一键发布

```powershell
# 框架依赖包（51MB 目录 / 14MB zip）
.\winui\build\release.ps1 -Version 2.0.1 -Notes "修复 xxx"

# 零依赖包（189MB / 70MB）
.\winui\build\release.ps1 -Version 2.0.1 -SelfContained -Notes "..."

# 只本地演练：不提交、不打 tag、不建 Release
.\winui\build\release.ps1 -Version 2.0.1 -NoGit
```

脚本依次完成：

1. 改写 `Directory.Build.props` 的版本号；
2. `dotnet publish -c Release -r win-x64` 到 `winui/artifacts/publish/Release`；
3. 打包 `winui/dist/SSHive-<version>-windows-x64.zip` 并输出 SHA256（`.sha256` 文件）；
4. 提交版本号、打 tag `v<version>`、推送；
5. 用 `gh release create` 创建 Release 并上传 zip（未安装 `gh` 时会打印手动命令）。

## 资产命名约定（重要）

```
SSHive-<version>-windows-x64.zip
```

旧版 Flutter 更新器与 WinUI 版更新器都按 `*-windows-x64.zip` 识别，改名会导致老用户收不到更新。

## 更新机制

1. **检查**：GitHub API `/releases/latest`；API 不可达时降级到 `releases/latest` 302 + `expanded_assets` 页面解析（国内网络常见）。
2. **下载**：最多 3 次重试、断点不保留（每次重下）、显示 MB 与百分比、可取消。
3. **解包**：优先 `tar -xf`，失败回退 `Expand-Archive`，校验解包后存在 `sshive.exe`。
4. **安装**：生成 `apply_update.cmd`，等当前进程退出后用
   `robocopy /MIR /XJ /XD EBWebView sshive.exe.WebView2 ...` 覆盖安装目录，再启动新版本。
5. **数据**：配置与密钥在 `%LOCALAPPDATA%\SSHive`，不在安装目录，更新不会丢；WebView2 数据目录被显式排除。
6. **保护**：
   - 安装目录不可写（如 Program Files）时提前提示，不启动助手；
   - 用户可"忽略此版本"，自动检查会跳过（`settings.json` 的 `skippedVersion`）；
   - 启动时静默检查一次，有新版本时状态栏显示"发现新版本 vX（点击更新）"。

## 升级路径

- Flutter 1.0.x → WinUI 2.0.0：旧版检查到 v2.0.0 后下载 `SSHive-2.0.0-windows-x64.zip`，按旧的 robocopy 流程覆盖，新 exe 名称同为 `sshive.exe`，配置由旧版导入逻辑读取。
- WinUI 2.0.x → 2.0.y：新更新器流程。

## 验证清单（每次发版前）

- [ ] `.\winui\build\release.ps1 -Version x.y.z -NoGit` 能产出 zip 与 SHA256
- [ ] `SSHIVE_FAKE_VERSION=1.0.0` 启动，设置页显示"发现新版本"、按钮与说明正常
- [ ] "忽略此版本"后重启，不再提示该版本
- [ ] 下载可取消；取消后按钮恢复
- [ ] 安装目录只读时提示"无法自动更新"
- [ ] 更新后版本号、配置、WebView2 登录态均保留

## 回滚

重新发布一个版本号更高的旧代码包即可（例如 v2.0.1 用旧代码构建），更新器按版本号比较，不降级。
