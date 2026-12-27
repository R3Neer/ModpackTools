"""Compare responses from two native hosts against the same disposable offline project."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile
import zipfile

from test_operations import project_at


def run(before, after, packwiz, root):
    packs = root / "packs"
    project = packs / "fixture"
    project_at(project)
    for name in ("alpha", "bravo", "charlie"):
        (project / "config" / f"{name}.txt").write_text("original")
    env = dict(os.environ, MODPACKTOOLS_CONFIG_HOME=str(root / "config"),
               MODPACKTOOLS_STATE_HOME=str(root / "state"), PATH="", NO_COLOR="1")
    for key in ("MODPACKTOOLS_PROJECT", "MODPACKTOOLS_CORE_PATH", "R3CLI_CONFIG"):
        env.pop(key, None)
    pairs = 0

    def execute(exe, args):
        result = subprocess.run([exe, *args], env=env, cwd=root, stdin=subprocess.DEVNULL,
                                capture_output=True, timeout=90)
        assert not result.stderr and result.returncode == 0, (args, result)
        payload = json.loads(result.stdout)
        assert payload["schema_version"] == 1 and payload["ok"], payload
        # The local executable directory is part of the doctor report.
        for check in payload["data"].get("doctor", {}).get("checks", []):
            if check["section"] == "SYSTEM" and check["label"] in ("ModpackTools", "R3CLI"):
                assert Path(check["detail"]).samefile(exe.parent)
                check["detail"] = "<app>"
        return payload

    def compare(*args):
        nonlocal pairs
        for options in ([], ["--json", "--no-human"]):
            first = execute(before, [*args, *options])
            second = execute(after, [*args, *options])
            assert first == second, (args, options, first, second)
            pairs += 1
        return second["data"]

    execute(before, ["config", "set", "root", packs])
    execute(before, ["config", "set", "packwiz", packwiz])
    execute(before, ["project", "register", "test", "--path", project])
    env["MODPACKTOOLS_PROJECT"] = "test"
    compare("project", "status")
    compare("doctor", "--details")
    compare("doctor", "--fix", "--dry-run")
    compare("content", "list")
    compare("build", "--dry-run")
    execute(before, ["build"])
    assert compare("diff")["diff"]["total"] == 0
    for name in ("one", "two"):
        (project / "config" / f"new-{name}.txt").write_text("added")
    for name in ("alpha", "bravo"):
        (project / "config" / f"{name}.txt").unlink()
    (project / "config" / "charlie.txt").write_text("changed")
    changes = compare("diff")["diff"]
    assert changes["total"] == 5 and len(changes["added"]) == 2 and len(changes["removed"]) == 2, changes
    assert changes["changed"]["path"] == "config/charlie.txt", changes
    with zipfile.ZipFile(project / "mods/demo.jar", "w") as archive:
        archive.writestr("fabric.mod.json", json.dumps(dict(
            schemaVersion=1, id="demo", name="Demonstration", version="1.0", environment="*",
            recommends=dict(optionalmod=">=2"))))
    with zipfile.ZipFile(project / "resourcepacks/textures.zip", "w") as archive:
        archive.writestr("pack.mcmeta", '{"pack":{"pack_format":34,"description":"Textures"}}')
    with zipfile.ZipFile(project / "shaderpacks/lighting.zip", "w") as archive:
        archive.writestr("shaders/composite.vsh", "void main(){}")
    data = compare("content", "list")
    assert data["inventory"]["total_matches"] == 3 and data["resource_packs"], data
    for kind in ("mod", "resourcepack", "shaderpack"):
        compare("content", "list", "--type", kind)
    compare("content", "list", "--match", "missing")
    compare("doctor", "--details")
    compare("build", "--dry-run")
    print(f"PASS {pairs} project, inventory, health, diff and build comparisons")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for role in ("before", "after", "packwiz"):
        parser.add_argument(role, type=lambda s: Path(s).resolve(strict=True))
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="ModpackTools protocol ") as tmp:
        run(args.before, args.after, args.packwiz, Path(tmp).resolve())
