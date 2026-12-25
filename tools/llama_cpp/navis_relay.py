"""Optional loopback schema discovery for OpenAI-compatible llama.cpp clients."""
import argparse
import http.client
import json
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HELPER = "load_navis_schemas"
COMMON = frozenset("""
    list_navisworks_hosts mcp_health_check active_model_context find_items
    select_items selected_items_preview match_handle_items cancel_current_operation
""".split())
MAX_ROUNDS = 2
MAX_BATCH = 8
MAX_BYTES = 16 * 1024 * 1024


def encode(obj):
    return json.dumps(obj, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode()


def tool_name(tool):
    if isinstance(tool, dict) and tool.get("type") == "function":
        function = tool.get("function")
        if isinstance(function, dict) and isinstance(function.get("name"), str):
            return function["name"]
    return ""


def discovery(hidden):
    return {"type": "function", "function": {
        "name": HELPER,
        "description": (
            "Need another NavisHelper operation? Request exact schemas by short name first. "
            "List all needed names together. This only loads tools. It never executes them."
        ),
        "parameters": {
            "type": "object",
            "properties": {"names": {"type": "array", "items": {"type": "string", "enum": sorted(hidden)},
                                     "minItems": 1, "maxItems": MAX_BATCH}},
            "required": ["names"],
            "additionalProperties": False,
        },
    }}


def plan(body, prefix):
    """Operate only on the actual request's provider and authorization scope."""
    tools = body.get("tools")
    if (not isinstance(tools, list) or body.get("n", 1) != 1 or
            body.get("tool_choice", "auto") not in ("auto", "required") or
            "functions" in body or "function_call" in body):
        return {}
    names = [tool_name(t) for t in tools]
    if not all(names) or len(set(names)) != len(names) or HELPER in names:
        return {}
    available = {name[len(prefix):]: name for name in names if name.startswith(prefix)}
    if not {"list_navisworks_hosts", "active_model_context", "find_items"} <= available.keys():
        return {}
    active = set(COMMON)
    # Reuse tools from recent genuine assistant calls, never from arbitrary message text.
    recent = []
    for message in reversed(body.get("messages") or []):
        if not isinstance(message, dict) or message.get("role") != "assistant":
            continue
        for call in message.get("tool_calls") or []:
            name = tool_name(call)
            if name.startswith(prefix) and name[len(prefix):] in available:
                recent.append(name[len(prefix):])
        if len(recent) >= MAX_BATCH:
            break
    active.update(recent[:MAX_BATCH])
    hidden = {short: full for short, full in available.items() if short not in active}
    return hidden if len(hidden) >= 4 else {}


def select_tools(tools, hidden):
    if not hidden:
        return tools
    withheld = set(hidden.values())
    return [t for t in tools if tool_name(t) not in withheld] + [discovery(hidden)]


def requested_calls(payload, streaming):
    """Reassemble only tool-call names and arguments. Never rewrite the returned completion."""
    if streaming:
        events = [line[5:].strip() for line in payload.splitlines() if line.startswith(b"data:")]
        if not events or events.pop() != b"[DONE]":
            raise ValueError("Incomplete stream")
        chunks = (json.loads(event) for event in events)
    else:
        chunks = [json.loads(payload)]
    calls = {}
    saw_choice = False
    interrupted = False
    for chunk in chunks:
        if "error" in chunk or not isinstance(chunk.get("choices"), list):
            raise ValueError("Model returned an error or an invalid completion")
        for choice in chunk["choices"]:
            saw_choice = True
            if choice.get("finish_reason") not in (None, "stop", "tool_calls"):
                interrupted = True
            msg = choice.get("delta" if streaming else "message") or {}
            if msg.get("function_call"):
                raise ValueError("Legacy function_call on an optimized request")
            for pos, call in enumerate(msg.get("tool_calls") or []):
                index = call.get("index", pos)
                parts = calls.setdefault(index, [[], []])
                function = call.get("function") or {}
                parts[0].append(function.get("name") or "")
                parts[1].append(function.get("arguments") or "")
    if not saw_choice or (calls and interrupted):
        raise ValueError("Missing completion or interrupted tool call")
    return [("".join(names), "".join(args)) for names, args in calls.values()]


def expand(calls, hidden, allowed):
    """Resolve metadata only. Discard mixed speculative calls and re-plan as a unit."""
    requested = set()
    for name, args in calls:
        if name == HELPER:
            obj = json.loads(args)
            names = obj.get("names") if isinstance(obj, dict) else None
            if (not isinstance(names, list) or set(obj) != {"names"} or
                    not 1 <= len(names) <= MAX_BATCH or not all(isinstance(x, str) for x in names)):
                raise ValueError("Invalid schema request")
            for item in names:
                if item in hidden:
                    requested.add(hidden[item])
                elif item in hidden.values():
                    requested.add(item)
                else:
                    raise ValueError("Unknown or already loaded schema")
        elif name not in allowed:
            raise ValueError("Unadvertised tool")
        elif name in hidden.values():
            # A model can guess a name in the index. Let it see the real contract first.
            requested.add(name)
    if len(requested) > MAX_BATCH:
        raise ValueError("Too many schemas requested")
    return requested


def complete(body, prefix, send, stats=False):
    """Finish discovery within one HTTP request, without replaying any MCP operations."""
    hidden = plan(body, prefix)
    if not hidden:
        if stats:
            print("discovery inactive", file=sys.stderr, flush=True)
        return send(body)
    allowed = {tool_name(t) for t in body["tools"]}
    full_size = len(encode(body["tools"])) if stats else 0
    for turn in range(MAX_ROUNDS + 1):
        tools = select_tools(body["tools"], hidden)
        if stats:
            print(f"round={turn + 1} tools={len(tools)}/{len(allowed)} "
                  f"bytes={len(encode(tools))}/{full_size}", file=sys.stderr, flush=True)
        status, mime, payload = send({**body, "tools": tools})
        if status != 200:
            return status, mime, payload
        streaming = mime.split(";")[0].strip().lower() == "text/event-stream"
        if bool(body.get("stream")) != streaming:
            raise ValueError("Unexpected completion format")
        calls = requested_calls(payload, streaming)
        requested = expand(calls, hidden, allowed)
        if not requested:
            return status, mime, payload
        if turn == MAX_ROUNDS:
            raise ValueError("Discovery budget exceeded")
        hidden = {k: v for k, v in hidden.items() if v not in requested}
    raise AssertionError("Unreachable")


class Relay(BaseHTTPRequestHandler):
    # Deliberately no request logging, remote upstream, redirects or browser CORS.
    def log_message(self, *args):
        pass

    timeout = 60

    def reply(self, status, mime, data):
        self.send_response(status)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(data)

    def error(self, status, message):
        self.reply(status, "application/json", encode({"error": {"message": message, "type": "relay_error"}}))

    def upstream(self, body):
        conn = http.client.HTTPConnection("127.0.0.1", self.server.upstream_port, timeout=600)
        headers = {"Content-Type": "application/json", "Accept-Encoding": "identity"}
        if self.headers.get("Authorization"):
            headers["Authorization"] = self.headers["Authorization"]
        try:
            conn.request(self.command, self.path, None if body is None else encode(body), headers)
            response = conn.getresponse()
            payload = response.read(MAX_BYTES + 1)
            if len(payload) > MAX_BYTES:
                raise ValueError("Response too large")
            return response.status, response.getheader("Content-Type", "application/json"), payload
        finally:
            conn.close()

    def handle_local(self):
        hosts = {f"{host}:{self.server.server_port}" for host in ("127.0.0.1", "localhost")}
        if self.headers.get("Host") not in hosts or "Origin" in self.headers:
            return self.error(403, "Local server clients only")
        if self.command == "GET" and self.path == "/v1/models":
            return self.reply(*self.upstream(None))
        if self.command != "POST" or self.path != "/v1/chat/completions":
            return self.error(404, "Unsupported endpoint")
        size = self.headers.get("Content-Length", "")
        if not size.isdecimal() or len(size) > 9 or "Transfer-Encoding" in self.headers:
            return self.error(411, "Content-Length required")
        if not 0 < int(size) <= MAX_BYTES:
            return self.error(413, "Invalid request size")
        try:
            body = json.loads(self.rfile.read(int(size)))
            if not isinstance(body, dict) or not isinstance(body.get("messages"), list):
                raise ValueError("Invalid chat request")
        except (ValueError, RecursionError):
            return self.error(400, "Invalid chat request")
        self.reply(*complete(body, self.server.prefix, self.upstream, getattr(self.server, "stats", False)))

    def do_POST(self):
        try:
            self.handle_local()
        except (OSError, http.client.HTTPException, ValueError, TypeError, AttributeError, RecursionError):
            self.error(502, "Local inference or schema discovery failed. Check llama.cpp or use its original URL.")

    do_GET = do_POST


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=18081)
    parser.add_argument("--upstream-port", type=int, default=8080)
    parser.add_argument("--prefix", default="navishelper_", help="Exact NavisHelper function prefix in the client")
    parser.add_argument("--stats", action="store_true", help="Report round, tool and byte counts only")
    args = parser.parse_args()
    if args.port == args.upstream_port or not all(1 <= p <= 65535 for p in (args.port, args.upstream_port)):
        parser.error("Use two different local ports in 1..65535")
    with ThreadingHTTPServer(("127.0.0.1", args.port), Relay) as server:
        server.upstream_port = args.upstream_port
        server.prefix = args.prefix
        server.stats = args.stats
        print(f"NavisHelper relay http://127.0.0.1:{args.port}/v1 -> 127.0.0.1:{args.upstream_port}", file=sys.stderr)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()
