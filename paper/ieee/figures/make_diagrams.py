"""Architecture and control-loop diagrams for the IEEE paper.

Drawn at the exact printed size (IEEE two-column: text width 7.16 in, column width 3.5 in), so a
font size of 11 here is 11 pt on the page. Run: python make_diagrams.py (needs matplotlib).
"""
import os
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import FancyBboxPatch

HERE = os.path.dirname(os.path.abspath(__file__))
plt.rcParams.update({"font.family": "serif", "font.serif": ["Times New Roman", "DejaVu Serif"],
                     "pdf.fonttype": 42})
FS = 11          # every label: 11 pt minimum
INK = "#1f2a44"
FILL = {"sim": "#eef3fb", "per": "#fbeeee", "dec": "#eaf6f2", "exe": "#f4f1fa", "eval": "#fdf6e6"}


def box(ax, x, y, w, h, title, body="", fill="#ffffff"):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0,rounding_size=0.06",
                                fc=fill, ec=INK, lw=1.0))
    if body:
        ax.text(x + w / 2, y + h - 0.08, title, ha="center", va="top", fontsize=FS, weight="bold", color=INK)
        ax.text(x + w / 2, y + h - 0.29, body, ha="center", va="top", fontsize=FS, color=INK, linespacing=1.05)
    else:
        ax.text(x + w / 2, y + h / 2, title, ha="center", va="center", fontsize=FS, weight="bold", color=INK)


def group(ax, x, y, w, h, label, fill):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0,rounding_size=0.08",
                                fc=fill, ec="#8a94a6", lw=0.8))
    ax.text(x + 0.08, y + h - 0.05, label, ha="left", va="top", fontsize=FS, weight="bold", color="#4a5568")


def arrow(ax, x0, y0, x1, y1):
    ax.annotate("", xy=(x1, y1), xytext=(x0, y0),
                arrowprops=dict(arrowstyle="-|>", color=INK, lw=1.0, shrinkA=0, shrinkB=0, mutation_scale=10))


def architecture():
    W, H = 7.16, 3.90
    fig = plt.figure(figsize=(W, H))
    ax = fig.add_axes([0, 0, 1, 1])
    ax.set_xlim(0, W); ax.set_ylim(0, H); ax.axis("off")
    gh, bh = 1.18, 0.80           # group and box heights
    rows = [H - 0.04 - gh, H - 0.16 - 2 * gh, H - 0.28 - 3 * gh]
    by = [r + 0.08 for r in rows]

    group(ax, 0.04, rows[0], 3.40, gh, "Simulation (Unity Test Town)", FILL["sim"])
    box(ax, 0.14, by[0], 1.56, bh, "Town", "code-generated roads,\n3x3 junctions, market")
    box(ax, 1.80, by[0], 1.56, bh, "Road users", "56 traffic agents,\npeople, cows, obstacles")
    group(ax, 3.56, rows[0], 3.56, gh, "Perception", FILL["per"])
    box(ax, 3.66, by[0], 1.62, bh, "Ground truth", "leader, lanes,\njunction, 7 rays")
    box(ax, 5.38, by[0], 1.64, bh, "YOLOv8-L", "/detect on frames,\nP 83.9%, R 67.8%")

    group(ax, 0.04, rows[1], 7.08, gh, "Decision layer (one per drive mode)", FILL["dec"])
    box(ax, 0.14, by[1], 2.20, bh, "PPO policy", "43 obs -> sideways\noffset and speed")
    box(ax, 2.46, by[1], 2.20, bh, "LLM planner", "follow, overtake, wait,\ncreep or yield")
    box(ax, 4.78, by[1], 2.24, bh, "Rule autopilot", "overtaking and\njunction rules")

    group(ax, 0.04, rows[2], 7.08, gh, "Execution and safety", FILL["exe"])
    box(ax, 0.14, by[2], 2.20, bh, "Steering and speed", "pure pursuit 6-14 m,\nIDM car following")
    box(ax, 2.46, by[2], 2.20, bh, "Safety layer", "shield, rule hand-over,\nroad clamp")
    box(ax, 4.78, by[2], 2.24, bh, "Recovery", "back off when wedged,\nnarrow-street give-way")

    mid0 = by[0] + bh / 2
    arrow(ax, 3.44, mid0, 3.66, mid0)
    arrow(ax, 4.47, rows[0], 4.47, rows[0] - 0.12)
    for xc in (1.24, 3.56, 5.90):
        arrow(ax, xc, by[1], xc, rows[1] - 0.12)
    fig.savefig(os.path.join(HERE, "architecture.pdf"))
    fig.savefig(os.path.join(HERE, "architecture.png"), dpi=200)


def control_loop():
    W, H = 3.5, 3.95
    fig = plt.figure(figsize=(W, H))
    ax = fig.add_axes([0, 0, 1, 1])
    ax.set_xlim(0, W); ax.set_ylim(0, H); ax.axis("off")
    x, w, h = 0.30, 2.90, 0.60
    rows = [("Observe", "43 values every 0.1 s"),
            ("PPO policy", "sideways offset, speed"),
            ("Parked ahead or stalled?", "yes: overtaking rule drives"),
            ("Pure pursuit + IDM", "steer and accelerate"),
            ("Safety layer", "brake if gap < 1.2 m")]
    ys = [3.30, 2.51, 1.72, 0.93, 0.14]
    fills = [FILL["per"], FILL["dec"], FILL["eval"], FILL["exe"], FILL["exe"]]
    for (t, b), y, f in zip(rows, ys, fills):
        box(ax, x, y, w, h, t, b, fill=f)
    for y0, y1 in zip(ys[:-1], ys[1:]):
        arrow(ax, x + w / 2, y0, x + w / 2, y1 + h)
    ax.annotate("", xy=(x, ys[0] + h / 2), xytext=(x, ys[-1] + h / 2),
                arrowprops=dict(arrowstyle="-|>", color=INK, lw=1.0, mutation_scale=10,
                                connectionstyle="bar,fraction=-0.08"))
    fig.savefig(os.path.join(HERE, "control_loop.pdf"))
    fig.savefig(os.path.join(HERE, "control_loop.png"), dpi=200)


if __name__ == "__main__":
    architecture()
    control_loop()
    print("ok")
