# Releasing ModpackTools

Publication uses a successful CI run for the exact commit on `main`. A merge
runs tests and produces candidates. Publishing a tag and a GitHub release is a
separate, manual action.

## Prepare a version

1. Set `ProductVersion.Current` and `ModuleVersion` in `ModpackTools.psd1`
   to the same stable `X.Y.Z`. Help derives its version from the native host.
2. Write `docs/releases/X.Y.Z.md`. Its first heading supplies the release title.
   Include upgrade, rollback and platform limitations.
3. Review the pinned `external/R3CLI` commit, SDK in `global.json` and NuGet
   lock files. Check that the installer still accepts the previous manifest
   and that updating an existing Windows 5.0.0 installation is covered.
4. Commit related inputs together and require all three CI jobs to pass.

## Reproduce the build

Use a native Windows x64, Linux x64 with glibc or macOS arm64 host. CI builds on
`windows-latest`, `ubuntu-24.04` and `macos-15`. Install the platform linker,
the pinned .NET SDK, Python 3.11 or later and, on Unix, Go 1.27.5.

```text
git submodule update --init external/R3CLI
python scripts/build_native.py --contracts
```

`build_native.py` restores locked dependencies, builds the CLI, launcher,
setup and contract host, then creates the candidate in `artifacts/release`.
Use a fresh output directory with `--out` when comparing builds. For a local
repack, `--pack-only` requires the previous publish outputs and restored CLI
assets for the target runtime.

On Linux and macOS, `build_packwiz.py` builds the pinned Go module with
verified dependencies and creates the embedded dependency archive. A new
Go toolchain or module revision needs fresh review of source hashes, linked
module notices, toolchain notices and the executable and archive digests in
`DependencyPackage.cs`. Windows uses the pinned official dependency download.
The installer preserves the 17-file payload understood by the previous Windows
bootstrap. The package `LICENSE` includes the .NET runtime and Spectre notices.

## Verify the candidates

CI tests protocol and command binding, native files and processes, transaction
recovery, presentation, interactive approval and real Packwiz operations.
It rebuilds the package with the same inputs and compares the SHA-256 with
the actual release candidate. It also checks launcher integrity, installation,
update, rollback and retirement in isolated directories. The Windows job
checks the released 5.0.0 updater and the optional Nushell adapter with
0.116.1.

Each successful job retains `native-<rid>-<tested-commit>` with exactly two
files. The archive is `ModpackTools-Native-<rid>-X.Y.Z.zip` and `SHA256SUMS`
covers that archive. The RIDs are `win-x64`, `linux-x64` and `osx-arm64`.
Store the entire archive unchanged. Repacking or adding files after the tests
invalidates the digest. The build does not issue publisher certificates or
Apple notarization.

## Publish an approved version

1. Check that the latest `main` commit is the reviewed version. Open its
   successful **CI** run and copy the numeric run ID.
2. In GitHub Actions, choose **Release**, select **Run workflow** on `main`
   and enter that run ID. If artifacts expired, run CI again on the same
   commit and review its results first.
3. `get-release-metadata.ps1` validates the release metadata and remote state.
   `collect_release.py` checks the CI workflow, event, repository, branch, SHA,
   conclusion, names, versions, runtime IDs and digests before combining the
   three checksum entries. The workflow rechecks the head of `main` and
   verifies that `vX.Y.Z` points to the tested commit. It never moves a tag.
4. Verify the three ZIP files, the combined `SHA256SUMS` and the notes on the
   release page. An existing release is left in place.

Source archives and the historical PowerShell module do not satisfy the
native installer contract. The release workflow never invokes the old
PowerShell installers or `scripts/build-release-package.ps1`.
