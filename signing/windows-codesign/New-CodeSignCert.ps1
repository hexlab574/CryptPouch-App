<#
.SYNOPSIS
    生成 CryptPouch 自签名代码签名证书链（根 CA + 代码签名叶证书）。

.DESCRIPTION
    为什么不用 New-SelfSignedCertificate：在部分机器上它的 CertEnroll 写入通道会报
    NTE_PROV_TYPE_NOT_DEF 0x80090017。这里改用 .NET 的 CertificateRequest 构造。

    为什么是两级：
    直接拿一张自签名 CA 证书去签 exe，Windows 会报「尚未观察到证书的基本约束扩展」
    （TRUST_E_BASIC_CONSTRAINTS），因为代码签名必须由 CA=false 的叶证书完成。
    因此生成：
      - 根证书  BasicConstraints CA=true，仅用于签发，安装到「受信任的根」后即可信任全部签名
      - 叶证书  CA=false，EKU=Code Signing，用来实际签程序

.PARAMETER OutputDirectory
    pfx / cer 输出目录，默认脚本所在目录。

.PARAMETER PfxPassword
    叶证书 pfx 的保护口令。

.EXAMPLE
    pwsh -File .\New-CodeSignCert.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory = $PSScriptRoot,
    [string]$PfxPassword = ''
)

$ErrorActionPreference = 'Stop'

if (-not $PfxPassword) {
    $raw = [byte[]]::new(18)
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($raw)
    $PfxPassword = [Convert]::ToBase64String($raw).Replace('/','_').Replace('+','-').TrimEnd('=')
    Write-Output "已生成 pfx 口令：$PfxPassword"
    Write-Output '请立刻保存该口令，脚本不会再次显示，丢失后 pfx 无法再导入。'
}
Add-Type -AssemblyName System.Security.Cryptography.X509Certificates

$rootSubject = 'CN=CryptPouch Self-Signed Root CA, O=HexLab, C=CN'
$leafSubject = 'CN=HexLab CryptPouch, OU=Release, O=HexLab, C=CN'
$ekuCodeSigning = '1.3.6.1.5.5.7.3.3'

function New-Request {
    param([string]$Subject, [System.Security.Cryptography.RSA]$Key)
    [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        $Subject, $Key,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
}

# ---------- 根 CA ----------
$rootKey = [System.Security.Cryptography.RSA]::Create(4096)
try {
    $rootReq = New-Request -Subject $rootSubject -Key $rootKey
    $rootReq.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $false, 0, $true))
    $rootKu = [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign -bor
              [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::CrlSign
    $rootReq.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new($rootKu, $true))
    $rootReq.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension]::new($rootReq.PublicKey, $false))

    $root = $rootReq.CreateSelfSigned((Get-Date).AddDays(-1), (Get-Date).AddYears(20))
}
finally {
    $rootKey.Dispose()
}

# ---------- 代码签名叶证书 ----------
$leafKey = [System.Security.Cryptography.RSA]::Create(4096)
try {
    $leafReq = New-Request -Subject $leafSubject -Key $leafKey
    $leafReq.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
    $leafReq.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))

    $leafOids = [System.Security.Cryptography.OidCollection]::new()
    [void]$leafOids.Add([System.Security.Cryptography.Oid]::new($ekuCodeSigning))
    $leafReq.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($leafOids, $false))

    $leafReq.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension]::new($leafReq.PublicKey, $false))

    $serial = [byte[]]::new(16)
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($serial)
    $serial[0] = [byte]([Math]::Max(1, $serial[0]))

    $leafPublicOnly = $leafReq.Create($root, (Get-Date).AddDays(-1), (Get-Date).AddYears(5), $serial)
    $leaf = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($leafPublicOnly, $leafKey)
}
finally {
    $leafKey.Dispose()
}

# ---------- 导出 ----------
$rootCerPath = Join-Path $OutputDirectory 'CryptPouch-CodeSign-Root.cer'
$leafPfxPath = Join-Path $OutputDirectory 'CryptPouch-CodeSign.pfx'
$leafCerPath = Join-Path $OutputDirectory 'CryptPouch-CodeSign.cer'

[IO.File]::WriteAllBytes($rootCerPath,
    $root.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
[IO.File]::WriteAllBytes($leafCerPath,
    $leaf.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

$pfxBytes = $leaf.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $PfxPassword)
[IO.File]::WriteAllBytes($leafPfxPath, $pfxBytes)

# ---------- 保留私钥：叶证书进 CurrentUser\My（含私钥），根证书也放一份便于复用 ----------
$flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::PersistKeySet -bor
         [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::UserKeySet
$leafImported = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($pfxBytes, $PfxPassword, $flags)

foreach ($pair in @(@{ Store = 'My'; Cert = $leafImported }, @{ Store = 'My'; Cert = $root })) {
    $st = [System.Security.Cryptography.X509Certificates.X509Store]::new($pair.Store, 'CurrentUser')
    $st.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try {
        if (-not ($st.Certificates | Where-Object Thumbprint -eq $pair.Cert.Thumbprint)) { $st.Add($pair.Cert) }
    }
    finally { $st.Close() }
}

[pscustomobject]@{
    RootSubject = $root.Subject
    RootThumb   = $root.Thumbprint
    RootNotAfter= $root.NotAfter
    LeafSubject = $leaf.Subject
    LeafThumb   = $leaf.Thumbprint
    LeafNotAfter= $leaf.NotAfter
    HasPrivate  = $leafImported.HasPrivateKey
    RootCer     = $rootCerPath
    LeafPfx     = $leafPfxPath
    LeafCer     = $leafCerPath
} | Format-List