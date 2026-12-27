"""Measure AOT process latency for local command routing and help, including process startup."""
import csv
import json
import os
from pathlib import Path
import statistics
import subprocess
import sys
import tempfile
import time


CASES = {
    "version": ["--version"],
    "help": ["content", "--help"],
    "local": ["project", "current"],
    "bind": ["content", "add", "demo", "--category=perf", "--strict", "-p", "project", "-n"],
}


def measure(executables):
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["case", "version", "sample", "elapsed_ms", "bytes"])
    with tempfile.TemporaryDirectory() as folder:
        env = dict(os.environ, MODPACKTOOLS_CONFIG_HOME=folder, MODPACKTOOLS_STATE_HOME=folder, PATH="")
        for key in ("MODPACKTOOLS_PROJECT", "R3CLI_CONFIG"):
            env.pop(key, None)
        for label, args in CASES.items():
            reference = None
            timings = {name: [] for name in executables}
            for sample in range(-3, 25):
                order = list(executables) if sample % 2 else list(reversed(executables))
                for name in order:
                    start = time.perf_counter_ns()
                    process = subprocess.run([executables[name], *args], env=env, cwd=folder,
                                             stdin=subprocess.DEVNULL, capture_output=True, timeout=15)
                    ms = (time.perf_counter_ns() - start) / 1e6
                    assert not process.stderr and process.returncode == (label == "bind"), process
                    response = json.loads(process.stdout)
                    if reference is None:
                        reference = response
                    assert reference == response, (label, response)
                    if sample >= 0:
                        timings[name].append(ms)
                        writer.writerow([label, name, sample, f"{ms:.3f}", len(process.stdout)])
            print(label, {key: round(statistics.median(values), 3) for key, values in timings.items()},
                  file=sys.stderr)


if __name__ == "__main__":
    measure(dict(before=Path(sys.argv[1]).resolve(), after=Path(sys.argv[2]).resolve()))
