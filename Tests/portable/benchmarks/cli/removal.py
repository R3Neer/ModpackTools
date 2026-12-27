"""Compare complete removal workflows using verified local Native AOT binaries and Packwiz."""

import csv
import hashlib
import io
import json
import os
from pathlib import Path
import statistics
import subprocess
import sys
import tempfile
import time
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from test_operations import project_at


def run(before, after, tool):
    hosts = {"before": before, "after": after}
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["case", "version", "sample", "elapsed_ms"])
    with tempfile.TemporaryDirectory(prefix="Removal benchmark ") as tmp:
        base = Path(tmp).resolve()
        packs = base / "packs"
        project = packs / "fixture"
        project_at(project)
        for i in range(128):
            (project / "config" / f"part-{i}.txt").write_bytes(b"fixture\n" * 512)
        env = dict(os.environ, MODPACKTOOLS_CONFIG_HOME=str(base / "config"),
                   MODPACKTOOLS_STATE_HOME=str(base / "state"), PATH="", NO_COLOR="1")
        for key in ("MODPACKTOOLS_PROJECT", "MODPACKTOOLS_CORE_PATH", "R3CLI_CONFIG"):
            env.pop(key, None)

        def invoke(exe, *args):
            result = subprocess.run([exe, *args], env=env, cwd=base, stdin=subprocess.DEVNULL,
                                    capture_output=True, timeout=90, check=True)
            data = json.loads(result.stdout)
            assert data["ok"], data
            return data

        invoke(before, "config", "set", "root", packs)
        invoke(before, "config", "set", "packwiz", tool)
        invoke(before, "project", "register", "fixture", "--path", project)
        env["MODPACKTOOLS_PROJECT"] = "fixture"
        contents = io.BytesIO()
        with zipfile.ZipFile(contents, "w") as archive:
            archive.writestr("fabric.mod.json", json.dumps(dict(
                schemaVersion=1, id="example", name="Example", version="1.0.0", environment="*")))
        jar = project / "mods" / "example.jar"
        request = base / "confirmed.json"
        args = ["content", "remove", "example.jar"]
        reference = None
        for mode in ("explicit", "reviewed"):
            timings = {name: [] for name in hosts}
            for sample in range(-2, 15):
                for name in (list(hosts) if sample % 2 else list(reversed(hosts))):
                    host = hosts[name]
                    jar.write_bytes(contents.getvalue())
                    start = time.perf_counter_ns()
                    if mode == "explicit":
                        data = invoke(host, "--human", "--json", *args, "--yes")
                    else:
                        review = invoke(host, *args)
                        assert review["data"]["transaction"]["preview"] and jar.exists()
                        request.write_text(json.dumps(dict(schema_version=1, arguments=[*args, "--yes"],
                                                           review_token=review["presentation"]["review_token"])))
                        data = invoke(host, "--request-path", request)
                    elapsed = (time.perf_counter_ns() - start) / 1e6
                    receipt = data["data"]["transaction"]
                    assert receipt["applied"] and not jar.exists(), receipt
                    if sample < 0:
                        continue
                    state = (receipt, *(hashlib.sha256((project / path).read_bytes()).digest()
                                         for path in ("pack.toml", "index.toml")))
                    if reference is None:
                        reference = state
                    assert reference == state, (mode, sample, receipt)
                    timings[name].append(elapsed)
                    writer.writerow([mode, name, sample, f"{elapsed:.3f}"])
            for name, samples in timings.items():
                print(mode, name, round(statistics.median(samples), 2), "ms", file=sys.stderr)


if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit("Usage: removal.py <before> <after> <packwiz>")
    run(*(Path(path).resolve(strict=True) for path in sys.argv[1:]))
