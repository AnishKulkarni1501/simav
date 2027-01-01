"""Diagrams and charts for the Progress Review #2 deck and report (run with DetectionServer/venv-gpu python).

    DetectionServer\\venv-gpu\\Scripts\\python docs\\review2\\make_figures.py
Writes PNGs into docs/review2/figures/.
"""
import os

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import FancyBboxPatch, Ellipse

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "figures")
os.makedirs(OUT, exist_ok=True)

INK = "#1F2A44"
BLUE = "#1F4E9C"
RED = "#C8102E"
TEAL = "#2A9D8F"
GREY = "#6B7280"
FILL = {"unity": "#E8F0FC", "python": "#FDECEC", "cloud": "#FFF4E0", "train": "#E6F5F2", "plain": "#F3F4F6"}
plt.rcParams.update({"font.family": "Arial", "font.size": 10, "axes.edgecolor": GREY})


def canvas(w, h):
    fig, ax = plt.subplots(figsize=(w, h), dpi=200)
    ax.set_xlim(0, w)
    ax.set_ylim(0, h)
    ax.axis("off")
    return fig, ax


def box(ax, x, y, w, h, title, lines=(), fill="plain", title_size=10.5, line_size=8.6, edge=INK, dashed=False):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0.02,rounding_size=0.08",
                                fc=FILL.get(fill, fill), ec=edge, lw=1.1, ls="--" if dashed else "-"))
    ax.text(x + w / 2, y + h - 0.2, title, ha="center", va="top", fontsize=title_size, fontweight="bold", color=INK)
    for i, line in enumerate(lines):
        ax.text(x + 0.12, y + h - 0.55 - i * 0.26, line, ha="left", va="top", fontsize=line_size, color=INK)


def group(ax, x, y, w, h, label, fill):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0.02,rounding_size=0.12",
                                fc=FILL[fill], ec=GREY, lw=1.0, alpha=0.55))
    ax.text(x + 0.15, y + h - 0.12, label, ha="left", va="top", fontsize=11.5, fontweight="bold", color=GREY)


def arrow(ax, x1, y1, x2, y2, label="", color=INK, both=False, dashed=False, label_offset=(0, 0.12), size=8.2, rad=0.0):
    ax.annotate("", xy=(x2, y2), xytext=(x1, y1),
                arrowprops=dict(arrowstyle="<|-|>" if both else "-|>", color=color, lw=1.2,
                                ls="--" if dashed else "-", shrinkA=2, shrinkB=2,
                                connectionstyle=f"arc3,rad={rad}"))
    if label:
        ax.text((x1 + x2) / 2 + label_offset[0], (y1 + y2) / 2 + label_offset[1], label, ha="center", va="bottom",
                fontsize=size, color=color, bbox=dict(fc="white", ec="none", pad=0.6, alpha=0.9))


def save(fig, name):
    fig.savefig(os.path.join(OUT, name), bbox_inches="tight", facecolor="white", pad_inches=0.08)
    plt.close(fig)
    print("wrote", name)


# ------------------------------------------------------------------ architecture
def architecture():
    fig, ax = canvas(14, 7.4)
    group(ax, 0.2, 0.25, 7.3, 6.9, "Unity 6 simulation (C#)", "unity")
    group(ax, 7.8, 2.65, 3.5, 4.5, "Python services (FastAPI, GPU)", "python")
    group(ax, 11.6, 4.35, 2.2, 2.8, "Cloud LLMs", "cloud")
    group(ax, 7.8, 0.25, 6.0, 2.15, "RL training (PyTorch, ML-Agents API)", "train")

    box(ax, 0.45, 4.6, 3.3, 2.05, "Test Town (code-generated)",
        ["3x3 junction grid, 4-lane + narrow roads", "56 traffic agents (IDM, passing)", "pedestrians, cows, dogs", "scenario director, hazards"], "white")
    box(ax, 4.0, 4.6, 3.25, 2.05, "Traffic world registry",
        ["TrafficWorld: actors, hazards, zones", "JunctionControl / TrafficSignal", "StreetWalker, StaticObstacle", "ground-truth for evaluation"], "white")
    box(ax, 0.45, 1.95, 3.3, 2.35, "Ego car: CarsController",
        ["modes: Manual | Heuristic | LLM | RL", "route planner (RoadRoute, arcs)", "pure pursuit + IDM speed control", "safety shield (brake, caps)"], "white")
    box(ax, 4.0, 3.15, 3.25, 1.15, "LLMPlannerClient", ["event-triggered scene summary"], "white")
    box(ax, 4.0, 1.95, 3.25, 1.0, "CameraCapture + DetectionClient", ["640x360 JPEG every 0.15-0.3 s"], "white", line_size=8.2)
    box(ax, 0.45, 0.45, 6.8, 1.25, "CarRLAgent (ML-Agents 4.0, ONNX inference)",
        ["43 observations -> tactical action (lateral offset, speed)", "trained policy runs in Unity (Inference Engine)"], "white")

    box(ax, 8.05, 4.85, 3.0, 1.75, "/plan   llm_planner.py",
        ["prompt + JSON schema", "validation, provider fallback", "/drive (earlier key driver)"], "white")
    box(ax, 8.05, 2.9, 3.0, 1.6, "server.py  /detect",
        ["detector.py: YOLOv8-L, FP16", "class filter, tracker, thresholds"], "white")
    box(ax, 11.8, 5.65, 1.85, 0.9, "Groq", ["gpt-oss-20b"], "white", line_size=8)
    box(ax, 11.8, 4.55, 1.85, 0.9, "Gemini", ["3.5 Flash-Lite"], "white", line_size=8)

    box(ax, 8.05, 0.45, 2.75, 1.55, "ppo_train.py",
        ["clipped PPO + GAE", "BC warm start (demos)"], "white")
    box(ax, 11.05, 0.45, 2.55, 1.55, "4 headless players",
        ["Builds/TestTownTrain", "~175 decisions/s"], "white")

    arrow(ax, 7.25, 3.9, 8.05, 5.6, both=True)
    ax.text(7.42, 4.95, "scene /\ndecision", ha="center", fontsize=8, color=INK)
    arrow(ax, 7.25, 2.45, 8.05, 3.6, both=True)
    ax.text(7.75, 2.55, "frames /\nboxes", ha="center", fontsize=8, color=INK)
    arrow(ax, 11.05, 6.05, 11.8, 6.1)
    arrow(ax, 11.05, 5.55, 11.8, 5.0)
    arrow(ax, 3.75, 3.7, 4.0, 3.7)
    arrow(ax, 2.1, 1.95, 2.1, 1.7, both=True)
    arrow(ax, 10.8, 1.2, 11.05, 1.2, both=True)
    arrow(ax, 8.05, 1.25, 7.25, 1.1, "ONNX policy", color=TEAL, label_offset=(0, 0.05))
    save(fig, "architecture.png")


# ------------------------------------------------------------------ class diagram
def uml_class(ax, x, y, w, name, attrs, methods, fill="white", stereo=None):
    line_h = 0.24
    h_name = 0.42 + (0.2 if stereo else 0)
    h = h_name + 0.12 + line_h * len(attrs) + 0.12 + line_h * len(methods) + 0.08
    top = y
    ax.add_patch(FancyBboxPatch((x, top - h), w, h, boxstyle="square,pad=0", fc=fill, ec=INK, lw=1.1))
    if stereo:
        ax.text(x + w / 2, top - 0.15, f"<<{stereo}>>", ha="center", va="top", fontsize=7.6, color=GREY, style="italic")
    ax.text(x + w / 2, top - (0.33 if stereo else 0.13), name, ha="center", va="top", fontsize=9.8, fontweight="bold", color=INK)
    y1 = top - h_name
    ax.plot([x, x + w], [y1, y1], color=INK, lw=0.9)
    for i, a in enumerate(attrs):
        ax.text(x + 0.08, y1 - 0.08 - i * line_h, a, ha="left", va="top", fontsize=7.8, color=INK, family="DejaVu Sans Mono")
    y2 = y1 - 0.12 - line_h * len(attrs)
    ax.plot([x, x + w], [y2, y2], color=INK, lw=0.9)
    for i, m in enumerate(methods):
        ax.text(x + 0.08, y2 - 0.08 - i * line_h, m, ha="left", va="top", fontsize=7.8, color=BLUE, family="DejaVu Sans Mono")
    return (x, top - h, w, h)


def class_diagram():
    fig, ax = canvas(14, 8.2)
    cc = uml_class(ax, 4.9, 8.0, 4.2, "CarsController", ["+ driveMode: DriveMode", "+ rlTactical: bool", "- route: RoadRoute", "- egoLateralTarget: float"],
                   ["+ SetDriveMode(mode)", "+ SetPlannerDecision(d)", "+ SetAgentTactical(lat, spd)", "+ GetExpertTacticalActions()", "- UpdateEgoAwareness()", "- PlanEgoLateral()"], FILL["unity"])
    rl = uml_class(ax, 0.2, 8.0, 3.9, "CarRLAgent : Agent", ["+ ObservationCount = 43", "+ obstacleStartShare"],
                   ["+ CollectObservations()", "+ OnActionReceived()", "+ Heuristic()  (expert demos)", "- AddStepReward()"], FILL["train"])
    lp = uml_class(ax, 9.9, 8.0, 3.9, "LLMPlannerClient", ["+ serverUrl", "- checkInInterval = 10 s"],
                   ["- BuildScene(): JSON", "- PostPlan() (coroutine)", "- BackOffAfterFailure()"], FILL["python"])
    rr = uml_class(ax, 0.2, 4.6, 3.9, "RoadRoute", ["- points, tangents", "- cumulative distances"],
                   ["+ Plan(start, goals, lane)", "+ LookaheadPoint(d)", "+ LateralError(p)", "+ TurnAngleAhead(d)"])
    tw = uml_class(ax, 4.9, 3.9, 4.2, "TrafficWorld", ["+ Actors: List<TrafficActor>", "+ Hazards, Zones, Junctions"],
                   ["+ FindLeader(...)", "+ CorridorClear(...)", "+ HazardAhead(...)", "+ ZoneSpeedLimit(p)"], FILL["plain"], stereo="static")
    ta = uml_class(ax, 9.9, 4.6, 3.9, "TrafficAgent", ["+ kind: ActorKind", "- path, lateral, speed"],
                   ["- Idm(...)", "- PlanLateral(...)", "- JunctionStopDistance()", "- HandleStuck()"])
    jc = uml_class(ax, 9.9, 1.75, 1.85, "JunctionControl", [], ["+ MayEnter()", "+ Release()"])
    sw = uml_class(ax, 11.95, 1.75, 1.85, "StreetWalker", ["+ mode"], ["- SidestepIfBlocked()"])
    dc = uml_class(ax, 0.2, 2.15, 1.85, "DetectionClient", [], ["- PostFrame()"], FILL["python"])
    so = uml_class(ax, 2.25, 2.15, 1.85, "StaticObstacle", ["+ kind"], [])

    def link(a, b, label="", style="-|>", dashed=False):
        ax.annotate("", xy=b, xytext=a, arrowprops=dict(arrowstyle=style, color=INK, lw=1.0, ls="--" if dashed else "-"))
        if label:
            ax.text((a[0] + b[0]) / 2, (a[1] + b[1]) / 2 + 0.06, label, fontsize=7.6, color=GREY, ha="center", va="bottom",
                    bbox=dict(fc="white", ec="none", pad=0.4))

    link((4.1, 6.9), (4.9, 6.9), "drives via", "-|>")
    link((9.9, 6.9), (9.1, 6.9), "decisions", "-|>")
    link((4.9, 4.9), (4.1, 4.2), "plans", "-|>")
    link((7.0, cc[1]), (7.0, 3.9), "queries", "-|>", dashed=True)
    link((9.9, ta[1] + ta[3] / 2), (9.1, ta[1] + ta[3] / 2), "registers", "-|>", dashed=True)
    link((10.8, ta[1]), (10.8, jc[1] + jc[3]), "", "-|>")
    link((12.85, ta[1]), (12.85, sw[1] + sw[3]), "", "-|>", dashed=True)
    link((so[0] + so[2], so[1] + so[3] / 2), (4.9, so[1] + so[3] / 2), "registers", "-|>", dashed=True)
    ax.text(0.2, 0.25, "Solid arrow: uses / controls.  Dashed: registers with or queries the shared TrafficWorld registry.",
            fontsize=8.5, color=GREY)
    save(fig, "class_diagram.png")


# ------------------------------------------------------------------ use case
def actor(ax, x, y, name):
    ax.add_patch(plt.Circle((x, y + 0.75), 0.16, fc="white", ec=INK, lw=1.2))
    ax.plot([x, x], [y + 0.59, y + 0.2], color=INK, lw=1.2)
    ax.plot([x - 0.25, x + 0.25], [y + 0.45, y + 0.45], color=INK, lw=1.2)
    ax.plot([x, x - 0.2], [y + 0.2, y - 0.1], color=INK, lw=1.2)
    ax.plot([x, x + 0.2], [y + 0.2, y - 0.1], color=INK, lw=1.2)
    ax.text(x, y - 0.25, name, ha="center", va="top", fontsize=9.5, fontweight="bold", color=INK)


def usecase(ax, x, y, text, w=3.1, h=0.6):
    ax.add_patch(Ellipse((x, y), w, h, fc=FILL["unity"], ec=INK, lw=1.0))
    ax.text(x, y, text, ha="center", va="center", fontsize=9, color=INK)


def use_case_diagram():
    fig, ax = canvas(13, 7.4)
    ax.add_patch(FancyBboxPatch((2.4, 0.3), 8.2, 6.8, boxstyle="round,pad=0.02,rounding_size=0.1", fc="white", ec=GREY, lw=1.1))
    ax.text(6.5, 6.95, "Indian-roads driving simulator", ha="center", va="top", fontsize=11.5, fontweight="bold", color=GREY)
    actor(ax, 0.9, 4.3, "Operator / presenter")
    actor(ax, 0.9, 1.1, "Researcher")
    actor(ax, 12.0, 4.4, "LLM provider")
    actor(ax, 12.0, 2.6, "Detection server")
    H = 1.55  # ellipse half width
    L, R = 4.4, 8.75
    cases = {
        "mode": (L, 6.3, "Choose driving mode"), "manual": (L, 5.55, "Drive manually (WASD)"),
        "llm": (L, 4.8, "Drive with LLM planner"), "rl": (L, 4.05, "Drive with RL policy"),
        "auto": (L, 3.3, "Run autopilot drive"),
        "trial": (L, 2.3, "Run headless drive trials"), "score": (L, 1.55, "Score runs & detection"),
        "train": (L, 0.8, "Train PPO policy"),
        "plan": (R, 4.8, "Request tactical decision"), "detect": (R, 3.3, "Detect road users"),
        "demo": (R, 0.8, "Record expert demos"),
    }
    for _, (x, y, t) in cases.items():
        usecase(ax, x, y, t)

    def l(a, b, dashed=False, label=""):
        ax.plot([a[0], b[0]], [a[1], b[1]], color=INK, lw=0.9, ls="--" if dashed else "-")
        if label:
            ax.text((a[0] + b[0]) / 2, (a[1] + b[1]) / 2 + 0.07, label, fontsize=7.5, color=GREY, ha="center", va="bottom")

    op = (1.2, 4.8)
    for k in ("mode", "manual", "llm", "rl", "auto"):
        l(op, (cases[k][0] - H, cases[k][1]))
    rs = (1.2, 1.6)
    for k in ("trial", "score", "train"):
        l(rs, (cases[k][0] - H, cases[k][1]))
    for a_, b_ in (("llm", "plan"), ("auto", "detect"), ("train", "demo")):
        l((cases[a_][0] + H, cases[a_][1]), (cases[b_][0] - H, cases[b_][1]), True, "<<include>>")
    l((cases["plan"][0] + H, cases["plan"][1]), (11.75, 4.95))
    l((cases["detect"][0] + H, cases["detect"][1]), (11.75, 3.15))
    save(fig, "use_case.png")


# ------------------------------------------------------------------ sequence diagram
def sequence_diagram():
    fig, ax = canvas(14, 7.6)
    parts = [("Ego car\n(CarsController)", 1.45), ("LLMPlannerClient", 3.65), ("FastAPI /plan\n(llm_planner)", 6.0),
             ("Gemini / Groq", 8.35), ("CameraCapture /\nDetectionClient", 10.6), ("YOLO /detect", 12.75)]
    for name, x in parts:
        ax.add_patch(FancyBboxPatch((x - 0.9, 6.75), 1.8, 0.62, boxstyle="round,pad=0.02,rounding_size=0.06",
                                    fc=FILL["unity"] if x < 5 or x > 10 else FILL["python"] if x < 8 else FILL["cloud"], ec=INK, lw=1.0))
        ax.text(x, 7.06, name, ha="center", va="center", fontsize=8.8, fontweight="bold", color=INK)
        ax.plot([x, x], [0.35, 6.75], color=GREY, lw=0.9, ls=(0, (4, 3)))

    def msg(y, a, b, text, ret=False):
        xa, xb = parts[a][1], parts[b][1]
        ax.annotate("", xy=(xb, y), xytext=(xa, y), arrowprops=dict(arrowstyle="-|>", color=BLUE if ret else INK, lw=1.1, ls="--" if ret else "-"))
        ax.text((xa + xb) / 2, y + 0.06, text, ha="center", va="bottom", fontsize=8.1, color=BLUE if ret else INK,
                bbox=dict(fc="white", ec="none", pad=0.3))

    def note(y, x, text, w=2.3):
        ax.add_patch(FancyBboxPatch((x - w / 2, y - 0.24), w, 0.48, boxstyle="round,pad=0.02,rounding_size=0.05", fc="#FFFBEA", ec=GREY, lw=0.8, zorder=3))
        ax.text(x, y, text, ha="center", va="center", fontsize=7.8, color=INK, zorder=4)

    note(6.35, 1.45, "trigger: held up 1.5 s, person or\nanimal < 20 m, junction, 10 s tick", 2.5)
    msg(5.8, 0, 1, "scene changed")
    msg(5.35, 1, 2, "POST /plan  {leader, gaps, lanes, junction, zone}")
    msg(4.9, 2, 3, "prompt + JSON schema")
    msg(4.45, 3, 2, "{maneuver, target_speed, reason}", ret=True)
    note(4.0, 6.0, "validate; on timeout or 429\ntry next provider", 2.4)
    msg(3.55, 2, 1, "decision (~1.5 s)", ret=True)
    msg(3.1, 1, 0, "SetPlannerDecision()", ret=True)
    note(2.55, 1.45, "autopilot executes: pass gated\nby PassAuthorized; shield brakes", 2.6)
    msg(1.85, 4, 5, "POST /detect  (frame, every 0.15-0.3 s)")
    msg(1.4, 5, 4, "boxes, classes, confidences (~170 ms)", ret=True)
    msg(0.85, 4, 0, "detections drawn and logged", ret=True)
    ax.text(0.1, 0.12, "Solid: request.  Dashed: response.  The perception loop runs in parallel with the planner loop.", fontsize=8.4, color=GREY)
    save(fig, "sequence.png")


# ------------------------------------------------------------------ deployment + packages
def deployment_diagram():
    fig, ax = canvas(14, 6.8)
    group(ax, 0.2, 0.3, 9.6, 6.25, "Node: Windows 11 laptop  (i5-12450HX, 16 GB RAM, RTX 3050 6 GB)", "plain")
    box(ax, 0.5, 3.35, 4.2, 2.6, "Unity 6000.3.10f1 (Editor or player)",
        ["Assets/Scenes/TestTown.unity", "Assets/Scripts  (CarsController, Traffic/*)", "Assets/Editor   (builders, checks, recorder)", "ML-Agents 4.0 + Inference Engine", "Builds/TestTownTrain/TestTown.exe"], "unity", line_size=8.3)
    box(ax, 5.4, 3.35, 4.2, 2.6, "Python: DetectionServer/venv-gpu",
        ["uvicorn server:app  (127.0.0.1:8000)", "detector.py  (Ultralytics, CUDA FP16)", "llm_planner.py, llm_driver.py", "evaluate_detection.py, evaluate_drive.py", ".env  (API keys, provider order)"], "python", line_size=8.3)
    box(ax, 0.5, 0.6, 4.2, 2.4, "Python: .venv-mlagents",
        ["mlagents-envs 1.1.0, PyTorch (CPU)", "RL/ppo_train.py, RL/export_onnx.py", "Demos/*.demo  (expert demonstrations)", "results/<run>/  (checkpoints, ONNX)"], "train", line_size=8.3)
    box(ax, 5.4, 0.6, 4.2, 2.4, "Launch + evaluation scripts",
        ["start_demo.bat, demo_check.py", "run_single_road_trials.sh", "TestTownPreviews/  (logs, frames)", "results/planner/  (trial records)"], "plain", line_size=8.3)
    group(ax, 10.2, 2.4, 3.6, 4.15, "Node: cloud (HTTPS)", "cloud")
    box(ax, 10.45, 4.55, 3.1, 1.4, "Google Gemini API", ["gemini-3.5-flash-lite", "primary, ~1.5 s"], "white")
    box(ax, 10.45, 2.75, 3.1, 1.4, "Groq API", ["openai/gpt-oss-20b", "fallback, ~2 s"], "white")
    arrow(ax, 4.7, 4.65, 5.4, 4.65, both=True)
    ax.text(5.05, 4.8, "HTTP\nJSON,\nJPEG", ha="center", fontsize=7.4, color=GREY)
    arrow(ax, 9.6, 4.9, 10.45, 5.2, "HTTPS", label_offset=(0, 0.05))
    arrow(ax, 9.6, 4.3, 10.45, 3.45)
    arrow(ax, 2.6, 3.0, 2.6, 3.35, both=True)
    ax.text(2.75, 3.12, "gRPC (ML-Agents)", fontsize=7.4, color=GREY, va="center")
    save(fig, "deployment.png")


# ------------------------------------------------------------------ end-to-end architecture (block flow)
def fbox(ax, x, y, w, h, title, sub="", fill="white", dashed=False, edge=INK, size=9.6):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0.01,rounding_size=0.06", fc=FILL.get(fill, fill),
                                ec=edge, lw=1.1, ls="--" if dashed else "-"))
    if sub:
        ax.text(x + w / 2, y + h * 0.66, title, ha="center", va="center", fontsize=size, fontweight="bold", color=INK)
        ax.text(x + w / 2, y + h * 0.3, sub, ha="center", va="center", fontsize=size - 1.6, color=INK, linespacing=1.15)
    else:
        ax.text(x + w / 2, y + h / 2, title, ha="center", va="center", fontsize=size, fontweight="bold", color=INK)


def frame(ax, x, y, w, h, label, fill, right=False):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0.02,rounding_size=0.1", fc=FILL[fill], ec=GREY, lw=1.0, alpha=0.6))
    ax.text(x + w - 0.12 if right else x + 0.12, y + h - 0.1, label, ha="right" if right else "left", va="top",
            fontsize=10.5, fontweight="bold", color=GREY)


def poly(ax, pts, label="", lx=None, ly=None, color=INK, dashed=False, ha="center"):
    xs, ys = zip(*pts)
    ax.plot(xs[:-1] + (xs[-2],), ys[:-1] + (ys[-2],), color=color, lw=1.2, ls="--" if dashed else "-")
    ax.annotate("", xy=pts[-1], xytext=pts[-2], arrowprops=dict(arrowstyle="-|>", color=color, lw=1.2, ls="--" if dashed else "-", shrinkA=0, shrinkB=1))
    if label:
        ax.text(lx, ly, label, ha=ha, va="bottom", fontsize=8.4, color=color, fontweight="bold",
                bbox=dict(fc="white", ec="none", pad=0.5, alpha=0.9))


def architecture_flow():
    fig, ax = canvas(16, 11)
    # --- row 1: detector development
    frame(ax, 0.2, 8.9, 5.2, 1.95, "1. Data preprocessing (IDD)", "plain")
    frame(ax, 5.6, 8.9, 5.2, 1.95, "2. Training YOLO", "plain")
    frame(ax, 11.0, 8.9, 4.8, 1.95, "3. Result evaluation", "plain")
    for x, t, sub in [(0.4, "Raw IDD data", "images + labels"), (2.1, "Cleaned data", "invalid boxes\nremoved"), (3.8, "YOLO format", "6 classes, txt labels")]:
        fbox(ax, x, 9.2, 1.45, 0.95, t, sub, size=8.9)
    for x, t, sub in [(5.8, "Choose classes", "6 road-user classes"), (7.5, "Hyperparameters", "640 px, 50 epochs"), (9.2, "Train on GPU", "YOLOv5m fine-tune")]:
        fbox(ax, x, 9.2, 1.45, 0.95, t, sub, size=8.9)
    fbox(ax, 11.2, 9.2, 2.1, 0.95, "Validate on IDD val", "held-out split")
    fbox(ax, 13.5, 9.2, 2.1, 0.95, "mAP / P / R", "mAP@0.5 0.422")
    for x1, x2 in [(1.85, 2.1), (3.55, 3.8), (7.25, 7.5), (8.95, 9.2), (13.3, 13.5)]:
        arrow(ax, x1, 9.67, x2, 9.67)
    arrow(ax, 5.4, 9.67, 5.6, 9.67)
    arrow(ax, 10.8, 9.67, 11.0, 9.67)
    fbox(ax, 3.6, 7.95, 2.5, 0.65, "Retrain: more data / larger YOLO", size=8.8)
    poly(ax, [(12.0, 8.9), (12.0, 8.27), (6.1, 8.27)], "unsatisfactory result", 9.0, 8.3)
    poly(ax, [(5.9, 8.6), (5.9, 8.9)])
    fbox(ax, 7.6, 6.95, 3.4, 0.85, "Detection service: DetectionServer", "FastAPI /detect, YOLOv8-L FP16, ~170 ms", fill="python")
    poly(ax, [(14.4, 8.9), (14.4, 7.37), (11.0, 7.37)], "satisfactory result", 12.7, 7.4)

    # --- simulation
    frame(ax, 0.2, 0.05, 15.6, 6.6, "4. Simulation (Unity Test Town)", "unity")
    fbox(ax, 0.45, 5.0, 2.05, 0.85, "Setup environment", "code-generated town,\n56 traffic agents, hazards")
    fbox(ax, 2.75, 5.0, 2.05, 0.85, "Setup ego AV car", "camera feed, rays,\nroute planner")
    fbox(ax, 5.05, 5.0, 1.95, 0.85, "Start episode", "random route or start,\n1-3 obstacles")
    arrow(ax, 2.5, 5.42, 2.75, 5.42)
    arrow(ax, 4.8, 5.42, 5.05, 5.42)

    frame(ax, 7.4, 3.8, 8.2, 2.6, "Car logic (every 0.1 s)", "plain", right=True)
    fbox(ax, 7.6, 5.1, 2.4, 0.85, "Object detection", "camera frame → /detect\n(YOLOv8 boxes)")
    fbox(ax, 10.3, 5.1, 2.4, 0.85, "Scored vs ground truth", "P 83.9%, R 67.8%\n(914 frames)")
    fbox(ax, 13.0, 5.1, 2.4, 0.85, "LLM tactical planner", "alternative mode: /plan\nmanoeuvre + speed", dashed=True, fill="cloud")
    fbox(ax, 7.6, 3.95, 2.4, 0.85, "Observations (43)", "rays + TrafficWorld:\nleader, lanes, junction")
    fbox(ax, 10.3, 3.95, 2.4, 0.85, "PPO RL policy", "ONNX, Inference Engine\n→ offset + speed", fill="train")
    fbox(ax, 13.0, 3.95, 2.4, 0.85, "Car movement", "pure pursuit + speed\ncontrol + safety shield")
    arrow(ax, 7.0, 5.42, 7.6, 5.42)
    arrow(ax, 7.0, 5.2, 7.6, 4.5)
    arrow(ax, 10.0, 5.52, 10.3, 5.52)
    arrow(ax, 10.0, 4.37, 10.3, 4.37)
    arrow(ax, 12.7, 4.37, 13.0, 4.37)
    arrow(ax, 14.2, 5.1, 14.2, 4.8, dashed=True)
    poly(ax, [(9.3, 6.95), (9.3, 5.95)])

    fbox(ax, 13.0, 2.75, 2.4, 0.8, "Ending episode", "reached B / collision /\noff-road / stuck")
    arrow(ax, 14.2, 3.95, 14.2, 3.55)

    # --- RL feedback loop
    frame(ax, 0.45, 0.25, 12.35, 2.25, "5. RL training feedback loop", "train")
    fbox(ax, 0.65, 0.95, 2.05, 0.95, "Expert demos", "rule-based autopilot,\n72k steps")
    fbox(ax, 3.0, 0.95, 2.05, 0.95, "Behaviour cloning", "warm start; weight\n1.0 → 0.05, final 0.2")
    fbox(ax, 5.35, 0.95, 2.45, 0.95, "PPO-based RL agent", "GAE + clipped objective,\n4 parallel players", fill="white")
    fbox(ax, 8.1, 0.95, 2.2, 0.95, "Threshold validation", "reached B, collisions,\nstuck, passed obstacles")
    fbox(ax, 10.6, 0.95, 2.0, 0.95, "Export ONNX", "CarDriving.onnx")
    arrow(ax, 2.7, 1.42, 3.0, 1.42)
    arrow(ax, 5.05, 1.42, 5.35, 1.42)
    arrow(ax, 7.8, 1.42, 8.1, 1.42)
    arrow(ax, 10.3, 1.42, 10.6, 1.42)
    ax.text(10.45, 2.0, "met", ha="center", fontsize=8.2, color=INK, fontweight="bold")
    poly(ax, [(13.0, 3.15), (6.57, 3.15), (6.57, 1.9)], "send result to agent: rewards + outcomes", 9.6, 3.18)
    ax.annotate("", xy=(6.57, 0.95), xytext=(9.2, 0.95), arrowprops=dict(arrowstyle="-|>", color=INK, lw=1.2, connectionstyle="arc3,rad=-0.35"))
    ax.text(9.45, 0.5, "not met: keep training (re-run episodes)", ha="left", va="center", fontsize=8.2, color=INK, fontweight="bold")
    poly(ax, [(11.6, 1.9), (11.6, 2.62), (11.5, 3.95)], "deploy", 11.95, 2.7, color=TEAL, dashed=True)
    fbox(ax, 13.1, 0.9, 2.45, 1.05, "Final simulation", "drive tests on the\n1.3 km route", fill="train")
    arrow(ax, 12.6, 1.42, 13.1, 1.42)
    save(fig, "architecture_flow.png")


# ------------------------------------------------------------------ RL pipeline (main figure)
def pipeline():
    fig, ax = canvas(14, 7.4)
    ax.add_patch(FancyBboxPatch((0.15, 4.3), 13.7, 2.95, boxstyle="round,pad=0.02,rounding_size=0.12", fc=FILL["unity"], ec=GREY, lw=1.0, alpha=0.55))
    ax.text(0.3, 7.12, "Driving loop in Unity: one decision every 0.1 s", ha="left", va="top", fontsize=11.5, fontweight="bold", color=GREY)
    ax.add_patch(FancyBboxPatch((0.15, 0.15), 13.7, 3.95, boxstyle="round,pad=0.02,rounding_size=0.12", fc=FILL["train"], ec=GREY, lw=1.0, alpha=0.55))
    ax.text(0.3, 3.97, "Training pipeline: Python + headless Unity players", ha="left", va="top", fontsize=11.5, fontweight="bold", color=GREY)

    top = [
        (0.35, "1. Test Town environment", ["56 traffic agents, people, animals", "parked / broken-down cars", "signals, narrow streets"]),
        (3.05, "2. Observations (43)", ["ego motion, route, leader", "junction, 7 obstacle rays", "road edges, side lanes"]),
        (5.75, "3. PPO policy  πθ", ["MLP 2 x 256 (Gaussian)", "ONNX in Unity", "Inference Engine"]),
        (8.45, "4. Tactical action", ["lateral offset from lane", "speed command", "(direct: steer, accel)"]),
        (11.15, "5. Executor", ["pure pursuit steering", "speed controller", "safety shield"]),
    ]
    for x, t, lines in top:
        box(ax, x, 4.5, 2.5, 1.75, t, lines, "white", title_size=10.2, line_size=8.6)
    for x in (2.85, 5.55, 8.25, 10.95):
        arrow(ax, x, 5.37, x + 0.2, 5.37)
    ax.plot([12.4, 12.4, 1.6], [6.25, 6.62, 6.62], color=INK, lw=1.2)
    arrow(ax, 1.6, 6.62, 1.6, 6.27)
    ax.text(7.0, 6.67, "vehicle moves: Unity physics at 50 Hz, traffic reacts", ha="center", va="bottom", fontsize=8.6, color=INK)

    bottom = [
        (0.35, 2.05, 2.9, "A. Expert demonstrations", ["rule-based autopilot drives", "72k recorded steps (8 .demo)"]),
        (3.55, 2.05, 2.9, "B. Behaviour cloning", ["MSE to expert actions", "weight 1.0 → 0.05 (final 0.2)"]),
        (6.75, 2.05, 3.35, "C. PPO trainer (ppo_train.py)", ["4 players in parallel, ~175 decisions/s", "rollout 8192 (final 4096), GAE", "γ 0.99, λ 0.95, clip 0.2, 4 epochs"]),
        (10.45, 2.05, 3.2, "D. Export", ["CarDriving.onnx", "(43 inputs, 2 outputs)"]),
        (3.55, 0.35, 2.9, "Curriculum", ["60% random routes, 1-3 obstacles", "30% of A-to-B starts near one"]),
        (6.75, 0.35, 3.35, "Reward (computed in Unity)", ["+ progress, passing, reaching B", "- lane, speed, comfort, collision, stuck"]),
    ]
    for x, y, w, t, lines in bottom:
        box(ax, x, y, w, 1.45 if y > 1 else 1.3, t, lines, "white", title_size=10, line_size=8.5)
    arrow(ax, 3.25, 2.77, 3.55, 2.77)
    arrow(ax, 6.45, 2.77, 6.75, 2.77)
    arrow(ax, 10.1, 2.77, 10.45, 2.77)
    arrow(ax, 8.42, 1.65, 8.42, 2.05)
    arrow(ax, 6.45, 1.35, 7.0, 2.05)
    arrow(ax, 12.05, 3.5, 7.0, 4.5, "deploy policy", color=TEAL, dashed=True, label_offset=(0.6, 0.0))
    save(fig, "pipeline.png")


# ------------------------------------------------------------------ RL sequence diagram
def rl_sequence_diagram():
    fig, ax = canvas(14, 7.6)
    parts = [("ppo_train.py\n(Python)", 1.45), ("CarRLAgent\n(ML-Agents)", 4.0), ("CarsController\n(executor)", 6.55),
             ("Test Town physics\n+ TrafficWorld", 9.1), ("Inference Engine\n(deployed ONNX)", 12.35)]
    for name, x in parts:
        ax.add_patch(FancyBboxPatch((x - 0.95, 6.75), 1.9, 0.62, boxstyle="round,pad=0.02,rounding_size=0.06",
                                    fc=FILL["train"] if x < 2 else FILL["cloud"] if x > 12 else FILL["unity"], ec=INK, lw=1.0))
        ax.text(x, 7.06, name, ha="center", va="center", fontsize=8.8, fontweight="bold", color=INK)
        ax.plot([x, x], [0.35, 6.75], color=GREY, lw=0.9, ls=(0, (4, 3)))

    def msg(y, a, b, text, ret=False):
        xa, xb = parts[a][1], parts[b][1]
        ax.annotate("", xy=(xb, y), xytext=(xa, y), arrowprops=dict(arrowstyle="-|>", color=BLUE if ret else INK, lw=1.1, ls="--" if ret else "-"))
        ax.text((xa + xb) / 2, y + 0.06, text, ha="center", va="bottom", fontsize=8.1, color=BLUE if ret else INK,
                bbox=dict(fc="white", ec="none", pad=0.3))

    def note(y, x, text, w=2.3):
        ax.add_patch(FancyBboxPatch((x - w / 2, y - 0.24), w, 0.48, boxstyle="round,pad=0.02,rounding_size=0.05", fc="#FFFBEA", ec=GREY, lw=0.8, zorder=3))
        ax.text(x, y, text, ha="center", va="center", fontsize=7.8, color=INK, zorder=4)

    note(6.35, 1.45, "BC warm start on\n72k expert steps", 2.2)
    msg(5.85, 0, 1, "reset: OnEpisodeBegin (random start / obstacle curriculum)")
    ax.add_patch(FancyBboxPatch((0.25, 2.05), 9.95, 3.5, boxstyle="square,pad=0", fc="none", ec=GREY, lw=0.9, ls="--"))
    ax.text(0.32, 5.5, "loop: every decision (5 physics steps = 0.1 s)", fontsize=8, color=GREY, va="top", style="italic")
    msg(5.0, 1, 3, "FindLeader, CorridorClear, raycasts")
    msg(4.6, 3, 1, "scene state", ret=True)
    msg(4.2, 1, 0, "43 observations", ret=True)
    msg(3.8, 0, 1, "action a ~ πθ(.|s): (lateral offset, speed)")
    msg(3.4, 1, 2, "SetAgentTactical(offset, speed)")
    msg(3.0, 2, 3, "steer / throttle / brake (pure pursuit + speed control)")
    msg(2.6, 3, 1, "progress, lane error, collisions", ret=True)
    msg(2.2, 1, 0, "reward r, done flag", ret=True)
    note(1.6, 1.45, "every 8192 (final 4096)\ndecisions: GAE + PPO", 2.5)
    note(1.0, 1.45, "after training: export\nCarDriving.onnx", 2.5)
    msg(0.65, 4, 1, "deployed: policy runs inside Unity, no Python needed", ret=True)
    save(fig, "rl_sequence.png")


# ------------------------------------------------------------------ timeline
def timeline():
    import datetime as dt
    tasks = [
        ("RL: reward tuning to cut collisions (19% of episodes)", "2026-11-05", "2026-11-16", TEAL),
        ("RL: narrow-street curriculum + longer training (5M+)", "2026-11-09", "2026-11-22", TEAL),
        ("RL evaluation: N>=10 seeded full-route drive tests", "2026-11-18", "2026-11-28", TEAL),
        ("Baselines: rule-based + LLM planner repeated trials", "2026-11-12", "2026-11-24", BLUE),
        ("Detector: IDD / simulator fine-tuning, re-evaluate", "2026-11-14", "2026-11-26", BLUE),
        ("Paper finalisation and submission", "2026-11-24", "2026-12-05", GREY),
        ("Final report, demo video, Review #3 prep", "2026-11-30", "2026-12-10", GREY),
    ]
    fig, ax = plt.subplots(figsize=(12, 4.2), dpi=200)
    base = dt.date(2026, 11, 3)
    for i, (name, start, end, color) in enumerate(tasks):
        s, e = dt.date.fromisoformat(start), dt.date.fromisoformat(end)
        ax.barh(i, (e - s).days, left=(s - base).days, color=color, alpha=0.85, height=0.55)
        ax.text((e - base).days + 0.4, i, f"{s:%d %b} - {e:%d %b}", va="center", fontsize=8.5, color=INK)
    ax.set_yticks(range(len(tasks)))
    ax.set_yticklabels([t[0] for t in tasks], fontsize=9.5, color=INK)
    ax.invert_yaxis()
    ticks = [dt.date(2026, 11, 3) + dt.timedelta(days=7 * k) for k in range(7)]
    ax.set_xticks([(t - base).days for t in ticks])
    ax.set_xticklabels([f"{t:%d %b}" for t in ticks], fontsize=9, color=GREY)
    ax.set_xlim(0, 45)
    ax.axvline((dt.date(2026, 11, 5) - base).days, color=RED, lw=1, ls="--")
    ax.text((dt.date(2026, 11, 5) - base).days + 0.3, -0.75, "Review #2", color=RED, fontsize=8.5)
    for side in ("top", "right"):
        ax.spines[side].set_visible(False)
    ax.grid(axis="x", color="#E5E7EB")
    ax.set_axisbelow(True)
    save(fig, "timeline.png")


# ------------------------------------------------------------------ charts (report)
def charts():
    # Detection recall by class (106 simulated frames, class-compatible matching).
    classes = ["car", "bus", "autorickshaw", "motorcycle", "cow", "dog", "person"]
    recall = [91.0, 100.0, 82.6, 73.3, 54.5, 100.0, 41.7]
    counted = [67, 6, 23, 15, 11, 1, 127]
    fig, ax = plt.subplots(figsize=(8, 3.6), dpi=200)
    bars = ax.bar(classes, recall, color=BLUE, width=0.6)
    for b, r, n in zip(bars, recall, counted):
        ax.text(b.get_x() + b.get_width() / 2, r + 1.5, f"{r:.0f}%\n(n={n})", ha="center", fontsize=8.5, color=INK)
    ax.set_ylim(0, 118)
    ax.set_ylabel("Recall (%)", color=GREY)
    ax.set_title("YOLOv8-L on simulated frames: recall by class", fontsize=11, color=INK, loc="left")
    for side in ("top", "right"):
        ax.spines[side].set_visible(False)
    save(fig, "chart_detection.png")

    # RL: direct control vs tactical control, outcome shares at end of training.
    labels = ["Reached B", "Passed obstacle*", "Stuck behind parked", "Hit road user", "Off-road"]
    direct = [30, 32, 29, 20, 0]
    tactical = [35, 60, 1, 19, 0]
    import numpy as np
    x = np.arange(len(labels))
    fig, ax = plt.subplots(figsize=(8.5, 3.6), dpi=200)
    ax.bar(x - 0.2, direct, 0.38, label="Direct control (steer/accel), 3M steps", color=GREY)
    ax.bar(x + 0.2, tactical, 0.38, label="Tactical control (offset/speed), 3M steps", color=TEAL)
    for i, (d, t) in enumerate(zip(direct, tactical)):
        ax.text(i - 0.2, d + 1, f"{d}%", ha="center", fontsize=8.5, color=INK)
        ax.text(i + 0.2, t + 1, f"{t}%", ha="center", fontsize=8.5, color=INK)
    ax.set_xticks(x)
    ax.set_xticklabels(labels, fontsize=9)
    ax.set_ylim(0, 72)
    ax.set_ylabel("% of training episodes", color=GREY)
    ax.legend(frameon=False, fontsize=8.5, loc="upper right")
    ax.set_title("PPO: outcome of the last 300k training decisions", fontsize=11, color=INK, loc="left")
    for side in ("top", "right"):
        ax.spines[side].set_visible(False)
    save(fig, "chart_rl.png")


if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    architecture_flow()
    pipeline()
    rl_sequence_diagram()
    sequence_diagram()
    deployment_diagram()
    timeline()
    charts()
