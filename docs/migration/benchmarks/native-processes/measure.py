"""Measure warm Linux x64 Native AOT process launches and owned tool runs."""

import argparse
import ctypes
import json
import os
from pathlib import Path
import platform
import random
import statistics
import subprocess
import tempfile
import time


def reap_orphans():
    count = 0
    while True:
        try:
            if os.waitpid(-1, os.WNOHANG)[0] == 0:
                return count
        except ChildProcessError:
            return count
        count += 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--direct", type=Path, required=True)
    parser.add_argument("--owned", type=Path, required=True)
    parser.add_argument("--samples", type=int, default=20)
    args = parser.parse_args()
    if platform.system() != "Linux" or args.samples < 1:
        parser.error("The benchmark requires Linux and a positive sample count.")

    # Adopt only this standalone benchmark's orphans so older runs leave no
    # zombies behind when the benchmark itself runs under a non-reaping init.
    prctl = ctypes.CDLL(None, use_errno=True).prctl
    prctl.argtypes = [ctypes.c_int, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_ulong]
    if prctl(36, 1, 0, 0, 0) != 0:  # PR_SET_CHILD_SUBREAPER
        raise OSError(ctypes.get_errno(), "could not enable benchmark orphan reaping")

    with tempfile.TemporaryDirectory(prefix="modpacktools-native-processes-") as temporary:
        work = Path(temporary)
        commands = {
            "direct_checkpoint": [args.direct.resolve(), "--tool-fixture", "both-ok"],
            "direct_current": [args.owned.resolve(), "--tool-fixture", "both-ok"],
        }
        request = work / "owned.json"
        request.write_text(json.dumps({
            "Executable": str(args.owned.resolve()),
            "Root": temporary,
            "Arguments": ["--tool-fixture", "both-ok"],
        }), encoding="utf-8")
        commands["owned_current"] = [args.owned.resolve(), "--inspect-packwiz-refresh", request]

        def run(case):
            start = time.perf_counter_ns()
            result = subprocess.run(commands[case], cwd=work, capture_output=True, check=True, timeout=20)
            elapsed_ms = round((time.perf_counter_ns() - start) / 1e6, 3)
            if case.startswith("owned"):
                output = json.loads(result.stdout)
                assert output == {"ExitCode": 0, "Stdout": "fixture stdout\n", "Stderr": "fixture stderr\n"}
                assert result.stderr == b""
            else:
                assert result.stdout == b"fixture stdout\n" and result.stderr == b"fixture stderr\n"
            return elapsed_ms, reap_orphans()

        for _ in range(3):
            for case in commands:
                run(case)
        samples = {case: [] for case in commands}
        orphans = {case: 0 for case in commands}
        randomizer = random.Random(20261227)
        for _ in range(args.samples):
            order = list(commands)
            randomizer.shuffle(order)
            for case in order:
                elapsed_ms, reaped = run(case)
                samples[case].append(elapsed_ms)
                orphans[case] += reaped
    print(json.dumps({
        "platform": platform.platform(),
        "raw_ms": samples,
        "median_ms": {case: statistics.median(values) for case, values in samples.items()},
        "reaped_orphans": orphans,
    }, indent=2))


if __name__ == "__main__":
    main()
