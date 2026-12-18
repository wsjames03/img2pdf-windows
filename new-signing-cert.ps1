<#
.SYNOPSIS
    生成 / 导入 / 导出 MSIX 签名用的自签名代码签名证书。

.DESCRIPTION
    自签名证书的私钥只保存在生成它的那台电脑的当前用户证书存储 (Cert:\CurrentUser\My) 中，
    不会随 git 仓库同步。仓库里的 signing\ 只有：
      - thumbprint.txt        证书指纹
      - Img2Pdf-CodeSigning.cer  公钥证书
    换一台电脑执行 build-msix.ps1 时，若本机证书存储里没有该指纹的证书（含私钥），
    就需要先运行本脚本：新建一张同主题的证书，或从 PFX 导入原证书。

    证书主题固定为 CN=Img2Pdf Dev, O=Img2Pdf, C=CN（MSIX Publisher 由脚本自动取自证书主题）。

.PARAMETER SigningDir
    写入 thumbprint.txt / .cer 的目录，默认 <仓库根>\signing。

.PARAMETER Force
    覆盖已有 signing\thumbprint.txt 与 .cer。

.PARAMETER Years
    新证书有效期年数，默认 3。

.PARAMETER ExportPfx
    新建证书时同时导出带私钥的 PFX（同一证书可在多台电脑间复用）。
    请妥善保管 .pfx 与密码，不要提交到 git（.gitignore 已忽略 *.pfx）。

.PARAMETER PfxPassword
    ExportPfx / ImportPfx 使用的密码（可为空）。

.PARAMETER ImportPfx
    从已有 PFX 导入证书到当前用户证书存储，并更新 signing\ 文件（用于复现同一签名证书）。

.EXAMPLE
    pwsh -File new-signing-cert.ps1 -Force

.EXAMPLE
    pwsh -File new-signing-cert.ps1 -Force -ExportPfx signing\Img2Pdf-CodeSigning.pfx -PfxPassword "secret"

.EXAMPLE
    pwsh -File new-signing-cert.ps1 -ImportPfx D:\keys\Img2Pdf.pfx -PfxPassword "secret" -Force
#>
[CmdletBinding()]
param(
    [string]$SigningDir,
    [switch]$Force,
    [int]$Years = 3,
    [string]$ExportPfx,
    [string]$PfxPassword = "",
    [string]$ImportPfx
)

$ErrorActionPreference = "Stop"

if (-not $SigningDir) { $SigningDir = Join-Path $PSScriptRoot "signing" }
$SigningDir = [System.IO.Path]::GetFullPath($SigningDir)
New-Item -ItemType Directory -Force -Path $SigningDir | Out-Null
$thumbFile = Join-Path $SigningDir "thumbprint.txt"
$cerFile = Join-Path $SigningDir "Img2Pdf-CodeSigning.cer"

if ($ImportPfx) {
    if (-not (Test-Path $ImportPfx)) { throw "找不到 PFX 文件：$ImportPfx" }
    $imported = if ($PfxPassword) {
        $sec = ConvertTo-SecureString -String $PfxPassword -AsPlainText -Force
        Import-PfxCertificate -FilePath (Resolve-Path $ImportPfx).Path -CertStoreLocation Cert:\CurrentUser\My -Password $sec
    } else {
        Import-PfxCertificate -FilePath (Resolve-Path $ImportPfx).Path -CertStoreLocation Cert:\CurrentUser\My
    }
    $cert = @($imported) | Where-Object { $_.HasPrivateKey } | Select-Object -First 1
    if (-not $cert) { $cert = @($imported)[0] }
    if (-not $cert) { throw "PFX 中没有可用证书。" }
    Write-Host "已从 PFX 导入证书：$($cert.Thumbprint)" -ForegroundColor Green
} else {
    if ((Test-Path $thumbFile) -and -not $Force) {
        throw "signing\thumbprint.txt 已存在。确需重新生成请加 -Force（注意：换证书后已安装用户需重新运行新的 install-cert.bat）。"
    }

    $params = @{
        Type               = 'CodeSigningCert'
        Subject            = 'CN=Img2Pdf Dev, O=Img2Pdf, C=CN'
        KeyAlgorithm       = 'RSA'
        KeyLength          = 3072
        HashAlgorithm      = 'SHA256'
        NotAfter           = (Get-Date).AddYears($Years)
        CertStoreLocation  = 'Cert:\CurrentUser\My'
        KeyExportPolicy    = if ($ExportPfx) { 'Exportable' } else { 'NonExportable' }
    }
    $cert = New-SelfSignedCertificate @params
    Write-Host "已生成新证书：$($cert.Thumbprint)" -ForegroundColor Green

    if ($ExportPfx) {
        $dir = Split-Path -Parent ([System.IO.Path]::GetFullPath($ExportPfx))
        if ($dir) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        $sec = ConvertTo-SecureString -String $PfxPassword -AsPlainText -Force
        Export-PfxCertificate -Cert $cert -FilePath $ExportPfx -Password $sec | Out-Null
        Write-Host "已导出 PFX：$ExportPfx（含私钥，请妥善保管，勿提交到 git）" -ForegroundColor Yellow
    }
}

[System.IO.File]::WriteAllText($thumbFile, $cert.Thumbprint)
[System.IO.File]::WriteAllBytes($cerFile, $cert.Export(
    [System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

Write-Host "已更新 $thumbFile"
Write-Host "已更新 $cerFile"
Write-Host ""
Write-Host "主题   : $($cert.Subject)"
Write-Host "指纹   : $($cert.Thumbprint)"
Write-Host "到期   : $($cert.NotAfter.ToString('yyyy-MM-dd'))"
if (-not $ImportPfx) {
    Write-Host ""
    Write-Host "注意：如换了新证书，已安装旧版的用户需重新运行一次新的 install-cert.bat 才能升级。" -ForegroundColor Yellow
}
Write-Host "下一步：pwsh -File build-msix.ps1"