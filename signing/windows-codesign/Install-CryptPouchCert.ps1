<#
.SYNOPSIS
    安装 CryptPouch 自签名代码签名根证书，使已签名的 CryptPouch 程序在本机被信任。

.DESCRIPTION
    自签名证书没有公共 CA 背书，Windows 默认不信任。把根证书导入「受信任的根证书颁发机构」
    后，由它签发的 CryptPouch 程序才会显示为有效签名，UAC 也不再提示「未知发布者」。

    脚本做的事：
      1. 读取同目录（或 -CertificatePath 指定）的 CryptPouch-CodeSign-Root.cer
      2. 校验证书指纹与预期一致，防止被替换
      3. 导入 CurrentUser\Root（默认，无需管理员）或 LocalMachine\Root（-AllUsers，需管理员）
      4. 顺带放入 TrustedPublisher，减少「是否信任此发布者」的弹窗
      5. 复验指定程序的签名状态

.PARAMETER CertificatePath
    根证书路径，默认脚本目录下的 CryptPouch-CodeSign-Root.cer

.PARAMETER AllUsers
    装到本机所有用户（LocalMachine），需要管理员权限

.PARAMETER VerifyPath
    安装后要复验签名的程序路径，可多个；默认自动查找同目录上级 artifacts 里的 exe

.EXAMPLE
    pwsh -ExecutionPolicy Bypass -File .\Install-CryptPouchCert.ps1

.EXAMPLE
    # 管理员身份，装给所有用户
    pwsh -ExecutionPolicy Bypass -File .\Install-CryptPouchCert.ps1 -AllUsers
#>
[CmdletBinding()]
param(
    [string]$CertificatePath,
    [switch]$AllUsers,
    [string[]]$VerifyPath
)

$ErrorActionPreference = 'Stop'
$expectedThumbprint = 'C28F02627BA5DF9EA3FDEE3048476AA5427B3605'

if (-not $CertificatePath) {
    $CertificatePath = Join-Path $PSScriptRoot 'CryptPouch-CodeSign-Root.cer'
}
if (-not (Test-Path -LiteralPath $CertificatePath)) {
    throw "找不到根证书：$CertificatePath"
}

$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
    (Resolve-Path -LiteralPath $CertificatePath).Path)

Write-Output "根证书：$($cert.Subject)"
Write-Output "指纹：  $($cert.Thumbprint)"
Write-Output "有效期：$($cert.NotBefore.ToString('yyyy-MM-dd')) ~ $($cert.NotAfter.ToString('yyyy-MM-dd'))"

if ($cert.Thumbprint -ne $expectedThumbprint) {
    throw "证书指纹不匹配。预期 $expectedThumbprint，实际 $($cert.Thumbprint)。若这是你自己重新生成的证书，请修改脚本里的 expectedThumbprint。"
}

$location = if ($AllUsers) { 'LocalMachine' } else { 'CurrentUser' }
if ($AllUsers) {
    $isAdmin = ([Security.Principal.WindowsPrincipal]::new(
        [Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) { throw '-AllUsers 需要管理员权限，请用「以管理员身份运行」打开 PowerShell 后重试。' }
}

foreach ($storeName in @('Root', 'TrustedPublisher')) {
    $store = [System.Security.Cryptography.X509Certificates.X509Store]::new($storeName, $location)
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try {
        if ($store.Certificates | Where-Object { $_.Thumbprint -eq $cert.Thumbprint }) {
            Write-Output "[$location\$storeName] 已存在，跳过"
        }
        else {
            $store.Add($cert)
            Write-Output "[$location\$storeName] 已导入"
        }
    }
    finally {
        $store.Close()
    }
}

if (-not $VerifyPath) {
    # 在脚本目录、上级目录、以及上级目录的 artifacts 子目录里找 CryptPouch 主程序
    $candidates = @(
        (Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'CryptPouch-*-win-x64.exe' -ErrorAction SilentlyContinue)
        (Get-ChildItem -LiteralPath (Split-Path -Parent $PSScriptRoot) -Filter 'CryptPouch-*-win-x64.exe' -ErrorAction SilentlyContinue)
        (Get-ChildItem -LiteralPath (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'artifacts') -Filter 'CryptPouch-*-win-x64.exe' -ErrorAction SilentlyContinue)
    ) | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($candidates) { $VerifyPath = @($candidates.FullName) }
}

if ($VerifyPath) {
    Write-Output ''
    foreach ($p in $VerifyPath) {
        if (-not (Test-Path -LiteralPath $p)) { Write-Output "跳过（不存在）：$p"; continue }
        $sig = Get-AuthenticodeSignature -LiteralPath $p
        Write-Output ("{0}  ->  {1}" -f (Split-Path -Leaf $p), $sig.Status)
        if ($sig.Status -eq 'Valid') {
            Write-Output "    签名者：$($sig.SignerCertificate.Subject)"
        }
        else {
            Write-Output "    原因：$($sig.StatusMessage)"
        }
    }
}

Write-Output ''
Write-Output '完成。若某个已下载的程序仍显示「未知发布者」，先解除文件锁定：'
Write-Output '    Unblock-File -LiteralPath <exe 路径>'
Write-Output '提示：本机信任只对本机生效，其他人使用仍需运行本脚本安装同一张根证书。'