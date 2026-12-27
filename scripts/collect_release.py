"""Collect and verify the exact native packages already tested by CI."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import zipfile


TARGETS = ("win-x64", "linux-x64", "osx-arm64")


def verify_run(run, repository, sha):
    if (run["path"] != ".github/workflows/ci.yml" or run["head_branch"] != "main"
            or run["repository"]["full_name"] != repository or run["head_repository"]["full_name"] != repository
            or run["head_sha"] != sha or run["event"] not in ("push", "workflow_dispatch")
            or run["status"] != "completed" or run["conclusion"] != "success"):
        raise ValueError("Select the successful CI run for this exact main commit")


def verify_package(directory, rid, version):
    name = f"ModpackTools-Native-{rid}-{version}.zip"
    files = list(directory.iterdir())
    if ({item.name for item in files} != {name, "SHA256SUMS"}
            or any(item.is_symlink() or not item.is_file() for item in files)):
        raise ValueError(f"Unexpected files in the {rid} artifact")
    archive = directory / name
    with archive.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest().upper()
    checksum = f"{digest}  {name}\n"
    if (directory / "SHA256SUMS").read_text(encoding="ascii") != checksum:
        raise ValueError(f"Checksum mismatch for {name}")
    with zipfile.ZipFile(archive) as package:
        identity = json.loads(package.read("package.json"))
    if (identity["product"], identity["rid"], identity["version"]) != ("ModpackTools.Native", rid, version):
        raise ValueError(f"Package identity mismatch for {name}")
    return archive, checksum


def main():
    repository = os.environ["GITHUB_REPOSITORY"]
    sha = os.environ["GITHUB_SHA"]
    version = os.environ["RELEASE_VERSION"]
    run_id = os.environ["CI_RUN_ID"]
    if not re.fullmatch(r"[1-9][0-9]*", run_id) or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
        raise ValueError("Expected a numeric run ID and stable version")
    run = json.loads(subprocess.check_output(["gh", "api", f"repos/{repository}/actions/runs/{run_id}"]))
    verify_run(run, repository, sha)

    destination = Path(tempfile.mkdtemp(dir=os.environ["RUNNER_TEMP"]))
    checksums = []
    with tempfile.TemporaryDirectory() as temp:
        for rid in TARGETS:
            source = Path(temp, rid)
            subprocess.run(["gh", "run", "download", run_id, "--repo", repository, "--name",
                            f"native-{rid}-{sha}", "--dir", source], check=True)
            archive, checksum = verify_package(source, rid, version)
            shutil.copyfile(archive, destination / archive.name)
            checksums.append(checksum)
    (destination / "SHA256SUMS").write_text("".join(checksums), encoding="ascii", newline="\n")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        print(f"assets={destination}", file=output)


if __name__ == "__main__":
    main()
