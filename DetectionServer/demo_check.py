"""Pre-demo check: is everything the Unity sim needs up and answering?

Run (server already started, e.g. by start_demo.bat):
    venv-gpu\\Scripts\\python demo_check.py
Checks: the server is up and on the GPU, YOLO detects objects in a test frame, and the LLM
planner (Gemini, Groq fallback) returns a decision. Uses one planner call of free-tier quota.
"""
import json
import os
import sys
import time
import urllib.request

BASE = os.getenv("DEMO_SERVER", "http://127.0.0.1:8000")
HERE = os.path.dirname(os.path.abspath(__file__))
failures = []


def report(name, ok, detail=""):
    print(f"  [{'OK' if ok else 'FAIL'}] {name:28s} {detail}")
    if not ok:
        failures.append(name)


def get(path, timeout=10):
    with urllib.request.urlopen(BASE + path, timeout=timeout) as response:
        return json.load(response)


def post_json(path, body, timeout=60):
    request = urllib.request.Request(BASE + path, data=json.dumps(body).encode(),
                                     headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return json.load(response)


def post_image(path, image_path, timeout=60):
    boundary = "----demo_check"
    with open(image_path, "rb") as f:
        image = f.read()
    body = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"frame.jpg\"\r\n"
            f"Content-Type: image/jpeg\r\n\r\n").encode() + image + f"\r\n--{boundary}--\r\n".encode()
    request = urllib.request.Request(BASE + path, data=body,
                                     headers={"Content-Type": f"multipart/form-data; boundary={boundary}"})
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return json.load(response)


def main():
    print(f"Demo check against {BASE}")
    # 1. Server up (wait up to 2 minutes: loading YOLO onto the GPU takes a while).
    info = None
    for _ in range(60):
        try:
            info = get("/")
            break
        except Exception:
            time.sleep(2)
    report("server running", info is not None, json.dumps(info) if info else "no answer on " + BASE)
    if info is None:
        return 1
    device = str(info.get("device", ""))
    report("detector on the GPU", "cpu" not in device.lower(), device)

    # 2. Object detection on a sim frame.
    frame = os.path.join(HERE, "test_images", "captured_frame.jpg")
    try:
        started = time.time()
        result = post_image("/detect", frame)
        detections = result.get("detections", [])
        classes = sorted({d.get("class") for d in detections})
        report("YOLO /detect", True, f"{len(detections)} objects {classes} in {1000 * (time.time() - started):.0f} ms")
    except Exception as error:
        report("YOLO /detect", False, str(error))

    # 3. LLM tactical planner (one call).
    scene = {"cruise_kph": 22, "leader_kind": "Car", "leader_gap_m": 8, "leader_stationary_s": 8,
             "leader_hazard_lights": True, "pass_option": "right lane is free"}
    try:
        started = time.time()
        decision = post_json("/plan", scene)
        report("LLM planner /plan", "maneuver" in decision,
               f"{decision.get('maneuver')} @ {decision.get('target_speed_kph')} km/h via "
               f"{decision.get('provider', '?')} in {1000 * (time.time() - started):.0f} ms")
    except Exception as error:
        report("LLM planner /plan", False, str(error)[:200])

    # 4. Trained RL policy available to Unity.
    model = os.path.join(HERE, "..", "Assets", "ML-Agents", "Models", "CarDriving.onnx")
    report("RL policy in Unity project", os.path.exists(model),
           f"{os.path.getsize(model) / 1024:.0f} KB" if os.path.exists(model) else "missing " + model)

    print("All good: ready for the demo." if not failures else f"{len(failures)} problem(s): {', '.join(failures)}")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
