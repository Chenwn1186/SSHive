<#
.SYNOPSIS
  发布 SSHive（WinUI 3 版）：改版本号 → 构建绿色包 → 打 tag → 建 GitHub Release。

.DESCRIPTION
  资产命名沿用旧版更新器的约定：SSHive-<version>-windows-x64.zip，
  这样 Flutter 版与 WinUI 版的自动更新都能识别。

.PARAMETER Version
  语义化版本，如 2.0.1（不带 v 前缀）。

.PARAMETER Notes
  发布说明（纯文本）。为空时由 GitHub 自动生成变更列表。

.PARAMETER SelfContained
  发布自包含包（约 189MB）；默认框架依赖（约 51MB）。

.PARAMETER SkipPush
  只做本地提交/tag，不推送、不建 Release（用于演练）。

.PARAMETER NoGit
  只产出 zip，不改版本号、不提交、不打 tag。

.EXAMPLE
  .\release.ps1 -Version 2.0.1 -Notes "修复文件管理器换行问题"
#>
param(
  [Parameter(Mandatory = $true, Position = 0)]
  [ValidatePattern('^\d+\.\d+\.\d+$')]
  [string]$Version,

  [string]$Notes = '',
  [switch]$SelfContained,
  [switch]$SkipPush,
  [switch]$NoGit
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot      # winui/
$repo = Split-Path -Parent $root              # 仓库根
$dist = Join-Path $root 'dist'
$zipName = "SSHive-$Version-windows-x64.zip"
$zipPath = Join-Path $dist $zipName
$tag = "v$Version"

$dotnet = 'dotnet'
$userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (Test-Path $userDotnet) { $dotnet = $userDotnet }

# ---------------------------------------------------------------- 版本号
if (-not $NoGit) {
  $propsPath = Join-Path $root 'Directory.Build.props'
  $props = Get-Content $propsPath -Raw
  $props = [regex]::Replace($props, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
  Set-Content $propsPath $props -Encoding UTF8
  Write-Host "版本号 → $Version"
}

# ---------------------------------------------------------------- 构建 + 打包
$publish = Join-Path $root "artifacts\publish\Release"
Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $dist | Out-Null

Write-Host '==> dotnet publish ...'
$publishArgs = @('publish', (Join-Path $root 'src\SSHive.App\SSHive.App.csproj'),
  '-c', 'Release', '-r', 'win-x64', '-o', $publish)
if ($SelfContained) { $publishArgs += @('-p:SelfContained=true', '-p:WindowsAppSDKSelfContained=true') }
& $dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { Write-Error '构建失败'; exit 1 }

if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Write-Host "==> 打包 $zipName ..."
Compress-Archive -Path "$publish\*" -DestinationPath $zipPath -CompressionLevel Optimal
$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash
Set-Content "$zipPath.sha256" "$hash  $zipName" -Encoding ASCII
$mb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 1)
Write-Host "产物: $zipPath ($mb MB)"
Write-Host "SHA256: $hash"

if ($NoGit) { Write-Host '==> -NoGit：跳过提交与发布'; exit 0 }

# ---------------------------------------------------------------- 提交 + tag
Push-Location $repo
try {
  git add winui/Directory.Build.props
  git commit -m "release: v$Version" | Out-Null
  git tag -f $tag | Out-Null
  Write-Host "已提交并打 tag $tag"
} finally { Pop-Location }

if ($SkipPush) {
  Write-Host '==> -SkipPush：未推送。手动执行：'
  Write-Host "  git push origin HEAD; git push origin $tag"
  Write-Host "  gh release create $tag `"$zipPath`" --title `"SSHive $tag`" --notes `"$Notes`""
  exit 0
}

Push-Location $repo
try { git push origin HEAD; git push origin $tag } finally { Pop-Location }

# ---------------------------------------------------------------- GitHub Release
$gh = Get-Command gh -ErrorAction SilentlyContinue
if (-not $gh) {
  Write-Warning '未找到 gh CLI。请手动上传资产：'
  Write-Host "  gh release create $tag `"$zipPath`" --title `"SSHive $tag`" --notes `"$Notes`""
  exit 0
}

$notesArgs = if ($Notes) { @('--notes', $Notes) } else { @('--generate-notes') }
& gh release create $tag $zipPath --title "SSHive $tag" @notesArgs
if ($LASTEXITCODE -ne 0) { Write-Error '创建 Release 失败'; exit 1 }
Write-Host "发布完成：$(gh release view $tag --json url -q .url)"
