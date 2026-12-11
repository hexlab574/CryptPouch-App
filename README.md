# CryptPouch - Windows and Android encryption app

CryptPouch is a local-first file and text encryption app built with .NET 9, MAUI and
Blazor Hybrid. It runs as a normal Windows desktop program and as an Android app, and
it interoperates with the bundled Python CLI at the ciphertext level.

Version 2.18.3 (versionCode 21830). No account, no network call, no telemetry. Every
ciphertext is produced and consumed on the local machine.

## Contents

- [Quick start](#quick-start)
- [Build from source](#build-from-source)
- [Release artifacts](#release-artifacts)
- [Single-exe distribution](#single-exe-distribution)
- [Application icon](#application-icon)
- [Features](#features)
- [Cipher suites and parameters](#cipher-suites-and-parameters)
- [Encoding board](#encoding-board)
- [Supported languages and formats](#supported-languages-and-formats)
- [Sensitive state and mode changes](#sensitive-state-and-mode-changes)
- [Wallpaper and appearance](#wallpaper-and-appearance)
- [Performance](#performance)
- [Android notes](#android-notes)
- [Windows code signing](#windows-code-signing)
- [Verification](#verification)
- [Known limitations](#known-limitations)
- [CLI interoperability](#cli-interoperability)

## Quick start

Windows: run `CryptPouch-2.18.3-win-x64.exe` from the
[2.18.3 release](https://github.com/hexlab574/CryptPouch-App/releases/tag/v2.18.3).
The first launch unpacks the runtime into `%LOCALAPPDATA%\CryptPouch\runtime\2.18.3`
and opens the window. Later launches reuse that cache. The exe carries a valid
Authenticode signature, but the certificate is self-signed: on a machine that has not
installed the root certificate, Windows reports the signature as unknown. See
[Windows code signing](#windows-code-signing).

Android: install `CryptPouch-2.18.3-arm64-v8a.apk` on a phone or tablet, or
`CryptPouch-2.18.3-x86_64.apk` on an emulator or an Intel device. Both come from the
same release and are signed with the same release key as earlier versions, so they
upgrade in place over v2.15.0 through v2.18.2 without uninstalling.

The interface starts in Chinese. Open Settings -> Language and choose English; every
page follows immediately.

## Build from source

Prerequisites:

- .NET 9 SDK with the MAUI workload
- Windows 10/11 SDK for the Windows target
- JDK 17 and Android SDK build-tools 36 for the Android target

The solution file does not include the app project, so build the project directly.

Windows Release:

```powershell
dotnet publish src\CryptPouch.App\CryptPouch.App.csproj `
  -c Release -f net9.0-windows10.0.19041.0
```

Android Release (signed):

```powershell
dotnet publish src\CryptPouch.App\CryptPouch.App.csproj `
  -f net9.0-android -c Release `
  -p:PublishTrimmed=true -p:AndroidLinkMode=SdkOnly -p:AndroidEnableProfiledAot=true `
  -p:AndroidKeyStore=true `
  -p:AndroidSigningKeyStore=signing\cryptpouch-release.jks `
  -p:AndroidSigningKeyAlias=cryptpouch `
  -p:AndroidSigningStorePass=$env:CP_STORE_PASS `
  -p:AndroidSigningKeyPass=$env:CP_KEY_PASS
```

Unit tests:

```powershell
dotnet test tests\CryptPouch.Tests\CryptPouch.Tests.csproj -c Release
```

## Release artifacts

Every published version is attached to a release in this repository:
https://github.com/hexlab574/CryptPouch-App/releases

| Artifact | Size | Notes |
| --- | --- | --- |
| `CryptPouch-2.18.3-win-x64.exe` | 142,110,496 B (135.53 MiB) | Single file; unpacks once to `%LOCALAPPDATA%\CryptPouch\runtime\2.18.3`; Authenticode-signed; SHA-256 `46F5464B9284BD792627D4B2C69CA06136EC668C01688EF1116232DA5E9196DD` |
| `CryptPouch-2.18.3-arm64-v8a.apk` | 25,292,288 B (24.12 MiB) | versionCode 21830, versionName 2.18.3, `arm64-v8a` |
| `CryptPouch-2.18.3-x86_64.apk` | 25,652,171 B (24.46 MiB) | versionCode 21830, versionName 2.18.3, `x86_64` |
| `SHA256SUMS-2.18.3.txt` | 95 B | Checksum for the Windows exe |
| `SHA256SUMS-2.18.3-apk.txt` | 193 B | Checksums for both APKs |

The APK is split per ABI to keep each file under the 30 MB limit of a release asset.
Both packages carry the same `versionCode` and the same signing certificate, so a
device installs whichever one matches its architecture and nothing else differs.
Files from earlier versions stay online unchanged.

Android package identity: `com.hexlab.cryptpouch`, minSdk 24, targetSdk 35.
## Single-exe distribution

A normal .NET single-file publish cannot absorb a MAUI Blazor `wwwroot`: the static
files stay next to the exe. CryptPouch therefore uses a small self-extracting launcher
(`tools\CryptPouch.Launcher`) that embeds the complete portable build as `payload.zip`.

- First launch verifies and unpacks 640 files into
  `%LOCALAPPDATA%\CryptPouch\runtime\2.18.3`, then starts `CryptPouch.App.exe` from
  that cache. On the reference machine this took 12.5 seconds.
- Later launches reuse the cache and start in about 1.4 seconds.
- A named mutex prevents two launches from unpacking at the same time.
- A `.ready` marker plus checks for `CryptPouch.App.exe`, `CryptPouch.App.dll` and
  `wwwroot\index.html` decide whether the cache is complete; a damaged cache is
  rebuilt automatically.
- Nothing is written to the registry and no administrator rights are required. To
  remove the app, delete the exe and `%LOCALAPPDATA%\CryptPouch`.

The exe is Authenticode-signed with a self-signed certificate, so Windows reports the
signature as valid only after the root certificate is installed. SmartScreen judges
download reputation rather than signature validity, so a freshly published file may
still show "Windows protected your PC"; choose "More info" then "Run anyway" after
confirming the SHA-256. See [Windows code signing](#windows-code-signing).

## Application icon

The real icon is the supplied 1024 x 1024 artwork (grey-haired character with the
"SOLD OUT" stamp). It lives in `src\CryptPouch.App\Resources\AppIcon`:

- `appicon.png` and `appicon-icon.png`: source artwork used by MAUI for Windows tiles
  and Android launcher icons.
- `app.ico`: 256 x 256 Windows icon used by `ApplicationIcon`.
- `tools\CryptPouch.Launcher\app.ico`: identical copy embedded in the single exe.

Version 2.17.0 fixes the v2.16.0 defect where the single exe and the portable
`CryptPouch.App.exe` displayed the purple .NET placeholder. Both executables now
carry the real artwork; the verification step extracts the icon from the final PE
file and compares it with the source image.

## Features

- Text encryption and decryption with automatic format detection.
- File encryption and decryption in 1 MiB chunks; XChaCha volumes up to 200 GiB.
- Batch encryption of a directory with a SHA-256 manifest, and packing a directory
  into one volume.
- Hashes: MD5, SHA-1, SHA-256 and SHA-512, for text and files.
- RSA: 2048, 3072 and 4096-bit keys, OAEP with SHA-256, PEM import and export,
  optional PBES2 passphrase protection.
- Password generator and strength report: dictionary words, years and keyboard runs,
  scored as you type.
- Encoding board with 12 encodings and 10 classical ciphers.
- Settings: Chinese/English UI, default algorithm, default KDF cost, clipboard
  auto-clear, Android screen guard, developer self-test.
- Appearance: light, dark or system; six accents plus a custom colour picker; five
  CSS wallpapers plus a local image; three gradient strengths; three looks each for
  buttons, cards and badges.
- Collapsible help on all eight pages, closed by default, describing real limits
  rather than marketing copy.

## Cipher suites and parameters

All text and volume formats are self-describing and authenticated. The header
(format marker, KDF parameters, salt and nonce) is part of the authenticated data, so
a single changed byte fails the whole operation instead of releasing partial
plaintext.

The text page stores and displays ciphertext as Base64 text around the `$...$`
payload, so it can go through chat or mail unchanged; the decrypt box accepts both
the Base64 form and the raw payload.

| Format | Cipher | Key | Nonce / IV | Authentication |
| --- | --- | --- | --- | --- |
| `$XS1$` | XChaCha20-Poly1305 | 256-bit | 24-byte nonce | 16-byte Poly1305 tag |
| `$CP4$`, `$CP3$` | AES-256-GCM | 256-bit | 12-byte nonce | 16-byte GCM tag |
| `$AC3$`, `$AC2$` | AES-256-CBC + HMAC-SHA256 | 256-bit enc + 256-bit MAC | 16-byte IV | 32-byte HMAC, encrypt-then-MAC |
| `$CC2$`, `$CC1$` | ChaCha20-Poly1305 | 256-bit | 12-byte nonce | 16-byte tag |
| `$AG2$` | AES-256-GCM with PBKDF2 | 256-bit | 12-byte nonce | 16-byte GCM tag |
| no prefix | earliest AES-CBC format | legacy | legacy | legacy |

Key derivation is Argon2id with a 16-byte random salt and a 32-byte output:

- Standard: 64 MiB memory, 3 passes, parallelism 4.
- High security: 256 MiB memory, 4 passes, parallelism 4.
- Legacy CBC and AG2 formats use PBKDF2-HMAC-SHA256 with 600,000 or 100,000
  iterations, depending on the format.

Passwords are 1 to 128 characters, encoded as UTF-8. Empty passwords are rejected.
Plaintext and passwords are never written to logs or to `ui-state.json`.

Legacy formats remain decryptable for data continuity. New work should use `$XS1$`
or `$CP4$`; the decrypt result marks legacy input and suggests re-encryption.

## Encoding board

The encoding board is deliberately separate from encryption: it produces no `$..$`
volume, no manifest entry and no batch job. Anyone can reverse its output.

Encodings (12):

1. Base64
2. Base64URL
3. Base32 (RFC 4648)
4. Base32hex
5. Base32 Crockford (O reads as 0, I/L as 1, hyphens ignored)
6. Base16 / hex
7. Base58 (Bitcoin alphabet)
8. Base62 (`0-9A-Za-z`)
9. Ascii85 (Adobe)
10. URL percent-encoding
11. HTML entities
12. Unicode escapes (`\uXXXX`, `\UXXXXXXXX`, `\\`)

Classical ciphers (10): Caesar, ROT13, Atbash, Affine, Vigenere, Beaufort,
Gronsfeld, Rail fence, Columnar transposition and Morse. They only transform ASCII
letters; CJK, digits and punctuation pass through unchanged. Morse rejects characters
it cannot represent instead of silently dropping them.

## Supported languages and formats

- Text: UTF-8. Chinese, English, Japanese, Korean, Arabic, Cyrillic, emoji, line
  breaks and punctuation round-trip exactly. No Unicode normalisation is applied, so
  composed and decomposed forms remain byte-distinct.
- Files: any byte stream, including zip, 7z, PDF, Office, images, video, APK and EXE.
  The app does not parse the container; it streams 1 MiB chunks.
- UI: Chinese and English. Ciphertext is language-neutral and decrypts in either UI.
- File names: volumes do not store the original name or extension. You choose the
  output name when decrypting.

## Sensitive state and mode changes

Switching between encrypt and decrypt is treated as a privacy boundary.

- Text page: plaintext, ciphertext, password, password visibility, message, detected
  format, legacy flag and the clipboard copy of the previous value are all cleared.
- Files page: selected file, file name, password, output path, last result and
  progress are cleared.
- Hash page: text, digest and selected file are cleared when switching text/file.
- Encoding page: input, key, result and clipboard copy are cleared when switching
  between encoding and classical ciphers, or between encode and decode.
- The Clear buttons also clear the clipboard entry only when it still holds the
  value this page produced; unrelated clipboard content is never touched.

## Wallpaper and appearance

Wallpapers accept PNG, JPEG, WebP, GIF and BMP. The custom image is decoded and
downscaled in the WebView, saved as JPEG with a 1600 px long edge and a size budget of
about 500 KB, then stored locally in `ui-state.json`. ICO, CUR, SVG, TIFF, HEIC and
AVIF are rejected before an `img` element decodes them, so a bad file cannot crash the
WebView. Version 2.17.0 adds both a filename/MIME gate and a magic-byte sniff; a PNG
file renamed to `.ico` and an ICO file renamed to `.png` are both stopped.

Custom UI colours are applied by writing `--accent`, `--accent-2`, `--accent-soft`,
`--accent-rgb`, `--accent-2-rgb` and `--on-accent` on `<html>`. Light themes darken
the pick until it reaches 4.5:1 against white; dark themes lighten it against the
near-black background. Button gradients, focus rings, selected segments and the
primary-button shadow all read these variables, so the buttons follow the picker
rather than staying cyan.

Appearance preferences: `cp_theme`, `cp_btn`, `cp_card`, `cp_badge`, `cp_accent`,
`cp_accent_hex`, `cp_wall`, `cp_wall_img`, `cp_grad`. `localStorage` keys `cpui` and
`cpwallimg` are only a first-paint hint; the C# values in `ui-state.json` are the
authority.

## Performance

- Progress reports are throttled to one Blazor render per stage change, 2 percent or
  90 ms, whichever comes first. A 1 GiB file therefore does not post thousands of
  renders.
- Appearance application is revision-checked; the shell and the settings page no
  longer repaint the WebView twice with the same values.
- Card pointer sheen runs only on devices with a fine pointer and hover. Touch
  layouts drop backdrop blur and large shadows.
- `prefers-reduced-motion` disables the non-essential transitions.
- Android Release uses SDK-only trimming plus Profiled AOT; this is the main fix for
  the "tap and wait" feel of earlier debug builds.

## Android notes

- Storage uses the Storage Access Framework; the app does not request
  `MANAGE_EXTERNAL_STORAGE`.
- Batch work happens in the app sandbox. Files imported through the picker are copied
  into the sandbox first.
- The screen-guard switch blocks screenshots and screen recording for the app window.
- Reading the clipboard in the background is restricted on recent Android versions;
  the auto-clear timer therefore only clears when the platform permits a read.
- Android release signing uses a keystore that is kept out of this repository, alias
  `cryptpouch`, certificate `CN=CryptPouch, OU=HexLab, O=HexLab, C=CN`, SHA-256
  `d0d88d62 0be2b3ba 8f61967d 8fe0a6f5 f7fb59da 135bcdd6 6d2842d6 56cda5e4`.
  Every future version must reuse the same key or Android treats it as a different app.
  The certificate fingerprint above identifies that key in public; the key itself is not
  distributed here. Generate your own keystore to build a signed APK locally.

## Windows code signing

The Windows build is signed with a two-level self-signed chain: a root CA that only
issues certificates, and a leaf certificate with `CA=false` and EKU Code Signing that
signs the executable. Signing directly with a self-signed CA certificate makes Windows
report `TRUST_E_BASIC_CONSTRAINTS` instead of a valid signature, which is why the chain
has two levels.

| | Subject | SHA-1 thumbprint | Valid until |
| --- | --- | --- | --- |
| Root | `CN=CryptPouch Self-Signed Root CA, O=HexLab, C=CN` | `C28F02627BA5DF9EA3FDEE3048476AA5427B3605` | 2046-12-09 |
| Leaf | `CN=HexLab CryptPouch, OU=Release, O=HexLab, C=CN` | `C3ABDD458735099487CBE17DC033BB7B11B2DCC6` | 2031-12-09 |

Both keys are 4096-bit RSA with SHA-256. The private keys are not in this repository.
`signing/windows-codesign/` holds the root certificate, the install script, the signing
script and a generator for a replacement chain; the README in that folder documents the
whole flow.

To trust the signature on a machine, download `CryptPouch-CodeSign-Root.cer` and
`Install-CryptPouchCert.ps1` from that folder, keep them side by side, and run:

```powershell
pwsh -ExecutionPolicy Bypass -File .\Install-CryptPouchCert.ps1           # current user
pwsh -ExecutionPolicy Bypass -File .\Install-CryptPouchCert.ps1 -AllUsers # all users
```

Afterwards `Get-AuthenticodeSignature .\CryptPouch-2.18.3-win-x64.exe` reports `Valid`.
Trust is per machine: the same unmodified file on a machine without the root
certificate reports an unknown error, which means the certificate is missing, not that
the file is damaged.
## Verification

*The table below records the run that shipped with 2.17.0. The 2.18.3 build uses the same pipeline and is checked by signature, checksum and package contents before upload.*

| Check | Method | Result |
| --- | --- | --- |
| Unit tests | `dotnet test -c Release` | 92 / 92 passed, including all 12 encodings and the new Crockford/Base62/HTML/Unicode cases |
| Windows build | `dotnet build -c Release -f net9.0-windows10.0.19041.0` | 0 warnings, 0 errors |
| Windows portable package | publish to `windows-x64-visual9` | 640 files, 261,930,164 B, FileVersion 2.17.0.0 |
| Windows exe icon | extract icon from `CryptPouch.App.exe` and compare with source artwork | Real artwork, not the .NET placeholder |
| Mode clearing (text) | CDP: type plaintext and password, switch to decrypt, switch back | Plaintext, ciphertext and password all empty in both directions |
| Encoding UI | CDP: read the encoding select and run Base62 on "Hello" | 12 options; output `5TP3P3v` |
| Encoding mode clearing | CDP: type input/key/result, switch direction | Input, key, result and clipboard copy cleared |
| Version labels | CDP: read sidebar and settings | `v2.17.0 / Win + Android`, settings pill `v2.17.0` |
| Wallpaper gate | JS gate: `.ico`, `.svg`, `.tif`, `.heic`, `.avif` names and magic bytes | Rejected with a message before decode, no WebView crash |
| Custom accent | Set `#7c3aed`, read `--accent`, `.btn.primary` background and shadow | Accent variables and button shadow follow the picker |
| Android APK | `apksigner verify` and `aapt2 dump badging` | Signer `CN=CryptPouch, OU=HexLab, O=HexLab, C=CN`, SHA-256 `d0d88d62...56cda5e4`; package `com.hexlab.cryptpouch`, versionCode 21700, versionName 2.17.0, minSdk 24, targetSdk 35; 40,799,106 B |

## Known limitations

- The single exe unpacks about 250 MiB into `%LOCALAPPDATA%` on first run and shows
  no progress window while it does so; this takes 12.5 seconds on the reference
  machine. This is a deliberate trade-off: a plain MAUI single-file publish still
  leaves `wwwroot` outside the exe.
- The Android release manifest declares `android.permission.INTERNET` and
  `ACCESS_NETWORK_STATE` because the MAUI template adds them. The app code opens no
  outbound connection; the UI is served from a local asset host.
- On Android, a volume write falls back to a plain flush when the platform refuses
  `Flush(flushToDisk: true)`; the data reaches the OS, but a power cut immediately
  afterwards can lose it. Settings -> Developer options -> Platform self-test shows
  whether the strong flush is available.
- The Windows exe is signed with a self-signed certificate, so SmartScreen reputation
  warnings can still appear until the file has been downloaded widely.
- The app has no true single-file direct-load mechanism for Blazor static assets.
- ICO is not supported as a wallpaper. The fix is a clean rejection, not ICO
  decoding; Windows ICO support would require a platform decoder and would still fail
  on Android.
- Android release builds need about 2 GB of free commit charge for AOT. If the build
  reports `MSB4018`, `IL1012` or `NETSDK1144`, stop stray dotnet processes and retry.
- Real-device Android testing is not available in this environment; the APK is
  verified by signature, manifest and package contents, not by installing it on a
  phone.
- Legacy `$AC2$`, `$CC1$`, `$AG2$` and no-prefix formats are kept for compatibility.
  They are older constructions; re-encrypt important data with `$XS1$` or `$CP4$`.
- Text encryption is intended for short messages. RSA OAEP-SHA256 accepts about 190
  bytes with a 2048-bit key, 318 with 3072 and 446 with 4096; use file volumes for
  larger data.

## CLI interoperability

The Python CLI and the app share the same ciphertext layout and prefixes. A value
encrypted in either place decrypts in the other, including the `$XS1$` header with
Argon2id parameters.

- The CLI writes and reads `$XS1$`, `$CP4$`, `$CP3$`, `$AG2$`, `$AC3$`, `$AC2$`,
  `$CC2$`, `$CC1$` and the no-prefix legacy format.
- XChaCha volumes use 1 MiB chunks and a 24-byte nonce; the header carries KDF cost,
  salt and nonce.
- RSA PEMs are SPKI public keys and PKCS#8 private keys. Passphrase-protected keys
  use PBES2 (PBKDF2-SHA256 + AES-256-CBC); the CLI's scrypt-protected PEMs must be
  exported without a passphrase before importing them in the app.
- The CLI remains dependency-free on the Python side; the app does not call it at
  runtime.

## Upgrade notes

- Windows: replace the old exe. The new version uses a separate cache folder
  (`runtime\2.18.3`), so a first run after upgrade unpacks again.
- Android: install the new APK over the old one. The signing certificate is unchanged,
  so user data and app settings survive.
- Appearance and language preferences persist in `ui-state.json` across both
  upgrades.

## Downloads

- Windows and Android builds: https://github.com/hexlab574/CryptPouch-App/releases
- Self-hosted F-Droid repository: https://hexlab574.github.io/CryptPouch-FDroid/repo

New versions never overwrite older files. Android APKs are also submitted to the
open-source stores (F-Droid and IzzyOnDroid).
## License

MIT. See [LICENSE](LICENSE).