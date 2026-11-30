"""LLM tactical planner for the Unity car: the model decides, the autopilot drives.

Unity (LLMPlannerClient.cs) posts a short scene summary to /plan when the situation changes;
this module asks a language model to pick one manoeuvre and a speed:

    follow    keep the lane, follow traffic (the autopilot keeps its gap, stops at junctions)
    overtake  authorise a pass of the vehicle/obstacle ahead (the autopilot still checks the
              next lane is clear before pulling out, then returns to the lane)
    wait      stop and hold (yield to people/animals, a queue, a signal, or unclear situations)
    creep     move at walking pace (crowds, tight spots)
    yield     pull over towards the kerb and slow (emergency vehicle behind)

Providers are tried in order (PLAN_LLM_PROVIDERS, default "gemini,groq"): if Gemini fails or is
rate limited, Groq answers. Every decision is appended to plan_log.jsonl for evaluation.
"""

import json
import os
import threading
import time

import llm_driver as llm

MANEUVERS = ["follow", "overtake", "wait", "creep", "yield"]

PLAN_SCHEMA = {
    "type": "object",
    "properties": {
        "maneuver": {"type": "string", "enum": MANEUVERS},
        "target_speed_kph": {"type": "number"},
        "reason": {"type": "string"},
    },
    "required": ["maneuver", "target_speed_kph", "reason"],
    "additionalProperties": False,
}

PLAN_INSTRUCTIONS = """You are the tactical planner of a self-driving car in a simulated Indian town \
(traffic keeps LEFT). A low-level autopilot steers along the route (it handles turns and lane keeping), \
keeps a safe gap, stops at junctions when it must, and executes your manoeuvre. You are asked when \
something changes. Pick ONE manoeuvre and a target speed (km/h, 0 to cruise_kph):
- follow: normal driving behind traffic. Use when the vehicle ahead is moving, is queuing at a junction \
or signal, or nothing is ahead.
- overtake: go round the vehicle or obstacle ahead. Use when it is IMMOVABLE: stationary for several \
seconds with hazard lights, parked/broken-down, a stall/barrier ("Static"), or crawling far below the \
limit with no queue or junction ahead. Choose overtake whenever pass_option is not "none" (an \
"oncoming" lane across the centre line IS a usable side lane), even if it is busy right now: overtake \
only AUTHORISES the pass. The autopilot \
picks the side (a "same direction" lane first; passing on the left is normal in India), waits behind \
the obstacle until the lane is clear alongside and ahead, pulls out, and returns. You do NOT judge \
the gap; a stopped or distant oncoming vehicle is no reason to refuse. Do not overtake a vehicle \
queuing at a signal or junction, or one stopped behind a person/animal. Be consistent: if \
current_maneuver is overtake and the same immovable leader is still ahead, keep overtake (the \
autopilot is waiting for its moment); never switch to follow or wait behind it.
- wait: stop and hold, for a pedestrian or animal in or near your path, or an immovable obstacle \
with no side lane at all (both "none").
- creep: walking pace (4-6 km/h) in crowds, markets, construction zones, or tight gaps.
- yield: pull towards the kerb and slow when an emergency vehicle is behind.
JUNCTIONS: the autopilot already stops for red lights and takes its turn at uncontrolled and broken \
signals (it waits until the junction is clear). So near a junction choose follow at 8-10 km/h; do NOT \
choose wait because of traffic in other lanes or crossing the junction, only for a person or animal \
in your path.
Speeds: about 8-12 km/h in markets, residential streets and road works, near people or animals, \
and approaching junctions; up to cruise_kph on a clear road. "leader_*" describes the road user \
directly ahead in your lane; "left_lane_*"/"right_lane_*" the lanes beside yours; "held_up_s" how \
long you have been slowed by the leader. Return JSON only; reason at most 12 words."""

PLAN_TASK = llm.LLMTask("tactical_plan", PLAN_INSTRUCTIONS, PLAN_SCHEMA)

LOG_PATH = os.getenv("PLAN_LOG", os.path.join(os.path.dirname(os.path.abspath(__file__)), "plan_log.jsonl"))
_log_lock = threading.Lock()


def _providers():
    names = [p.strip() for p in os.getenv("PLAN_LLM_PROVIDERS", "gemini,groq").split(",") if p.strip()]
    chain = []
    for name in names:
        if name not in llm.FREE_PROVIDERS:
            continue
        preset = dict(llm.FREE_PROVIDERS[name])
        override = os.getenv(f"{name.upper()}_PLAN_MODEL")
        if override:
            preset["model"] = override
        if not preset.get("key_env") or os.getenv(preset["key_env"]):
            chain.append((name, preset))
    return chain


def _validate(command, cruise_kph):
    maneuver = str(command.get("maneuver", "")).lower()
    if maneuver not in MANEUVERS:
        raise RuntimeError(f"unknown manoeuvre {command.get('maneuver')!r}")
    try:
        speed = float(command.get("target_speed_kph", 0))
    except (TypeError, ValueError):
        speed = 0.0
    if speed != speed:  # NaN
        speed = 0.0
    speed = max(0.0, min(speed, cruise_kph))
    if maneuver == "wait":
        speed = 0.0
    return maneuver, round(speed, 1), str(command.get("reason", ""))[:160]


def request_plan(scene, image_jpeg=None, providers=None):
    """One planner decision for a Unity scene summary. Tries each provider in turn."""
    cruise = float(scene.get("cruise_kph") or 22.0)
    errors = []
    for name, preset in providers or _providers():
        started = time.time()
        try:
            command, model = llm._request_compat_command(scene, preset, task=PLAN_TASK, image_jpeg=image_jpeg)
            maneuver, speed, reason = _validate(command, cruise)
        except llm.DriveConfigError as error:
            errors.append(f"{name}: {error}")
            continue
        except Exception as error:  # rate limit, timeout, bad JSON: try the next provider
            errors.append(f"{name}: {error}")
            continue
        reply = {"maneuver": maneuver, "target_speed_kph": speed, "reason": reason, "model": model,
                 "provider": name, "latency_ms": round((time.time() - started) * 1000), "vision": image_jpeg is not None}
        _log({"t": time.time(), "scene": scene, "reply": reply, "errors": errors})
        return reply
    _log({"t": time.time(), "scene": scene, "reply": None, "errors": errors})
    if not errors:
        raise llm.DriveConfigError("No planner provider configured: set GEMINI_API_KEY or GROQ_API_KEY.")
    raise RuntimeError("; ".join(errors))


def _log(entry):
    with _log_lock, open(LOG_PATH, "a", encoding="utf-8") as f:
        f.write(json.dumps(entry) + "\n")
