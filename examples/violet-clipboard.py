#!/usr/bin/env python3
"""Relay requested plain text between a Violet Linux desktop and its viewer."""

import argparse
import base64
import os
from pathlib import Path
import re
import select
import shutil
import subprocess
import time


PORT = Path("/dev/virtio-ports/org.violet.clipboard")
LIMIT = 65536
LINE_LIMIT = 88 * 1024
RULE = 'SUBSYSTEM=="virtio-ports", ATTR{name}=="org.violet.clipboard", TAG+="uaccess"\n'


def clipboard(command, data=None):
    if "KDE" in os.environ.get("XDG_CURRENT_DESKTOP", "").split(":"):
        try:
            from gi.repository import Gio, GLib

            bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
            method = "getClipboardContents" if command == "GET" else "setClipboardContents"
            args = None if command == "GET" else GLib.Variant("(s)", (data.decode("utf-8"),))
            reply = bus.call_sync(
                "org.kde.klipper", "/klipper", "org.kde.klipper.klipper", method, args,
                None, Gio.DBusCallFlags.NO_AUTO_START, 650, None,
            )
            return reply.unpack()[0].encode("utf-8") if command == "GET" else b""
        except ImportError:
            pass
        except GLib.Error:
            pass
    if os.environ.get("WAYLAND_DISPLAY"):
        get = ["wl-paste", "--no-newline", "--type", "text"]
        put = ["wl-copy", "--type", "text/plain;charset=utf-8"]
    elif os.environ.get("DISPLAY"):
        get = ["xclip", "-selection", "clipboard", "-out"]
        put = ["xclip", "-selection", "clipboard", "-in"]
    else:
        raise OSError("Graphical session required")
    if command == "SET":
        subprocess.run(put, input=data, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                       timeout=1.4, check=True)
        return b""
    with subprocess.Popen(get, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL) as child:
        # Bound time and memory even when a guest program offers a large or slow clipboard.
        output = bytearray()
        deadline = time.monotonic() + 1.4
        while len(output) <= LIMIT:
            if not select.select([child.stdout], [], [], max(0, deadline - time.monotonic()))[0]:
                child.kill()
                raise TimeoutError("Clipboard request timed out")
            part = os.read(child.stdout.fileno(), min(8192, LIMIT + 1 - len(output)))
            if not part:
                return bytes(output)
            output.extend(part)
        child.kill()
        raise ValueError("Clipboard text exceeds the limit")


def text_bytes(data):
    if len(data) > LIMIT or b"\0" in data:
        raise ValueError("Invalid clipboard text")
    data.decode("utf-8")
    return data


def response(line):
    parts = line.removesuffix(b"\n").split(b" ", 3)
    if len(parts) < 3 or parts[0] != b"V1" or not re.fullmatch(rb"[0-9a-f]{32}", parts[1]):
        return None
    prefix = b"V1 " + parts[1] + b" "
    try:
        if parts[2] == b"GET" and len(parts) == 3:
            return prefix + b"TEXT " + base64.b64encode(text_bytes(clipboard("GET"))) + b"\n"
        if parts[2] == b"SET" and len(parts) == 4:
            clipboard("SET", text_bytes(base64.b64decode(parts[3], validate=True)))
            return prefix + b"OK\n"
    except (OSError, ValueError, subprocess.SubprocessError):
        pass
    return prefix + b"ERROR\n"


def run():
    import fcntl

    if os.geteuid() == 0 or not (os.environ.get("WAYLAND_DISPLAY") or os.environ.get("DISPLAY")):
        raise SystemExit("Run from a signed-in Linux desktop as its regular user.")
    with open(Path(os.environ["XDG_RUNTIME_DIR"]) / "violet-clipboard.lock", "a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            return
        while PORT.exists():
            try:
                # Use independent buffered input and raw output on the same virtio port.
                with PORT.open("r+b", buffering=0) as port, open(port.fileno(), "rb", closefd=False) as reader:
                    while line := reader.readline(LINE_LIMIT):
                        if not line.endswith(b"\n"):
                            break
                        reply = response(line)
                        if reply:
                            pending = memoryview(reply)
                            while pending:
                                count = port.write(pending)
                                if not count:
                                    raise OSError("Disconnected clipboard channel")
                                pending = pending[count:]
            except PermissionError:
                raise SystemExit("Clipboard port access denied. Check the udev rule and sign in again.")
            except OSError:
                pass
            time.sleep(0.15)


def install():
    if os.geteuid() == 0:
        raise SystemExit("Run --install as the desktop user. It calls sudo for the udev rule.")
    helper = Path.home() / ".local" / "share" / "violet" / "violet-clipboard.py"
    entry = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config")) / "autostart" / "violet-clipboard.desktop"
    rule = "/etc/udev/rules.d/70-violet-clipboard.rules"
    subprocess.run(["sudo", "tee", rule], input=RULE.encode(), stdout=subprocess.DEVNULL, check=True)
    subprocess.run(["sudo", "udevadm", "control", "--reload-rules"], check=True)
    helper.parent.mkdir(parents=True, exist_ok=True)
    if Path(__file__).resolve() != helper.resolve():
        shutil.copyfile(__file__, helper)
    entry.parent.mkdir(parents=True, exist_ok=True)
    executable = str(helper).replace("\\", "\\\\\\\\").replace('"', '\\\\"').replace("$", "\\\\$").replace("`", "\\\\`").replace("%", "%%")
    entry.write_text(
        '[Desktop Entry]\nType=Application\nName=Violet Clipboard\n'
        f'Exec=python3 "{executable}"\nTerminal=false\n',
        encoding="utf-8",
    )
    print("Violet Clipboard installed. Restart the instance and sign in to the Linux desktop.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--install", action="store_true", help="install for this desktop user")
    if parser.parse_args().install:
        install()
    else:
        run()
