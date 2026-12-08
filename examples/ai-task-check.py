"""Exercise the complete AI MCP workflow against a separate Violet workspace."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import time
import uuid


class Client:
    def __init__(self, exe, env, mode="ai-mcp"):
        self.process = subprocess.Popen(
            [str(exe), mode], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            text=True, encoding="utf-8", env=env,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        self.next_id = 0
        self.rpc("initialize", {
            "protocolVersion": "2025-06-18", "capabilities": {},
            "clientInfo": {"name": "violet-ai-check", "version": "1"},
        })
        self.process.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
        self.process.stdin.flush()

    def rpc(self, method, params=None):
        self.next_id += 1
        self.process.stdin.write(json.dumps({
            "jsonrpc": "2.0", "id": self.next_id, "method": method, "params": params or {},
        }) + "\n")
        self.process.stdin.flush()
        raw = self.process.stdout.readline()
        assert raw, "MCP connection closed"
        reply = json.loads(raw)
        assert reply["id"] == self.next_id, reply
        return reply

    def call(self, tool, **args):
        reply = self.rpc("tools/call", {"name": tool, "arguments": args})
        result = reply.get("result")
        assert result and not result.get("isError"), reply
        return result["structuredContent"]

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.process.stdin.close()
        self.process.wait(timeout=10)
        self.process.stdout.close()


def until(client, task_id, predicate, observe=lambda: None):
    deadline = time.monotonic() + 175
    previous = None
    while time.monotonic() < deadline:
        task = client.call("ai_task_status", task_id=task_id)
        if task["phase"] != previous:
            print(task["title"], task["phase"], task["error"] or "", flush=True)
            previous = task["phase"]
        if predicate(task):
            return task
        assert not task["terminal"], task
        observe()
        time.sleep(0.8)
    raise AssertionError("AI task timed out")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", type=Path, default=Path("target/release/violet.exe"))
    parser.add_argument("--home", type=Path, required=True, help="separate test workspace")
    parser.add_argument("--qemu", type=Path, help="absolute path to the test QEMU executable")
    args = parser.parse_args()
    exe = args.exe.resolve(strict=True)
    home = args.home.resolve(strict=True)
    env = dict(os.environ, VIOLET_HOME=str(home), VIOLET_AI_NETWORK="0", VIOLET_AI_DOWNLOAD="0")
    if args.qemu:
        env["VIOLET_QEMU"] = str(args.qemu.resolve(strict=True))
    with Client(exe, env, "mcp") as desktop:
        initial = desktop.call("inventory")["instances"]
        with Client(exe, env) as ai:
            advertised = {t["name"] for t in ai.rpc("tools/list")["result"]["tools"]}
            assert advertised == {
                "ai_capabilities", "ai_task_submit", "ai_task_list",
                "ai_task_status", "ai_task_cancel", "ai_task_artifact",
            }, advertised
            assert "error" in ai.rpc("tools/call", {"name": "instance_remove", "arguments": {}})
            assert ai.call("ai_capabilities")["ready"], "missing test QEMU, WHP, or cached Alpine ISO"
            task_id = uuid.uuid4().hex
            params = dict(
                request_id=task_id, title="Alpine MCP lifecycle",
                input_base64=base64.b64encode(b"abc").decode(),
                setup="export VIOLET_CHECK=ready\nprintf '%s' setup-ok > check.txt",
                command=(
                    'test "$VIOLET_CHECK" = ready && test "$(cat check.txt)" = setup-ok && '
                    'test "$(cat "$VIOLET_INPUT")" = abc && '
                    'printf "%s\\n" "VIOLET_AI_OK $(uname -m)" && sleep 3 && '
                    'cat "$VIOLET_INPUT" > "$VIOLET_OUTPUT"'
                ),
                artifact_name="probe.txt",
            )
            assert ai.call("ai_task_submit", **params)["id"] == task_id
            assert ai.call("ai_task_submit", **params)["id"] == task_id
        with Client(exe, env) as ai:
            def check_library():
                assert desktop.call("inventory")["instances"] == initial

            task = until(ai, task_id, lambda t: t["terminal"], check_library)
            assert task["phase"] == "succeeded" and task["exit_code"] == 0, task
            assert "VIOLET_AI_OK x86_64" in task["log_tail"], task
            chunk = ai.call("ai_task_artifact", task_id=task_id, limit=2)
            last = ai.call("ai_task_artifact", task_id=task_id, offset=chunk["next_offset"])
            data = base64.b64decode(chunk["base64"]) + base64.b64decode(last["base64"])
            assert data == b"abc" and hashlib.sha256(data).hexdigest() == last["sha256"], last
            assert Path(task["artifact"]["path"]).name == "probe.txt"
            assert not (home / "ai-tasks" / task_id / "vm").exists()
            cancel_id = uuid.uuid4().hex
            ai.call("ai_task_submit", request_id=cancel_id, title="Alpine MCP cancellation",
                    command='printf "VIOLET_CANCEL_ME\\n"; sleep 90')
            until(ai, cancel_id, lambda t: "VIOLET_CANCEL_ME" in t.get("log_tail", ""), check_library)
            ai.call("ai_task_cancel", task_id=cancel_id)
            cancelled = until(ai, cancel_id, lambda t: t["terminal"], check_library)
            assert cancelled["phase"] == "cancelled", cancelled
            assert not (home / "ai-tasks" / cancel_id / "vm").exists()
        check_library()
    print("AI MCP lifecycle, reconnect, artifact hash, isolation and cancellation passed.", flush=True)


if __name__ == "__main__":
    main()
