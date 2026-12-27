#!/usr/bin/env python3
"""Compare guarded dry-run staging against syncing every temporary copy."""
import csv
import hashlib
import json
from pathlib import Path
import statistics
import subprocess
import sys
import tempfile
import time

if len(sys.argv) != 3:
    raise SystemExit("Usage: measure.py <sync-all-native-host> <bounded-sync-native-host>")
fixtures = [Path(path).resolve(strict=True) for path in sys.argv[1:]]
with tempfile.TemporaryDirectory(prefix="ModpackTools staging benchmark ") as scratch:
    root = Path(scratch) / "pack"
    root.mkdir()
    content = bytes(range(256)) * 16
    for folder in range(24):
        directory = root / "mods" / f"set{folder}" / "nested"
        directory.mkdir(parents=True)
        for file in range(16):
            (directory / f"artifact-{file}.dat").write_bytes(content)
    request = Path(scratch) / "requests.json"
    values = [[] for _ in fixtures]
    receipts = set()
    log = csv.writer(sys.stdout)
    log.writerow(("executable", "trial", "files", "bytes", "elapsed_ms", "fingerprint"))
    for index in range(6):
        order = list(range(len(fixtures)))
        if index % 2:
            order.reverse()
        for fixture in order:
            request.write_text(json.dumps({
                "Root": str(root), "StateDirectory": str(Path(scratch) / f"state{fixture}"), "DryRun": True
            }), encoding="utf-8")
            start = time.perf_counter_ns()
            response = subprocess.run([str(fixtures[fixture]), "--inspect-project-transaction", str(request)],
                                      capture_output=True, check=True, timeout=40)
            elapsed = (time.perf_counter_ns() - start) / 1e6
            answer = json.loads(response.stdout)
            assert not answer["Applied"] and not answer["Changes"]
            assert len([item for item in answer["Trace"] if item["Phase"] == "StageFileCopied"]) == 384
            digest = answer["Expectation"]["BeforeFingerprint"]
            receipts.add(digest)
            if index:
                values[fixture].append(elapsed)
            log.writerow((fixtures[fixture].parent.name, index, 384, 384 * len(content), f"{elapsed:.3f}", digest))
    assert len(receipts) == 1
    for executable, samples in zip(fixtures, values):
        print(f"{executable.parent.name} median {statistics.median(samples):.3f} ms", file=sys.stderr)
