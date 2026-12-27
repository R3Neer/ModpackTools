"""Build the pinned Packwiz dependency for a portable ModpackTools release."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import zipfile


VERSION = "v0.0.0-20260218225342-dfd8b68a4796"
MODULE = "github.com/packwiz/packwiz"
CHECKSUM = "h1:e6WSGD9fo7V8sbxGNOZiBHX6HnlBezOcQxVBZD6R0fM="
TOOLCHAIN = "go1.27.5"
TARGETS = {"linux-x64": ("linux", "amd64"), "osx-arm64": ("darwin", "arm64")}


def build(rid: str, dest: Path) -> None:
    system, arch = TARGETS[rid]
    env = dict(os.environ, GOOS=system, GOARCH=arch, CGO_ENABLED="0", GOTOOLCHAIN="local",
               GOWORK="off", GOFLAGS="", GOENV="off")
    version = subprocess.check_output(["go", "env", "GOVERSION"], env=env, text=True).strip()
    if version != TOOLCHAIN:
        raise SystemExit(f"Expected {TOOLCHAIN}, found {version}")
    module = json.loads(subprocess.check_output(
        ["go", "mod", "download", "-json", MODULE + "@" + VERSION], env=env))
    if module["Sum"] != CHECKSUM or module["Version"] != VERSION:
        raise SystemExit("Packwiz module checksum mismatch")
    source = Path(module["Dir"])
    dest.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as work:
        binary = Path(work) / "packwiz"
        subprocess.run(["go", "build", "-mod=readonly", "-trimpath", "-buildvcs=false",
                        "-ldflags=-s -w", "-o", str(binary), "."], cwd=source, env=env, check=True)
        executable = binary.read_bytes()
        print(rid, "packwiz", hashlib.sha256(executable).hexdigest())
        with zipfile.ZipFile(dest, "w") as archive:
            for name, content in [("packwiz", executable), ("LICENSE.packwiz.txt", (source / "LICENSE").read_bytes())]:
                entry = zipfile.ZipInfo(name)
                entry.create_system = 3
                entry.external_attr = (0o100755 if name == "packwiz" else 0o100644) << 16
                archive.writestr(entry, content)
    print(rid, "archive", hashlib.sha256(dest.read_bytes()).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=TARGETS)
    parser.add_argument("archive", type=Path)
    args = parser.parse_args()
    build(args.rid, args.archive)
