"""How close did our car come to others in the validation runs? Reads the nearmiss_<pid>.csv files next to the episodes;
what their lines and columns mean is written at the top of Assets/Scripts/Traffic/NearMissMeter.cs.

Near misses count per km, for our car while it moves (0.5 m/s or more). Those with parked things and those that others
did while our car stood are shown apart. With two runs the same seeds are compared: the second minus the first, with a
95% interval from drawing whole drives again (events of one drive hang together, so single events must not be drawn).

Usage:
  python RL/nearmiss_report.py <result folder, or run name under results/validation> [<second one>]
"""

import csv
import glob
import os
import random
import sys
from collections import Counter

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ppo_validate import VALIDATION_DIR, read_episodes  # noqa: E402

NUMBERS = ("t v_us v_them ttc closing pet decel gap rel_speed over_line gap_fast our_braking their_braking x z km seconds "
           "light_s near_misses serious_ones near_parked while_stood made_brake_hard made_stand made_stand_not_behind plain_ttc").split()
LIMITS = {"decel": 3.0, "ttc": 1.5, "pet": 1.5, "gap": 0.3}      # near miss
SERIOUS = {"decel": 4.5, "ttc": 1.0, "pet": 1.0, "gap": 0.0}
ON_FOOT = ("Pedestrian", "Animal")
DRAWS = 4000


def read_drives(folder, rows):
    """{seed: {"drive": its line, "event": [...], "held": [...], "junction": [...], "pass": [...]}} for finished drives."""
    blocks = {}
    for path in sorted(glob.glob(os.path.join(folder, "nearmiss_*.csv"))):
        names, block = None, None
        with open(path, encoding="utf-8", errors="replace", newline="") as f:
            for parts in csv.reader(f):
                if len(parts) > 1 and parts[1] == "seed":
                    names = parts
                    continue
                if names is None or len(parts) != len(names) or parts[0] != names[0]:
                    continue   # cut off when the player was stopped
                line = dict(zip(names, parts))
                for key in NUMBERS:
                    if key in line:
                        line[key] = float(line[key]) if line[key] else None
                block = block or {"event": [], "held": [], "junction": [], "pass": []}
                if parts[0] != "drive":
                    block[parts[0]].append(line)
                    continue
                block["drive"] = line   # the last line of a drive
                blocks.setdefault(line["seed"], []).append(block)
                block = None
    drives = {}
    for row in rows:
        if row["seed"] in blocks:   # driven twice (a player was started again): the one the episode is about
            drives[row["seed"]] = min(blocks[row["seed"]], key=lambda b: abs(b["drive"]["seconds"] - float(row["seconds"])))
    return drives


def beyond(event, limits):
    """The measures of an event that are beyond these limits."""
    over = [key for key in ("ttc", "pet") if event[key] is not None and event[key] < limits[key]]
    if event["decel"] is not None and event["decel"] > limits["decel"]:
        over.append("decel")
    if event["gap"] is not None and event["gap"] < limits["gap"] and event["rel_speed"] > 1.0:
        over.append("gap")
    return over


def ours(event):
    return event["v_us"] >= 0.5


def road_user(event):
    return ours(event) and event["class"] != "Parked"


def count(test, kind="event"):
    return lambda drive: sum(1 for line in drive[kind] if test(line))


NEAR = count(lambda e: road_user(e) and beyond(e, LIMITS))
GRAVE = count(lambda e: road_user(e) and beyond(e, SERIOUS))
MEASURES = [
    ("near misses with road users", NEAR),
    ("  serious ones", GRAVE),
    ("  with people and animals", count(lambda e: road_user(e) and e["class"] in ON_FOOT and beyond(e, LIMITS))),
    ("  by needed braking (over 3 m/s2)", count(lambda e: road_user(e) and "decel" in beyond(e, LIMITS))),
    ("  by time to collision (under 1.5 s)", count(lambda e: road_user(e) and "ttc" in beyond(e, LIMITS))),
    ("  by time gap (under 1.5 s)", count(lambda e: road_user(e) and "pet" in beyond(e, LIMITS))),
    ("  by distance (under 0.3 m)", count(lambda e: road_user(e) and "gap" in beyond(e, LIMITS))),
    ("near misses with parked things", count(lambda e: ours(e) and e["class"] == "Parked" and beyond(e, LIMITS))),
    ("left out: while our car stood", count(lambda e: not ours(e) and beyond(e, LIMITS))),
    ("others brake hard because of us", lambda d: d["drive"]["made_brake_hard"]),
    ("others stop because of us, not behind us", lambda d: d["drive"]["made_stand_not_behind"]),
    ("any ttc under 1.5 s, closing queues too", lambda d: d["drive"]["plain_ttc"]),   # not a near miss by itself
]


def rate(drives, seeds, f):
    return sum(f(drives[s]) for s in seeds) / max(1e-9, sum(drives[s]["drive"]["km"] for s in seeds))


def middle(values):
    values = sorted(values)
    return values[len(values) // 2] if values else float("nan")


def load(name):
    folder = name if os.path.isdir(name) else os.path.join(VALIDATION_DIR, name)
    rows = read_episodes(folder)
    drives = read_drives(folder, rows)
    if not rows or not drives:
        sys.exit(f"{folder}: no episodes, or no nearmiss_*.csv for them (a player built before the near-miss meter?)")
    return os.path.basename(os.path.normpath(folder)), rows, drives


def report(name, rows, drives):
    km = sum(d["drive"]["km"] for d in drives.values())
    print(f"\n{name}: {len(rows)} drives, {km:.1f} km" +
          (f"   ATTENTION: {len(rows) - len(drives)} drives without a line" if len(drives) < len(rows) else ""))
    for text, f in MEASURES:
        n = sum(f(d) for d in drives.values())
        print(f"  {text:42s} {n:5.0f}  {n / km:6.2f} per km   in {sum(f(d) > 0 for d in drives.values())} drives")

    events = [e for d in drives.values() for e in d["event"]]
    near = [e for e in events if ours(e) and beyond(e, LIMITS)]
    print("  with whom (near, serious):  " + ", ".join(
        f"{kind} {n} ({sum(1 for e in near if e['class'] == kind and beyond(e, SERIOUS))})" for kind, n in Counter(e["class"] for e in near).most_common()))
    near = [e for e in near if road_user(e)]
    print("  how they met:  " + ", ".join(f"{g} {n}" for g, n in Counter(e["geometry"] for e in near).most_common()) +
          "   who would have to brake:  " + ", ".join(f"{w} {n}" for w, n in Counter(e["who_brakes"] for e in near if e["who_brakes"]).most_common()))
    print("  they touched:  " + f"{sum(1 for e in near if e['gap'] is not None and e['gap'] <= 0.02)}")
    print("  the same with other limits, per km (ttc counts only when more than 2 m/s2 would be needed):")
    for key, values in (("ttc", (1.0, 1.5, 2.0, 3.0)), ("pet", (1.0, 1.5, 2.0, 3.0)), ("decel", (2.5, 3.0, 4.0, 4.5)), ("gap", (0.1, 0.2, 0.3, 0.5))):
        print(f"    {key:6s}" + "   ".join(
            f"{v:g}: {sum(1 for e in events if road_user(e) and key in beyond(e, {**LIMITS, key: v})) / km:.2f}" for v in values))
    places = Counter((round(e["x"] / 10) * 10, round(e["z"] / 10) * 10) for e in near)
    print("  most in one place (10 m):  " + ", ".join(f"({x:.0f}, {z:.0f}) {n}" for (x, z), n in places.most_common(5)))

    passes = [p for d in drives.values() for p in d["pass"]]
    fast = [p for p in passes if p["v_us"] >= 10 / 3.6]
    if passes:
        print(f"  passes under 1 m: {len(passes)}, middle gap {middle(p['gap'] for p in passes):.2f} m at {3.6 * middle(p['v_us'] for p in passes):.0f} km/h; "
              f"at 10 km/h or more {len(fast)}, under 0.5 m {sum(1 for p in fast if p['gap'] < 0.5)}, under 0.3 m {sum(1 for p in fast if p['gap'] < 0.3)}")
    entries = [j for d in drives.values() for j in d["junction"]]
    ahead = [j for j in entries if j["backwards"] == "0"]
    red = [j for j in ahead if j["light"] == "Red"]
    print(f"  into a junction: {len(ahead)} times, {len(red)} on red ({sum(1 for j in red if j['light_s'] > 2)} more than 2 s after it came on), "
          f"{sum(1 for j in ahead if j['light'] == 'Amber')} on amber, {sum(1 for j in ahead if j['answer'].startswith('no'))} although the last answer was no, "
          f"{sum(1 for j in ahead if j['place'] == '0')} without a place in the box; {len(entries) - len(ahead)} backwards")


def compare(first, second):
    """Second minus first on the seeds both have, drawing whole drives again."""
    (name_a, _, a), (name_b, _, b) = first, second
    seeds = sorted(set(a) & set(b), key=int)
    print(f"\n{name_b} minus {name_a}, {len(seeds)} seeds both have")
    if not seeds:
        return
    dice = random.Random(174)
    draws = [Counter(dice.choices(range(len(seeds)), k=len(seeds))) for _ in range(DRAWS)]
    km_a, km_b = [a[s]["drive"]["km"] for s in seeds], [b[s]["drive"]["km"] for s in seeds]
    total = [(sum(km_a[i] * n for i, n in draw.items()), sum(km_b[i] * n for i, n in draw.items())) for draw in draws]
    for text, f in MEASURES:
        x, y = [f(a[s]) for s in seeds], [f(b[s]) for s in seeds]
        spread = sorted(sum(y[i] * n for i, n in draw.items() if y[i]) / max(1e-9, kb) - sum(x[i] * n for i, n in draw.items() if x[i]) / max(1e-9, ka)
                        for draw, (ka, kb) in zip(draws, total))
        low, high = spread[int(0.025 * DRAWS)], spread[int(0.975 * DRAWS) - 1]
        old, new = rate(a, seeds, f), rate(b, seeds, f)
        print(f"  {text:42s} {old:6.2f} -> {new:6.2f} per km   {new - old:+6.2f}  [{low:+.2f}, {high:+.2f}]   "
              f"{'more' if low > 0 else 'fewer' if high < 0 else 'no difference shown'}")
    print("  (Each line stands for itself: of twenty such lines one shows a difference by luck alone.)")


if __name__ == "__main__":
    if not 2 <= len(sys.argv) <= 3:
        sys.exit(__doc__)
    runs = [load(name) for name in sys.argv[1:]]
    for run in runs:
        report(*run)
    if len(runs) == 2:
        compare(*runs)
