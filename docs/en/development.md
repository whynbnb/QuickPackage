# Development

## Project layout

```text
QuickPackage.slnx              solution
src/QuickPackage/              Avalonia application
src/QuickPackage/Core/         package managers, models, storage, services
src/QuickPackage/ViewModels/   MVVM view models
src/QuickPackage/Views/        AXAML windows and views
src/QuickPackage/Assets/       embedded application assets
data/                          desktop entry, AppStream metadata and icons
docs/en, docs/zh-CN            detailed bilingual documentation
packaging/                     release channels and package builders
```

The application targets .NET 10 with C# 14 and Avalonia 12. Package actions
are orchestrated by `PackageManager`; the APT-side queries and helpers live in
`PackageManager.Apt.cs`, and distribution facts live in `SystemInfo`.

Feature-specific components worth knowing:

- `Core/AurIndexStore.cs` downloads, streams and caches the complete AUR
  metadata archive into a compact TSV.
- `Core/RepoBaseline.cs` and `Core/RepoPackageIndex.cs` implement the official
  repository new-package filter and its offline fallback.
- `Core/PackageTags.cs`, `Core/PackageLanguages.cs` and
  `Core/DesktopAppIndex.cs` provide custom tags, language prefixes and the
  derived desktop-app tag.
- `ViewModels/MainWindowViewModel.Maintenance.cs`, `SoftwareHistoryView` and
  `SnapshotsView` back the inline maintenance, history and snapshot pages.
- `ViewModels/BulkObservableCollection.cs` replaces the package list in one
  reset so the 100k+ AUR rows do not trigger per-item change storms.

## Build and publish

```bash
dotnet build QuickPackage.slnx -c Release
dotnet run --project src/QuickPackage/QuickPackage.csproj

dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained false
```

Publishing output:

```text
src/QuickPackage/bin/Release/net10.0/linux-x64/publish/
```

## Release packaging

Official releases use Native AOT. The scripts in `packaging/` produce the
tarball, `.deb`, Arch `.pkg.tar.zst` and AppImage:

```bash
./packaging/build.sh                 # current arch: AOT + all package formats
./packaging/build.sh --formats tar   # portable tarball only
```

- Native AOT is the primary channel; deb and pacman packages are built from the
  AOT publish tree.
- x64 can be built locally; **arm64 AOT cannot cross-compile**, so it needs the
  arm64 CI runner or an arm64 machine.
- Release debs are built on Ubuntu 22.04 so they link the older glibc baseline.
- `aot-static` remains experimental and is not released by default; AppImage is
  the recommended single-file channel.
- AUR publication is not implemented; `packaging/arch/PKGBUILD.in` is only a
  template.
- The release workflow runs only on tags from `v1.0` onwards (`v[1-9]*.*`);
  pre-1.0 `v0.*` tags are ignored.

See [packaging/README.md](../../packaging/README.md) for the full matrix.

## Localization rules

- The UI source language is English. Add new user-visible strings with the
  English text as the key.
- Add every new string to `Core/TranslationsZh.cs`; the Chinese UI must not
  fall back silently to English.
- Backend names are localized through `BackendInfo.NameKey` and `Loc.T`.
- Views must not hardcode user-facing backend names.
- Language switches must update labels immediately; avoid caching translated
  strings in fields that are not refreshed.

## Backend rules

- The main package scope belongs to the active system manager only.
- Isolated backends never mix with the system list or with each other.
- Backend-specific actions must not appear for unrelated backends. pacman-only
  actions must not be shown for APT packages and vice versa.
- Every ignored-update, snapshot and software-history identity is
  backend-qualified.
- Uninstall must refresh only the affected backends and must not run a network
  update check.
- Do not assume the exact distribution name. Arch and Debian families include
  many derivatives; check the package-manager database for the real manager.

## Commit conventions

- Commit only when explicitly asked.
- Use lowercase English `feat:` or `fix:` messages.
- Never push.
- Keep the working tree clean after a commit.

## Manual verification: snapshots

1. Open **Snapshots** and create one with **Save icons with the snapshot**
   enabled; confirm the list shows an icon count and that
   `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<id>` contains PNG/JPEG files.
2. Select the snapshot and open **Details**; filter by backend, install reason
   and package name, then inspect origin, version, size, install date,
   architecture and description.
3. Open **Compare**; the snapshot pairs with the previous one and the summary
   shows added, removed and updated counts. Switch the status chips and
   confirm only the selected category appears.
4. Create a second snapshot after installing or upgrading a package and
   confirm it opens directly on the comparison with the previous snapshot.
5. Install or read an AppImage, create a snapshot, and confirm it appears under
   the **AppImage** backend and can be filtered like any other backend.
   Reinstall a newer AppImage version and confirm the comparison reports it as
   updated; the snapshot stores only metadata and an optional icon, never the
   AppImage file.
6. Export a snapshot to JSON and import it again; imported snapshots keep the
   package and AppImage data but not the local icon files.

## Manual verification: AppImage desktop entries

QuickPackage names the generated desktop entry after the AppImage's embedded
`.desktop` file (for example `me.whynbnb.SourceFork.desktop`), so KDE can match
the Wayland window to the launcher. `StartupWMClass` is always written; when
the embedded entry does not provide one, the embedded desktop basename is the
fallback. If the name is already used by another application, the entry falls
back to `quickpackage-<id>.desktop`; a desktop file that does not belong to
QuickPackage is never overwritten.

Reinstalling migrates an older `quickpackage-<id>.desktop` entry to the new
name and removes the old file. Because the launcher filename changes, a pinned
entry from an older install may need to be unpinned and pinned once more.

1. Install `sourcefork-1.2-linux-x64-aot.AppImage` and confirm that
   `~/.local/share/applications/me.whynbnb.SourceFork.desktop` exists.
2. Confirm that the file contains
   `StartupWMClass=me.whynbnb.SourceFork`, even though the embedded desktop
   file has no `StartupWMClass` key.
3. Install an AppImage whose embedded desktop file contains
   `StartupWMClass=custom.Class` and confirm that the generated entry keeps it
   unchanged.
4. Launch SourceFork from the application menu under KDE Wayland and confirm
   that the task bar shows a single SourceFork icon and not the generic
   Wayland placeholder.
5. Create a foreign
   `~/.local/share/applications/com.example.Conflict.desktop`, install an
   AppImage whose embedded desktop is `com.example.Conflict.desktop`, and
   confirm that QuickPackage writes `quickpackage-<id>.desktop` instead and
   leaves the foreign file untouched. Repeat with a desktop file that has
   `X-QuickPackage-AppImage=true` and a different
   `X-QuickPackage-AppImage-Id`; it must also fall back.
6. Reinstall the same AppImage and confirm that the old
   `quickpackage-<id>.desktop` file is removed once the new entry is written.
7. Remove the AppImage and confirm that the recorded desktop entry is deleted
   and the menu cache is refreshed.
8. Inspect an AppImage whose embedded desktop file has spaces or other unsafe
   characters in its name and confirm that the generated file uses a cleaned
   basename (or `quickpackage-<id>.desktop`) and still contains
   `StartupWMClass`.

## Manual verification: AUR and new-package filters

1. Enable **Load the complete AUR index**, open the **AUR** scope and confirm
   the first visit downloads the archive and the list contains the complete
   catalogue. Reopen the scope within 24 hours and confirm the local cache is
   used instead of a new download.
2. Check that AUR rows show votes/popularity and an out-of-date pill where
   applicable, and that the details pane shows votes, popularity, maintainer,
   first submission and last modification.
3. Confirm the AUR scope starts sorted by popularity descending, and that
   leaving it restores the previous repository sort.
4. Apply the AUR 7/30/60-day first-submission filter and compare the row
   counts with the cached TSV.
5. On a pacman system, use **All packages → new in the repository** and
   confirm the first use downloads the historical archive baseline. Verify
   that packages from derivative repositories are never included.
6. Disable **Show newly added repository packages filter**, restart, and
   confirm the filter is hidden and no baseline download is attempted.
7. Disable **Load the complete AUR index** and confirm the AUR scope falls
   back to installed AUR packages without downloading the archive.

## Manual verification: tags and layout memory

1. Add a custom tag and a favourite to an installed package, then uninstall
   it. Confirm the tags remain in the software history and tag filter, and
   that `package-tags.json` contains the entry.
2. Enable and disable **Tag desktop applications**, **Tag language packages**
   and **Tag packages built over a year ago** in Preferences and confirm the
   tags disappear and reappear without a restart.
3. Confirm a `python-*` package gets the Python tag while the `python`
   runtime does not, and that `yt-dlp` does not get a guessed language tag.
4. Resize the window, the sidebar and the activity log, restart, and confirm
   all three sizes are restored.
5. Turn off **Remember window size**, restart, and confirm the default
   1320×820 size. Restore the setting afterwards.
6. Move the saved window size outside the current work area (or disconnect a
   monitor) and confirm the app falls back to the default instead of opening
   off screen.

## Manual verification: APT and pacman

- On a Debian/Ubuntu test machine, load packages, check update detection,
  install a package, inspect its files and install reason, then remove it.
- Test a held package: `apt-mark hold pkg`; the package must remain installed
  but disappear from the upgradable list. `apt-mark unhold pkg` restores it.
- Test a local `.deb` on APT and a `.pkg.tar.zst` on pacman.
- On an Arch derivative without `checkupdates`, confirm update checks still
  work through `pacman -Qu`.
- Check that pacman-only actions are absent on APT packages and vice versa.
