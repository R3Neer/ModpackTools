"""Talk to the real native CLI under a PTY or Windows ConPTY."""

import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time


def interact(command, env, answers, code):
    data = ""
    deadline = time.monotonic() + 30
    steps = iter(answers)
    waiting = next(steps, None)

    def consume(part):
        nonlocal data, waiting
        data += part
        plain = re.sub(r"\x1b\[[0-?]*[ -/]*[@-~]", "", data)
        if waiting and waiting[0] in plain:
            send(waiting[1])
            waiting = next(steps, None)

    if os.name == "nt":
        from winpty import PTY, Backend
        console = PTY(130, 32, backend=Backend.ConPTY)
        block = "\0".join(f"{key}={value}" for key, value in env.items()) + "\0"
        assert console.spawn(str(command[0]), cmdline=" " + subprocess.list2cmdline(command[1:]), env=block)

        def send(answer):
            console.write(answer + "\r")

        try:
            while time.monotonic() < deadline:
                part = console.read()
                if part:
                    consume(part)
                elif not console.isalive():
                    break
                else:
                    time.sleep(.01)
            assert console.get_exitstatus() == code, (data, waiting)
        finally:
            console.cancel_io()
    else:
        import fcntl
        import pty
        import select
        import struct
        import termios
        master, slave = pty.openpty()
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", 32, 130, 0, 0))

        def send(answer):
            os.write(master, (answer + "\n").encode())

        try:
            with subprocess.Popen(command, env=env, stdin=slave, stdout=slave, stderr=slave) as child:
                try:
                    while time.monotonic() < deadline:
                        if select.select([master], [], [], .05)[0]:
                            consume(os.read(master, 65536).decode(errors="replace"))
                        elif child.poll() is not None:
                            break
                    assert child.poll() == code, (data, waiting, child.poll())
                finally:
                    if child.poll() is None:
                        child.kill()
        finally:
            os.close(slave)
            os.close(master)
    assert waiting is None, (waiting, data)
    return data


def verify(exe):
    with tempfile.TemporaryDirectory(prefix="ModpackTools wizard ") as folder:
        home = Path(folder).resolve()
        config = home / "settings"
        root = home / "Demo packs"
        root.mkdir()
        env = dict(os.environ, MODPACKTOOLS_CONFIG_HOME=str(config),
                   MODPACKTOOLS_STATE_HOME=str(home / "state"), TERM="xterm-256color")
        for variable in ("CI", "GITHUB_ACTIONS", "R3CLI_CONFIG", "MODPACKTOOLS_PROJECT"):
            env.pop(variable, None)
        command = [exe, "--human", "--color=never", "config", "init"]
        path = config / "config.psd1"
        result = subprocess.run([*command, "--json"], env=env, input=b"yes\n", capture_output=True, timeout=15)
        assert result.returncode == 1 and not path.exists()
        assert json.loads(result.stdout)["error"]["id"] == "ModpackTools.Configuration.InteractiveRequired"
        result = subprocess.run([exe, "config", "init"], env=env, input=b"yes\n", capture_output=True, timeout=15)
        assert result.returncode == 1 and not result.stderr and not path.exists()
        for flag in ("--yes", "-y", "--dry-run"):
            batch = [exe, "--human", "--color=never", "-p", "demo", "content", "remove", "sample", flag]
            text = interact(batch, env, [], 1)
            assert "MissingRoot" in text and "Start setup?" not in text and not path.exists(), text
        answers = [("Existing project root", str(root)), ("Packwiz executable", "auto")]
        interact(command, env, [*answers, ("Save these settings", "n")], 1)
        assert not path.exists()
        start = [exe, "--human", "--color=never", "project", "list"]
        interact(start, env, [("Start setup?", "y"), *answers, ("Save these settings", "yes")], 0)
        original = path.read_bytes()
        assert str(root).encode() in original
        wrong = [("Existing project root", str(home)), ("Packwiz executable", str(home / "absent")),
                 ("Save these settings", "y")]
        interact(command, env, wrong, 1)
        assert path.read_bytes() == original
        print("PASS interactive first run, decline, missing executable, preflight and redirected input")


if __name__ == "__main__":
    verify(Path(sys.argv[1]).resolve())
