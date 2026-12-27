"""Compare two native protocol-1 executables offline in an isolated configuration."""
from pathlib import Path
import json
import os
import subprocess
import sys
import tempfile


def capture(exe, args, folder):
    env = dict(os.environ, MODPACKTOOLS_CONFIG_HOME=str(folder / "config"),
               MODPACKTOOLS_STATE_HOME=str(folder / "state"))
    env.pop("MODPACKTOOLS_PROJECT", None)
    process = subprocess.run([exe, *args], cwd=folder, env=env, stdin=subprocess.DEVNULL,
                             capture_output=True, timeout=15)
    assert process.returncode in (0, 1, 2) and not process.stderr, (args, process)
    result = json.loads(process.stdout)
    if result.get("error", {}).get("id") == "ModpackTools.SelfUpdate.NotManaged":
        assert Path(result["error"]["target"]).samefile(exe)
        result["error"]["target"] = "<executable>"
    assert result["schema_version"] == 1 and result["ok"] == (process.returncode == 0)
    return process.returncode, result


def compare(before, after):
    cases = [
        [], ["-h"], ["-V"], ["--version", "extra"], ["--project", "x", "-V"],
        ["project", "current"], ["project", "current", "--project", "x"],
        ["PROJECT", "LIST"], ["project", "status"], ["project", "use", ""],
        ["project", "use", "missing"], ["project", "status", "--unknown"],
        ["config", "get", "root"], ["config", "get", "packwiz"], ["config", "set"],
        ["config", "set", "bad", "x"], ["config", "get", "other"],
        ["content", "list"], ["content", "search"], ["content", "versions"],
        ["content", "add"], ["content", "remove"], ["content", "update"],
        ["content", "pin"], ["content", "unpin"], ["category", "list"], ["category", "clear"],
        ["category", "remove"], ["category", "assign"], ["category", "create"],
        ["project", "create"], ["project", "register"], ["mod", "set-side"],
        ["resource-pack", "enable"], ["diff"], ["build"], ["doctor", "--yes"],
        ["self-update", "--check"], ["bad"], ["--color", "invalid"], ["--no-human"],
        ["--json", "--json"], ["--ascii=1"], ["--request-path"], ["-p"], ["-h", "x"],
        ["project", "use", "x", "y"], ["project", "list", "x", "y"], ["--unknown", "--help"],
    ]
    catalogue = json.loads(Path(__file__).parents[2].joinpath("src/ModpackTools.Cli/Help/catalogue.json").read_text())
    cases.extend([entry["name"], "--help"] for entry in catalogue["commands"])
    with tempfile.TemporaryDirectory() as home:
        folder = Path(home)
        for args in cases:
            left = capture(before, args, folder)
            right = capture(after, args, folder)
            assert left == right, (args, left, right)
    print(f"{len(cases)} protocol comparisons passed")


if __name__ == "__main__":
    compare(*(Path(p).resolve() for p in sys.argv[1:]))
