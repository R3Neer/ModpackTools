"""Exercise the published native package without an installed shell or SDK."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import stat
import subprocess
import tempfile
import zipfile


SUFFIX = ".exe" if os.name == "nt" else ""
EXECUTABLES = {stem + SUFFIX for stem in ("modpack", "modpacktools", "modpacktools-setup")}
LICENSE_INPUTS = {
    "licenses/Tomlyn.txt": "Private/lib/LICENSE.Tomlyn.txt",
    "licenses/Newtonsoft.Json.txt": "Private/lib/Newtonsoft.Json.LICENSE.txt",
}


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def native_process(executable, arguments, environment, code=0):
    result = subprocess.run(
        [str(executable), *map(str, arguments)],
        env=environment,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        encoding="utf-8",
        timeout=240,
        check=False,
    )
    require(
        result.returncode == code,
        f"{executable.name} exited {result.returncode} instead of {code}.\n"
        f"stdout: {result.stdout}\nstderr: {result.stderr}",
    )
    return result


def setup_json(executable, arguments, environment, code=0):
    result = native_process(executable, [*arguments, "--json"], environment, code)
    require(not result.stderr, result.stderr)
    return json.loads(result.stdout)


def machine_version(executable, environment):
    result = native_process(executable, ["--version", "--no-human"], environment)
    require(not result.stderr, result.stderr)
    envelope = json.loads(result.stdout)
    require(envelope["schema_version"] == 1 and envelope["ok"], repr(envelope))
    return envelope["data"]["version"]["version"]


def human_version(executable, environment, version):
    arguments = ["-V", "--ascii", "--color", "never"]
    result = native_process(executable, arguments, environment)
    require(not result.stdout and version in result.stderr and "\x1b" not in result.stderr,
            f"Human streams were not clean: {result.stdout!r} {result.stderr!r}")
    dual = native_process(executable, [*arguments, "--json"], environment)
    require(version in dual.stderr and json.loads(dual.stdout)["data"]["version"]["version"] == version,
            "Explicit JSON did not retain both human and structured output.")


def unpack(archive, target, expected_sha):
    require(digest(archive) == expected_sha.upper(), "Archive digest differs from its trusted value.")
    target.mkdir()
    with zipfile.ZipFile(archive) as package:
        for entry in package.infolist():
            parts = entry.filename.split("/")
            require(not entry.is_dir() and all(part not in ("", ".", "..") and "\\" not in part and ":" not in part
                                                for part in parts), f"Unsafe package entry: {entry.filename}")
            path = target.joinpath(*parts)
            path.parent.mkdir(parents=True, exist_ok=True)
            with package.open(entry) as source, path.open("xb") as destination:
                shutil.copyfileobj(source, destination)
            if os.name != "nt" and entry.filename in EXECUTABLES:
                mode = (entry.external_attr >> 16) & 0xFFFF
                require(stat.S_ISREG(mode) and stat.S_IMODE(mode) == 0o755, f"ZIP lost executable mode: {entry.filename}")
                path.chmod(stat.S_IMODE(mode))
    return json.loads((target / "package.json").read_text(encoding="utf-8"))


def pack(args, archive, environment, assets=None):
    built = setup_json(args.setup,
                       ["pack", "--core", args.core, "--launcher", args.launcher,
                        "--assets", assets or args.assets, "--output", archive],
                       environment)
    require(digest(archive) == built["sha256"], "Setup returned a mismatched archive digest.")
    return built


def copy_package_assets(manifest, package_root, assets):
    for file in manifest["files"]:
        name = file["path"]
        if name in EXECUTABLES:
            continue
        target = assets / LICENSE_INPUTS.get(name, name)
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(package_root / name, target)


def assert_bootstrap_unchanged(bin_path, previous):
    current = {path.name: digest(path) for path in bin_path.iterdir() if path.is_file()}
    require(current == previous, "Update or rollback replaced the stable bootstrap.")


def check_portable(args, root, environment):
    wrong_image = root / ("wrong-image" + SUFFIX)
    wrong_image.write_text("This is an owned fixture, not a native executable.", encoding="utf-8")
    rejected = root / "wrong-image.zip"
    invalid = setup_json(args.setup,
                         ["pack", "--core", wrong_image, "--launcher", args.launcher,
                          "--assets", args.assets, "--output", rejected],
                         environment, code=1)
    require(invalid["id"] == "ModpackTools.Package.NotNativeExecutable" and not rejected.exists(),
            "Setup packaged a file with the wrong executable format.")

    initial = root / "initial package.zip"
    first = pack(args, initial, environment)
    repeated = pack(args, root / "repeat.zip", environment)
    require(first["sha256"] == repeated["sha256"] and first["build_id"] == repeated["build_id"],
            "Packing identical input produced a different archive or build ID.")
    if args.release:
        archives = list(args.release.glob("*.zip"))
        require(len(archives) == 1 and digest(archives[0]) == first["sha256"],
                "The candidate for publication differs from the package under test.")
        with zipfile.ZipFile(archives[0]) as package:
            notices = package.read("LICENSE")
            for name in (b"Spectre.Console.Ansi", b".NET Native AOT", b".NET third-party notices"):
                require(name in notices, f"Missing license notice for {name!r}.")

    standalone = root / "standalone # it's isolated"
    manifest = unpack(initial, standalone, first["sha256"])
    rid = {"Windows": "win-x64", "Linux": "linux-x64", "Darwin": "osx-arm64"}[platform.system()]
    require(manifest["rid"] == rid and manifest["schema_version"] == 1, repr(manifest))
    require(EXECUTABLES.issubset({file["path"] for file in manifest["files"]}), "Native roles are missing.")
    portable = standalone / ("modpack" + SUFFIX)
    version = machine_version(portable, environment)
    require(version == manifest["version"], "Standalone core did not match the manifest version.")
    human_version(portable, environment, version)

    readme = standalone / "README.md"
    original = readme.read_bytes()
    readme.write_bytes(original + b"\nChanged after extraction.\n")
    altered = native_process(portable, ["--version", "--no-human"], environment, code=1)
    require(not altered.stdout and "ModpackTools.Package.StageChanged" in altered.stderr,
            "The standalone launcher accepted changed payload.")
    readme.write_bytes(original)
    if os.name != "nt":
        core = standalone / "modpacktools"
        core.chmod(0o644)
        mode_error = native_process(portable, ["--version", "--no-human"], environment, code=1)
        require("ModpackTools.Package.InvalidExecutableMode" in mode_error.stderr,
                "The portable launcher accepted a core without executable permissions.")
        core.chmod(0o755)

    application = root / "application # it's isolated"
    options = ["--root", application, "--package", initial]
    bad = setup_json(args.setup, ["install", *options, "--sha256", "0" * 64], environment, code=1)
    require(bad["id"] == "ModpackTools.Package.ArchiveHashMismatch" and not application.exists(),
            "Setup created an app root for an untrusted archive.")

    installed = setup_json(args.setup, ["install", *options, "--sha256", first["sha256"]], environment)
    require(all(installed[key] for key in ("root_created", "version_published", "control_switched", "active_ready")),
            repr(installed))
    owner_path = application / "installation.json"
    owner = json.loads(owner_path.read_text(encoding="utf-8"))
    require(owner["schema_version"] == 1 and owner["nu_executable"] == "", repr(owner))
    require(Path(installed["nu_module"]).is_file(), "Optional Nu bootstrap was not preserved.")
    stable = Path(installed["launcher"])
    stable_setup = stable.with_name("modpacktools-setup" + SUFFIX)
    bootstrap = {path.name: digest(path) for path in stable.parent.iterdir() if path.is_file()}
    require(machine_version(stable, environment) == version, "Installed machine launcher failed.")
    human_version(stable, environment, version)

    # A missing owner and bootstrap manifest must not turn a version directory
    # into a standalone package that can run without an admission pin.
    markers = (owner_path, stable.parent / "bootstrap.json")
    saved = [marker.read_bytes() for marker in markers]
    for marker in markers:
        marker.unlink()
    try:
        versioned = application / "versions" / first["build_id"] / stable.name
        lost_owner = native_process(versioned, ["--version", "--no-human"], environment, code=1)
        require(not lost_owner.stdout and "ModpackTools.Installation.InvalidOwner" in lost_owner.stderr
                and "installation.json" in lost_owner.stderr,
                f"The versioned launcher did not diagnose missing installation ownership: {lost_owner.stderr!r}")
    finally:
        for marker, original_bytes in zip(markers, saved, strict=True):
            marker.write_bytes(original_bytes)

    # Simulate an existing optional Nu whose executable has since been replaced.
    obsolete_nu = root / ("obsolete-nu" + SUFFIX)
    obsolete_nu.write_text("A formerly configured tool is no longer an executable.", encoding="utf-8")
    rejected_nu_root = root / "explicit broken Nu"
    rejected = setup_json(args.setup,
                          ["install", "--root", rejected_nu_root, "--nu", obsolete_nu,
                           "--package", initial, "--sha256", first["sha256"]],
                          environment, code=1)
    require(not rejected["root_created"] and not rejected_nu_root.exists(),
            "Setup accepted an explicitly requested Nu whose executable is invalid.")
    owner["nu_executable"] = str(obsolete_nu)
    owner_path.write_text(json.dumps(owner), encoding="utf-8")

    assets = root / "alternate assets"
    copy_package_assets(manifest, standalone, assets)
    (assets / "README.md").write_bytes(original + b"\nIndependent update fixture.\n")
    alternate = root / "alternate.zip"
    second = pack(args, alternate, environment, assets)
    require(second["build_id"] != first["build_id"], "Changed payload reused the initial build ID.")
    update = ["update", "--root", application, "--package", alternate, "--sha256", second["sha256"]]
    updated = setup_json(stable_setup, update, environment)
    require(updated["control_switched"] and updated["active_ready"] and updated["build_id"] == second["build_id"],
            repr(updated))
    require((application / "versions" / first["build_id"] / "README.md").read_bytes() == original,
            "Update modified the previous immutable version.")
    assert_bootstrap_unchanged(stable.parent, bootstrap)
    human_version(stable, environment, version)
    noop = setup_json(stable_setup, update, environment)
    require(not noop["control_switched"] and not noop["version_published"] and noop["active_ready"], repr(noop))
    rollback = setup_json(stable_setup, ["rollback", "--root", application], environment)
    require(rollback["control_switched"] and rollback["build_id"] == first["build_id"], repr(rollback))
    assert_bootstrap_unchanged(stable.parent, bootstrap)
    human_version(stable, environment, version)

    retired = setup_json(stable_setup, ["cleanup", "--root", application], environment)
    retired_entries = [item for item in retired["items"] if item["build_id"] == second["build_id"]]
    require(len(retired_entries) == 1, repr(retired))
    require(retired_entries[0]["status"] in ("removed", "deferred"), repr(retired_entries[0]))
    require(machine_version(stable, environment) == version, "Cleanup affected the active build.")
    print("PASS native portable package, streams, hashes, executable mode, fresh no-Nu install, update and rollback")
    return initial, first["sha256"], version


def check_legacy(args, root, environment, package, sha, version):
    legacy = root / "extracted Windows 5.0.0"
    manifest = unpack(args.legacy_package, legacy, args.legacy_sha256)
    require(manifest["version"] == "5.0.0", "Supply the independently verified Windows 5.0.0 release package.")

    def install_legacy(app):
        installed = setup_json(legacy / "modpacktools-setup.exe",
                               ["install", "--root", app, "--nu", args.legacy_nu,
                                "--package", args.legacy_package, "--sha256", args.legacy_sha256], environment)
        require(installed["active_ready"] and installed["build_id"] == manifest["build_id"], repr(installed))
        return Path(installed["launcher"])

    app = root / "legacy Windows installation"
    legacy_launcher = install_legacy(app)
    legacy_setup = legacy_launcher.with_name("modpacktools-setup.exe")
    bootstrap = {path.name: digest(path) for path in legacy_launcher.parent.iterdir() if path.is_file()}
    owner = (app / "installation.json").read_bytes()
    updated = setup_json(legacy_setup,
                         ["update", "--root", app, "--package", package, "--sha256", sha], environment)
    require(updated["control_switched"] and updated["version"] == version, repr(updated))
    require((app / "installation.json").read_bytes() == owner, "Upgrade rewrote the v5.0.0 owner record.")
    assert_bootstrap_unchanged(legacy_launcher.parent, bootstrap)
    human_version(legacy_launcher, environment, version)
    rollback = setup_json(legacy_setup, ["rollback", "--root", app], environment)
    require(rollback["control_switched"] and rollback["build_id"] == manifest["build_id"], repr(rollback))
    assert_bootstrap_unchanged(legacy_launcher.parent, bootstrap)
    require(machine_version(legacy_launcher, environment) == manifest["version"],
            "The original Windows launcher failed after rollback.")
    restored = native_process(legacy_launcher, ["--version"], environment)
    require(manifest["version"] in restored.stderr, "Legacy Nushell human output failed after rollback.")
    print("PASS published Windows 5.0.0 stable-bootstrap upgrade and rollback")

    public_root = root / "legacy Windows self-update"
    public_launcher = install_legacy(public_root)
    require(machine_version(public_launcher, environment) == manifest["version"], "The starting launcher must be 5.0.0.")
    control_path = public_root / "control" / "current.json"
    before = json.loads(control_path.read_bytes())
    public_owner = (public_root / "installation.json").read_bytes()
    public_bootstrap = {path.name: digest(path) for path in public_launcher.parent.iterdir() if path.is_file()}
    with zipfile.ZipFile(package) as target:
        target_manifest = json.loads(target.read("package.json"))
    result = native_process(public_launcher,
                            ["self-update", "--package", package, "--sha256", sha, "--yes", "--no-human"], environment)
    receipt = json.loads(result.stdout)
    require(not result.stderr and receipt["schema_version"] == 1 and receipt["ok"]
            and receipt["command"] == "self-update" and receipt["data"] == {} and "presentation" not in receipt,
            f"Legacy self-update changed its machine result: {result.stdout!r} {result.stderr!r}")
    after = json.loads(control_path.read_bytes())
    require(after["current"]["build_id"] == target_manifest["build_id"] and after["current"]["version"] == version
            and after["previous_build_id"] == manifest["build_id"] and after["generation"] != before["generation"],
            f"Legacy self-update did not activate the replacement and retain 5.0.0: {after!r}")
    require((public_root / "installation.json").read_bytes() == public_owner, "Legacy self-update rewrote its owner record.")
    assert_bootstrap_unchanged(public_launcher.parent, public_bootstrap)
    human_version(public_launcher, environment, version)
    print("PASS published Windows 5.0.0 public self-update activated the replacement")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("core", "launcher", "setup", "assets"):
        parser.add_argument("--" + name, type=lambda value: Path(value).resolve(), required=True)
    parser.add_argument("--release", type=Path, help="Compare the actual candidate ZIP with the test build.")
    parser.add_argument("--legacy-package", type=lambda value: Path(value).resolve())
    parser.add_argument("--legacy-sha256")
    parser.add_argument("--legacy-nu", type=lambda value: Path(value).resolve())
    args = parser.parse_args()
    legacy_options = (args.legacy_package, args.legacy_sha256, args.legacy_nu)
    if any(legacy_options) and (os.name != "nt" or not all(legacy_options)):
        parser.error("The Windows compatibility case requires all three legacy package, digest and Nu options.")

    with tempfile.TemporaryDirectory(prefix="modpacktools-portable-") as work:
        root = Path(work).resolve()
        environment = dict(os.environ, PATH="")
        for variable in ("MODPACKTOOLS_CONFIG_HOME", "MODPACKTOOLS_STATE_HOME", "APPDATA", "LOCALAPPDATA", "HOME"):
            directory = root / variable
            directory.mkdir()
            environment[variable] = str(directory)
        for variable in ("MODPACKTOOLS_PROJECT", "MODPACKTOOLS_CORE_PATH", "R3CLI_CONFIG"):
            environment.pop(variable, None)
        config = Path(environment["MODPACKTOOLS_CONFIG_HOME"])
        sentinel = config / "unrelated sentinel"
        sentinel.write_text("personal settings stay private", encoding="utf-8")
        package, sha, version = check_portable(args, root, environment)
        if all(legacy_options):
            check_legacy(args, root, environment, package, sha, version)
        require(list(config.iterdir()) == [sentinel] and sentinel.read_text(encoding="utf-8") == "personal settings stay private",
                "Installation or smoke changed the caller's configuration.")


if __name__ == "__main__":
    main()
