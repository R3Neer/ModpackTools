"""Exercise release provenance and content checks without creating a tag or publishing."""
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "scripts"))
from collect_release import TARGETS, verify_package, verify_run


class ReleaseTests(unittest.TestCase):
    def test_only_main_ci(self):
        repo = {"full_name": "example/project"}
        run = dict(repository=repo, head_repository=repo, head_branch="main", head_sha="abc",
                   event="push", status="completed", conclusion="success", path=".github/workflows/ci.yml")
        verify_run(run, repo["full_name"], "abc")
        for key, value in (("path", "other"), ("event", "pull_request"), ("head_branch", "feature"),
                           ("head_sha", "old"), ("status", "running"), ("conclusion", "failure"),
                           ("head_repository", {"full_name": "other/project"})):
            with self.subTest(field=key), self.assertRaises(ValueError):
                verify_run(run | {key: value}, repo["full_name"], "abc")

    def test_all_artifacts(self):
        for rid in TARGETS:
            with self.subTest(rid=rid), tempfile.TemporaryDirectory() as temp:
                directory = Path(temp)
                archive = directory / f"ModpackTools-Native-{rid}-6.0.0.zip"
                sums = directory / "SHA256SUMS"

                def write_package(identity):
                    with zipfile.ZipFile(archive, "w") as package:
                        package.writestr("package.json", json.dumps(dict(
                            version="6.0.0", rid=identity, product="ModpackTools.Native")))
                    digest = hashlib.sha256(archive.read_bytes()).hexdigest().upper()
                    sums.write_text(f"{digest}  {archive.name}\n", encoding="ascii")

                write_package(rid)
                self.assertEqual(verify_package(directory, rid, "6.0.0")[0], archive)
                archive.write_bytes(b"changed")
                with self.assertRaisesRegex(ValueError, "Checksum"):
                    verify_package(directory, rid, "6.0.0")
                write_package("mismatched")
                with self.assertRaisesRegex(ValueError, "identity"):
                    verify_package(directory, rid, "6.0.0")
                write_package(rid)
                (directory / "extra").touch()
                with self.assertRaisesRegex(ValueError, "files"):
                    verify_package(directory, rid, "6.0.0")


if __name__ == "__main__":
    unittest.main()
