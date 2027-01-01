"""Who held up our car in the validation runs? Reads the jams_<pid>.csv files next to the episodes; what the causes
and roots in them mean is written at the top of Assets/Scripts/Traffic/JamMeter.cs.

Usage:
  python RL/jam_report.py <result folder, or run name under results/validation> ...
"""

import csv
import glob
import os
import sys
from collections import Counter, defaultdict

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ppo_validate import VALIDATION_DIR, read_episodes  # noqa: E402

CAUSES = ["signal", "driver", "shared", "traffic", "other"]
LONG = 20.0   # seconds; a timeout counts as stuck from there on too
TOP = 10


def read_jams(folder, seeds):
    """The lines about finished drives (a run that was stopped leaves some about others)."""
    jams = []
    for path in sorted(glob.glob(os.path.join(folder, "jams_*.csv"))):
        with open(path, encoding="utf-8", errors="replace", newline="") as f:
            jams += [jam for jam in csv.DictReader(f) if jam["seed"] in seeds]
    for jam in jams:
        jam["seconds"] = float(jam["seconds"])
        jam["place"] = f"({round(float(jam['x']), -1):.0f}, {round(float(jam['z']), -1):.0f})"
    return jams


def top(title, jams, key):
    """The keys that cost most time, with how often and why."""
    groups = defaultdict(list)
    for jam in jams:
        groups[jam[key]].append(jam)
    print(f"  {title}")
    for name, group in sorted(groups.items(), key=lambda g: -sum(j["seconds"] for j in g[1]))[:TOP]:
        why = ", ".join(f"{root} {n}" for root, n in Counter(j["root"] for j in group).most_common(3))
        print(f"    {sum(j['seconds'] for j in group) / 60:6.1f} min in {len(group):3d}  {name}   ({why})")


def report(folder):
    rows = read_episodes(folder)
    jams = read_jams(folder, {row["seed"] for row in rows})
    print(f"\n{os.path.basename(folder)}: {len(rows)} drives, {sum(float(r['seconds']) for r in rows) / 60:.0f} min")
    if not glob.glob(os.path.join(folder, "jams_*.csv")):
        print("  no jams_*.csv: nobody stood for 3 s, or the player was built before the jam meter")
        return
    ours = [jam for jam in jams if jam["kind"] == "car"]
    circles = [jam for jam in jams if jam["kind"] == "scripted"]

    # What each timeout ended in: the jam still going on at that moment, if any.
    last = {jam["seed"]: jam for jam in ours if jam["ended"] == "drive"}
    timeouts = [row["seed"] for row in rows if row["outcome"] == "timeout"]
    ends = defaultdict(list)
    for seed in timeouts:
        ends[last[seed]["cause"] if seed in last else "moving"].append(seed)

    print(f"  {'cause':<10}{'stood, min':>11}{'jams':>7}{f'of {LONG:.0f} s+':>10}{'timeouts ended in it':>22}")
    for cause in CAUSES:
        group = [jam for jam in ours if jam["cause"] == cause]
        print(f"  {cause:<10}{sum(j['seconds'] for j in group) / 60:11.1f}{len(group):7d}"
              f"{sum(j['seconds'] >= LONG for j in group):10d}{len(ends[cause]):22d}")
    print(f"  {'all':<10}{sum(j['seconds'] for j in ours) / 60:11.1f}{len(ours):7d}"
          f"{sum(j['seconds'] >= LONG for j in ours):10d}{len(timeouts):22d}   ({len(ends['moving'])} of them not standing)")

    roots = Counter()
    for jam in ours:
        for part in filter(None, jam["roots"].split(";")):
            root, seconds = part.rsplit(" ", 1)
            roots[root] += float(seconds)
    print("  minutes by root: " + ", ".join(f"{root} {seconds / 60:.1f}" for root, seconds in roots.most_common()))

    if timeouts:
        print("  timeouts:")
        for cause, seeds in sorted(ends.items(), key=lambda e: -len(e[1])):
            for seed in seeds:
                jam = last.get(seed)
                print(f"    {seed}  {cause:<8}" + (f"{jam['seconds']:6.1f} s at {jam['place']}: {jam['chain']}" if jam else ""))
    # Red lights are where they are; everything else is worth a look.
    blocked = [jam for jam in ours if jam["cause"] != "signal"]
    if blocked:
        top("who held us up (without red lights):", blocked, "actor")
        top("where (to 10 m; without red lights):", blocked, "place")

    print(f"  circles of scripted vehicles, over 10 s: {len(circles)} in {len({c['seed'] for c in circles})} drives, "
          f"{sum(c['seconds'] for c in circles) / 60:.1f} min")
    for circle in sorted(circles, key=lambda c: -c["seconds"])[:TOP]:
        print(f"    {circle['seconds']:6.1f} s  seed {circle['seed']} from {circle['start']} s at {circle['place']}: {circle['chain']}")


if __name__ == "__main__":
    if len(sys.argv) < 2 or sys.argv[1].startswith("-"):
        raise SystemExit(__doc__)
    for name in sys.argv[1:]:
        path = os.path.abspath(name if os.path.isdir(name) else os.path.join(VALIDATION_DIR, name))
        if not os.path.isdir(path):
            raise SystemExit(f"No such folder: {path}")
        report(path)
