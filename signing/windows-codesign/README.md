# Windows 代码签名

CryptPouch 的 Windows 构建使用**自签名**代码签名证书做 Authenticode 签名，不是商业 CA 证书。Windows 默认不信任它，需要先安装本目录的根证书，签名才会显示为「有效」，UAC 也不再提示「未知发布者」。

## 文件

| 文件 | 用途 |
| --- | --- |
| `New-CodeSignCert.ps1` | 生成根证书 + 代码签名叶证书（只需一次，或被吊销后重来） |
| `Sign-CryptPouch.ps1` | 用叶证书给 exe 签名，签完自动复验 |
| `Install-CryptPouchCert.ps1` | 在目标机器安装根证书并复验程序签名 |
| `CryptPouch-CodeSign-Root.cer` | 根证书，对外分发的就是这一个文件，不含私钥 |

私钥（`*.pfx`）与根证书私钥不随仓库分发。

## 证书

| | 根证书 | 叶证书 |
| --- | --- | --- |
| 主体 | `CN=CryptPouch Self-Signed Root CA, O=HexLab, C=CN` | `CN=HexLab CryptPouch, OU=Release, O=HexLab, C=CN` |
| 指纹 | `C28F02627BA5DF9EA3FDEE3048476AA5427B3605` | `C3ABDD458735099487CBE17DC033BB7B11B2DCC6` |
| 有效期 | 至 2046-12-09 | 至 2031-12-09 |
| 密钥 | 4096 位 RSA | 4096 位 RSA |
| 约束 | `CA=true`，仅用于签发 | `CA=false`，EKU=Code Signing |

为什么分两级：直接拿自签名 CA 证书去签 exe，Windows 会报「尚未观察到证书的基本约束扩展」（`TRUST_E_BASIC_CONSTRAINTS`）。Authenticode 要求由 `CA=false` 的叶证书签名，根只负责签发。

## 安装根证书

下载的程序在没装证书的机器上签名状态是「未知错误」，这不是文件损坏。把 `CryptPouch-CodeSign-Root.cer` 和 `Install-CryptPouchCert.ps1` 放在同一目录，然后：

```powershell
# 只影响当前用户，不需要管理员
pwsh -ExecutionPolicy Bypass -File .\Install-CryptPouchCert.ps1

# 装给本机所有用户，需要管理员
pwsh -ExecutionPolicy Bypass -File .\Install-CryptPouchCert.ps1 -AllUsers
```

脚本会先核对证书指纹再导入，防止被替换，导入到「受信任的根证书颁发机构」和「受信任的发布者」，然后复验程序签名，输出 `Valid` 表示成功。

安装后仍提示未知发布者时，先解除文件锁定：

```powershell
Unblock-File -LiteralPath .\CryptPouch-<版本>-win-x64.exe
```

## 给新版本签名

```powershell
# 证书在 CurrentUser\My 中，按指纹自动取用
pwsh -File .\Sign-CryptPouch.ps1 -Path ..\..\artifacts\CryptPouch-<版本>-win-x64.exe

# 证书不在本机时，用 pfx 并让脚本提示输入口令
$env:CP_SIGN_PFX_PASSWORD = '你的口令'
pwsh -File .\Sign-CryptPouch.ps1 -Path <exe> -PfxPath .\CryptPouch-CodeSign.pfx
```

签名后文件大小会增加约 2.3 KB，SHA-256 会变，发布时要重新记录校验值。

## 两点限制

- **信任是本机的**。别人要用，必须自己运行一次安装脚本；没装证书的机器上签名不会通过校验。
- **SmartScreen 看的是下载声誉，不是签名有效性**。刚发布的文件即使签名有效，也可能弹「Windows 已保护你的电脑」，点「更多信息 → 仍要运行」即可。只有商业 OV/EV 证书能消除这个提示。