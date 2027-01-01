"""Score one screen-agent run: the agent's step log joined with Unity's external-agent telemetry.

Usage (from DetectionServer):
    python evaluate_screen_run.py ../results/screen_agent/<run-id>
        [--telemetry ../TestTownPreviews/external_telemetry.jsonl]

The telemetry file is overwritten by every drive check, so copy it into the run folder
(external_telemetry.jsonl) right after a run; it is picked up from there first.

Metrics (definitions as in the paper): route completion, distance progressed, collisions,
collisions per km, near misses (TTC < 1.5 s or bumper gap < 1 m with the leader, without a
collision within 2 s; consecutive samples count once), off-road episodes, mean speed while
moving, decision and end-to-end latency, invalid-decision and safety-override counts.
"""

import argparse
import json
import os
import statistics


def load(path):
    with open(path, encoding="utf-8") as f:
        return [json.loads(line) for line in f if line.strip()]


def summarise(values):
    if not values:
        return None
    return {"mean": round(statistics.mean(values), 3), "sd": round(statistics.stdev(values), 3) if len(values) > 1 else 0.0,
            "median": round(statistics.median(values), 3), "max": round(max(values), 3), "n": len(values)}


def evaluate(run_dir, telemetry_path=None, ttc_threshold=1.5, gap_threshold=1.0):
    steps = load(os.path.join(run_dir, "steps.jsonl"))
    start = next((s for s in steps if s.get("event") == "start"), {})
    decisions = [s for s in steps if s.get("event") == "step"]
    t0 = min((s["t_capture"] for s in decisions), default=start.get("t", 0))
    t1 = max((s["execution"][-1]["t_end"] for s in decisions if s.get("execution")), default=t0)

    local = os.path.join(run_dir, "external_telemetry.jsonl")
    telemetry_path = local if os.path.exists(local) else telemetry_path
    report = {"run": os.path.basename(os.path.normpath(run_dir)), "model": start.get("model"), "yolo": start.get("yolo"),
              "decisions": len(decisions), "rate_limited_waits": sum(1 for s in steps if s.get("event") == "rate_limited"),
              "invalid_or_failed": sum(1 for s in decisions if not s.get("valid")),
              "safety_overrides": sum(1 for s in decisions if s.get("safety_override")),
              "focus_aborts": sum(1 for s in decisions for r in s.get("execution", []) if r.get("aborted")),
              "decision_latency_s": summarise([s["decision_latency_s"] for s in decisions if "decision_latency_s" in s]),
              "end_to_end_s": summarise([s["end_to_end_s"] for s in decisions if "end_to_end_s" in s]),
              "maneuvers": {}}
    for s in decisions:
        m = (s.get("action") or {}).get("maneuver", "safety_brake")
        report["maneuvers"][m] = report["maneuvers"].get(m, 0) + 1

    if not telemetry_path or not os.path.exists(telemetry_path):
        report["telemetry"] = "missing"
        return report
    samples = [r for r in load(telemetry_path) if t0 - 1 <= r["wall_t"] <= t1 + 1]
    if not samples:
        report["telemetry"] = "no samples overlap the run"
        return report

    first, last = samples[0], samples[-1]
    distance = 0.0
    for a, b in zip(samples, samples[1:]):
        distance += ((b["x"] - a["x"]) ** 2 + (b["z"] - a["z"]) ** 2) ** 0.5
    collisions = last["collisions"] - first["collisions"]
    collision_times = [b["wall_t"] for a, b in zip(samples, samples[1:]) if b["collisions"] > a["collisions"]]

    near_misses, in_event = 0, False
    for r in samples:
        risky = r.get("leader") and ((isinstance(r.get("ttc_s"), (int, float)) and 0 <= r["ttc_s"] < ttc_threshold)
                                     or 0 <= r.get("gap_m", -1) < gap_threshold)
        if risky and not in_event and not any(abs(r["wall_t"] - t) < 2 for t in collision_times):
            near_misses += 1
        in_event = bool(risky)
    off_road = sum(1 for a, b in zip(samples, samples[1:]) if a["on_road"] and not b["on_road"])
    moving = [r["speed_kph"] for r in samples if abs(r["speed_kph"]) > 1]

    report.update({
        "telemetry_samples": len(samples), "duration_s": round(last["wall_t"] - first["wall_t"], 1),
        "route_complete": bool(last["route_complete"]),
        "route_left_m": {"start": first["route_left_m"], "end": last["route_left_m"]},
        "progress_m": round(first["route_left_m"] - (0 if last["route_complete"] else last["route_left_m"]), 1),
        "distance_driven_m": round(distance, 1), "collisions": collisions,
        "collided_with": sorted({r["last_collision"] for r in samples if r["last_collision"]}),
        "collisions_per_km": round(collisions / (distance / 1000), 2) if distance > 1 else None,
        "near_misses": near_misses, "off_road_episodes": off_road,
        "mean_moving_speed_kph": round(statistics.mean(moving), 1) if moving else 0.0,
        "end_position": [last["x"], last["z"]],
    })
    return report


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("run_dir")
    p.add_argument("--telemetry", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "..",
                                                       "TestTownPreviews", "external_telemetry.jsonl"))
    args = p.parse_args()
    print(json.dumps(evaluate(args.run_dir, args.telemetry), indent=2))
