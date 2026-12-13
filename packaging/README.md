# Release packaging

QuickPackage is Linux-only and ships two CPU architectures:

| Channel | Artifact | Runtime requirement | Notes |
| --- | --- | --- | --- |
| **Native AOT** (primary) | tarball, `.deb`, `.pkg.tar.zst`, AppImage | glibc only | Deb and Arch packages are built from this output |
| `self-contained` | tarball | glibc only | Fallback if Native AOT is unavailable |
| `framework` | tarball | .NET 10 runtime | Alternative channel; no deb/Arch package |
| `static` | tarball | static runtime | Experimental; see below |

Native AOT is the primary release channel. The `.deb` and Arch packages are
always produced from the AOT publish directory.

## Quick start (native host)

```bash
# AOT + tarball + deb + Arch package + AppImage for the current architecture
./packaging/build.sh

# Only the portable tarball
./packaging/build.sh --formats tar

# Alternative channels
./packaging/build.sh --mode framework --formats tar
./packaging/build.sh --mode self-contained --formats tar
```

Artifacts are written to `dist/release/`. Intermediate publish trees live in
`dist/<version>/<rid>/<mode>/`. On a non-Debian host the default build skips
the `.deb` with a warning; set `ALLOW_NATIVE_DEB=1` to build a local test
package anyway.

Useful environment variables:

- `VERSION` or `--version`: package version (defaults to `<Version>` in the
  csproj).
- `MAINTAINER`: maintainer field used by deb and Arch packages.
- `ALLOW_NATIVE_DEB=1`: allow building a test `.deb` on a non-Debian host.
  Release debs must be built on the Ubuntu 22.04 CI runner.
- `SKIP_APPIMAGE_SMOKE=1`: skip the AppImage self-test.
- `PKGREL`: Arch `pkgrel` (default `1`).

## Architecture rules

- `linux-x64` and `linux-arm64` are supported.
- Native AOT **cannot cross-compile**. An arm64 AOT build must run on an arm64
  host (the CI `ubuntu-22.04-arm` runner).
- Framework-dependent and self-contained builds can be cross-published, but
  the arm64 CI runner builds them natively anyway.
- Build release binaries on the oldest supported glibc. The workflow uses
  Ubuntu 22.04 (glibc 2.35), so the artifacts run on Debian 12+, Ubuntu 22.04+
  and current Arch. A binary built on Arch links Arch's glibc and is only safe
  for local testing; the deb script refuses to publish such a package unless
  `ALLOW_NATIVE_DEB=1` is set.

## AOT / static / AppImage exploration

### Native AOT (primary)

- `dotnet publish -r linux-x64 -p:PublishAot=true` works with Avalonia 12 and
  SkiaSharp. The x64 output is about 42 MB when the `.dbg` file is removed
  (29 MB executable + `libSkiaSharp.so` + `libHarfBuzzSharp.so`).
- The AOT executable only needs glibc and libm; ICU and OpenSSL are loaded at
  runtime, and Skia/HarfBuzz are native side-by-side libraries.
- JSON persistence now uses a source-generated `JsonSerializerContext`
  (`Core/AppJsonContext.cs`), and caption refresh preserves reflection metadata
  explicitly, so the AOT publish has no trim/AOT warnings.
- Every release binary is checked with:

  ```bash
  ./QuickPackage --aot-self-test
  ```

  This round-trips the snapshot and catalogue JSON and verifies caption
  notifications without starting Avalonia.

### AOT-static (experimental, not in the default release matrix)

- `-p:StaticExecutable=true -p:PositionIndependentExecutable=false
  -p:LinkerFlavor=lld` produces a statically linked glibc executable.
- ICU must be disabled for the static runtime (`InvariantGlobalization=true`);
  otherwise the binary crashes in `icu_78::umtx_initImplPreInit`.
- Even with invariant globalization, Mesa/LLVM can crash when Avalonia probes
  the Wayland/EGL renderer, because a static glibc process `dlopen`s complex
  graphics libraries. In this environment the Wayland renderer segfaults in
  `libLLVM`.
- Therefore the static channel is implemented as `--mode static` for
  experiments, but it is **not** part of the default release matrix. Use the
  AppImage when a single-file distribution is needed.

### AppImage

- The AppImage is built from the AOT publish directory and contains
  `QuickPackage`, `libSkiaSharp.so`, `libHarfBuzzSharp.so`, `AppRun`, the
  desktop entry, icons and AppStream metadata.
- `appimagetool` is downloaded from the continuous release and cached in
  `dist/tools/`. It is invoked with `--appimage-extract-and-run`, so FUSE is not
  needed to build it.
- The produced AppImage is smoke-tested with
  `--appimage-extract-and-run --aot-self-test`.
- Users need FUSE 2 for the normal mount path, or can run the AppImage with
  `--appimage-extract-and-run` on systems without it.

### Framework-dependent

- `--mode framework` produces a small tarball but requires the .NET 10 runtime.
  Debian/Ubuntu do not ship .NET 10 in their official repositories, so this is
  an alternative channel, not the deb/Arch source.

## What the packagers install

All packages use the same layout:

```text
/usr/lib/quickpackage/                 application + native libraries
/usr/bin/quickpackage -> ../lib/quickpackage/QuickPackage
/usr/share/applications/me.whynbnb.QuickPackage.desktop
/usr/share/icons/hicolor/*/apps/me.whynbnb.QuickPackage.png
/usr/share/metainfo/me.whynbnb.QuickPackage.metainfo.xml
/usr/share/doc/quickpackage/           deb docs
/usr/share/licenses/quickpackage/      Arch license
```

The `.deb` is assembled with `ar`/`tar` and does not require `dpkg-deb`. The
Arch package is assembled directly with `bsdtar`/`zstd` and does not require
`makepkg`, which is what makes arm64 packaging possible on the Ubuntu arm
runner.

## Local data migration (1.0)

The 1.0 rebrand uses the application id `me.whynbnb.QuickPackage` for the XDG
config and data directories:

```text
$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackagerc
$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackage-snapshots.json
$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackage-snapshot-prefs.json
$XDG_DATA_HOME/me.whynbnb.QuickPackage/appimages
$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-catalog.json
$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-tags.json
$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons
$XDG_DATA_HOME/me.whynbnb.QuickPackage/aur-index
$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-baseline
$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-package-first-seen.tsv
```

The tag file and the AUR/repository caches are recreated as needed; copying
`package-tags.json` preserves custom tags and favourites.

The application intentionally does not contain migration code. A one-time
helper moves a local profile and rewrites the absolute paths stored in the
AppImage manifest and generated desktop entries:

```bash
./packaging/migrate-local-data.sh
```

It also renames the application desktop entry and icons to the new id. Run it
once after upgrading; it is safe to re-run.

## GitHub Actions

`.github/workflows/release.yml` runs on version tags from `v1.0` onwards
(`v[1-9]*.*`); older `v0.*` tags are ignored. Manual dispatch is also
available:

- `ubuntu-22.04` builds `linux-x64`.
- `ubuntu-22.04-arm` builds `linux-arm64` (public repositories; private
  repositories need an arm64 runner or a self-hosted runner).
- Each job publishes AOT, builds the tarball, deb, Arch package and AppImage,
  runs the AOT self-test, and builds the framework-dependent tarball.
- The release job attaches every artifact plus `SHA256SUMS` to the GitHub
  Release.

No AUR publication is performed.

## Local arm64 without an arm host

Only these options exist for arm64 AOT:

1. GitHub `ubuntu-22.04-arm` runner (recommended).
2. A self-hosted arm64 machine.
3. An arm64 container under QEMU (`docker run --platform linux/arm64`). This is
   very slow for Native AOT and only recommended as a last resort.

## 中文要点

- **AOT 是主发布版本**，deb 和 pacman 包都从 AOT 产物打包。
- x64 本机可直接构建；**arm64 AOT 不能交叉编译**，必须用 arm64 CI/机器。
- `aot-static` 已实现为实验模式：静态 glibc 下 ICU 需要 `InvariantGlobalization`，
  且 Mesa/LLVM 仍可能崩溃，因此默认不发布。
- AppImage 用 AOT 产物制作，是“单文件分发”的推荐方案。
- 发布 deb 应在 Ubuntu 22.04 上构建，避免 Arch glibc 过新导致 Debian 不兼容。
- 1.0 的应用 ID 是 `me.whynbnb.QuickPackage`，XDG 配置/数据目录随之改变；
  应用本身不做迁移，可执行一次 `packaging/migrate-local-data.sh` 移动本地数据。
- 暂不发布 AUR；`packaging/arch/PKGBUILD.in` 只是模板。
