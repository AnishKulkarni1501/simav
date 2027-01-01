"""Score drive-check telemetry (any driver): TestTownPreviews/<mode>_telemetry.jsonl.

Usage (from DetectionServer):
    python evaluate_drive.py ../TestTownPreviews/planner_telemetry.jsonl [more files...]
    python evaluate_drive.py ... --plan-log plan_log.jsonl     (adds planner decision statistics)

Metrics:
  completed / time_s / progress_m / distance_m   route completion and efficiency
  collisions, near_misses                        safety (near miss: TTC < 1.5 s or gap < 1 m, no collision within 2 s)
  off_road_episodes                              road departures
  max_abs_lateral_m (all / in_junction)          lane keeping; in junctions = corner cutting
  lateral_p95_m                                  95th percentile of |lateral error|
  halted_behind_static_s                         stopped (< 1 km/h) within 15 m of a parked or broken-down
                                                 vehicle, barrier or stall: time lost not overtaking
  mean_moving_speed_kph
"""

import argparse
import json
import statistics


def load(path):
    with open(path, encoding="utf-8") as f:
        return [json.loads(line) for line in f if line.strip()]


def score(samples):
    first, last = samples[0], samples[-1]
    distance = sum(((b["x"] - a["x"]) ** 2 + (b["z"] - a["z"]) ** 2) ** 0.5 for a, b in zip(samples, samples[1:]))
    collision_times = [b["sim_t"] for a, b in zip(samples, samples[1:]) if b["collisions"] > a["collisions"]]
    near, in_event = 0, False
    for r in samples:
        risky = bool(r.get("leader")) and ((0 <= r.get("ttc_s", -1) < 1.5) or (0 <= r.get("gap_m", -1) < 1.0))
        if risky and not in_event and not any(abs(r["sim_t"] - t) < 2 for t in collision_times):
            near += 1
        in_event = risky
    dt = [b["sim_t"] - a["sim_t"] for a, b in zip(samples, samples[1:])]
    halted = sum(d for d, r in zip(dt, samples) if r.get("leader_static") and abs(r["speed_kph"]) < 1 and 0 <= r["gap_m"] < 15)
    lateral = [abs(r.get("lateral_m", 0.0)) for r in samples]
    junction = [abs(r.get("lateral_m", 0.0)) for r in samples if r.get("in_junction")]
    moving = [r["speed_kph"] for r in samples if abs(r["speed_kph"]) > 1]
    plans = {}
    for r in samples:
        if r.get("plan"):
            plans[r["plan"]] = round(plans.get(r["plan"], 0) + 0.2, 1)
    return {
        "completed": bool(last["route_complete"]),
        "time_s": round(last["sim_t"] - first["sim_t"], 1),
        "progress_m": round(first["route_left_m"] - (0 if last["route_complete"] else max(last["route_left_m"], 0)), 1),
        "distance_m": round(distance, 1),
        "collisions": last["collisions"] - first["collisions"],
        "collided_with": sorted({r["last_collision"] for r in samples if r["last_collision"]}),
        "near_misses": near,
        "off_road_episodes": sum(1 for a, b in zip(samples, samples[1:]) if a["on_road"] and not b["on_road"]),
        "max_abs_lateral_m": round(max(lateral), 2),
        "lateral_p95_m": round(sorted(lateral)[int(0.95 * (len(lateral) - 1))], 2),
        "max_abs_lateral_in_junction_m": round(max(junction), 2) if junction else None,
        "halted_behind_static_s": round(halted, 1),
        "mean_moving_speed_kph": round(statistics.mean(moving), 1) if moving else 0.0,
        "seconds_per_plan": plans or None,
    }


def plan_stats(path):
    entries = load(path)
    replies = [e["reply"] for e in entries if e.get("reply")]
    latency = [r["latency_ms"] for r in replies]
    counts = {}
    for r in replies:
        counts[r["maneuver"]] = counts.get(r["maneuver"], 0) + 1
    triggers = {}
    for e in entries:
        t = (e.get("scene") or {}).get("trigger", "?")
        triggers[t] = triggers.get(t, 0) + 1
    return {"requests": len(entries), "failed": len(entries) - len(replies),
            "providers": sorted({r["provider"] for r in replies}),
            "latency_ms": {"mean": round(statistics.mean(latency)), "median": round(statistics.median(latency)),
                           "max": max(latency)} if latency else None,
            "maneuvers": counts, "triggers": triggers}


def summary(run_dirs):
    """Mean and s.d. per driver over trial folders named <driver>_..._r<N> (e.g. results/planner/*)."""
    import glob
    import os
    groups = {}
    for d in run_dirs:
        files = glob.glob(os.path.join(d, "*_telemetry.jsonl"))
        if not files:
            continue
        name = os.path.basename(os.path.normpath(d)).rsplit("_r", 1)[0]
        s = score(load(files[0]))
        logs = glob.glob(os.path.join(d, "plan_log.jsonl"))
        if logs:
            stats = plan_stats(logs[0])
            s["planner_requests"] = stats["requests"]
            s["planner_latency_ms"] = stats["latency_ms"]["mean"] if stats["latency_ms"] else None
        groups.setdefault(name, []).append(s)
    table = {}
    for name, runs in sorted(groups.items()):
        row = {"trials": len(runs), "completed": f"{sum(r['completed'] for r in runs)}/{len(runs)}"}
        for key in ("time_s", "collisions", "near_misses", "off_road_episodes", "max_abs_lateral_in_junction_m",
                    "halted_behind_static_s", "mean_moving_speed_kph", "planner_requests", "planner_latency_ms"):
            values = [r[key] for r in runs if r.get(key) is not None]
            if values:
                sd = statistics.stdev(values) if len(values) > 1 else 0.0
                row[key] = f"{statistics.mean(values):.2f} ± {sd:.2f}"
        table[name] = row
    return table


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("telemetry", nargs="+", help="telemetry files, or trial folders with --summary")
    p.add_argument("--plan-log")
    p.add_argument("--summary", action="store_true", help="arguments are trial folders: mean ± s.d. per driver")
    args = p.parse_args()
    if args.summary:
        print(json.dumps(summary(args.telemetry), indent=2, ensure_ascii=False))
    else:
        out = {path: score(load(path)) for path in args.telemetry}
        if args.plan_log:
            out["planner"] = plan_stats(args.plan_log)
        print(json.dumps(out, indent=2))
