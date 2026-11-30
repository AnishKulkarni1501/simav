"""Project graphs from real training logs, plus the scenario overview figure.

    DetectionServer\\venv-gpu\\Scripts\\python docs\\review2\\make_graphs.py
Reads docs/review2/data/rl_scalars.json (exported from the TensorBoard logs of results/ppo_tac
(tactical control) and results/ppo_v3 (direct control)); writes PNGs into docs/review2/figures/.
"""
import json
import os

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
from matplotlib.patches import FancyBboxPatch

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "figures")
INK, GREY, TEAL, SLATE, RED, BLUE, AMBER = "#1F2A44", "#6B7280", "#2A9D8F", "#7A8494", "#C8102E", "#1F4E9C", "#E09F3E"
plt.rcParams.update({"font.family": "Arial", "font.size": 10, "axes.edgecolor": "#9CA3AF", "axes.labelcolor": GREY,
                     "xtick.color": GREY, "ytick.color": GREY})

data = json.load(open(os.path.join(HERE, "data", "rl_scalars.json")))
RUNS = {"ppo_tac": ("Tactical control (lateral offset + speed)", TEAL), "ppo_v3": ("Direct control (steer + accel)", SLATE)}
ENDS = ["reached_B", "hit_road_user", "hit_object", "off_road", "stuck_behind_parked", "stalled", "timeout"]


def series(run, tag):
    pts = data[run].get(tag, [])
    return np.array([p[0] for p in pts], float), np.array([p[1] for p in pts], float)


def smooth(y, k=15):
    k = max(1, min(k, len(y)))
    pad = np.pad(y, (k // 2, k - 1 - k // 2), mode="edge")
    return np.convolve(pad, np.ones(k) / k, mode="valid")


def windows(run, width=150_000, total=3_000_000):
    """Share of episode endings per training window (counts per PPO update summed per window)."""
    edges = np.arange(0, total + width, width)
    counts = {k: np.zeros(len(edges) - 1) for k in ENDS + ["passed_obstacle"]}
    for k in counts:
        for step, value in data[run].get("episode_end/" + k, []):
            i = min(int(step // width), len(edges) - 2)
            counts[k][i] += value
    n = sum(counts[k] for k in ENDS)
    n[n == 0] = 1
    mids = (edges[:-1] + edges[1:]) / 2
    return mids, {k: 100 * counts[k] / n for k in counts}


def style(ax, title):
    ax.set_title(title, loc="left", fontsize=12, color=INK, fontweight="bold")
    for side in ("top", "right"):
        ax.spines[side].set_visible(False)
    ax.grid(axis="y", color="#E5E7EB")
    ax.set_axisbelow(True)
    ax.xaxis.set_major_formatter(matplotlib.ticker.FuncFormatter(lambda v, _: f"{v / 1e6:.1f}M"))


def save(fig, name):
    fig.savefig(os.path.join(OUT, name), bbox_inches="tight", facecolor="white", pad_inches=0.1, dpi=200)
    plt.close(fig)
    print("wrote", name)


# 1. Learning curve -------------------------------------------------------------------------------
def learning_curve():
    fig, (a, b) = plt.subplots(1, 2, figsize=(12, 4.0), gridspec_kw={"wspace": 0.25})
    for run, (label, color) in RUNS.items():
        x, y = series(run, "episode/return")
        a.plot(x, y, color=color, alpha=0.18, lw=0.8)
        a.plot(x, smooth(y), color=color, lw=2.2, label=label)
        x, y = series(run, "episode/length")
        b.plot(x, smooth(y) * 0.1, color=color, lw=2.2, label=label)
    style(a, "Mean episode return")
    a.set_xlabel("training decisions")
    a.set_ylabel("return per episode")
    a.axhline(0, color="#9CA3AF", lw=0.8)
    a.legend(frameon=False, fontsize=9, loc="lower right")
    style(b, "Mean episode length")
    b.set_xlabel("training decisions")
    b.set_ylabel("seconds driven per episode")
    fig.text(0.5, -0.04, "PPO with behaviour-cloning warm start, 4 parallel Unity players, 3M decisions per run "
             "(thin line: per update; thick: moving average of 15 updates).", ha="center", fontsize=9, color=GREY)
    save(fig, "graph_learning_curve.png")


# 2. How episodes end during training (tactical policy) ----------------------------------------------
def outcomes_over_training():
    mids, share = windows("ppo_tac")
    order = [("reached_B", "Reached B", TEAL), ("timeout", "Time limit", "#A7B4C2"), ("stalled", "Stalled", AMBER),
             ("hit_road_user", "Hit road user", RED), ("hit_object", "Hit object", "#E57373"),
             ("stuck_behind_parked", "Stuck behind parked car", "#5B4B8A"), ("off_road", "Off road", INK)]
    fig, ax = plt.subplots(figsize=(12, 4.4))
    ax.stackplot(mids, [share[k] for k, _, _ in order], labels=[l for _, l, _ in order], colors=[c for _, _, c in order], alpha=0.9)
    ax.plot(mids, share["passed_obstacle"], color="white", lw=3.2)
    ax.plot(mids, share["passed_obstacle"], color=INK, lw=1.6, ls="--", label="Passed a parked car (per episode)")
    style(ax, "Tactical PPO policy: how training episodes end")
    ax.set_xlim(mids[0], mids[-1])
    ax.set_ylim(0, 100)
    ax.set_ylabel("% of episodes (150k-decision windows)")
    ax.set_xlabel("training decisions")
    ax.legend(frameon=False, fontsize=8.8, loc="upper left", bbox_to_anchor=(1.01, 1.0))
    save(fig, "graph_outcomes_over_training.png")


# 3. Tactical vs direct over training ----------------------------------------------------------------
def tactical_vs_direct():
    fig, axes = plt.subplots(1, 3, figsize=(13, 3.8), gridspec_kw={"wspace": 0.28})
    panels = [("stuck_behind_parked", "Stuck behind a parked car"), ("passed_obstacle", "Passed a parked car"), ("reached_B", "Reached destination B")]
    for ax, (key, title) in zip(axes, panels):
        for run, (label, color) in RUNS.items():
            mids, share = windows(run)
            ax.plot(mids, share[key], color=color, lw=2.2, marker="o", ms=3, label=label)
            ax.annotate(f"{share[key][-1]:.0f}%", (mids[-1], share[key][-1]), xytext=(6, 0), textcoords="offset points",
                        fontsize=9, color=color, va="center", fontweight="bold")
        style(ax, title)
        ax.set_ylim(0, max(70, ax.get_ylim()[1]))
        ax.set_xlabel("training decisions")
    axes[0].set_ylabel("% of episodes")
    axes[0].legend(frameon=False, fontsize=8.6, loc="upper right")
    save(fig, "graph_tactical_vs_direct.png")


# 4. Scenario overview --------------------------------------------------------------------------------
SCEN = [
    ("S1", "Straight road, light traffic", "Four-lane roads between junctions", "Reach segment end in lane", "Collision, off-road, timeout", "Road"),
    ("S2", "Curved road / junction turns", "Turns at the 3x3 junction grid", "Complete turn on route", "Off-road, wrong turn", "Road"),
    ("S3", "Dense mixed traffic", "Central blocks: cars, autos, bikes, buses", "Reach end, no collision", "Collision, deadlock > 60 s", "Traffic"),
    ("S4", "Motorcycle cut-in", "Scenario director event", "Brake / yield, no collision", "Collision, near miss", "Traffic"),
    ("S5", "Sudden braking ahead", "Autorickshaw / bus stopping", "Stop or pass safely", "Rear-end collision", "Traffic"),
    ("S6", "Pedestrian crossing", "Jaywalkers; person behind a stopped bus", "Stop before their path", "Contact, near miss", "People"),
    ("S7", "Restricted space", "Market stalls, construction zone, narrow street", "Pass obstacle or wait safely", "Collision, stuck > 60 s", "Hazard"),
    ("S8", "Obstacles on the road", "Broken-down car, potholes, speed breakers, cows", "Slow / stop / pass as required", "Collision, no slow-down", "Hazard"),
    ("S9", "Junction control", "Working, broken and no signals", "Stop on red, turn when clear", "Red-light entry, collision", "Junction"),
]
CAT = {"Road": BLUE, "Traffic": AMBER, "People": RED, "Hazard": "#5B4B8A", "Junction": TEAL}


def scenarios():
    fig, ax = plt.subplots(figsize=(14, 9.6))
    ax.set_xlim(0, 14)
    ax.set_ylim(0, 9.6)
    ax.axis("off")
    w, h, gx, gy = 4.4, 2.0, 0.25, 0.28
    for i, (sid, name, where, ok, fail, cat) in enumerate(SCEN):
        r, c = divmod(i, 3)
        x, y = 0.15 + c * (w + gx), 9.35 - (r + 1) * h - r * gy
        col = CAT[cat]
        ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0.02,rounding_size=0.08", fc="white", ec=col, lw=1.6))
        ax.add_patch(FancyBboxPatch((x, y + h - 0.52), w, 0.52, boxstyle="round,pad=0.02,rounding_size=0.08", fc=col, ec=col, lw=1.6))
        ax.text(x + 0.15, y + h - 0.26, f"{sid}  {name}", color="white", fontsize=11.5, fontweight="bold", va="center")
        ax.text(x + w - 0.15, y + h - 0.26, cat, color="white", fontsize=8.5, va="center", ha="right")
        ax.text(x + 0.15, y + h - 0.78, where, color=INK, fontsize=9.4, va="center")
        ax.text(x + 0.15, y + h - 1.17, "Success:", color=TEAL, fontsize=9, va="center", fontweight="bold")
        ax.text(x + 0.95, y + h - 1.17, ok, color=INK, fontsize=9, va="center")
        ax.text(x + 0.15, y + h - 1.55, "Failure:", color=RED, fontsize=9, va="center", fontweight="bold")
        ax.text(x + 0.95, y + h - 1.55, fail, color=INK, fontsize=9, va="center")
    strips = [
        ("Along the 1.3 km route (8 goals)", "working signal, broken signal, uncontrolled junctions, wrong-way scooter, broken-down car in the lane, potholes, "
         "speed breakers, market stalls, construction zone with a closed lane, narrow street with cars parked both sides, car reversing out of a driveway, jaywalkers, cows, dogs"),
        ("Scenario director (staged near the ego car)", "motorcycle cut-ins, sudden stops ahead, ambulance approaching from behind (logged per trial)"),
        ("RL training curriculum", "random start points along the route; 30% of episodes start just before a parked obstacle to practise passing"),
    ]
    y = 2.3
    for title, text in strips:
        ax.text(0.2, y, title, fontsize=10.5, fontweight="bold", color=INK, va="top")
        import textwrap
        lines = textwrap.wrap(text, 118)
        ax.text(4.1, y, chr(10).join(lines), fontsize=9.3, color=INK, va="top", linespacing=1.3)
        y -= 0.24 * len(lines) + 0.28
    save(fig, "scenarios.png")


# 5. Results table for the whole project ------------------------------------------------------------
RESULTS = [
    ("A. Perception (object detection)", ["Model / setting", "Data", "Result", "", "", "Notes"], [
        ["YOLOv5m fine-tuned on IDD", "IDD validation split", "mAP@0.5 0.422, mAP@0.5:0.95 0.226, P 0.559, R 0.342", "", "", "50 epochs, 640 px, 6 classes"],
        ["YOLOv8-L (COCO), deployed", "106 simulated frames", "precision 80.5%, recall 62.8%", "", "", "class-compatible matching, IoU 0.5"],
        ["YOLOv8-L, exact classes", "106 simulated frames", "precision 50.3%, recall 39.2%", "", "", "label must match exactly"],
        ["YOLOv8-L, confidence >= 0.5", "106 simulated frames", "precision 89.2%, recall 49.6%", "", "", "fewer false alarms, more misses"],
        ["Recall by distance", "106 simulated frames", "68.9% / 57.4% / 53.8%", "", "", "0-20 m / 20-40 m / 40 m+"],
        ["Recall by class", "106 simulated frames", "car 91%, bus 100%, autorickshaw 83%", "", "", "motorcycle 73%, cow 55%, person 42%"],
    ]),
    ("B. RL training: outcomes of the last 300k decisions (% of episodes)", ["Outcome", "PPO tactical", "PPO direct", "", "", "Meaning"], [
        ["Reached B", "35.0%", "29.7%", "", "", "completed the route segment"],
        ["Passed a parked car", "60.5%", "31.9%", "", "", "got fully round a parked / broken-down car"],
        ["Stuck behind parked car", "0.8%", "29.0%", "", "", "waited > 12 s instead of passing"],
        ["Hit road user / object", "19.4% / 4.8%", "20.3% / 4.5%", "", "", "episode ends on contact"],
        ["Stalled / time limit", "13.5% / 26.5%", "0.4% / 15.6%", "", "", "stopped 20 s with way clear / 6000 steps"],
        ["Off road", "0.0%", "0.4%", "", "", "more than 4 m off the road"],
    ]),
    ("C. Closed-loop drive tests in Unity (headless)", ["Driver", "Route", "Reached B", "Time (mean ± sd) / distance", "Collisions", "Notes"], [
        ["PPO + overtaking rule (current)", "Single road (168 m)", "3 / 3", "48 ± 1 s", "0", "rule took over once per run"],
        ["PPO + overtaking rule (current)", "Narrow street (204 m)", "3 / 3", "71 ± 10 s", "0", "rule took over once per run"],
        ["PPO + overtaking rule (current)", "Full route (1,317 m)", "3 / 3", "474 ± 68 s", "0", "rule took over 9-23 times per run"],
        ["PPO tactical policy alone", "Single road (168 m)", "0 / 3", "52 m driven", "0", "stops at the first parked car"],
        ["PPO tactical policy alone", "Narrow street (204 m)", "0 / 3", "40 m driven", "0", "stops at the first parked car"],
        ["PPO tactical policy alone", "Full route (1,317 m)", "0 / 2", "54 m driven", "0", "stops at the first parked car"],
        ["Rule-based autopilot (expert)", "Single road (168 m)", "2 / 2", "48 s", "0", "same code as the PPO executor"],
        ["Rule-based autopilot (expert)", "Narrow street (204 m)", "2 / 2", "61 ± 2 s", "0", "street lined with parked cars"],
        ["Rule-based autopilot (expert)", "Full route (1,317 m)", "2 / 2", "427 ± 29 s", "0", "8 goals, 56 traffic agents"],
        ["LLM tactical planner", "Single road (168 m)", "4 / 4", "69 ± 12 s", "0", "Groq gpt-oss-20b"],
        ["LLM tactical planner", "Full route (1,317 m)", "1 / 2", "564 s", "0", "other run stopped 208 m short"],
    ]),
    ("D. System performance", ["Component", "Measure", "Value", "", "", "Notes"], [
        ["DetectionServer /detect", "latency per frame", "~170 ms", "", "", "YOLOv8-L FP16 on RTX 3050 6 GB"],
        ["LLM planner /plan", "latency per decision", "~2 s (Groq)", "", "", "Gemini timed out at ~11 s, kept as fallback"],
        ["PPO training", "throughput", "~175 decisions/s", "", "", "4 headless Unity players; 3M decisions in ~5 h"],
        ["Behaviour cloning", "expert data", "35,986 steps", "", "", "4 demo files from the rule-based autopilot"],
    ]),
]


def results_table():
    widths = [3.3, 2.45, 1.45, 2.9, 1.25, 4.25]
    total = sum(widths)
    row_h, head_h, title_h, gap = 0.36, 0.38, 0.42, 0.22
    height = sum(title_h + head_h + row_h * len(rows) + gap for _, _, rows in RESULTS) + 0.1
    fig, ax = plt.subplots(figsize=(total * 0.86, height * 0.86))
    ax.set_xlim(0, total)
    ax.set_ylim(0, height)
    ax.axis("off")
    y = height - 0.05
    for title, header, rows in RESULTS:
        ax.text(0.02, y - title_h / 2, title, fontsize=11.5, fontweight="bold", color=INK, va="center")
        y -= title_h
        # merge empty header columns into the previous one
        spans = []
        for i, h in enumerate(header):
            if h == "" and spans:
                spans[-1][1] += widths[i]
            else:
                spans.append([sum(widths[:i]), widths[i], i])
        ax.add_patch(plt.Rectangle((0, y - head_h), total, head_h, fc=BLUE, ec="none"))
        for x0, w, i in spans:
            ax.text(x0 + 0.08, y - head_h / 2, header[i], color="white", fontsize=9.2, fontweight="bold", va="center")
        y -= head_h
        for r, row in enumerate(rows):
            ax.add_patch(plt.Rectangle((0, y - row_h), total, row_h, fc="#EEF3FF" if r % 2 == 0 else "white", ec="none"))
            highlight = "current" in row[0]
            for x0, w, i in spans:
                ax.text(x0 + 0.08, y - row_h / 2, row[i], fontsize=8.9, va="center",
                        color=INK, fontweight="bold" if (i == 0 or highlight) else "normal")
            y -= row_h
        ax.plot([0, total], [y, y], color="#C9D3E6", lw=0.8)
        y -= gap
    save(fig, "results_table.png")


if __name__ == "__main__":
    learning_curve()
    outcomes_over_training()
    tactical_vs_direct()
    scenarios()
    results_table()
