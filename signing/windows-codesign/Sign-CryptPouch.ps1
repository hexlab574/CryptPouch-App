<#
.SYNOPSIS
    用 CryptPouch 自签名叶证书给程序做 Authenticode 签名。

.DESCRIPTION
    优先从 CurrentUser\My 按指纹取带私钥的叶证书；取不到时用 pfx 导入。
    签名算法 SHA-256，签名后立即复验。

    注意：单文件发布（self-contained single file）的 exe 可以直接签；
    若发布的是解压目录，应对目录里的主程序 exe 逐个签。

.PARAMETER Path
    要签名的文件，可多个

.PARAMETER PfxPath
    叶证书 pfx，默认脚本目录下的 CryptPouch-CodeSign.pfx

.PARAMETER PfxPassword
    pfx 口令

.EXAMPLE
    pwsh -File .\Sign-CryptPouch.ps1 -Path ..\..\artifacts\CryptPouch-2.18.3-win-x64.exe

.EXAMPLE
    pwsh -File .\Sign-CryptPouch.ps1 -Path .\dist\CryptPouch.App.exe, .\dist\RestartAgent.exe
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string[]]$Path,

    [string]$PfxPath,
    [string]$PfxPassword = $env:CP_SIGN_PFX_PASSWORD,
    [string]$CertificateThumbprint = 'C3ABDD458735099487CBE17DC033BB7B11B2DCC6'
)

$ErrorActionPreference = 'Stop'

if (-not $PfxPath) { $PfxPath = Join-Path $PSScriptRoot 'CryptPouch-CodeSign.pfx' }

$cert = Get-ChildItem Cert:\CurrentUser\My |
        Where-Object { $_.Thumbprint -eq $CertificateThumbprint -and $_.HasPrivateKey } |
        Select-Object -First 1

if (-not $cert) {
    if (-not (Test-Path -LiteralPath $PfxPath)) {
        throw "证书不在证书存储中，也找不到 pfx：$PfxPath"
    }
    if (-not $PfxPassword) {
        $sec = Read-Host -AsSecureString '输入 pfx 口令'
        $PfxPassword = [System.Net.NetworkCredential]::new('', $sec).Password
    }
    $pfxBytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PfxPath).Path)
    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::PersistKeySet -bor
             [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::UserKeySet
    $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($pfxBytes, $PfxPassword, $flags)
    $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', 'CurrentUser')
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try { if (-not ($store.Certificates | Where-Object Thumbprint -eq $cert.Thumbprint)) { $store.Add($cert) } }
    finally { $store.Close() }
    Write-Output "已从 pfx 导入叶证书：$($cert.Thumbprint)"
}

Write-Output "签名证书：$($cert.Subject)（$($cert.Thumbprint)）"

foreach ($item in $Path) {
    if (-not (Test-Path -LiteralPath $item)) { Write-Output "跳过（不存在）：$item"; continue }
    $full = (Resolve-Path -LiteralPath $item).Path
    $before = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash

    $null = Set-AuthenticodeSignature -LiteralPath $full -Certificate $cert -HashAlgorithm SHA256
    $sig = Get-AuthenticodeSignature -LiteralPath $full

    Write-Output ''
    Write-Output "文件：$full"
    Write-Output "  大小  $((Get-Item -LiteralPath $full).Length) B（签名前 $($before.Substring(0,16))…）"
    Write-Output "  状态  $($sig.Status)"
    if ($sig.Status -ne 'Valid') { Write-Output "  原因  $($sig.StatusMessage)（安装根证书后重新复验即可）" }
    Write-Output "  签名后 SHA-256  $((Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash)"
}