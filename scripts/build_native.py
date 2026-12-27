"""Publish the host's Native AOT binaries and assemble the standalone package."""

import argparse
import hashlib
import json
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import zipfile

from build_packwiz import build as build_packwiz

ROOT = Path(__file__).resolve().parents[1]
OS_TARGETS = {("win32", "amd64"): "win-x64", ("linux", "x86_64"): "linux-x64",
              ("darwin", "arm64"): "osx-arm64"}


def publish(project, directory, packwiz=None):
    properties = [] if packwiz is None else ["-p:PackwizArchive=" + str(packwiz)]
    subprocess.run(["dotnet", "restore", str(project), "--locked-mode", "-m:1"], cwd=ROOT, check=True)
    subprocess.run(["dotnet", "publish", str(project), "-m:1", "-c", "Release", "--no-restore",
                    "-o", str(directory), *properties], cwd=ROOT, check=True)


def stage_assets(artifacts, rid):
    """Keep the original bootstrap file list while carrying the native runtime notices."""
    assets = artifacts / "assets"
    sources = [ROOT / path for path in ("README.md", "cli.nu", "Private/lib/LICENSE.Tomlyn.txt",
                                       "Private/lib/Newtonsoft.Json.LICENSE.txt")]
    sources.extend((ROOT / "Nushell").glob("*.nu"))
    sources.extend((ROOT / "presentation/r3cli").glob("*"))
    for source in sources:
        destination = assets / source.relative_to(ROOT)
        destination.parent.mkdir(exist_ok=True, parents=True)
        shutil.copyfile(source, destination)

    cli = ROOT / "src/ModpackTools.Cli"
    packages = json.loads((cli / "obj/project.assets.json").read_bytes())["packageFolders"]
    locked = json.loads((cli / "packages.lock.json").read_bytes())["dependencies"]["net11.0"]
    version = locked["Microsoft.DotNet.ILCompiler"]["resolved"]
    runtime = Path("microsoft.netcore.app.runtime.nativeaot." + rid) / version
    notices = next((Path(p) / runtime for p in packages if (Path(p) / runtime).is_dir()), None)
    if notices is None:
        raise SystemExit(f"Restore the CLI on this host to locate the runtime notices for {rid}.")
    with (assets / "LICENSE").open("wb") as target:
        target.write((ROOT / "LICENSE").read_bytes())
        for heading, source in (
            ("Spectre.Console and Spectre.Console.Ansi", ROOT / "Private/lib/Spectre.Console.LICENSE.txt"),
            (f".NET Native AOT {version}", notices / "LICENSE.TXT"),
            (".NET third-party notices", notices / "THIRD-PARTY-NOTICES.TXT"),
        ):
            target.write(f"\n\n--- {heading} ---\n\n".encode())
            target.write(source.read_bytes())
    return assets


def package(artifacts, rid):
    suffix = ".exe" if rid == "win-x64" else ""
    setup = artifacts / "setup" / ("modpacktools-setup" + suffix)
    core = artifacts / "cli" / ("modpacktools" + suffix)
    launcher = artifacts / "launcher" / ("modpack" + suffix)
    version = subprocess.check_output([setup, "--version"], text=True).strip()
    if json.loads(subprocess.check_output([core, "--version"]))["data"]["version"]["version"] != version:
        raise SystemExit("Native binaries have different versions")
    target = artifacts / "release"
    target.mkdir(parents=True, exist_ok=True)
    archive = target / f"ModpackTools-Native-{rid}-{version}.zip"
    assets = stage_assets(artifacts, rid)
    output = subprocess.check_output([setup, "pack", "--core", core, "--launcher", launcher,
                                      "--assets", assets, "--output", archive, "--json"])
    with archive.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest().upper()
    with zipfile.ZipFile(archive) as result:
        metadata = json.loads(result.read("package.json"))
    if metadata["rid"] != rid or metadata["version"] != version or digest != json.loads(output)["sha256"]:
        raise SystemExit("Package identity, runtime or digest mismatch")
    (target / "SHA256SUMS").write_text(f"{digest}  {archive.name}\n", encoding="ascii", newline="\n")
    print(f"Built {archive.name} ({digest})")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=ROOT / "artifacts")
    parser.add_argument("--contracts", action="store_true", help="Also publish the CoreContracts test executable")
    parser.add_argument("--pack-only", action="store_true", help="Use already published binaries in --out")
    args = parser.parse_args()
    artifacts = args.out.resolve()
    rid = OS_TARGETS.get((sys.platform, platform.machine().lower()))
    if rid is None:
        raise SystemExit("Use a supported native host (Windows x64, Linux x64 or macOS arm64)")
    if not args.pack_only:
        if not (ROOT / "external/R3CLI/src/R3Cli/R3Cli.csproj").is_file():
            raise SystemExit("Initialize the pinned dependency with git submodule update --init external/R3CLI")
        archive = None
        if rid != "win-x64":
            archive = artifacts / "inputs" / f"packwiz-{rid}.zip"
            build_packwiz(rid, archive)
        publish("src/ModpackTools.Cli", artifacts / "cli", archive)
        for project in ("Launcher", "Setup"):
            publish("src/ModpackTools." + project, artifacts / project.lower())
        if args.contracts:
            publish("Tests/CoreContracts", artifacts / "contracts")
    package(artifacts, rid)


if __name__ == "__main__":
    main()
