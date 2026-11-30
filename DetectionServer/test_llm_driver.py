"""Offline test of llm_driver's free-provider (OpenAI-compatible) path.

Run from DetectionServer:  python test_llm_driver.py
Starts a fake Chat Completions server on localhost, so no API key, internet or
Ollama install is needed.
"""
import json
import os
import sys
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer

os.environ["OLLAMA_BASE_URL"] = "http://127.0.0.1:18734/v1"
os.environ["DRIVE_LLM_PROVIDER"] = "ollama"
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import llm_driver as d  # noqa: E402

replies, seen = [], []


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        seen.append(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
        code, content = replies.pop(0)
        self.send_response(code)
        if code == 429:
            self.send_header("retry-after", "3")
        self.end_headers()
        body = {"model": "llama3.2:3b", "choices": [{"finish_reason": "stop", "message": {"content": content}}]}
        self.wfile.write(json.dumps(body if code == 200 else {"error": "x"}).encode())


server = HTTPServer(("127.0.0.1", 18734), Handler)
threading.Thread(target=server.serve_forever, daemon=True).start()

state = dict(speed_kph=5.123456, signed_speed_kph=5.0, obstacle_ranges_m=[30.0] * 5,
             rear_obstacle_m=10.0, waypoint_distance_m=40.0, waypoint_bearing_degrees=20.987)
failures = []


def check(name, code, content, expect_keys=None, expect_error=None, s=state):
    replies.append((code, content))
    try:
        result = d.request_llm_drive(s)
        outcome = result["keys"]
        ok = expect_keys is not None and outcome == expect_keys
    except Exception as error:
        outcome = f"{type(error).__name__}: {error}"
        ok = expect_error is not None and type(error).__name__ == expect_error
    print(f"{'PASS' if ok else 'FAIL'}  {name:26s} {outcome}")
    if not ok:
        failures.append(name)


check("fenced json", 200, '```json\n{"keys":["W","D"],"reason":"turn right"}\n```', ["D", "W"])
check("bare SPACE string", 200, '{"keys":"SPACE","reason":"stop"}', ["SPACE"])
check("lowercase + junk", 200, 'Sure! {"keys":["w",7,"a"],"reason":"left"}', ["A", "W"])
check("obstacle overrides W", 200, '{"keys":["W"],"reason":"go"}', ["SPACE"],
      s=dict(state, obstacle_ranges_m=[30, 30, 3.0, 30, 30]))
check("not json", 200, "I think you should brake", expect_error="RuntimeError")
check("404 model", 404, "", expect_error="DriveConfigError")
check("429 rate limit", 429, "", expect_error="RuntimeError")
calls_before = len(seen)
replies.append((200, '{"keys":["W"],"reason":"x"}'))
try:
    d.request_llm_drive(state)
    failures.append("cooldown")
    print("FAIL  cooldown skips the call")
except RuntimeError:
    print(f"{'PASS' if len(seen) == calls_before else 'FAIL'}  cooldown skips the call")
replies.clear()
server.shutdown()

d.FREE_PROVIDERS["ollama"]["base_url"] = "http://127.0.0.1:18799/v1"
d._rate_limited_until.clear()
try:
    d.request_llm_drive(state)
    failures.append("ollama down")
except d.DriveConfigError as error:
    print(f"PASS  ollama not running        {error}")

print("payload sent:", seen[0]["messages"][1]["content"][:80])
print("FAILURES:" if failures else "All checks passed.", ", ".join(failures))
sys.exit(1 if failures else 0)
