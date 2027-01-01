"""Offline test of the screen agent and its keyboard driver.

Run from DetectionServer:  python test_screen_agent.py
No keys are sent and no window is captured: the Win32 calls are replaced by fakes, and a fake
OpenAI-compatible server stands in for the model, so no API key, Unity or internet is needed.
"""
import json
import os
import shutil
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer

os.environ["OLLAMA_BASE_URL"] = "http://127.0.0.1:18735/v1"
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from PIL import Image  # noqa: E402

import keyboard_driver as kd  # noqa: E402
import screen_agent as sa  # noqa: E402

failures = []


def check(name, ok, detail=""):
    print(f"{'PASS' if ok else 'FAIL'}  {name:40s} {detail}")
    if not ok:
        failures.append(name)


# ---- keyboard driver -------------------------------------------------------------------------
events = []
focus = {"on": True}
driver = kd.KeyboardDriver(min_hold_ms=50, max_hold_ms=200, send=lambda k, down: events.append((k, down)),
                           has_focus=lambda: focus["on"], poll_s=0.005)

check("validate W+A", kd.validate_keys(["w", "a"]) == (["W", "A"], None))
check("reject W+S", kd.validate_keys(["W", "S"])[1] is not None)
check("reject unknown key", kd.validate_keys(["Q"])[1] is not None)
check("bare string wrapped", kd.validate_keys("space") == (["SPACE"], None))

result = driver.hold(["W", "A"], 120)
check("hold presses, then releases in reverse", events == [("W", True), ("A", True), ("A", False), ("W", False)], str(events))
check("hold lasts ~120 ms", 110 <= result["held_ms"] < 250, f"{result['held_ms']} ms")

events.clear()
result = driver.hold(["D"], 5000)
check("duration clamped to max", result["clamped_ms"] == 200 and result["held_ms"] < 300, f"{result['held_ms']} ms")

events.clear()
result = driver.hold(["W", "S"], 100)
check("invalid action sends nothing", events == [] and not result["executed"], result["aborted"])

focus["on"] = False
result = driver.hold(["W"], 100)
check("no focus: nothing sent", events == [] and result["aborted"] == "window not focused")

focus["on"] = True
timer = threading.Timer(0.05, lambda: focus.update(on=False))
timer.start()
result = driver.hold(["W"], 200)
check("focus lost mid-hold releases key", result["aborted"] == "focus lost during hold" and events[-1] == ("W", False)
      and result["held_ms"] < 150, f"{result['held_ms']} ms")
focus["on"] = True

events.clear()
calls = {"n": 0}


def flaky(key, down):
    calls["n"] += 1
    events.append((key, down))
    if key == "A" and down:
        raise OSError("simulated SendInput failure")


bad = kd.KeyboardDriver(min_hold_ms=50, max_hold_ms=200, send=flaky, has_focus=lambda: True)
result = bad.hold(["W", "A"], 100)
check("send failure still releases W", ("W", False) in events and result["aborted"].startswith("send failed"),
      result["aborted"])

# ---- full loop against a fake model ----------------------------------------------------------
replies, seen = [], []


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        seen.append(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
        content = replies.pop(0) if replies else act([(["SPACE"], 300)], "stop")
        self.send_response(200)
        self.end_headers()
        body = {"model": "llava:7b", "choices": [{"finish_reason": "stop", "message": {"content": content}}]}
        self.wfile.write(json.dumps(body).encode())


def act(segments, maneuver="follow_lane", plan="drive on"):
    return json.dumps({"observation": "road ahead", "plan": plan, "maneuver": maneuver, "reason": "test",
                       "segments": [{"keys": k, "duration_ms": d} for k, d in segments]})


server = HTTPServer(("127.0.0.1", 18735), Handler)
threading.Thread(target=server.serve_forever, daemon=True).start()

sent_keys = []
kd.make_dpi_aware = lambda: None
kd.find_window = lambda title: (4242, "Fake Unity")
kd.ScreenCapture.bbox = lambda self: (0, 0, 1280, 720)
kd.ScreenCapture.grab = lambda self: Image.new("RGB", (1280, 720), (90, 90, 90))
kd.window_has_focus = lambda hwnd: True
kd.send_scan_code = lambda key, down: sent_keys.append((key, down))

replies += [
    act([(["W"], 400)], "accelerate", plan="approach the parked car"),
    act([(["W", "S"], 200)]),
    'I would brake here',
    act([(["w", "d"], 250), (["W"], 5000), (["W", "A"], 200), (["W"], 100)], "overtake_pull_out", plan="overtaking"),
]
log_dir = tempfile.mkdtemp()
code = sa.run(sa.parse_args(["--provider", "ollama", "--model", "llava:7b", "--max-steps", "4", "--log-dir", log_dir,
                             "--run-id", "t", "--min-hold-ms", "50", "--max-hold-ms", "300", "--brake-ms", "60",
                             "--image-width", "640"]))
lines = [json.loads(line) for line in open(os.path.join(log_dir, "t", "steps.jsonl"), encoding="utf-8")]
steps = [line for line in lines if line["event"] == "step"]
check("loop ran 4 steps", code == 0 and len(steps) == 4, str(len(steps)))
check("step 1 executes W", steps[0]["valid"] and steps[0]["execution"][0]["keys"] == ["W"])
check("step 2 conflicting keys -> brake", not steps[1]["valid"] and steps[1]["execution"][0]["keys"] == ["SPACE"],
      steps[1].get("problem"))
check("step 3 bad JSON -> brake", not steps[2]["valid"] and steps[2]["execution"][0]["keys"] == ["SPACE"],
      steps[2].get("problem", "")[:50])
segs = steps[3]["action"]["segments"]
check("step 4 overtake segments run in order", [s["keys"] for s in segs] == [["W", "D"], ["W"], ["W", "A"]]
      and [r["keys"] for r in steps[3]["execution"]] == [["W", "D"], ["W"], ["W", "A"]], str(segs))
check("segment clamped, 4th dropped (3 max)", [s["duration_ms"] for s in segs] == [250, 300, 200])
check("every key released", all(sent_keys.count((k, True)) <= sent_keys.count((k, False)) for k in kd.ALLOWED_KEYS))
check("latencies logged", all("decision_latency_s" in s and "end_to_end_s" in s for s in steps))
user = seen[0]["messages"][1]["content"]
check("image sent, downscaled", isinstance(user, list) and user[1]["type"] == "image_url" and steps[0]["image_size"] == [640, 360])
check("later frames stacked with previous", steps[1]["image_size"] == [640, 724], str(steps[1]["image_size"]))
check("previous plan in context", '"your_previous_plan":"approach the parked car"' in seen[1]["messages"][1]["content"][0]["text"])
check("plan survives a failed step", '"your_previous_plan":"approach the parked car"' in seen[3]["messages"][1]["content"][0]["text"])
check("schema is the screen task", seen[0]["response_format"]["json_schema"]["name"] == "screen_drive_action")
check("text-only model refused", sa.supports_images("groq", "openai/gpt-oss-20b") is False)

captures = {"n": 0}
real_grab = kd.ScreenCapture.grab
kd.ScreenCapture.grab = lambda self: (captures.update(n=captures["n"] + 1), real_grab(self))[1]
kd.window_has_focus = lambda hwnd: False
requests_before = len(seen)
code = sa.run(sa.parse_args(["--provider", "ollama", "--model", "llava:7b", "--max-steps", "3", "--log-dir", log_dir,
                             "--run-id", "nofocus", "--max-pause", "1"]))
check("unfocused: no capture, no model call", captures["n"] == 0 and len(seen) == requests_before,
      f"{captures['n']} captures, {len(seen) - requests_before} requests")

server.shutdown()
shutil.rmtree(log_dir, ignore_errors=True)
print("FAILURES:" if failures else "All checks passed.", ", ".join(failures))
sys.exit(1 if failures else 0)
