"""Offline test of llm_planner: validation and provider fallback, against fake servers.

Run from DetectionServer:  python test_llm_planner.py   (no API keys or internet needed)
"""
import json
import os
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer

os.environ["PLAN_LOG"] = os.path.join(tempfile.mkdtemp(), "plan_log.jsonl")
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import llm_driver as llm  # noqa: E402
import llm_planner as planner  # noqa: E402

failures = []


def check(name, ok, detail=""):
    print(f"{'PASS' if ok else 'FAIL'}  {name:42s} {detail}")
    if not ok:
        failures.append(name)


def fake(port, replies):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            self.rfile.read(int(self.headers["Content-Length"]))
            code, content = replies.pop(0)
            self.send_response(code)
            if code == 429:
                self.send_header("retry-after", "2")
            self.end_headers()
            body = {"model": f"fake-{port}", "choices": [{"finish_reason": "stop", "message": {"content": content}}]}
            self.wfile.write(json.dumps(body if code == 200 else {"error": "x"}).encode())

    server = HTTPServer(("127.0.0.1", port), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server


first, second = [], []
servers = [fake(18741, first), fake(18742, second)]
providers = [
    ("gemini", dict(llm.FREE_PROVIDERS["ollama"], label="FakeGemini", base_url="http://127.0.0.1:18741/v1", model="g")),
    ("groq", dict(llm.FREE_PROVIDERS["ollama"], label="FakeGroq", base_url="http://127.0.0.1:18742/v1", model="q")),
]
scene = {"cruise_kph": 22, "leader_kind": "Car", "leader_stationary_s": 8, "leader_hazard_lights": True}

first.append((200, '{"maneuver":"overtake","target_speed_kph":15,"reason":"broken-down car"}'))
reply = planner.request_plan(scene, providers=providers)
check("first provider answers", reply["maneuver"] == "overtake" and reply["provider"] == "gemini")

first.append((200, '{"maneuver":"wait","target_speed_kph":12,"reason":"pedestrian"}'))
check("wait forces speed 0", planner.request_plan(scene, providers=providers)["target_speed_kph"] == 0.0)

first.append((200, '{"maneuver":"follow","target_speed_kph":90,"reason":"clear"}'))
check("speed clamped to cruise", planner.request_plan(scene, providers=providers)["target_speed_kph"] == 22.0)

llm._rate_limited_until.clear()
first.append((429, ""))
second.append((200, '{"maneuver":"creep","target_speed_kph":5,"reason":"crowd"}'))
reply = planner.request_plan(scene, providers=providers)
check("rate-limited first -> second provider", reply["provider"] == "groq" and reply["maneuver"] == "creep")

llm._rate_limited_until.clear()
first.append((200, '{"maneuver":"teleport","target_speed_kph":5,"reason":"x"}'))
second.append((200, 'not json'))
try:
    planner.request_plan(scene, providers=providers)
    check("all providers bad -> error", False)
except RuntimeError as error:
    check("all providers bad -> error", "teleport" in str(error), str(error)[:60])

log = [json.loads(line) for line in open(os.environ["PLAN_LOG"], encoding="utf-8")]
check("every request logged", len(log) == 5 and log[-1]["reply"] is None)

for server in servers:
    server.shutdown()
print("FAILURES:" if failures else "All checks passed.", ", ".join(failures))
sys.exit(1 if failures else 0)
