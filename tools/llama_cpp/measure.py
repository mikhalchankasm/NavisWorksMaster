"""Audit a local stdio tools/list. No model inference, Navisworks connection or tool execution."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import threading

from navis_relay import HELPER, complete, encode, plan, select_tools, tool_name


def collect(exe, args, timeout=30):
    if not exe.is_file():
        raise FileNotFoundError(exe)
    proc = subprocess.Popen([str(exe), *args], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            cwd=exe.parent, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    expired = threading.Event()

    def stop_stalled_server():
        expired.set()
        if proc.poll() is None:
            proc.kill()

    timer = threading.Timer(timeout, stop_stalled_server)
    timer.start()

    def request(method, params, number=None):
        msg = {"jsonrpc": "2.0", "method": method, "params": params}
        if number is not None:
            msg["id"] = number
        proc.stdin.write(encode(msg) + b"\n")
        proc.stdin.flush()
        if number is not None:
            for line in proc.stdout:
                reply = json.loads(line)
                if reply.get("id") == number:
                    return reply["result"]
            raise RuntimeError("Unexpected end of MCP output")

    try:
        request("initialize", {"protocolVersion": "2024-11-05", "capabilities": {},
                               "clientInfo": {"name": "schema-cost", "version": "1"}}, 1)
        request("notifications/initialized", {})
        result = request("tools/list", {}, 2)
        if result.get("nextCursor"):
            raise ValueError("Cannot measure a partial catalog")
        return result["tools"]
    finally:
        timer.cancel()
        timer.join()
        proc.stdin.close()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()
        proc.stdout.close()
        if expired.is_set():
            raise TimeoutError("MCP catalog discovery timed out")


def measure(catalog, tokenizer=None):
    prefix = "navishelper_"
    tools = [{"type": "function", "function": {"name": prefix + item["name"],
              "description": item["description"], "parameters": item["inputSchema"]}} for item in catalog]
    body = {"tools": tools, "messages": []}
    hidden = plan(body, prefix)
    brief = select_tools(tools, hidden)
    if not hidden:
        raise ValueError("Profile did not activate discovery")

    def size(label, items):
        data = encode(items)
        tokens = len(tokenizer.encode(data.decode(), add_special_tokens=False).ids) if tokenizer else "-"
        print(f"{label:26} {len(items):3} tools   {len(data):7} bytes   {tokens} tokens")

    size("Full", tools)
    size("First request", brief)
    if len(tools) >= 148 and len(encode(brief)) * 5 >= len(encode(tools)):
        raise ValueError("Initial tool payload is not below 20% of full size")
    print(f"Tool bytes saved: {1 - len(encode(brief)) / len(encode(tools)):.1%}")
    direct = {tool_name(t) for t in brief}
    by_name = {tool_name(t): t for t in tools}
    for t in brief:
        if tool_name(t) != HELPER and t != by_name[tool_name(t)]:
            raise ValueError("Changed direct definition")
    for short, name in hidden.items():
        attempts = []

        def simulate(request):
            attempts.append(request)
            if len(attempts) == 1:
                call = {"name": HELPER, "arguments": json.dumps({"names": [short]})}
            else:
                if by_name[name] not in request["tools"]:
                    raise ValueError(f"Wrong definition for {name}")
                call = {"name": name, "arguments": "{}"}
            answer = {"choices": [{"message": {"tool_calls": [{"type": "function", "function": call}]}}]}
            return 200, "application/json", encode(answer)

        complete(body, prefix, simulate)
        if len(attempts) != 2:
            raise ValueError("Unexpected number of inference rounds")
        if short in ("measure_min_distance", "clash_run_batch"):
            size("After " + short, attempts[-1]["tools"])
    if len(direct) - 1 + len(hidden) != len(tools):
        raise ValueError("Coverage mismatch")
    print(f"Verified {len(tools)} original function definitions. "
          f"{len(direct)-1} immediate, {len(hidden)} on demand. Simulated calls only.")


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--server", type=Path, default=Path(os.environ.get("LOCALAPPDATA", ".")) /
                     "NavisHelper/McpServer/NavisHelper.McpServer.exe")
    cli.add_argument("--tokenizer", type=Path, help="Optional local tokenizer.json (requires tokenizers)")
    cli.add_argument("--read-only", action="store_true")
    cli.add_argument("--tools", help="Optional MCP profile, otherwise inherit the server's default")
    args = cli.parse_args()
    local = None
    if args.tokenizer:
        from tokenizers import Tokenizer
        local = Tokenizer.from_file(str(args.tokenizer))
    options = (["--tools=" + args.tools] if args.tools else []) + (["--read-only"] if args.read_only else [])
    measure(collect(args.server.absolute(), options), local)
