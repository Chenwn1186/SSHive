<#
.SYNOPSIS
  SSHive（WinUI 3 版）一键构建、部署、打包绿色 zip。

.DESCRIPTION
  与仓库根目录的 build_windows.ps1（Flutter 版）行为保持一致：
    构建 → 部署到 -Target 目录（保留 WebView2 运行时数据）→ 打包 SSHive-Windows-x64.zip → 启动

  部署前会做安全校验（拒绝盘符根目录/系统目录），并结束正在运行的 sshive.exe（DLL 文件锁）。

.PARAMETER Target
  部署目录（必填）。目录不存在会自动创建。

.PARAMETER Configuration
  构建配置，默认 Release。

.PARAMETER SkipBuild
  跳过构建，直接用上次 dotnet publish 的产物部署。

.PARAMETER NoStart
  部署后不启动。

.PARAMETER SkipZip
  跳过 zip 打包。

.EXAMPLE
  .\build_windows.ps1 -Target 'D:\exe dire\SSHive'
#>
param(
  [Parameter(Mandatory = $true, Position = 0, HelpMessage = '本机实际部署目录，例如 D:\exe dire\SSHive')]
  [string]$Target,

  [ValidateSet('Debug', 'Release')]
  [string]$Configuration = 'Release',

  [switch]$SkipBuild,
  [switch]$NoStart,
  [switch]$SkipZip,

  # 默认框架依赖（44MB，需预装 .NET 10 桌面运行时 + Windows App Runtime 2.7）。
  # 传 -SelfContained 产出零依赖绿色包（~182MB）。
  [switch]$SelfContained,

  # 版本号（默认取 Directory.Build.props 的 <Version>），用于绿色包命名与发布
  [string]$Version
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot          # winui/
$repo = Split-Path -Parent $root                  # 仓库根
$publish = Join-Path $root "artifacts\publish\$Configuration"
$exeName = 'sshive.exe'
if (-not $Version) {
  $props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
  if ($props -match '<Version>([^<]+)</Version>') { $Version = $Matches[1] } else { $Version = '0.0.0' }
}
$zipName = "SSHive-$Version-windows-x64.zip"

# ---------------------------------------------------------------- dotnet 解析
$dotnet = 'dotnet'
$userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (Test-Path $userDotnet) { $dotnet = $userDotnet }
if (-not (Get-Command $dotnet -ErrorAction SilentlyContinue) -and -not (Test-Path $dotnet)) {
  Write-Error "未找到 dotnet。请先安装 .NET 10 SDK（见 winui\docs\README-winui.md）"
  exit 1
}

# ---------------------------------------------------------------- 目标目录校验
$target = [System.IO.Path]::GetFullPath($Target.Trim().Trim('"'))
$driveRoot = [System.IO.Path]::GetPathRoot($target).TrimEnd('\')
if ($target.TrimEnd('\') -eq $driveRoot) {
  Write-Error "拒绝部署到盘符根目录（会误删整盘）: $target"
  exit 1
}
if ($target -like "$env:SystemRoot*") {
  Write-Error "拒绝部署到系统目录: $target"
  exit 1
}

# 运行时数据目录：部署时保留（网页登录态/缓存）
$runtimeDirs = @('EBWebView', 'sshive.exe.WebView2', 'sshagent.exe.WebView2')

# ---------------------------------------------------------------- 运行期检查（框架依赖）
if (-not $SelfContained) {
  $missing = @()
  $dotnet10 = & $dotnet --list-runtimes 2>$null | Select-String 'Microsoft.WindowsDesktop.App 10\.'
  if (-not $dotnet10) { $missing += '.NET 10 桌面运行时（https://dotnet.microsoft.com/download/dotnet/10.0）' }
  if (-not (Get-AppxPackage *WindowsAppRuntime.2* -ErrorAction SilentlyContinue)) {
    $missing += 'Windows App Runtime 2.7（https://aka.ms/windowsappsdk/2.7/latest/windowsappruntimeinstall-x64.exe）'
  }
  if ($missing.Count -gt 0) {
    Write-Warning ('目标机器可能缺少：' + ($missing -join '；') + '。可加 -SelfContained 产出零依赖包。')
  }
}

# ---------------------------------------------------------------- 结束旧进程
$running = Get-Process -Name 'sshive' -ErrorAction SilentlyContinue |
  Where-Object { $_.Path -and $_.Path.StartsWith($target, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
  Write-Host '==> 结束目标目录中运行中的实例 ...'
  $running | Stop-Process -Force
  Start-Sleep -Milliseconds 800
}

# ---------------------------------------------------------------- 构建
if (-not $SkipBuild) {
  Write-Host ("==> dotnet publish ({0}, win-x64, {1}) ..." -f $Configuration, $(if ($SelfContained) { '自包含' } else { '框架依赖' }))
  $publishArgs = @(
    'publish', (Join-Path $root 'src\SSHive.App\SSHive.App.csproj'),
    '-c', $Configuration, '-r', 'win-x64', '-o', $publish
  )
  if ($SelfContained) {
    $publishArgs += @('-p:SelfContained=true', '-p:WindowsAppSDKSelfContained=true')
  }
  & $dotnet @publishArgs
  if ($LASTEXITCODE -ne 0) {
    Write-Error '构建失败，已中止部署（未覆盖目标目录）'
    exit 1
  }
} else {
  Write-Host '==> 跳过构建（-SkipBuild）'
}

if (-not (Test-Path (Join-Path $publish $exeName))) {
  Write-Error "未找到构建产物: $publish\$exeName（请先不带 -SkipBuild 运行一次）"
  exit 1
}

# ---------------------------------------------------------------- 部署
Write-Host "==> 部署到 $target ..."
New-Item -ItemType Directory -Force -Path $target | Out-Null

# 清掉目标目录里除运行时数据与 zip 外的旧文件（含旧 Flutter 版 DLL）
Get-ChildItem $target -Force | Where-Object {
  $_.Name -notin $runtimeDirs -and $_.Name -ne $zipName -and $_.Name -ne 'SSH-Agent-Windows-x64.zip'
} | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

Get-ChildItem $publish -Force | Where-Object { $_.Name -notin $runtimeDirs } | ForEach-Object {
  Copy-Item $_.FullName -Destination $target -Recurse -Force
}

$fileCount = (Get-ChildItem $target -Recurse -File -ErrorAction SilentlyContinue | Measure-Object).Count
$sizeMB = [Math]::Round((Get-ChildItem $target -Recurse -File -ErrorAction SilentlyContinue |
  Measure-Object Length -Sum).Sum / 1MB, 1)
Write-Host "部署完成：$fileCount 个文件，$sizeMB MB"

# ---------------------------------------------------------------- 打包 zip
if ($SkipZip) {
  Write-Host '==> 跳过 zip 打包（-SkipZip）'
} else {
  Write-Host '==> 打包绿色 zip ...'
  $zipPath = Join-Path $target $zipName
  $stage = Join-Path $env:TEMP 'sshive_winui_zip_stage'
  Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
  New-Item -ItemType Directory -Force -Path $stage | Out-Null
  Get-ChildItem $publish -Force | Where-Object { $_.Name -notin $runtimeDirs } | ForEach-Object {
    Copy-Item $_.FullName -Destination $stage -Recurse -Force
  }
  foreach ($d in $runtimeDirs) {
    Remove-Item (Join-Path $stage $d) -Recurse -Force -ErrorAction SilentlyContinue
  }
  Get-ChildItem $stage -Filter '*.zip' | Remove-Item -Force -ErrorAction SilentlyContinue
  Compress-Archive -Path "$stage\*" -DestinationPath $zipPath -Force
  Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
  $zipMB = [Math]::Round((Get-Item $zipPath).Length / 1MB, 1)
  $hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash
  Write-Host "zip 完成: $zipPath ($zipMB MB)"
  Write-Host "SHA256 : $hash"
}

# ---------------------------------------------------------------- 启动
if ($NoStart) {
  Write-Host '==> 跳过启动（-NoStart）'
} else {
  Write-Host "==> 启动 $exeName ..."
  Start-Process (Join-Path $target $exeName)
  Start-Sleep -Seconds 2
  $p = Get-Process -Name 'sshive' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($target, [StringComparison]::OrdinalIgnoreCase) }
  if ($p) { Write-Host "OK $exeName 已启动" } else { Write-Warning '进程未检测到，请检查是否启动失败' }
}

Write-Host "完成。部署目录: $target"
