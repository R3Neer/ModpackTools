"""Exercise the optional Nushell module from a native Unix package offline."""

import argparse
import json
import os
from pathlib import Path
import sys
import tempfile

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "compatibility"))
from test_portable_distribution import (
    assert_bootstrap_unchanged, copy_package_assets, digest, native_process,
    pack, require, setup_json, unpack,
)


def nu_literal(path):
    text = str(path)
    hashes = "#"
    while "'" + hashes in text:
        hashes += "#"
    return f"r{hashes}'{text}'{hashes}"


def check(args, root):
    environment = dict(os.environ, PATH="")
    for variable in ("MODPACKTOOLS_CONFIG_HOME", "MODPACKTOOLS_STATE_HOME", "HOME", "TMPDIR"):
        directory = root / variable
        directory.mkdir()
        environment[variable] = str(directory)
    for variable in ("MODPACKTOOLS_PROJECT", "MODPACKTOOLS_CORE_PATH", "R3CLI_CONFIG"):
        environment.pop(variable, None)
    nu_config = root / "Nu config"
    nu_config.mkdir()

    def run_nu(module, body):
        driver = root / "fixture.nu"
        driver.write_text(f"use {nu_literal(module)} *\n{body}\n", encoding="utf-8")
        return native_process(args.nu, ["--no-config-file", "--config-home", nu_config, driver], environment)

    initial = root / "initial package.zip"
    first = pack(args, initial, environment)
    standalone = root / "unpacked package"
    manifest = unpack(initial, standalone, first["sha256"])
    help_result = run_nu(standalone / "Nushell" / "modpack.nu", "modpack content --help --ascii --color never")
    require(not help_result.stdout and "CONTENT" in help_result.stderr.upper()
            and "USAGE" in help_result.stderr.upper() and "modpack content list" in help_result.stderr
            and "\x1b" not in help_result.stderr, f"Unexpected imported help streams: {help_result!r}")

    application = root / "managed application '# á"
    installed = setup_json(args.setup, ["install", "--root", application, "--nu", args.nu,
                                      "--package", initial, "--sha256", first["sha256"]], environment)
    require(installed["root_created"] and installed["control_switched"] and installed["active_ready"], repr(installed))
    application = Path(installed["root"])
    launcher = Path(installed["launcher"])
    bootstrap = Path(installed["nu_module"])
    stable_bytes = {path.name: digest(path) for path in launcher.parent.iterdir() if path.is_file()}
    owner_path = application / "installation.json"
    owner = owner_path.read_bytes()
    require(json.loads(owner)["nu_executable"] == str(args.nu), "Installer lost the optional Nu path.")

    catalog = root / "offline projects"
    project = catalog / "fixture with spaces"
    project.mkdir(parents=True)
    (project / "pack.toml").write_text('name = "Offline fixture"\nversion = "1"\n[index]\nfile = "index.toml"\n'
                                       '[versions]\nminecraft = "1.21.1"\nfabric = "0.16.10"\n', encoding="utf-8")
    (project / "index.toml").write_text('hash-format = "sha256"\nfiles = []\n', encoding="utf-8")
    session = run_nu(bootstrap, f"""
modpack config set root {nu_literal(catalog)} --no-human | ignore
modpack project register fixture --path {nu_literal(project)} --no-human | ignore
let before = (modpack project current --no-human).active_project
modpack project use fixture --ascii --color never
let current = (modpack project current --no-human).active_project
let status = (modpack project status --no-human).project.id
{{before: $before, current: $current, status: $status, environment: $env.MODPACKTOOLS_PROJECT}} | to json -r
""")
    require("Active project" in session.stderr and "fixture" in session.stderr and "\x1b" not in session.stderr
            and json.loads(session.stdout) == dict(
        before=None, current="fixture", status="fixture", environment="fixture"),
        f"Nu did not retain project selection within its session: {session!r}")

    assets = root / "replacement assets"
    copy_package_assets(manifest, standalone, assets)
    with (assets / "README.md").open("ab") as readme:
        readme.write(b"\nIndependent Nushell update fixture.\n")
    alternate = root / "replacement package.zip"
    second = pack(args, alternate, environment, assets)
    require(second["build_id"] != first["build_id"], "Update fixture did not produce a different build.")
    updated = run_nu(bootstrap, f"modpack self-update --package {nu_literal(alternate)} "
                               f"--sha256 {second['sha256']} --yes --ascii --color never")
    require(not updated.stdout and "installed and verified" in updated.stderr and "\x1b" not in updated.stderr,
            f"Nu did not accept and display the update receipt: {updated!r}")

    control = json.loads((application / "control" / "current.json").read_bytes())
    require(control["current"]["build_id"] == second["build_id"] and control["previous_build_id"] == first["build_id"],
            repr(control))
    require(owner_path.read_bytes() == owner, "Nu update rewrote installation ownership.")
    assert_bootstrap_unchanged(launcher.parent, stable_bytes)
    fresh = run_nu(bootstrap, """
let current = (modpack project current --no-human).active_project
let version = (modpack -V --no-human).version
{current: $current, version: $version, core: $env.MODPACKTOOLS_CORE_PATH} | to json -r
""")
    require(not fresh.stderr and json.loads(fresh.stdout) == dict(
        current=None, version=manifest["version"], core=str(application / "versions" / second["build_id"] / "modpacktools")),
        f"Fresh Nu session did not import the updated build: {fresh!r}")
    print("PASS optional Nu package import, help and session selection, and verified local update without PowerShell")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("core", "launcher", "setup", "assets", "nu"):
        parser.add_argument("--" + name, type=lambda value: Path(value).resolve(), required=True)
    args = parser.parse_args()
    if os.name == "nt":
        parser.error("This gate uses the Unix package and native role names.")
    with tempfile.TemporaryDirectory(prefix="modpacktools-nu-") as temporary:
        check(args, Path(temporary).resolve())


if __name__ == "__main__":
    main()
