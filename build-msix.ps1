<#
.SYNOPSIS
    图片转PDF小工具 — 一键构建与 MSIX 打包脚本

.DESCRIPTION
    技术路线：WPF + .NET 10 自包含发布 → 自签名 MSIX 安装包 → 可覆盖升级的分发目录。
    注意：MSIX 内不采用单文件自解压（PublishSingleFile），而是打包完整自包含输出目录，
          避免运行时向 TEMP 解压原生 DLL 失败（0x8000809F / 0x800080A0）。

    按顺序完成：
      1. 检查工具链（dotnet / makeappx / signtool）
      2. 定位签名证书（signing\thumbprint.txt 或 -CertThumbprint）
      3. 自包含发布主程序到 staging（自带 .NET 运行时，目标机无需安装）
      4. 准备磁贴图标与 AppxManifest（版本号取自 csproj，Publisher 取自证书主题）
      5. --probe 冒烟验证（可 -SkipProbe 跳过）
      6. makeappx 打包 + signtool 签名（时间戳）
      7. 输出分发目录：msix + 证书 + install-cert 脚本 + INSTALL.txt + zip

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER OutputDir
    产物目录，默认 <仓库根>\dist-msix。

.PARAMETER SigningDir
    签名目录（含 thumbprint.txt / Img2Pdf-CodeSigning.cer）。
    默认依次查找 <仓库根>\signing、<仓库根>\..\signing（当前工作区布局）。

.PARAMETER CertThumbprint
    直接指定证书指纹，优先于 thumbprint.txt。

.PARAMETER NewCert
    当签名证书在本机不存在时，自动生成新的自签名证书并更新 signing\（等同先运行 new-signing-cert.ps1 -Force）。
    注意：换证书后，已安装旧版的用户需重新运行一次新的 install-cert.bat。

.PARAMETER Version
    覆盖版本号（如 1.3.0，脚本会补成 4 段）。默认读取 Img2Pdf.csproj 的 <Version>。
    覆盖升级要求新版本号高于已安装版本。

.PARAMETER SkipProbe
    跳过 UI 冒烟验证。

.PARAMETER BuildToolsVersion
    本机未安装 Windows SDK 时，自动下载的 Microsoft.Windows.SDK.BuildTools NuGet 版本。

.PARAMETER Yes
    跳过构建前的确认提示（用于自动化/CI）。

.EXAMPLE
    pwsh -File build-msix.ps1

.EXAMPLE
    pwsh -File build-msix.ps1 -Version 1.3.0 -SkipProbe
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OutputDir,
    [string]$SigningDir,
    [string]$CertThumbprint,
    [switch]$NewCert,
    [string]$Version,
    [switch]$SkipProbe,
    [string]$BuildToolsVersion = "10.0.26100.9457",
    [switch]$Yes
)

$ErrorActionPreference = "Stop"

$RepoRoot   = $PSScriptRoot
$Csproj     = Join-Path $RepoRoot "Img2Pdf.csproj"
$MsixDir    = Join-Path $RepoRoot "msix"
$AssetDir   = Join-Path $MsixDir "Assets"
$StagingDir = Join-Path $MsixDir "staging"

if (-not $OutputDir) { $OutputDir = Join-Path $RepoRoot "dist-msix" }

function Write-Ok([string]$msg)   { Write-Host "  [OK]   $msg" -ForegroundColor Green }
function Write-Info([string]$msg) { Write-Host "         $msg" -ForegroundColor Gray }
function Fail([string]$msg) {
    Write-Host "[FAILED] $msg" -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "============================================" -ForegroundColor White
Write-Host " 图片转PDF小工具 — MSIX 打包" -ForegroundColor White
Write-Host "============================================" -ForegroundColor White
Write-Info "仓库根   : $RepoRoot"
Write-Info "输出目录 : $OutputDir"
Write-Info "配置     : $Configuration"

# ---------------------------------------------------------------------------
# 1. 工具链
# ---------------------------------------------------------------------------
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) { Fail "未找到 dotnet。请安装 .NET 10 SDK：https://dot.net" }
Write-Ok "dotnet $(dotnet --version)"

$sdkToolsRoot = Join-Path $env:LOCALAPPDATA "Img2Pdf\tools\WindowsSDKBuildTools"

function Find-SdkTool([string]$name) {
    $dirs = @(
        "C:\Program Files (x86)\Windows Kits\10\bin",
        "C:\Program Files\Windows Kits\10\bin",
        $sdkToolsRoot
    ) | Where-Object { Test-Path $_ }
    foreach ($d in $dirs) {
        $hit = Get-ChildItem $d -Recurse -Filter $name -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\' -and $_.FullName -notmatch '\\x86\\' } |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
        if ($hit) { return $hit }
    }
    return $null
}

$makeappx = Find-SdkTool "makeappx.exe"
$signtool = Find-SdkTool "signtool.exe"

if (-not $makeappx -or -not $signtool) {
    Write-Info "未找到 Windows SDK（makeappx/signtool），下载 Microsoft.Windows.SDK.BuildTools $BuildToolsVersion …"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    New-Item -ItemType Directory -Force -Path $sdkToolsRoot | Out-Null
    $pkgDir = Join-Path $sdkToolsRoot $BuildToolsVersion
    $nupkg = Join-Path $env:TEMP "microsoft.windows.sdk.buildtools.$BuildToolsVersion.nupkg"
    $url = "https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/$BuildToolsVersion/microsoft.windows.sdk.buildtools.$BuildToolsVersion.nupkg"
    try {
        $oldProgress = $ProgressPreference
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -Uri $url -OutFile $nupkg -UseBasicParsing
        $ProgressPreference = $oldProgress
        if (Test-Path $pkgDir) { Remove-Item $pkgDir -Recurse -Force }
        [System.IO.Compression.ZipFile]::ExtractToDirectory($nupkg, $pkgDir)
        Remove-Item $nupkg -Force -ErrorAction SilentlyContinue
    } catch {
        Fail "下载 Windows SDK BuildTools 失败：$($_.Exception.Message)`n  请安装 Windows SDK，或网络可用后重试。"
    }
    $makeappx = Find-SdkTool "makeappx.exe"
    $signtool = Find-SdkTool "signtool.exe"
}
if (-not $makeappx) { Fail "未找到 makeappx.exe（需要 Windows SDK）" }
if (-not $signtool) { Fail "未找到 signtool.exe（需要 Windows SDK）" }
Write-Ok "makeappx  $makeappx"
Write-Ok "signtool  $signtool"

# ---------------------------------------------------------------------------
# 2. 签名证书
# ---------------------------------------------------------------------------
if (-not $SigningDir) {
    foreach ($cand in @(
        (Join-Path $RepoRoot "signing"),
        (Join-Path (Split-Path -Parent $RepoRoot) "signing")
    )) {
        if (Test-Path (Join-Path $cand "thumbprint.txt")) { $SigningDir = $cand; break }
    }
}

$thumb = $CertThumbprint
if (-not $thumb) {
    if (-not $SigningDir) {
        Fail "找不到 signing\thumbprint.txt。请用 -SigningDir 指定，或用 -CertThumbprint 指定证书指纹。"
    }
    $thumbFile = Join-Path $SigningDir "thumbprint.txt"
    if (-not (Test-Path $thumbFile)) { Fail "找不到 $thumbFile" }
    $thumb = (Get-Content $thumbFile).Trim()
}

function Find-SigningCert([string]$t) {
    return Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Thumbprint -eq $t } | Select-Object -First 1
}

$cert = Find-SigningCert $thumb

if (-not $cert -and $NewCert) {
    Write-Info "证书 $thumb 不在本机，按 -NewCert 生成新证书…"
    $newCertScript = Join-Path $RepoRoot "new-signing-cert.ps1"
    if (-not (Test-Path $newCertScript)) { Fail "找不到 $newCertScript" }
    try {
        & $newCertScript -Force -SigningDir (Join-Path $RepoRoot "signing")
    } catch {
        Fail "生成新证书失败：$($_.Exception.Message)"
    }
    $SigningDir = Join-Path $RepoRoot "signing"
    $thumb = (Get-Content (Join-Path $SigningDir "thumbprint.txt")).Trim()
    $cert = Find-SigningCert $thumb
}

if (-not $cert) {
    Write-Host ""
    Write-Host "[FAILED] 当前用户证书存储 (Cert:\CurrentUser\My) 中找不到指纹 $thumb 的证书。" -ForegroundColor Red
    Write-Host @"

  原因：自签名证书的私钥只保存在生成它的那台电脑 / 用户证书存储中。
        仓库里的 signing\ 只有公钥 .cer 和指纹，不包含私钥，换电脑后证书不存在。

  解决方法（任选其一，在该电脑上执行）：
   1) 本机生成新证书并更新 signing\：
        pwsh -File new-signing-cert.ps1 -Force
      然后重新运行 build-msix.ps1（或直接：pwsh -File build-msix.ps1 -NewCert 一步完成）
      注意：换证书后，已安装旧版的用户需重新运行一次新的 install-cert.bat。
   2) 从原电脑导出的同一证书 PFX 导入（保持覆盖升级连续性）：
        pwsh -File new-signing-cert.ps1 -ImportPfx <证书.pfx> -PfxPassword <密码> -Force
   3) 本机已有其他签名证书时直接指定指纹：
        pwsh -File build-msix.ps1 -CertThumbprint <指纹>
"@ -ForegroundColor Yellow
    exit 1
}
if (-not $cert.HasPrivateKey) { Fail "证书 $thumb 没有私钥，无法签名。" }
Write-Ok "证书: $($cert.Subject)  到期 $($cert.NotAfter.ToString('yyyy-MM-dd'))"
Write-Info "指纹: $thumb"

# ---------------------------------------------------------------------------
# 版本号：参数优先，否则读 csproj，补成 4 段
# ---------------------------------------------------------------------------
if (-not $Version) {
    $m = [regex]::Match((Get-Content $Csproj -Raw), '<Version>([^<]+)</Version>')
    if (-not $m.Success) { Fail "csproj 中找不到 <Version>" }
    $Version = $m.Groups[1].Value
}
$verParts = @($Version -split '\.')
while ($verParts.Count -lt 4) { $verParts += '0' }
if ($verParts.Count -gt 4) { Fail "版本号格式不正确：$Version" }
$pkgVer = ($verParts -join '.')
if ($pkgVer -notmatch '^\d+\.\d+\.\d+\.\d+$') { Fail "版本号格式不正确：$Version" }
$msixName = "Img2Pdf_${pkgVer}_x64.msix"

# ---------------------------------------------------------------------------
# 构建前确认
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "============================================" -ForegroundColor White
Write-Host " 即将开始构建，请确认以下信息" -ForegroundColor Yellow
Write-Host "============================================" -ForegroundColor White
Write-Info "版本号    : $Version  ->  包版本 $pkgVer"
Write-Info "构建配置  : $Configuration"
Write-Info "输出目录  : $OutputDir"
Write-Info "安装包    : $msixName"
Write-Info "分发压缩包: Img2Pdf_msix_package.zip"
Write-Info "签名证书  : $($cert.Subject)"
Write-Info "证书指纹  : $thumb"
Write-Info "证书到期  : $($cert.NotAfter.ToString('yyyy-MM-dd'))"
Write-Info "UI 冒烟   : $(if ($SkipProbe) { '跳过（-SkipProbe）' } else { '启用（--probe）' })"
if ((Test-Path $OutputDir) -and (Get-ChildItem $OutputDir -Force -ErrorAction SilentlyContinue)) {
    Write-Info "注意      : 输出目录内现有文件会被清空"
}
Write-Host ""
if ($Yes) {
    Write-Info "已指定 -Yes，跳过确认。"
} else {
    $ans = Read-Host "按回车开始构建，输入 N 取消"
    if ($ans.Trim().ToLowerInvariant() -match '^(n|no|q|取消)$') {
        Write-Host "已取消，未做任何修改。" -ForegroundColor Yellow
        exit 0
    }
}

# ---------------------------------------------------------------------------
# 3. 自包含发布
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[1/6] 发布自包含主程序（win-x64，自带 .NET 运行时，非单文件）" -ForegroundColor Cyan
if (Test-Path $StagingDir) { Remove-Item $StagingDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $StagingDir | Out-Null

& dotnet publish $Csproj -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -o $StagingDir --nologo -v q
if ($LASTEXITCODE -ne 0) { Fail "dotnet publish 失败（退出码 $LASTEXITCODE）" }

$stagedExe = Join-Path $StagingDir "Img2Pdf.exe"
if (-not (Test-Path $stagedExe)) { Fail "发布后未找到 $stagedExe" }
$stagedFiles = @(Get-ChildItem $StagingDir -Recurse -File)
$stagedSize = ($stagedFiles | Measure-Object Length -Sum).Sum
Write-Ok ("Img2Pdf.exe + {0} 个运行时文件，共 {1:0.0} MB" -f ($stagedFiles.Count - 1), ($stagedSize / 1MB))

# ---------------------------------------------------------------------------
# 4. 图标与清单
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[2/6] 准备图标与 AppxManifest" -ForegroundColor Cyan

if (-not (Test-Path (Join-Path $AssetDir "Square150x150Logo.png"))) {
    Write-Info "生成磁贴图标…"
    New-Item -ItemType Directory -Force -Path $AssetDir | Out-Null
    Add-Type -AssemblyName System.Drawing
    function New-Tile([int]$w, [int]$h, [string]$name, [string]$text) {
        $bmp = New-Object System.Drawing.Bitmap($w, $h)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $g.Clear([System.Drawing.Color]::FromArgb(0x2F, 0x6F, 0xEB))
        $px = [Math]::Max(8, [int]($h * 0.26))
        $font = New-Object System.Drawing.Font("Segoe UI", $px, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $sf = New-Object System.Drawing.StringFormat
        $sf.Alignment = [System.Drawing.StringAlignment]::Center
        $sf.LineAlignment = [System.Drawing.StringAlignment]::Center
        $rect = New-Object System.Drawing.RectangleF(0, 0, $w, $h)
        $g.DrawString($text, $font, [System.Drawing.Brushes]::White, $rect, $sf)
        $g.Dispose()
        $bmp.Save((Join-Path $AssetDir $name), [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }
    New-Tile 50 50 "StoreLogo.png" "PDF"
    New-Tile 44 44 "Square44x44Logo.png" "PDF"
    New-Tile 150 150 "Square150x150Logo.png" "PDF"
    New-Tile 310 310 "Square310x310Logo.png" "PDF"
    New-Tile 310 150 "Wide310x150Logo.png" "Img2Pdf"
}
Copy-Item $AssetDir (Join-Path $StagingDir "Assets") -Recurse -Force

$manifest = Get-Content (Join-Path $MsixDir "AppxManifest.xml") -Raw -Encoding UTF8
$manifest = [regex]::Replace($manifest, '(<Identity[\s\S]*?Version=")[^"]+', '${1}' + $pkgVer)
$manifest = [regex]::Replace($manifest, 'Publisher="[^"]*"', 'Publisher="' + $cert.Subject + '"')
$manifest = [regex]::Replace($manifest, '(<Application\s+Id="Img2Pdf"\s+Executable=")[^"]+', '${1}Img2Pdf.exe')
[System.IO.File]::WriteAllText(
    (Join-Path $StagingDir "AppxManifest.xml"), $manifest,
    (New-Object System.Text.UTF8Encoding($false)))
Write-Ok "版本 $pkgVer，Publisher = $($cert.Subject)"

# ---------------------------------------------------------------------------
# 5. 冒烟验证
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[3/6] UI 冒烟（--probe）" -ForegroundColor Cyan
if ($SkipProbe) {
    Write-Info "已跳过（-SkipProbe）"
} else {
    $probe = Start-Process -FilePath $stagedExe -ArgumentList "--probe" -Wait -PassThru -WindowStyle Hidden
    if ($probe.ExitCode -eq 0) {
        Write-Ok "窗口可正常初始化"
    } else {
        $code = [int]$probe.ExitCode
        $hex = '{0:X8}' -f [BitConverter]::ToUInt32([BitConverter]::GetBytes($code), 0)
        $hint = if ($hex -eq '8000809F' -or $hex -eq '800080A0') {
            "`n  0x$hex 表示程序向 TEMP 解压文件失败（权限/杀软/临时目录异常）。`n  当前打包已改用非单文件发布，正常不会再触发；若仍出现请检查 TEMP 目录或加 -SkipProbe。"
        } else {
            "`n  可能是当前会话无法创建窗口（远程/无桌面会话）或程序初始化异常；可加 -SkipProbe 跳过冒烟继续打包。"
        }
        Fail "--probe 失败（退出码 $code / 0x$hex）$hint"
    }
}

# ---------------------------------------------------------------------------
# 6. 打包 + 签名
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[4/6] makeappx 打包" -ForegroundColor Cyan
if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null }
# 输出目录会被清空重建，禁止指向仓库根或盘符根，避免误删
$outFull = [System.IO.Path]::GetFullPath($OutputDir).TrimEnd('\')
$repoFull = [System.IO.Path]::GetFullPath($RepoRoot).TrimEnd('\')
$rootFull = [System.IO.Path]::GetPathRoot($outFull).TrimEnd('\')
if ($outFull -eq $repoFull -or $outFull -eq $rootFull) { Fail "OutputDir 不能是仓库根或盘符根目录：$OutputDir" }
Get-ChildItem $OutputDir -Force | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

$msixPath = Join-Path $OutputDir $msixName
& $makeappx pack /d $StagingDir /p $msixPath /o
if ($LASTEXITCODE -ne 0) { Fail "makeappx 打包失败（退出码 $LASTEXITCODE）" }
Write-Ok ("$msixName  {0:0.0} MB" -f ((Get-Item $msixPath).Length / 1MB))

Write-Host ""
Write-Host "[5/6] signtool 签名" -ForegroundColor Cyan
& $signtool sign /sha1 $thumb /fd SHA256 /td SHA256 /tr http://timestamp.digicert.com $msixPath
if ($LASTEXITCODE -ne 0) { Fail "signtool 签名失败（退出码 $LASTEXITCODE）" }
& $signtool verify /pa $msixPath | Out-Null
if ($LASTEXITCODE -eq 0) { Write-Ok "签名验证通过" }
else { Write-Info "signtool verify /pa 未通过（证书仅被当前用户信任时属正常）" }

# ---------------------------------------------------------------------------
# 7. 分发目录
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[6/6] 生成分发目录" -ForegroundColor Cyan

# 公钥证书（从证书存储导出，保证与签名证书一致）
[System.IO.File]::WriteAllBytes(
    (Join-Path $OutputDir "Img2Pdf-CodeSigning.cer"),
    $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

# 安装证书脚本：
# MSIX 部署只认「本地计算机」信任库，当前用户信任库不够（0x800B0109），
# 因此需要管理员权限 + UAC 提权。脚本用 UTF-8 带 BOM，兼容 Windows PowerShell 5.1 中文。
$certPs1 = @'
$ErrorActionPreference = 'Stop'
$cer = Join-Path $PSScriptRoot 'Img2Pdf-CodeSigning.cer'
if (-not (Test-Path $cer)) {
    Write-Host '未找到 Img2Pdf-CodeSigning.cer' -ForegroundColor Red
    Read-Host '按回车退出'
    exit 1
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host '需要管理员权限来安装信任证书，请在弹出的 UAC 窗口点「是」…'
    $argLine = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '"'
    $p = Start-Process powershell -Verb RunAs -Wait -PassThru -ArgumentList $argLine
    exit $p.ExitCode
}

$c = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cer)
$s = New-Object System.Security.Cryptography.X509Certificates.X509Store('TrustedPeople', 'LocalMachine')
$s.Open('ReadWrite')
if (-not ($s.Certificates | Where-Object { $_.Thumbprint -eq $c.Thumbprint })) { $s.Add($c) }
$s.Close()
Write-Host ''
Write-Host '证书已安装到「本地计算机 -> 受信任的人」。现在可以双击 .msix 文件安装 图片转PDF小工具。' -ForegroundColor Green
Read-Host '按回车退出'
'@
[System.IO.File]::WriteAllText(
    (Join-Path $OutputDir "install-cert.ps1"), $certPs1,
    (New-Object System.Text.UTF8Encoding($true)))

$bat = @'
@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-cert.ps1"
'@
[System.IO.File]::WriteAllText(
    (Join-Path $OutputDir "install-cert.bat"), $bat,
    (New-Object System.Text.UTF8Encoding($false)))

$readme = @"
图片转PDF小工具 安装说明
=========================

1. 双击 install-cert.bat，安装信任证书（只需一次；会弹 UAC，点「是」）。
2. 双击 $msixName，系统会打开「应用安装程序」，点「安装」。
3. 安装完成后，从开始菜单搜索「图片转PDF小工具」即可启动；以后无需再运行前两步。

覆盖安装 / 升级
---------------
- 以后拿到新版 .msix，直接双击安装即可覆盖升级（无需再装证书，数据不受影响）。
- 新版需使用同一张证书签名、且版本号高于旧版。

说明
----
- 证书是自签名证书，只用于证明该安装包来自作者；
  安装后此证书签名的所有后续版本都可直接安装。
- 需要 Windows 10 (1809 及以上) / Windows 11，以及安装时的管理员权限（仅第一次装证书）。
- 安装包自带 .NET 运行时，无需额外安装任何依赖（约 50+ MB 属正常）。
- 卸载：设置 → 应用 → 已安装的应用 → 图片转PDF小工具 → 卸载。
"@
[System.IO.File]::WriteAllText(
    (Join-Path $OutputDir "INSTALL.txt"), $readme,
    (New-Object System.Text.UTF8Encoding($true)))

# 打包成便于直接发送的 zip（文件名保持 ASCII，避免压缩包编码问题）
$zipPath = Join-Path $OutputDir "Img2Pdf_msix_package.zip"
Compress-Archive -Path @(
    (Join-Path $OutputDir $msixName),
    (Join-Path $OutputDir "Img2Pdf-CodeSigning.cer"),
    (Join-Path $OutputDir "install-cert.bat"),
    (Join-Path $OutputDir "install-cert.ps1"),
    (Join-Path $OutputDir "INSTALL.txt")
) -DestinationPath $zipPath -Force

Remove-Item $StagingDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "完成，产物在 $OutputDir：" -ForegroundColor Green
Get-ChildItem $OutputDir | Sort-Object Name | ForEach-Object {
    $size = if ($_.Length -ge 1MB) { "{0,8:0.00} MB" -f ($_.Length / 1MB) }
            else { "{0,8:0.0} KB" -f ($_.Length / 1KB) }
    Write-Host ("  {0}  {1}" -f $size, $_.Name)
}
Write-Host ""
Write-Host "分发：把 Img2Pdf_msix_package.zip 发给对方即可。" -ForegroundColor Gray