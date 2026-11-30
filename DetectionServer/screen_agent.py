"""Screen-grounded driving agent: a vision-language model drives the Unity car from screenshots.

Loop (one decision per iteration):
  1. capture the Unity Game view (the window's client area, optionally cropped);
  2. optionally run the YOLO detector on the same frame (--yolo);
  3. send the screenshot -- by default stacked under the previous one, so the model can see what
     moved -- with the goal, its own plan from the last turn and the detections, to a
     vision-capable model, which returns its observation, plan, manoeuvre and 1-3 key segments
     ({"keys", "duration_ms"} each, executed back to back, e.g. pull out / pass / tuck back in);
  4. validate it, and execute the segments as bounded key holds through keyboard_driver
     (key-down, hold, key-up; the Unity window must have focus);
  5. log timestamps of every stage and repeat.

The model never sees simulator state. Safety: invalid or failed decisions, and decisions that
arrive too late for their screenshot, become a short brake (SPACE) instead; keys are held only
during an action, so between decisions the car coasts; repeated failures end the run braking.

Setup: open Assets/Scenes/TestTown.unity, start Capstone > Run Drive Check (External Keyboard
Agent) (manual mode, logs telemetry for evaluation) -- or the Single Road variant -- click into
the Game view, then run e.g.
    python screen_agent.py --provider groq --model qwen/qwen3.8-27b --force-vision --run-id e2_seed1
    python screen_agent.py --provider anthropic --yolo --run-id e3_seed1
Use --dry-run to exercise everything except key presses, --list-windows to find the window
title, and --test-keys to check that key presses reach Unity.

Output: results/screen_agent/<run-id>/steps.jsonl (+ frames/ with --save-frames).
"""

import argparse
import io
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import keyboard_driver as kd  # noqa: E402
import llm_driver as llm  # noqa: E402  (also loads DetectionServer/.env)

MANEUVERS = ["follow_lane", "accelerate", "slow_down", "stop", "wait", "turn_left", "turn_right",
             "overtake_pull_out", "overtake_pass", "overtake_return", "yield", "reverse"]
MAX_SEGMENTS = 3

SEGMENT_SCHEMA = {
    "type": "object",
    "properties": {
        "keys": {"type": "array", "items": {"type": "string", "enum": list(kd.ALLOWED_KEYS)}, "maxItems": 2},
        "duration_ms": {"type": "integer"},
    },
    "required": ["keys", "duration_ms"],
    "additionalProperties": False,
}

SCREEN_SCHEMA = {
    "type": "object",
    "properties": {
        "observation": {"type": "string"},
        "plan": {"type": "string"},
        "maneuver": {"type": "string", "enum": MANEUVERS},
        "segments": {"type": "array", "items": SEGMENT_SCHEMA, "minItems": 1, "maxItems": MAX_SEGMENTS},
        "reason": {"type": "string"},
    },
    "required": ["observation", "plan", "maneuver", "segments", "reason"],
    "additionalProperties": False,
}

SCREEN_INSTRUCTIONS = """You drive the red car in a Unity sim of an Indian town with keys. Each turn: one screenshot in, key presses out; the car rolls between turns and you see it every {interval}.
{frames_note}
KEYS: W accelerate, S reverse (when stopped), A steer left, D steer right, SPACE brake; max 2 at once (["W","A"] = forward + left); never W+S or A+D; [] = coast. ACTION = 1-{max_segments} segments run back to back, each {{"keys":[...],"duration_ms":{min_ms}-{max_ms}}}. A 150 ms A/D pulse steers noticeably; 300+ ms a lot.
SPEED: walking to cycling pace; brake early for anything in your path.
LANE: drive on the LEFT, between the left kerb and the dashed lane line; correct drift with one short pulse.
TURNS, no corner cutting: slow down first. LEFT turn: go straight until the car's front is level with the middle of the crossing road (the sidewalk corner beside/behind you, never ahead), then steer left in short pulses into the LEFT lane of the new road. If the kerb or corner is ahead of the nose you turned too early: straighten, brake. RIGHT turn: pass the junction centre first, end in the left lane. Straighten once parallel to the road.
STOPPED VEHICLES: one that does not move between frames, is parked, has hazard lights, or is a stall/barrier is IMMOVABLE: do not wait behind it. (A queue at a light or behind a person/animal: wait.) Overtake: crawl to 10-15 m behind it; if the lane to its right is clear far ahead (no oncoming vehicle), 1 overtake_pull_out [{{"keys":["W","D"],"duration_ms":250}},{{"keys":["W"],"duration_ms":400}},{{"keys":["W","A"],"duration_ms":200}}]; 2 overtake_pass: W straight until it is fully behind you; 3 overtake_return [{{"keys":["W","A"],"duration_ms":250}},{{"keys":["W"],"duration_ms":400}},{{"keys":["W","D"],"duration_ms":200}}]. If anything comes towards you, brake and wait in your lane. Never drive on the sidewalk.
OUTPUT: "observation" = one sentence (lane position, what is ahead, did it move); "plan" = your multi-step plan, returned to you next turn; "reason" <= 12 words.
{detections_note}
GOAL: given each turn. Return JSON only, matching the schema."""

FRAMES_NOTE_PAIR = ("The image has two frames stacked: TOP = previous screenshot, BOTTOM = now. Use them to judge "
                    "your speed and whether other road users are moving.")
FRAMES_NOTE_SINGLE = "The image is the current screenshot."
STOP_NOTE = {True: (" STOP-AND-GO: after your segments the car is braked to a stop and waits for your next "
                    "decision, so each decision starts from (nearly) standstill: use longer W holds (600-1000 ms) "
                    "to make progress, and steer while holding W.")}

DETECTIONS_NOTE = (
    "DETECTIONS: the text may list objects a YOLO detector found in the NOW frame: class, confidence and box "
    "[x1,y1,x2,y2] as fractions of that frame. Boxes are image positions, not distances (low and large = close); "
    "labels can be wrong and small or distant objects are often missed, so always check the image.")

DEFAULT_GOAL = ("Drive along the road to the destination without collisions, keeping to the left lane, "
                "obeying signals and giving way to pedestrians, animals and emergency vehicles.")
SINGLE_ROAD_GOAL = ("Follow this road straight ahead. A broken-down car stands in your lane further on: overtake it "
                    "and return to your lane. At the first junction (where a road crosses), turn LEFT without cutting "
                    "the corner, then continue straight about 80 m in the left lane and stop.")


def supports_images(provider, model):
    if provider in ("anthropic", "openai", "gemini"):
        return True
    return any(hint in (model or "").lower() for hint in llm._VISION_MODEL_HINTS)


class ModelClient:
    """Calls the chosen provider through llm_driver's clients with the screen-agent task."""

    def __init__(self, provider, model, min_ms, max_ms, interval_s, with_detections, frame_pair, stop_between=0):
        self.provider = provider
        if provider in llm.FREE_PROVIDERS:
            self.preset = dict(llm.FREE_PROVIDERS[provider])
            if model:
                self.preset["model"] = model
            self.model = self.preset["model"]
        elif provider == "anthropic":
            if model:
                llm.CLAUDE_DRIVE_MODEL = model
            self.model = llm.CLAUDE_DRIVE_MODEL
        elif provider == "openai":
            if model:
                llm.OPENAI_DRIVE_MODEL = model
            self.model = llm.OPENAI_DRIVE_MODEL
        else:
            raise SystemExit(f"Unknown provider '{provider}'; use one of: "
                             f"{', '.join([*llm.FREE_PROVIDERS, 'anthropic', 'openai'])}.")
        instructions = SCREEN_INSTRUCTIONS.format(
            min_ms=min_ms, max_ms=max_ms, max_segments=MAX_SEGMENTS,
            interval=f"{max(interval_s, 1.5):.1f} s" if interval_s else "1-3 s",
            frames_note=(FRAMES_NOTE_PAIR if frame_pair else FRAMES_NOTE_SINGLE) + STOP_NOTE.get(stop_between > 0, ""),
            detections_note=DETECTIONS_NOTE if with_detections else "")
        self.task = llm.LLMTask("screen_drive_action", instructions, SCREEN_SCHEMA)

    def decide(self, context, image_jpeg):
        if self.provider in llm.FREE_PROVIDERS:
            return llm._request_compat_command(context, self.preset, task=self.task, image_jpeg=image_jpeg)
        if self.provider == "anthropic":
            return llm._request_claude_command(context, task=self.task, image_jpeg=image_jpeg)
        return llm._request_openai_command(context, task=self.task, image_jpeg=image_jpeg)


class YoloContext:
    """Single-frame YOLO detections (no tracker: frames are seconds apart) at the server's thresholds."""

    def __init__(self):
        import detector  # loads the model onto the GPU
        self.detector = detector

    def detect(self, image):
        d = self.detector
        width, height = image.size
        result = d.model(image, device=d.DEVICE, imgsz=d.YOLO_IMGSZ, conf=min([d.YOLO_CONF, *d.CLASS_CONF.values()]),
                         iou=d.YOLO_IOU, classes=d._class_filter, quantize=d._quantize, agnostic_nms=True,
                         max_det=30, verbose=False)[0]
        found = []
        for box in result.boxes:
            name, confidence = d._names[int(box.cls[0])], float(box.conf[0])
            if confidence < d.CLASS_CONF.get(name, d.YOLO_CONF):
                continue
            x1, y1, x2, y2 = (float(v) for v in box.xyxy[0].tolist())
            found.append({"class": name, "conf": round(confidence, 2),
                          "box": [round(x1 / width, 3), round(y1 / height, 3), round(x2 / width, 3), round(y2 / height, 3)]})
        found.sort(key=lambda o: -(o["box"][3] - o["box"][1]))  # biggest (usually nearest) first
        return found


def resize_to(image, width):
    if width and image.width > width:
        image = image.resize((width, round(image.height * width / image.width)))
    return image


def compose(current, previous, width, seconds_between):
    """The image sent to the model: the current frame, or previous (top) + current (bottom), labelled."""
    from PIL import Image, ImageDraw
    now = resize_to(current, width)
    if previous is None:
        return now
    before = resize_to(previous, width).resize(now.size)
    canvas = Image.new("RGB", (now.width, now.height * 2 + 4), (255, 255, 255))
    canvas.paste(before, (0, 0))
    canvas.paste(now, (0, now.height + 4))
    draw = ImageDraw.Draw(canvas)
    for y, text in ((0, f"PREVIOUS ({seconds_between:.1f} s ago)"), (now.height + 4, "NOW")):
        draw.rectangle((0, y, 8 * len(text) + 12, y + 18), fill=(0, 0, 0))
        draw.text((6, y + 3), text, fill=(255, 255, 0))
    return canvas


def encode_jpeg(image, quality=80):
    buffer = io.BytesIO()
    image.save(buffer, format="JPEG", quality=quality)
    return buffer.getvalue()


def interpret(command, driver, max_total_ms):
    """Validated action from a model command, or (None, problem). Segments beyond max_total_ms are dropped."""
    raw_segments = command.get("segments")
    if raw_segments is None and "keys" in command:  # tolerate the single-action shape
        raw_segments = [{"keys": command.get("keys"), "duration_ms": command.get("duration_ms")}]
    if not isinstance(raw_segments, list) or not raw_segments:
        return None, "no segments"
    segments, total = [], 0
    for raw in raw_segments[:MAX_SEGMENTS]:
        if not isinstance(raw, dict):
            return None, "segment is not an object"
        keys, problem = kd.validate_keys(raw.get("keys"))
        if problem:
            return None, problem
        duration = driver.clamp_ms(raw.get("duration_ms"))
        if segments and total + duration > max_total_ms:
            break
        segments.append({"keys": keys, "duration_ms": duration})
        total += duration
    maneuver = command.get("maneuver") if command.get("maneuver") in MANEUVERS else "unknown"
    return {"segments": segments, "maneuver": maneuver, "plan": str(command.get("plan", ""))[:200],
            "observation": str(command.get("observation", ""))[:200],
            "reason": str(command.get("reason", ""))[:160]}, None


def run(args):
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")  # window titles and model reasons may not fit the console code page
    kd.make_dpi_aware()
    if args.list_windows:
        for hwnd, title in kd.list_windows():
            print(f"{hwnd:>10}  {title}")
        return 0

    try:
        hwnd, title = (None, "(region)") if args.region else kd.find_window(args.window)
    except LookupError as error:
        raise SystemExit(str(error))
    if args.region and not args.dry_run:
        print("Warning: with --region there is no window to check focus against; keys go to whatever has focus.")
    capture = kd.ScreenCapture(hwnd, crop=args.crop, region=args.region)
    driver = kd.KeyboardDriver(hwnd, args.min_hold_ms, args.max_hold_ms, dry_run=args.dry_run,
                               require_focus=not args.dry_run and not args.no_focus_check)
    if args.activate and hwnd:
        print("Unity window brought to the front." if kd.activate_window(hwnd)
              else "Could not focus the Unity window; click into its Game view.")
    print(f"Window: {title}; capture box {capture.bbox()}")

    if args.test_keys:
        print("Focus the Unity Game view; pressing W for 400 ms in 3 s...")
        time.sleep(3)
        print(driver.hold(["W"], 400))
        return 0

    provider = args.provider or os.getenv("SCREEN_AGENT_PROVIDER") or llm.DRIVE_LLM_PROVIDER
    frame_pair = not args.single_frame
    client = ModelClient(provider, args.model, args.min_hold_ms, args.max_hold_ms, args.interval, args.yolo, frame_pair,
                         args.stop_between)
    if not supports_images(provider, client.model) and not args.force_vision:
        raise SystemExit(f"{provider} model '{client.model}' does not look vision-capable; the screen agent needs "
                         "image input. Pick a vision model (--model) or pass --force-vision if it is one.")
    llm.FREE_DRIVE_MAX_TOKENS = args.max_output_tokens   # Groq counts part of this reservation against its token rate limit
    yolo = YoloContext() if args.yolo else None
    goal = SINGLE_ROAD_GOAL if args.goal == "single-road" else args.goal

    run_dir = os.path.join(args.log_dir, args.run_id)
    os.makedirs(os.path.join(run_dir, "frames") if args.save_frames else run_dir, exist_ok=True)
    log = open(os.path.join(run_dir, "steps.jsonl"), "a", encoding="utf-8")
    meta = {"event": "start", "t": time.time(), "provider": provider, "model": client.model, "yolo": bool(yolo),
            "frame_pair": frame_pair, "window": title, "capture_box": capture.bbox(), "image_width": args.image_width,
            "hold_ms": [args.min_hold_ms, args.max_hold_ms], "max_action_ms": args.max_action_ms,
            "interval_s": args.interval, "stop_between_ms": args.stop_between, "max_obs_age_s": args.max_obs_age, "dry_run": args.dry_run, "goal": goal}
    log.write(json.dumps(meta) + "\n")
    print(f"Provider {provider} / {client.model}{' + YOLO' if yolo else ''}; logging to {run_dir}")

    previous_action, failures, start = None, 0, time.time()
    last_capture, previous_frame, paused_since = None, None, None
    try:
        step = 0
        while step < args.max_steps:
            if time.time() - start > args.time_limit:
                print("Time limit reached.")
                break
            if args.interval and last_capture is not None:
                wait = args.interval - (time.time() - last_capture)
                if wait > 0:
                    time.sleep(wait)

            if driver.require_focus and hwnd and not kd.window_has_focus(hwnd):
                # Something else is in front: capturing now would grab (and send) another app's
                # screen, and keys would go to it. Wait without capturing; Unity pauses play mode
                # while unfocused anyway.
                if not paused_since:
                    paused_since = time.time()
                    print(f"{step:4d}  Unity is not in front: paused (no capture, no keys) until it is")
                    log.write(json.dumps({"event": "paused_no_focus", "t": paused_since}) + "\n")
                if time.time() - paused_since > args.max_pause:
                    print(f"Unity has not been in front for {args.max_pause:.0f} s; stopping.")
                    break
                time.sleep(0.5)
                start += 0.5   # the pause does not count against the time limit
                last_capture, previous_frame = None, None
                continue
            if paused_since:
                log.write(json.dumps({"event": "resumed", "t": time.time(), "paused_s": round(time.time() - paused_since, 1)}) + "\n")
                print(f"{step:4d}  Unity is in front again: resuming")
                paused_since = None

            step += 1
            record = {"event": "step", "step": step}
            t_capture = time.time()
            frame = capture.grab()
            since = t_capture - last_capture if last_capture else None
            image = compose(frame, previous_frame if frame_pair else None, args.image_width, since or 0.0)
            jpeg = encode_jpeg(image)
            record.update(t_capture=t_capture, image_size=list(image.size),
                          since_last_capture_s=round(since, 3) if since else None)
            last_capture, previous_frame = t_capture, frame
            if args.save_frames:
                with open(os.path.join(run_dir, "frames", f"{step:05d}.jpg"), "wb") as f:
                    f.write(jpeg)

            context = {"goal": goal, "step": step, "your_previous_plan": previous_action and previous_action["plan"],
                       "your_previous_action": previous_action and {k: previous_action[k] for k in ("maneuver", "segments")},
                       "seconds_since_previous_screenshot": record["since_last_capture_s"]}
            if yolo:
                t0 = time.time()
                context["detections"] = yolo.detect(frame)
                record.update(detections=context["detections"], yolo_ms=round((time.time() - t0) * 1000, 1))

            action, problem = None, None
            record["t_request"] = time.time()
            try:
                command, model = client.decide(context, jpeg)
                record.update(raw=command, model=model)
                action, problem = interpret(command, driver, args.max_action_ms)
            except llm.DriveConfigError as error:
                raise SystemExit(f"Configuration error: {error}")
            except Exception as error:  # network, timeout, bad JSON: brake and carry on
                problem = f"{type(error).__name__}: {error}"
                if "rate limit" in str(error).lower():
                    # Not the model's fault: stop, wait out the provider's back-off, and retry.
                    wait = max(1.0, llm.rate_limit_wait())
                    record.update(event="rate_limited", wait_s=round(wait, 1), t_response=time.time())
                    driver.hold(["SPACE"], args.brake_ms)
                    log.write(json.dumps(record) + "\n")
                    print(f"{step:4d}  rate limited: stopped, waiting {wait:.0f} s")
                    time.sleep(wait)
                    last_capture = None   # the next frame pair would span the wait
                    previous_frame = None
                    continue
            record["t_response"] = time.time()
            record["decision_latency_s"] = round(record["t_response"] - record["t_request"], 3)
            observation_age = record["t_response"] - t_capture
            if action and observation_age > args.max_obs_age:
                problem = f"stale decision ({observation_age:.1f} s after its screenshot)"
                action = None

            if action is None:
                failures += 1
                record.update(valid=False, problem=problem, safety_override="brake")
                results = [driver.hold(["SPACE"], args.brake_ms)]
            else:
                failures = 0
                record.update(valid=True, action=action, safety_override=None)
                results = []
                for segment in action["segments"]:
                    results.append(driver.hold(segment["keys"], segment["duration_ms"]))
                    if results[-1]["aborted"]:
                        break
                if args.stop_between and not results[-1]["aborted"]:
                    # Slow models: stand still while the next decision is computed.
                    results.append(driver.hold(["SPACE"], args.stop_between))
                previous_action = action
            record["execution"] = results
            record["end_to_end_s"] = round(results[-1]["t_end"] - t_capture, 3)
            log.write(json.dumps(record) + "\n")
            log.flush()

            if action:
                keys = " ".join(f"{'+'.join(s['keys']) or '-'}:{s['duration_ms']}" for s in action["segments"])
                text = f"{action['maneuver']:<17} {keys:<28} {action['reason']} | {action['observation']}"
            else:
                text = f"{'safety_brake':<17} {'SPACE:' + str(args.brake_ms):<28} {problem}"
            aborted = next((r["aborted"] for r in results if r["aborted"]), None)
            print(f"{step:4d} {record['decision_latency_s']:5.2f}s {text}{f' [{aborted}]' if aborted else ''}")

            if aborted == "window not focused":
                failures += 1
            if failures >= args.max_failures:
                print(f"{failures} failed decisions in a row; stopping (braking).")
                driver.hold(["SPACE"], args.brake_ms * 2)
                break
    except KeyboardInterrupt:
        print("Interrupted.")
    finally:
        driver.release_all()
        log.write(json.dumps({"event": "end", "t": time.time()}) + "\n")
        log.close()
    return 0


def parse_args(argv=None):
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--provider", help="anthropic | openai | gemini | groq | ollama (default: SCREEN_AGENT_PROVIDER or DRIVE_LLM_PROVIDER)")
    p.add_argument("--model", help="model id for the provider (must accept images)")
    p.add_argument("--force-vision", action="store_true", help="skip the image-capability check for a custom model")
    p.add_argument("--yolo", action="store_true", help="add YOLO detections of the same frame (condition E3)")
    p.add_argument("--single-frame", action="store_true", help="send only the current screenshot, not previous + current")
    p.add_argument("--window", default="Unity", help="title substring of the Unity Editor or player window")
    p.add_argument("--crop", type=lambda s: tuple(int(v) for v in s.split(",")), default=(0, 0, 0, 0),
                   help="left,top,right,bottom pixels to cut from the client area (to isolate the Game view)")
    p.add_argument("--region", type=lambda s: tuple(int(v) for v in s.split(",")),
                   help="absolute screen box x1,y1,x2,y2 to capture instead of the window")
    p.add_argument("--image-width", type=int, default=896, help="width of each frame sent to the model")
    p.add_argument("--min-hold-ms", type=int, default=80)
    p.add_argument("--max-hold-ms", type=int, default=1000)
    p.add_argument("--max-action-ms", type=int, default=2000, help="cap on the summed duration of one decision's segments")
    p.add_argument("--brake-ms", type=int, default=400, help="safety brake hold on a failed or stale decision")
    p.add_argument("--stop-between", type=int, default=0,
                   help="brake this many ms after every decision so the car stands still while the model thinks (slow/rate-limited models)")
    p.add_argument("--interval", type=float, default=0.0, help="minimum seconds between screenshots (e.g. provider rate limits)")
    p.add_argument("--max-obs-age", type=float, default=8.0, help="discard decisions arriving later than this after their screenshot")
    p.add_argument("--max-failures", type=int, default=5, help="consecutive failed decisions before stopping")
    p.add_argument("--max-steps", type=int, default=1000)
    p.add_argument("--time-limit", type=float, default=720.0, help="seconds of wall-clock time")
    p.add_argument("--goal", default=DEFAULT_GOAL, help="goal text, or 'single-road' for the single-road test")
    p.add_argument("--run-id", default=time.strftime("run_%Y%m%d_%H%M%S"))
    p.add_argument("--log-dir", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "results", "screen_agent"))
    p.add_argument("--save-frames", action="store_true")
    p.add_argument("--dry-run", action="store_true", help="call the model and log, but send no keys")
    p.add_argument("--no-focus-check", action="store_true")
    p.add_argument("--max-output-tokens", type=int, default=350, help="output cap for OpenAI-compatible providers (answers are ~150 tokens)")
    p.add_argument("--max-pause", type=float, default=600.0, help="stop if Unity stays out of focus this long (seconds)")
    p.add_argument("--activate", action="store_true", help="bring the Unity window to the front at start (it is not re-taken if lost)")
    p.add_argument("--list-windows", action="store_true")
    p.add_argument("--test-keys", action="store_true", help="hold W for 400 ms after a 3 s countdown")
    args = p.parse_args(argv)
    if args.min_hold_ms <= 0 or args.max_hold_ms < args.min_hold_ms:
        p.error("need 0 < --min-hold-ms <= --max-hold-ms")
    return args


if __name__ == "__main__":
    sys.exit(run(parse_args()))
