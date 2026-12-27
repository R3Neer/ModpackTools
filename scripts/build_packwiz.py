"""Build the pinned Packwiz dependency for a portable ModpackTools release."""

import argparse
from collections.abc import Iterator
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
MAX_MODULE_NOTICE_BYTES = 64 * 1024
MAX_BUNDLE_NOTICE_BYTES = 256 * 1024
LICENSE_NAMES = {"copying", "licence", "license", "unlicense"}
NOTICE_NAMES = LICENSE_NAMES | {"copyright", "notice", "patents"}
README_LICENSES = {("github.com/igorsobreira/titlecase", "v0.0.0-20140109233139-4156b5b858ac")}

# Notices recorded inside source files in the pinned Go toolchain.
# Line ranges include the complete upstream comment and are one-based.
GO_INLINE_NOTICES = (
    ("math", "acosh.go", 13, 18),
    ("math", "cbrt.go", 11, 16),
    ("math", "exp.go", 29, 33),
    ("math", "atan.go", 36, 52),
    ("crypto/internal/fips140/edwards25519", "scalar.go", 35, 54),
    ("crypto/internal/fips140/aes", "aes_generic.go", 5, 30),
    ("runtime", "memmove_amd64.s", 1, 24),
)


def json_objects(raw: str) -> Iterator[dict]:
    decoder = json.JSONDecoder()
    remaining = raw.lstrip()
    while remaining:
        value, end = decoder.raw_decode(remaining)
        yield value
        remaining = remaining[end:].lstrip()


def module_notices(module: dict) -> list[tuple[str, bytes]]:
    path, version = module["Path"], module["Version"]
    prefix = f"{path}@{version}/"
    with zipfile.ZipFile(module["Zip"]) as archive:
        roots = {name[len(prefix):]: name for name in archive.namelist()
                 if name.startswith(prefix) and "/" not in name[len(prefix):]}
        names = {name for name in roots if Path(name).stem.lower() in NOTICE_NAMES}
        if (path, version) in README_LICENSES:
            names.add("README.md")
        elif not any(Path(name).stem.lower() in LICENSE_NAMES for name in names):
            raise SystemExit(f"No distributable license found for {path}@{version}")
        if not names.issubset(roots):
            raise SystemExit(f"Expected license file missing for {path}@{version}")
        total = sum(archive.getinfo(roots[name]).file_size for name in names)
        if not 0 < total <= MAX_MODULE_NOTICE_BYTES:
            raise SystemExit(f"Notice quota exceeded for {path}@{version}")
        return [(name, archive.read(roots[name])) for name in sorted(names)]


def linked_notices(binary: Path, source: Path, primary: dict, env: dict[str, str]) -> bytes:
    # The binary records only the module versions actually used by the build.
    build_info = json.loads(subprocess.check_output(["go", "version", "-m", "-json", str(binary)], env=env))
    dependencies = build_info["Deps"]
    if build_info["GoVersion"] != TOOLCHAIN or build_info["Main"]["Path"] != MODULE or any("Replace" in dep for dep in dependencies):
        raise SystemExit("The Packwiz build has unexpected module metadata")
    wanted = {f"{dep['Path']}@{dep['Version']}": dep["Sum"] for dep in dependencies}
    downloaded = subprocess.check_output(["go", "mod", "download", "-json", *sorted(wanted)],
                                         cwd=source, env=env, text=True)
    modules = {f"{dep['Path']}@{dep['Version']}": dep for dep in json_objects(downloaded)}
    if {name: dep.get("Sum") for name, dep in modules.items()} != wanted:
        raise SystemExit("Downloaded notice sources do not match the linked module checksums")

    # Go's build metadata does not list the packages vendored in its standard library.
    package_info = subprocess.check_output(["go", "list", "-deps", "-json", "-mod=readonly", "-buildvcs=false", "."],
                                           cwd=source, env=env, text=True)
    standard = {pkg["ImportPath"]: pkg for pkg in json_objects(package_info) if pkg.get("Standard")}
    goroot = Path(subprocess.check_output(["go", "env", "GOROOT"], env=env, text=True).strip())
    vendor = goroot / "src" / "vendor"
    vendor_packages = {name.removeprefix("vendor/") for name in standard if name.startswith("vendor/")}
    sections = []

    def append(label: str, notices: list[tuple[str, bytes]]) -> None:
        if sum(len(content) for _, content in notices) > MAX_MODULE_NOTICE_BYTES:
            raise SystemExit(f"Notice quota exceeded for {label}")
        for name, content in notices:
            if not content.strip():
                raise SystemExit(f"Empty notice {name} for {label}")
            sections.extend((f"\n--- {label} · {name} ---\n\n".encode(), content, b"\n"))

    append(f"{MODULE}@{VERSION}", module_notices(primary))
    go_notices = [(name, read_notice(goroot / name)) for name in ("LICENSE", "PATENTS")]
    for package, name, first, last in GO_INLINE_NOTICES:
        files = standard.get(package, {})
        if name not in files.get("GoFiles", []) + files.get("SFiles", []):
            continue
        path = goroot / "src" / package / name
        lines = read_notice(path).decode("utf-8").splitlines()[first - 1:last]
        if len(lines) != last - first + 1 or any(not line.startswith("//") for line in lines):
            raise SystemExit(f"Expected notice comment missing in {package}/{name}")
        notice = "\n".join(line[2:].removeprefix(" ") for line in lines).encode()
        go_notices.append((f"{package}/{name}", notice))
    append(TOOLCHAIN, go_notices)
    for line in (vendor / "modules.txt").read_text(encoding="utf-8").splitlines():
        if not line.startswith("# "):
            continue
        _, path, version, *_ = line.split()
        matched = {name for name in vendor_packages if name == path or name.startswith(path + "/")}
        if matched:
            append(f"{TOOLCHAIN} vendor {path}@{version}",
                   [(name, read_notice(vendor / path / name)) for name in ("LICENSE", "PATENTS")])
            vendor_packages -= matched
    if vendor_packages:
        raise SystemExit(f"Unknown Go standard library vendor packages: {sorted(vendor_packages)}")
    for name in sorted(modules):
        append(name, module_notices(modules[name]))
    notices = b"".join(sections).lstrip(b"\n")
    if len(notices) > MAX_BUNDLE_NOTICE_BYTES:
        raise SystemExit("Packwiz bundled notices exceed 256 KiB")
    return notices


def read_notice(path: Path) -> bytes:
    with path.open("rb") as stream:
        content = stream.read(MAX_MODULE_NOTICE_BYTES + 1)
    if len(content) > MAX_MODULE_NOTICE_BYTES:
        raise SystemExit(f"Notice quota exceeded for {path}")
    return content


def build(rid: str, dest: Path) -> None:
    system, arch = TARGETS[rid]
    env = dict(os.environ, GOOS=system, GOARCH=arch, CGO_ENABLED="0", GOTOOLCHAIN="local",
               GOAMD64="v1", GOARM64="v8.0", GOEXPERIMENT="", GOWORK="off", GOFLAGS="", GOENV="off")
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
        notices = linked_notices(binary, source, module, env)
        with zipfile.ZipFile(dest, "w") as archive:
            for name, content in [("packwiz", executable), ("LICENSE.packwiz.txt", notices)]:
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
