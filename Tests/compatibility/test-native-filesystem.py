"""Check transaction locks and recovery against a published native contracts host."""

import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import time


def verify(executable: Path) -> None:
    with tempfile.TemporaryDirectory(prefix="ModpackTools filesystem ") as location:
        fixture = Path(location)
        root = fixture / "pack espace é"
        root.mkdir()
        state = fixture / "transaction state"
        edit, remove = root / "a edited.txt", root / "z removed.txt"
        edit.write_bytes(b"old\r\n")
        remove.write_bytes(b"keep\n")
        if os.name != "nt":
            edit.chmod(0o700)

        request = {"Root": str(root), "StateDirectory": str(state)}
        marker = fixture / "paused"
        mutating = {
            **request,
            "Mutations": [
                {"Path": "a edited.txt", "Operation": "write", "Text": "new"},
                {"Path": "b new/sub.txt", "Operation": "write", "Text": "new file"},
                {"Path": "z removed.txt", "Operation": "delete"},
            ],
            "PausePhase": "FileCommitted",
            "PauseAfterWrites": 2,
            "MarkerPath": str(marker),
        }

        def command(filename: str, data: dict) -> list[str]:
            request_file = fixture / filename
            request_file.write_text(json.dumps(data), encoding="utf-8")
            return [str(executable), "--inspect-project-transaction", str(request_file)]

        with subprocess.Popen(command("mutating.json", mutating), stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE) as writer:
            try:
                deadline = time.monotonic() + 20
                while not marker.is_file() or marker.stat().st_size == 0:
                    if writer.poll() is not None:
                        raise AssertionError(("Transaction exited before publication", writer.communicate()))
                    if time.monotonic() >= deadline:
                        raise TimeoutError("Transaction never reached the publication checkpoint")
                    time.sleep(0.02)

                assert edit.read_bytes() == b"new"
                assert (root / "b new/sub.txt").read_bytes() == b"new file"
                assert remove.read_bytes() == b"keep\n"

                conflicting = {**request, "StateDirectory": str(fixture / "different state"), "DryRun": True}
                environment = os.environ.copy()
                if os.name != "nt":
                    different_home = fixture / "contender home"
                    different_home.mkdir()
                    environment["HOME"] = str(different_home)
                attempt = subprocess.run(command("conflict.json", conflicting), capture_output=True, timeout=15,
                                         env=environment)
                assert attempt.returncode == 1, (attempt.stdout, attempt.stderr)
                assert json.loads(attempt.stdout)["error"]["id"] == "ModpackTools.Transaction.Busy"
            finally:
                writer.kill()
                writer.wait(timeout=15)

        workspace = Path(marker.read_text(encoding="utf-8"))
        assert (workspace / "journal.json").is_file()
        result = subprocess.run(command("recover.json", {**request, "DryRun": True}),
                                capture_output=True, timeout=30)
        assert result.returncode == 0, (result.stdout, result.stderr)
        receipt = json.loads(result.stdout)
        assert not receipt["Applied"]
        assert not workspace.exists()
        assert not (root / "b new").exists()
        assert edit.read_bytes() == b"old\r\n" and remove.read_bytes() == b"keep\n"
        if os.name != "nt":
            assert stat.S_IMODE(edit.stat().st_mode) == 0o700


if __name__ == "__main__":
    verify(Path(sys.argv[1]).resolve(strict=True))
    print("Native cross-process ownership and crash recovery passed")
