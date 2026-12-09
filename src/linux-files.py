#!/usr/bin/env python3
"""Violet's per-session file exchange, confined to the user's Violet/Shared folder."""

import base64
import hashlib
import os
from pathlib import Path
import re
import stat
import time
import uuid

PORT = Path("/dev/virtio-ports/org.violet.files")
ROOT = b"/Violet/Shared/"
LIMIT = 512 * 1024 * 1024
BLOCK = 256 * 1024


def parts(raw):
    value = raw.decode()
    items = value.split("/")
    if len(raw) > 768 or len(items) > 16 or any(
        not name or name.startswith(".") or name.strip() != name or len(name.encode()) > 200
        or any(ord(char) < 32 or ord(char) == 127 or char in ':\\<>|?*"' for char in name)
        for name in items
    ):
        raise ValueError("invalid path")
    return items


def directory(base, names, create=False):
    fd = os.dup(base)
    try:
        for name in names:
            if create:
                try:
                    os.mkdir(name, mode=0o700, dir_fd=fd)
                except FileExistsError:
                    pass
            next_fd = os.open(name, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
            os.close(fd)
            fd = next_fd
        return fd
    except BaseException:
        os.close(fd)
        raise


def send(out, data):
    pending = memoryview(data)
    while pending:
        size = out.write(pending)
        if not size:
            raise BrokenPipeError("file channel disconnected")
        pending = pending[size:]


def index(root):
    listings = bytearray()
    examined = 0
    for parent, dirs, files, fd in os.fwalk(".", follow_symlinks=False, dir_fd=root):
        examined += 1
        if examined > 4096:
            return listings
        dirs[:] = [d for d in dirs if not d.startswith(".")] if parent.count("/") < 15 else []
        for leaf in files:
            examined += 1
            if examined > 4096:
                return listings
            rel = os.path.join(parent, leaf)[2:].encode("utf-8", errors="surrogateescape")
            try:
                parts(rel)
                info = os.stat(leaf, dir_fd=fd, follow_symlinks=False)
            except (OSError, ValueError):
                continue
            if stat.S_ISREG(info.st_mode) and info.st_size <= LIMIT:
                if len(listings) + len(rel) + 1 > 262144:
                    return listings
                listings.extend(rel + b"\0")
    return listings


def upload(root, incoming, out, ticket, size, digest, names):
    temp = ".violet-" + uuid.uuid4().hex
    fd = os.open(temp, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=root)
    try:
        checksum = hashlib.sha256()
        with os.fdopen(fd, "wb") as dest:
            send(out, b"send-" + ticket + b"\n")
            remaining = size
            while remaining:
                data = incoming.read(min(remaining, BLOCK))
                if not data:
                    raise EOFError("incomplete file")
                dest.write(data)
                checksum.update(data)
                remaining -= len(data)
            dest.flush()
            os.fsync(dest.fileno())
        if checksum.hexdigest().encode() != digest:
            raise ValueError("checksum mismatch")
        parent = directory(root, names[:-1], create=True)
        try:
            os.link(temp, names[-1], src_dir_fd=root, dst_dir_fd=parent, follow_symlinks=False)
            os.fsync(parent)
        finally:
            os.close(parent)
    finally:
        os.unlink(temp, dir_fd=root)


def download(root, out, ticket, names):
    parent = directory(root, names[:-1])
    try:
        fd = os.open(names[-1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
    finally:
        os.close(parent)
    with os.fdopen(fd, "rb") as source:
        info = os.fstat(source.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_size > LIMIT:
            raise ValueError("invalid file")
        remaining = info.st_size
        checksum = hashlib.sha256()
        while remaining:
            chunk = source.read(min(remaining, BLOCK))
            if not chunk:
                raise EOFError("incomplete file")
            checksum.update(chunk)
            remaining -= len(chunk)
        source.seek(0)
        send(out, b"data-" + ticket + b":%d:" % info.st_size + checksum.hexdigest().encode() + b"\n")
        remaining = info.st_size
        while remaining:
            chunk = source.read(min(remaining, BLOCK))
            if not chunk:
                raise EOFError("file changed")
            send(out, chunk)
            remaining -= len(chunk)


def session(root, incoming, out, available=lambda: True):
    while line := incoming.readline(4096):
        if not line.endswith(b"\n") or not available():
            return
        fields = line.split()
        if len(fields) < 2 or not re.fullmatch(rb"[0-9a-f]{32}", fields[0]):
            continue
        ticket, op = fields[:2]
        if op == b"hello":
            send(out, b"ready-" + ticket + b"\n")
            continue
        send(out, b"begin-" + ticket + b"\n")
        status = b"0"
        try:
            if op == b"index" and len(fields) == 2:
                send(out, base64.b64encode(index(root)) + b"\n")
            elif op in (b"file", b"share") and len(fields) == 5:
                size = int(fields[2])
                if not 0 < size <= LIMIT or not re.fullmatch(rb"[0-9a-f]{64}", fields[3]):
                    raise ValueError("invalid file header")
                names = parts(base64.b64decode(fields[4], validate=True))
                upload(root, incoming, out, ticket, size, fields[3], names)
            elif op == b"pull" and len(fields) == 3:
                path = base64.b64decode(fields[2], validate=True)
                if not path.startswith(ROOT):
                    raise ValueError("invalid transfer path")
                download(root, out, ticket, parts(path[len(ROOT):]))
            else:
                raise ValueError("unsupported operation")
        except EOFError:
            return
        except (OSError, ValueError):
            send(out, b"file unavailable, changed or already present\n")
            status = b"1"
        send(out, b"\nend-" + ticket + b":" + status + b"\n")


def main():
    import fcntl

    if os.geteuid() == 0 or not PORT.exists():
        return
    with open(Path(os.environ["XDG_RUNTIME_DIR"]) / "violet-files.lock", "a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            return
        home = os.open(Path.home(), os.O_RDONLY | os.O_DIRECTORY)
        try:
            root = directory(home, ["Violet", "Shared"], create=True)
        finally:
            os.close(home)
        try:
            while PORT.exists():
                try:
                    with PORT.open("r+b", buffering=0) as out, open(out.fileno(), "rb", closefd=False) as incoming:
                        session(root, incoming, out, lambda: os.access(PORT, os.R_OK | os.W_OK))
                except PermissionError:
                    time.sleep(1)
                except OSError:
                    time.sleep(0.15)
                else:
                    time.sleep(0.15)
        finally:
            os.close(root)


if __name__ == "__main__":
    main()
