"""Measure fresh native version invocations with a warm filesystem cache."""

import argparse
import csv
import json
import os
from pathlib import Path
import platform
import statistics
import subprocess
import sys
import tempfile
import time

sys.dont_write_bytecode = True
TESTS = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(TESTS / "compatibility"))
from test_portable_distribution import SUFFIX, pack, require, setup_json, unpack


def timed(command, environment):
    start = time.perf_counter_ns()
    result = subprocess.run(command, env=environment, stdin=subprocess.DEVNULL,
                            capture_output=True, timeout=30, check=False)
    elapsed = time.perf_counter_ns() - start
    require(result.returncode == 0, f"{command!r} failed: {result.stdout!r} {result.stderr!r}")
    return elapsed, result


def verify(result, mode, version):
    if mode == "machine":
        require(not result.stderr, f"Unexpected machine stderr: {result.stderr!r}")
        envelope = json.loads(result.stdout)
        require(envelope["ok"] and envelope["schema_version"] == 1
                and envelope["data"]["version"]["version"] == version, repr(envelope))
    else:
        require(not result.stdout and version.encode("ascii") in result.stderr and b"\x1b" not in result.stderr,
                f"Unexpected human streams: {result.stdout!r} {result.stderr!r}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("core", "launcher", "setup", "assets", "output-dir"):
        parser.add_argument("--" + name, type=lambda value: Path(value).resolve(), required=True)
    parser.add_argument("--rounds", type=int, default=20)
    parser.add_argument("--warmups", type=int, default=3)
    parser.add_argument("--note", default="")
    args = parser.parse_args()
    if args.rounds < 1 or args.warmups < 1:
        parser.error("Use positive round and warmup counts.")

    rows = []
    with tempfile.TemporaryDirectory(prefix="modpacktools-launch-bench-") as work:
        root = Path(work).resolve()
        environment = dict(os.environ, PATH="")
        for key in ("MODPACKTOOLS_CONFIG_HOME", "MODPACKTOOLS_STATE_HOME", "APPDATA", "LOCALAPPDATA", "HOME"):
            directory = root / key
            directory.mkdir()
            environment[key] = str(directory)
        for key in ("MODPACKTOOLS_PROJECT", "MODPACKTOOLS_CORE_PATH", "R3CLI_CONFIG"):
            environment.pop(key, None)

        # Package creation and installation are setup work, outside the measured loops.
        archive = root / "benchmark.zip"
        package = pack(args, archive, environment)
        extracted = root / "standalone"
        manifest = unpack(archive, extracted, package["sha256"])
        version = manifest["version"]
        installed = setup_json(args.setup, ["install", "--root", root / "installed", "--package", archive,
                                            "--sha256", package["sha256"]], environment)
        require(installed["active_ready"], repr(installed))

        programs = {
            "direct": extracted / ("modpacktools" + SUFFIX),
            "standalone": extracted / ("modpack" + SUFFIX),
            "managed": Path(installed["launcher"]),
        }
        options = {
            ("direct", "machine"): ["--version", "--json", "--no-human"],
            ("direct", "human"): ["--human", "--version", "--ascii", "--color", "never"],
            ("standalone", "machine"): ["--version", "--no-human"],
            ("standalone", "human"): ["--version", "--ascii", "--color", "never"],
            ("managed", "machine"): ["--version", "--no-human"],
            ("managed", "human"): ["--version", "--ascii", "--color", "never"],
        }
        cases = [(route, mode, [str(programs[route]), *tokens])
                 for (route, mode), tokens in options.items()]
        for index in range(-args.warmups, args.rounds):
            first = index % len(cases)
            for route, mode, command in cases[first:] + cases[:first]:
                elapsed, result = timed(command, environment)
                verify(result, mode, version)
                rows.append({
                    "phase": "warmup" if index < 0 else "sample",
                    "round": index,
                    "route": route,
                    "mode": mode,
                    "milliseconds": f"{elapsed / 1e6:.6f}",
                    "stdout_bytes": len(result.stdout),
                    "stderr_bytes": len(result.stderr),
                })

        hashes = {file["path"]: file["sha256"] for file in manifest["files"]}
        metadata = {
            "workload": "Fresh native process, --version, stdin closed, redirected stdout/stderr, empty PATH",
            "cache": "Warm filesystem cache; rotate the six-case order each round",
            "platform": platform.platform(),
            "architecture": platform.machine(),
            "logical_cpus": os.cpu_count(),
            "python": platform.python_version(),
            "repository": subprocess.check_output(["git", "-C", str(args.assets), "rev-parse", "HEAD"], text=True).strip(),
            "sdk_pin": json.loads((args.assets / "global.json").read_text(encoding="utf-8"))["sdk"]["version"],
            "version": version,
            "rid": manifest["rid"],
            "build_id": package["build_id"],
            "archive_sha256": package["sha256"],
            "archive_bytes": package["length"],
            "payload_bytes": sum(file["length"] for file in manifest["files"]),
            "core_sha256": hashes["modpacktools" + SUFFIX],
            "launcher_sha256": hashes["modpack" + SUFFIX],
            "setup_sha256": hashes["modpacktools-setup" + SUFFIX],
            "rounds": args.rounds,
            "warmups": args.warmups,
            "note": args.note,
        }

    args.output_dir.mkdir(parents=True, exist_ok=True)
    with (args.output_dir / "samples.csv").open("x", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0].keys(), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
    with (args.output_dir / "metadata.json").open("x", encoding="utf-8") as stream:
        json.dump(metadata, stream, indent=2)
        stream.write("\n")
    for route, mode in options:
        samples = [float(row["milliseconds"]) for row in rows
                   if (row["route"], row["mode"], row["phase"]) == (route, mode, "sample")]
        print(f"{route:10} {mode:7} {statistics.median(samples):8.3f} ms median")


if __name__ == "__main__":
    main()
