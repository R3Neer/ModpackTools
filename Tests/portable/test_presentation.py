"""Black-box checks for the native human entry point and the protocol boundary."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def check(executable):
    catalogue = json.loads((Path(__file__).parents[2] / "src/ModpackTools.Cli/Help/catalogue.json").read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory(prefix="ModpackTools presentation ") as work:
        root = Path(work)
        env = dict(os.environ, MODPACKTOOLS_CONFIG_HOME=str(root / "configuration"),
                   MODPACKTOOLS_STATE_HOME=str(root / "state"), NO_COLOR="1")
        for variable in ("R3CLI_CONFIG", "MODPACKTOOLS_PROJECT"):
            env.pop(variable, None)

        def run(*args, expected=0, human=True):
            result = subprocess.run([executable, *(["--human"] if human else []), *args], env=env, cwd=root,
                                    input=b"yes\n", capture_output=True, timeout=15)
            out = result.stdout.decode("utf-8")
            err = result.stderr.decode("utf-8")
            assert result.returncode == expected, (args, result.returncode, out, err)
            if human and "--json" not in args:
                assert not out, (args, out)
            if not human or "--no-human" in args:
                assert not err, (args, err)
            return out, err

        assert run("--human-protocol", human=False)[0].strip() == "1"
        version = json.loads(run("--version", human=False)[0])["data"]["version"]["version"]
        assert version in run("-V")[1]
        assert version in run("-V", "--json")[1]
        text, help_page = run("--help", "--json")
        payload = json.loads(text)
        assert payload["schema_version"] == 1 and payload["ok"] and payload["command"] == "--help"
        assert catalogue["description"] in help_page and "\x1b" not in help_page
        assert all(item["name"] in help_page for item in catalogue["commands"])
        for item in catalogue["commands"]:
            page = run(item["name"], "--help", "--color=never", "--ascii")[1]
            assert item["name"] in page and "Usage" in page and "\x1b" not in page, page
            assert not any(symbol in page for symbol in "─╔═╚└│"), page
        assert "\x1b[" in run("--help", "--color", "always")[1]
        assert "Option.InvalidColor" in run("--color=bogus", expected=1)[1]
        failure, explanation = run("bad-command", "--json", expected=1)
        assert json.loads(failure)["error"]["id"] == "Command.Unknown"
        assert "Unknown command" in explanation and "bad-command" in explanation
        assert "Command.Unknown" in run("bad-command", expected=1)[1]
        assert "\x1b" not in run("bad-\x1b[2J-command", expected=1)[1]
        extra = run("project", "list", "extra-a", "extra-b", expected=1)[1]
        assert "extra-a" in extra and "extra-b" in extra, extra
        config = root / "theme.toml"
        env["R3CLI_CONFIG"] = str(config)
        config.write_text('[output]\ncolour="always"\ncharacters="ascii"\nmotion="never"\n', encoding="utf-8")
        assert "\x1b[" in run("--help")[1]
        plain = run("--help", "--color=never")[1]
        assert "\x1b" not in plain and "---" in plain and "─" not in plain
        config.write_text('[output]\ncolour="bad"\n', encoding="utf-8")
        # Broken themes cannot block recovery through --version or machine mode.
        assert version in run("-V")[1]
        assert version in run("-V", human=False)[0]
        invalid = run("--help", "--ascii", expected=1)[1]
        assert "InvalidConfiguration" in invalid and "×" not in invalid, invalid
        response, message = run("config", "set", "root", str(root), "--json", expected=1)
        assert json.loads(response)["error"]["id"] == "ModpackTools.Presentation.InvalidConfiguration"
        assert "output.colour" in message and not (root / "configuration").exists()
        assert json.loads(run("-V", "--no-human", "--json")[0])["ok"]
        assert json.loads(run("-V", human=False)[0])["ok"]
        print("Native human/JSON presentation, help topics, configuration and failure checks passed")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve())
