import copy
import http.client
import json
from pathlib import Path
import sys
import threading
import unittest
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import navis_relay as relay
from measure import collect

PREFIX = "navishelper_"
OTHER = {"type": "function", "function": {"name": "calculator", "parameters": {"type": "object"}}}


def fixture():
    extra = ["measure_min_distance", "clash_run_batch", "section_box", "create_viewpoint", "show_all"]
    tools = [{"type": "function", "function": {
        "name": PREFIX + name, "description": "original " + name, "strict": True,
        "parameters": {"type": "object", "properties": {"value": {"type": "integer", "default": -1}}}
    }} for name in sorted(relay.COMMON) + extra]
    return {"messages": [{"role": "user", "content": "synthetic"}], "tools": [OTHER, *tools], "model": "fixture"}


def tool_call(name, **kwargs):
    return {"type": "function", "id": "t1", "function": {"name": name, "arguments": json.dumps(kwargs)}}


def completion(*calls):
    return 200, "application/json", relay.encode({"choices": [{"message": {"role": "assistant", "tool_calls": calls}}]})


def sse(name, args):
    def event(part):
        return b"data: " + relay.encode({"choices": [{"delta": part}]}) + b"\r\n\r\n"
    chunks = [event({"role": "assistant"}), event({"reasoning_content": "draft"})]
    for values in ({"name": name[:3]}, {"name": name[3:], "arguments": args[:4]}, {"arguments": args[4:]}):
        chunks.append(event({"tool_calls": [{"index": 0, "function": values}]}))
    return 200, "text/event-stream; charset=utf-8", b"".join(chunks) + b"data: [DONE]\n\n"


class DiscoveryTests(unittest.TestCase):
    def run_turns(self, body, *answers):
        sent = []

        def send(request):
            sent.append(copy.deepcopy(request))
            return answers[len(sent) - 1]

        result = relay.complete(body, PREFIX, send)
        self.assertEqual(result, answers[-1])
        self.assertEqual(len(sent), len(answers))
        return sent

    def test_lookup_selection_and_preview_are_direct_with_other_providers_intact(self):
        req = fixture()
        old = copy.deepcopy(req)
        for name in ("find_items", "select_items", "selected_items_preview"):
            first, = self.run_turns(req, completion(tool_call(PREFIX + name)))
            self.assertIn(OTHER, first["tools"])
            self.assertIn(next(t for t in req["tools"] if relay.tool_name(t) == PREFIX + name), first["tools"])
            self.assertEqual(relay.tool_name(first["tools"][-1]), relay.HELPER)
        self.assertEqual(old, req)

    def test_load_multiple_and_keep_the_client_in_charge_of_execution(self):
        req = fixture()
        visible = ["clash_run_batch", "measure_min_distance"]
        request = tool_call(relay.HELPER, names=visible)
        real = tool_call(PREFIX + visible[0], apply=False)
        first, second = self.run_turns(req, completion(request, real), completion(real))
        for name in visible:
            original = next(t for t in req["tools"] if relay.tool_name(t) == PREFIX + name)
            self.assertNotIn(original, first["tools"])
            self.assertIn(original, second["tools"])
        self.assertEqual(second["messages"], req["messages"])
        self.assertEqual(self.run_turns(req, completion())[0], first)

    def test_guessed_name_requires_review_of_the_original_schema(self):
        guessed = tool_call(PREFIX + "section_box", operation="read")
        first, second = self.run_turns(fixture(), completion(guessed), completion(guessed))
        self.assertEqual(len(second["tools"]), len(first["tools"]) + 1)

    def test_prior_native_calls_load_again_only_if_still_allowed(self):
        req = fixture()
        req["messages"].append({"role": "assistant", "tool_calls": [tool_call(PREFIX + "show_all")]})
        first, = self.run_turns(req, completion())
        self.assertIn(PREFIX + "show_all", list(map(relay.tool_name, first["tools"])))
        req["tools"] = [t for t in req["tools"] if relay.tool_name(t) != PREFIX + "show_all"]
        filtered, = self.run_turns(req, completion())
        self.assertNotIn("show_all", json.dumps(filtered["tools"]))
        self.assertEqual(req["messages"], filtered["messages"])
        with self.assertRaises(ValueError):
            self.run_turns(req, completion(tool_call(relay.HELPER, names=["show_all"])))

    def test_stops_invalid_discovery_and_bounds_rounds(self):
        for names in ([], ["missing"], ["select_items"], "show_all", [None], ["section_box"] * 9):
            with self.subTest(names=names), self.assertRaises(ValueError):
                self.run_turns(fixture(), completion(tool_call(relay.HELPER, names=names)))
        with self.assertRaisesRegex(ValueError, "budget"):
            self.run_turns(fixture(), *(completion(tool_call(relay.HELPER, names=[name]))
                                        for name in ("section_box", "show_all", "create_viewpoint")))
        with self.assertRaisesRegex(ValueError, "Unadvertised"):
            self.run_turns(fixture(), completion(tool_call("not_allowed")))
        with self.assertRaisesRegex(ValueError, "Invalid schema request"):
            self.run_turns(fixture(), completion(tool_call(relay.HELPER, names=["show_all"], extra=True)))

    def test_provider_prefix_and_catalog_are_taken_from_this_request(self):
        req = fixture()
        for t in req["tools"][1:]:
            t["function"]["name"] = t["function"]["name"].replace(PREFIX, "mcp__navishelper__")
        self.assertFalse(relay.plan(req, PREFIX))
        hidden = relay.plan(req, "mcp__navishelper__")
        self.assertEqual("mcp__navishelper__section_box", hidden["section_box"])
        self.assertNotIn("calculator", hidden.values())

    def test_rejected_upstream_does_not_retry_or_emit_intermediate_calls(self):
        first = completion(tool_call(relay.HELPER, names=["section_box"]))
        self.run_turns(fixture(), first, (400, "application/json", b'{"error":"context full"}'))
        with self.assertRaises(ValueError):
            self.run_turns(fixture(), (200, "application/json", b'{"error":"cancelled"}'))

    def test_never_release_partial_calls_or_retry_stream_errors(self):
        req = {**fixture(), "stream": True}
        _, mime, native = sse(PREFIX + "select_items", '{"clear":true}')
        _, _, load = sse(relay.HELPER, '{"names":["section_box"]}')
        sentinel = b"data: [DONE]\n\n"
        for payload in (native.removesuffix(sentinel),
                        native.replace(sentinel, b'data: {"choices":[{"finish_reason":"length"}]}\n\n' + sentinel),
                        load.replace(sentinel, b'data: {"error":{"message":"failed"}}\n\n' + sentinel)):
            attempts = []
            with self.assertRaises(ValueError):
                relay.complete(req, PREFIX, lambda q: attempts.append(q) or (200, mime, payload))
            self.assertEqual(1, len(attempts))

    def test_measurement_timeout(self):
        with self.assertRaises(TimeoutError):
            collect(Path(sys.executable), ["-c", "import time; time.sleep(20)"], timeout=0.3)

    def test_pass_through(self):
        for change in ({"tool_choice": "none"}, {"tool_choice": {"type": "function"}},
                       {"tools": [OTHER]}, {"n": 2}, {"tools": [*fixture()["tools"], OTHER]},
                       {"tools": [*fixture()["tools"], tool_call(relay.HELPER)]}):
            req = {**fixture(), **change}
            self.assertEqual(self.run_turns(req, completion()), [req])
        self.run_turns(fixture(), (429, "application/json", b'{"error":"limit"}'))


@contextmanager
def running(server):
    with server:
        thread = threading.Thread(target=server.serve_forever, args=(0.03,), daemon=True)
        thread.start()
        try:
            yield server
        finally:
            server.shutdown()
            thread.join(timeout=3)


class HttpTests(unittest.TestCase):
    def test_split_stream_and_route_guards(self):
        sent = []
        final = sse(PREFIX + "section_box", '{"operation":"read"}')
        first = sse(relay.HELPER, '{"names":["section_box"]}')

        class FakeModel(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_POST(self):
                sent.append(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
                status, mime, data = first if len(sent) == 1 else final
                self.send_response(status)
                self.send_header("Content-Type", mime)
                self.end_headers()
                self.wfile.write(data)

        address = ("127.0.0.1", 0)
        with running(ThreadingHTTPServer(address, FakeModel)) as model:
            proxy = ThreadingHTTPServer(address, relay.Relay)
            proxy.upstream_port = model.server_port
            proxy.prefix = PREFIX
            with running(proxy):
                for path, headers, status in (("/v1/models", {}, 404),
                                              ("/v1/chat/completions", {"Origin": "https://example.org"}, 403),
                                              ("/v1/chat/completions", {"Host": "example.org"}, 403),
                                              ("/v1/chat/completions", {}, 200)):
                    conn = http.client.HTTPConnection(*proxy.server_address, timeout=5)
                    try:
                        body = relay.encode({**fixture(), "stream": True}) if status == 200 else b""
                        conn.request("POST", path, body, headers)
                        response = conn.getresponse()
                        data = response.read()
                        self.assertEqual(status, response.status)
                        if status == 200:
                            self.assertEqual(data, final[2])
                    finally:
                        conn.close()
        self.assertEqual(len(sent), 2)
        self.assertIn(PREFIX + "section_box", list(map(relay.tool_name, sent[1]["tools"])))


if __name__ == "__main__":
    unittest.main()
