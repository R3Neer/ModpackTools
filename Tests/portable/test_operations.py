"""Offline user workflow using the real Native AOT host and verified Packwiz."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile


def project_at(path):
    for directory in ("config", "mods", "resourcepacks", "shaderpacks", "dist"):
        (path / directory).mkdir(parents=True)
    index = b'hash-format = "sha256"\nfiles = []\n'
    (path / "index.toml").write_bytes(index)
    (path / "pack.toml").write_text(f'''name = "Offline Á"
version = "1.2.3"
pack-format = "packwiz:1.1.0"
[index]
file = "index.toml"
hash-format = "sha256"
hash = "{hashlib.sha256(index).hexdigest()}"
[versions]
fabric = "0.15.11"
minecraft = "1.20.1"
''', encoding="utf-8")
    (path / "config/example.txt").write_text("before")
    (path / ".packwizignore").write_bytes(b"/.modpack/\n/dist/\n/private.txt\n")
    (path / "private.txt").write_text("exclude me")


def verify(exe, root, supplied_tool):
    config = root / "config"
    packs = root / "My packs Ω"
    project = packs / "Fixture with spaces"
    project_at(project)
    env = dict(os.environ, MODPACKTOOLS_CONFIG_HOME=str(config), MODPACKTOOLS_STATE_HOME=str(root / "state"),
               PATH="", NO_COLOR="1")
    for key in ("MODPACKTOOLS_PROJECT", "MODPACKTOOLS_CORE_PATH", "R3CLI_CONFIG"):
        env.pop(key, None)

    def invoke(*args, human=True, expected=0):
        mode = ["--human", "--json"] if human else []
        process = subprocess.run([exe, *mode, *args], env=env, cwd=root, stdin=subprocess.DEVNULL,
                                 capture_output=True, timeout=120)
        assert process.returncode == expected, (args, process)
        assert bool(process.stderr) == human and b"\x1b" not in process.stderr, (args, process)
        result = json.loads(process.stdout)
        assert result["schema_version"] == 1 and result["ok"] == (expected == 0), (args, result)
        return result

    invoke("config", "set", "root", packs)
    initial = (config / "config.psd1").read_bytes()
    dry = invoke("doctor", "--fix", "--dry-run")["data"]["doctor"]["repair"]
    assert dry["dry_run"] and not dry["applied"] and not (config / "tools").exists(), dry
    assert (config / "config.psd1").read_bytes() == initial
    if supplied_tool is None:
        repair = invoke("doctor", "--fix", "--yes")["data"]["doctor"]["repair"]
        assert repair["applied"] and repair["packwiz_installed"] and repair["configuration_updated"], repair
        tool = Path(repair["packwiz_path"])
        assert tool.is_relative_to(config) and os.access(tool, os.X_OK), tool
        assert tool.stat().st_mode & 0o077 == 0, oct(tool.stat().st_mode)
        again = invoke("doctor", "--fix", "--yes")["data"]["doctor"]["repair"]
        assert not again["packwiz_installed"] and not again["configuration_updated"], again
    else:
        invoke("config", "set", "packwiz", supplied_tool)
    checks = invoke("doctor")["data"]["doctor"]["checks"]
    assert any(row["section"] == "PACKWIZ" and row["status"] == "pass" for row in checks), checks
    assert any(row["label"] == "R3CLI" and row["status"] == "pass" for row in checks), checks

    invoke("project", "register", "test", "--path", project)
    projects = invoke("project", "list")["data"]["projects"]["items"]
    assert [entry["id"] for entry in projects] == ["test"], projects
    assert invoke("project", "use", "test")["data"]["active_project"] == "test"
    assert invoke("project", "current")["data"]["active_project"] is None
    env["MODPACKTOOLS_PROJECT"] = "test"
    assert invoke("project", "current")["data"]["active_project"] == "test"
    assert invoke("project", "status", "--project=test")["data"]["project"]["name"] == "Offline Á"
    invoke("category", "create", "local", "--name", "Local")
    assert invoke("content", "list")["data"]["inventory"]["total_matches"] == 0

    before = (project / "pack.toml").read_bytes()
    invoke("build", "-n")
    assert (project / "pack.toml").read_bytes() == before and not list((project / "dist").iterdir())
    ignore = (project / ".packwizignore").read_bytes()
    for _ in range(2):
        result = invoke("build")["data"]["build"]
        artifact = Path(result["path"])
        assert artifact.is_relative_to(project / "dist") and result["size_bytes"] == artifact.stat().st_size
        with zipfile.ZipFile(artifact) as package:
            assert package.read("overrides/config/example.txt") == b"before"
            assert "overrides/private.txt" not in package.namelist()
            assert not any(name.startswith(("overrides/.modpack/", "overrides/dist/")) for name in package.namelist())
        assert (project / ".packwizignore").read_bytes() == ignore
    assert invoke("diff")["data"]["diff"]["total"] == 0
    (project / "config/example.txt").write_text("after")
    diff = invoke("diff")["data"]["diff"]
    assert diff["total"] == 1 and diff["changed"]["path"] == "config/example.txt", diff

    jar = project / "mods/example.jar"
    with zipfile.ZipFile(jar, "w") as archive:
        archive.writestr("fabric.mod.json", json.dumps(dict(
            schemaVersion=1, id="example", name="Example", version="1.0.0", environment="*")))
    item = invoke("content", "list", "--type=mod")["data"]["inventory"]["items"][0]
    assert item["name"] == "Example" and item["number"] == 1 and item["source"] == "local", item
    assert invoke("mod", "set-side", "client", "1")["data"]["transaction"]["applied"]
    assert invoke("content", "list", "--type", "mod")["data"]["inventory"]["items"][0]["side"] == "client"
    assert invoke("category", "assign", "local", "1")["data"]["transaction"]["applied"]

    preview = invoke("content", "remove", "1")
    assert preview["data"]["transaction"]["preview"] and jar.exists()
    # Changing project bytes between review and apply must invalidate the review.
    (project / "config/example.txt").write_text("another change")
    request_path = root / "approved.json"
    request_path.write_text(json.dumps(dict(schema_version=1, arguments=["content", "remove", "1", "--yes"],
                                            review_token=preview["presentation"]["review_token"])))
    refusal = invoke("--request-path", request_path, human=False, expected=1)
    assert refusal["error"]["id"] == "ModpackTools.Transaction.ReviewChanged" and jar.exists(), refusal
    assert invoke("content", "remove", "1", "-y")["data"]["transaction"]["applied"] and not jar.exists()
    print("PASS configuration, Packwiz, projects, builds, diff, local JAR, review invalidation and removal")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="ModpackTools native ") as folder:
        verify(Path(sys.argv[1]).resolve(), Path(folder).resolve(),
               Path(sys.argv[2]).resolve() if len(sys.argv) > 2 else None)
