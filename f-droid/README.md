# F-Droid main repository submission

`metadata/com.hexlab.cryptpouch.yml` is the app description used by
[fdroiddata](https://gitlab.com/fdroid/fdroiddata). It is kept here so the
submission can be reproduced, and so the build situation is documented.

## Status

F-Droid builds every app from source on its own build servers. This app cannot
be built there: it is a .NET 9 + MAUI Blazor Hybrid application, and producing a
signed APK requires the .NET SDK, the Android NDK/AOT toolchain and roughly 2 GB
of RAM per ABI. The recipe therefore carries `Binaries:` (the signed APK attached
to the tagged upstream release) and a `disable:` note on the build entry.

Submitting it needs one of:

- an `fdroiddata` merge request that adds `metadata/com.hexlab.cryptpouch.yml`
  (fork, commit, open MR, state the build limitation and ask for a Binaries
  based listing), or
- a request to the F-Droid team to accept the upstream APK.

Without an accepted build method the main repository will normally decline the
app, which is why the listing that actually gets published today is the one at
IzzyOnDroid (it ships developer-signed APKs).

## APKs

Both files are signed with the release key
`d0d88d620be2b3ba8f61967d8fe0a6f5f7fb59da135bcdd66d2842d656cda5e4`:

| File | Size | SHA-256 |
| --- | --- | --- |
| `CryptPouch-2.18.3-arm64-v8a.apk` | 25,292,288 B | `1CAD6D216424DAFAFA51FA42C49A2C48AA00EE6202D0A609ED722A0E590912CE` |
| `CryptPouch-2.18.3-x86_64.apk` | 25,652,171 B | `1752223EB3EAB6F61C39459C93887D2B1AE6F609A0D5AF1A61C44481F6C9FEEA` |
