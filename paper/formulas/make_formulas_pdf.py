"""Builds Capstone174_Formulas.pdf: the main formulas of Project 174, typeset with matplotlib
mathtext (no LaTeX needed) and laid out with reportlab.

    python make_formulas_pdf.py
"""
import os
import tempfile
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from reportlab.lib import colors
from reportlab.lib.enums import TA_CENTER
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle, getSampleStyleSheet
from reportlab.lib.units import cm
from reportlab.platypus import (Image, KeepTogether, PageBreak, Paragraph, SimpleDocTemplate,
                                Spacer, Table, TableStyle)

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "Capstone174_Formulas.pdf")
TMP = tempfile.mkdtemp(prefix="formulas_")
DPI = 300
FRAME_W = A4[0] - 4 * cm

matplotlib.rcParams["mathtext.fontset"] = "cm"
matplotlib.rcParams["font.family"] = "serif"

ss = getSampleStyleSheet()
NAVY = colors.HexColor("#17375E")
H1 = ParagraphStyle("H1", parent=ss["Heading1"], fontName="Helvetica-Bold", fontSize=15, textColor=NAVY,
                    spaceBefore=10, spaceAfter=6)
H2 = ParagraphStyle("H2", parent=ss["Heading2"], fontName="Helvetica-Bold", fontSize=11.5, textColor=NAVY,
                    spaceBefore=8, spaceAfter=2)
BODY = ParagraphStyle("Body", parent=ss["BodyText"], fontName="Helvetica", fontSize=9.6, leading=13)
WHERE = ParagraphStyle("Where", parent=BODY, fontSize=9, leading=12, textColor=colors.HexColor("#333333"),
                       leftIndent=14, spaceAfter=6)
TITLE = ParagraphStyle("Title", parent=ss["Title"], fontName="Helvetica-Bold", fontSize=20, textColor=NAVY,
                       spaceAfter=4)
SUB = ParagraphStyle("Sub", parent=BODY, alignment=TA_CENTER, fontSize=10.5, textColor=colors.HexColor("#555555"))

_count = [0]
_eqno = [0]


def _render(tex, size):
    _count[0] += 1
    path = os.path.join(TMP, f"eq{_count[0]:03d}.png")
    fig = plt.figure(figsize=(0.01, 0.01))
    fig.text(0, 0, f"${tex}$", fontsize=size)
    fig.savefig(path, dpi=DPI, bbox_inches="tight", pad_inches=0.04, transparent=False, facecolor="white")
    plt.close(fig)
    from PIL import Image as PILImage
    w, h = PILImage.open(path).size
    wpt, hpt = w / DPI * 72, h / DPI * 72
    max_w = FRAME_W - 2.2 * cm
    if wpt > max_w:
        print("  scaled down:", tex[:60])
        hpt *= max_w / wpt
        wpt = max_w
    return Image(path, width=wpt, height=hpt)


def eq(tex, size=14, numbered=True):
    """A formula (or a list of lines of one formula) centred, with an equation number on the right."""
    lines = tex if isinstance(tex, (list, tuple)) else [tex]
    imgs = [_render(t, size) for t in lines]
    if len(imgs) == 1:
        body = imgs[0]
    else:
        body = Table([[im] for im in imgs], colWidths=[FRAME_W - 2.2 * cm])
        body.setStyle(TableStyle([("ALIGN", (0, 0), (-1, -1), "CENTER"), ("TOPPADDING", (0, 0), (-1, -1), 1),
                                  ("BOTTOMPADDING", (0, 0), (-1, -1), 1)]))
    label = ""
    if numbered:
        _eqno[0] += 1
        label = Paragraph(f"({_eqno[0]})", ParagraphStyle("n", parent=BODY, alignment=2))
    t = Table([["", body, label]], colWidths=[1.1 * cm, FRAME_W - 2.2 * cm, 1.1 * cm])
    t.setStyle(TableStyle([("ALIGN", (1, 0), (1, 0), "CENTER"), ("VALIGN", (0, 0), (-1, -1), "MIDDLE"),
                           ("TOPPADDING", (0, 0), (-1, -1), 3), ("BOTTOMPADDING", (0, 0), (-1, -1), 3)]))
    return t


def where(text):
    return Paragraph("<i>where</i> " + text, WHERE)


def note(text):
    return Paragraph(text, WHERE)


def block(title, *items):
    """Keep a sub-heading with its formula(s) and explanation on one page."""
    return KeepTogether([Paragraph(title, H2), *items])


def table(rows, widths, size=9):
    t = Table(rows, colWidths=widths, repeatRows=1)
    t.setStyle(TableStyle([
        ("FONT", (0, 0), (-1, 0), "Helvetica-Bold", size),
        ("FONT", (0, 1), (-1, -1), "Helvetica", size),
        ("BACKGROUND", (0, 0), (-1, 0), NAVY),
        ("TEXTCOLOR", (0, 0), (-1, 0), colors.white),
        ("ROWBACKGROUNDS", (0, 1), (-1, -1), [colors.white, colors.HexColor("#F1F5FC")]),
        ("GRID", (0, 0), (-1, -1), 0.4, colors.HexColor("#C8D0DE")),
        ("VALIGN", (0, 0), (-1, -1), "MIDDLE"),
        ("TOPPADDING", (0, 0), (-1, -1), 3), ("BOTTOMPADDING", (0, 0), (-1, -1), 3),
    ]))
    return t


story = [
    Paragraph("Project 174: Key Formulas", TITLE),
    Paragraph("Simulating ML-based Autonomous Vehicles Environment for India", SUB),
    Paragraph("Reinforcement learning, control, perception and evaluation, as implemented in the code "
              "(CarRLAgent.cs, CarController.cs, RL/ppo_train.py, the detector and the benchmark tools)", SUB),
    Spacer(1, 10),
]

# ---------------------------------------------------------------- 1
story += [Paragraph("1. Reinforcement-learning formulation", H1)]
story += [block("1.1 Markov decision process",
    Paragraph("The agent is queried every 0.1 s of simulated time. It observes a 43-dimensional state, "
              "chooses a two-dimensional action and receives a reward.", BODY),
    eq(r"s_t \in \mathbb{R}^{43},\qquad a_t = (a_1, a_2) \in [-1, 1]^2,\qquad r_t = r(s_t, a_t)"),
    where("s<sub>t</sub> holds speed, heading and lane error, route curvature, 7 distance rays, the leader's gap, "
          "speed and sideways position, neighbour-lane gaps, distances to both road edges and the next junction's state."),
)]
story += [block("1.2 Tactical action space",
    eq([r"o = a_1 \cdot 1.1\, w_{\mathrm{lane}}\quad (\mathrm{clamped\ to\ the\ road})",
        r"v^{*} = \max(0,\ a_2)\, v_{\mathrm{cruise}},\qquad a_2 < -0.6\ \Rightarrow\ \mathrm{reverse}"]),
    where("o is the sideways offset from the lane centre, w<sub>lane</sub> the lane width and v* the target speed; "
          "pure pursuit and the speed controller (Section 4) turn them into steering and pedals."),
)]
story += [block("1.3 Policy and observation normalisation",
    eq([r"\pi_\theta(a \mid s) = \mathcal{N}\!\left(\mu_\theta(s),\ \mathrm{diag}(\sigma^2)\right)",
        r"\log\sigma\ \mathrm{is\ state\ independent:}\ -0.5\ \mathrm{initially},\ -1.2\ \mathrm{after\ BC}"]),
    eq(r"\tilde{x} = \mathrm{clip}\!\left(\dfrac{x - \hat{\mu}}{\sqrt{\hat{\sigma}^2 + 10^{-8}}},\ -5,\ 5\right)"),
    where("the actions are sampled from the Gaussian and clipped to [-1, 1]; "
          "mu-hat and sigma-hat-squared are running (Welford) estimates of each observation's mean and variance."),
)]

# ---------------------------------------------------------------- 2
story += [Paragraph("2. Reward function", H1),
          Paragraph("The reward is added on every physics step. Rate-type terms are written per 0.1 s decision "
                    "and multiplied by k so that the total does not depend on the physics step.", BODY)]
story += [block("2.1 Step scaling",
    eq(r"k = \dfrac{\Delta t_{\mathrm{physics}}}{0.1\ \mathrm{s}}"),
)]
story += [block("2.2 Shaping terms per step",
    eq([r"r_t = -0.001\,k \;+\; 0.05\,\mathrm{clip}(\Delta d,\,-2,\,2) \;-\; r_{\mathrm{lane}} "
        r"\;-\; 0.01\,k\,(1 - \cos e_{\mathrm{head}})",
        r"-\, r_{\mathrm{kerb}} - r_{\mathrm{centre}} - r_{\mathrm{speed}} "
        r"- 0.005\,|\Delta\delta| - 0.002\,|\Delta u| - r_{\mathrm{offroad}} + R_{\mathrm{event}}"]),
    where("&Delta;d is the distance gained along the route (m), e<sub>head</sub> the heading error, "
          "&Delta;&delta; and &Delta;u the changes in the steering and acceleration actions since the last step."),
)]
story += [block("2.3 Lane keeping (only when not passing an obstacle)",
    eq([r"r_{\mathrm{lane}} = k\left[\,0.004\,|e_{\mathrm{lat}}| + (0.03 + 0.03\,\tau)\,\max(0,\ |e_{\mathrm{lat}}| - 0.6)\,\right]",
        r"\tau = \mathrm{clip}\!\left(\dfrac{\theta_{15\,\mathrm{m}}}{45^\circ},\ 0,\ 1\right)"]),
    where("e<sub>lat</sub> is the lateral error from the lane centre (capped at 4 m) and &theta;<sub>15 m</sub> "
          "the route's turn angle over the next 15 m: cutting a corner costs more on bends."),
)]
story += [block("2.4 Road edges and off-road",
    eq([r"r_{\mathrm{kerb}} = 0.02\,k\,\mathrm{clip}(0.3 - d_{\mathrm{kerb}},\ 0,\ 2)\quad \mathrm{if}\ d_{\mathrm{kerb}} < 0.3\ \mathrm{m}",
        r"r_{\mathrm{centre}} = 0.01\,k\quad \mathrm{if\ over\ the\ centre\ line\ by\ more\ than\ 0.5\ m}",
        r"r_{\mathrm{offroad}} = 0.02\,k\quad \mathrm{per\ step\ off\ the\ asphalt}"]),
    where("d<sub>kerb</sub> is the clearance from the car's side to the kerb; neither edge term applies inside a junction, "
          "and the centre-line term is waived while passing an obstacle."),
)]
story += [block("2.5 Safe speed",
    eq([r"v_{\mathrm{safe}} = \min\!\left(v_{\mathrm{limit}},\ \sqrt{2 \cdot 3 \cdot \max(0,\ d_{\mathrm{stop}})} + 0.5\,v_{\mathrm{lead}}\right)",
        r"d_{\mathrm{stop}} = \min(g_{\mathrm{ahead}},\ g_{\mathrm{junction}}) - 2.5\ \mathrm{m}"]),
    eq(r"r_{\mathrm{speed}} = 0.05\,k\,\min\!\left(\dfrac{v - v_{\mathrm{safe}}}{3},\ 3\right)\ \ \mathrm{if}\ v > v_{\mathrm{safe}} + 0.5"),
    where("v<sub>safe</sub> is the highest speed from which the car can still stop (at 3 m/s&sup2;) within the free distance ahead; "
          "v<sub>lead</sub> is the speed of the road user ahead and v<sub>limit</sub> the situation's speed limit."),
)]
story += [block("2.6 Event rewards",
    table([["Event", "Reward", "Episode"],
           ["Reaching the goal", "+5", "ends"],
           ["Collision", "-3", "ends (in training)"],
           ["Leaving the road (more than 4 m beyond the edge)", "-2", "ends"],
           ["Waiting behind a parked car until the time limit", "-3", "ends"],
           ["Struck by a moving road user while standing still (< 0.5 m/s)", "0", "continues"]],
          [9.5 * cm, 2.2 * cm, 4.5 * cm]),
    Spacer(1, 4),
)]

# ---------------------------------------------------------------- 3 (PPO)
story += [PageBreak(), Paragraph("3. Proximal policy optimisation with behaviour cloning", H1)]
story += [block("3.1 Probability ratio and clipped surrogate",
    eq(r"\rho_t(\theta) = \dfrac{\pi_\theta(a_t \mid s_t)}{\pi_{\theta_{\mathrm{old}}}(a_t \mid s_t)}"),
    eq(r"L^{\mathrm{CLIP}}(\theta) = \mathbb{E}_t\!\left[\min\!\left(\rho_t\,\hat{A}_t,\ "
       r"\mathrm{clip}(\rho_t,\ 1-\epsilon,\ 1+\epsilon)\,\hat{A}_t\right)\right],\qquad \epsilon = 0.2"),
    where("the clip keeps each update close to the policy that collected the data."),
)]
story += [block("3.2 Generalised advantage estimation",
    eq(r"\delta_t = r_t + \gamma\,V(s_{t+1})\,(1 - \mathrm{done}_t) - V(s_t)"),
    eq(r"\hat{A}_t = \delta_t + \gamma\lambda\,(1 - \mathrm{done}_t)\,\hat{A}_{t+1}"
       r"\;=\; \sum_{l \geq 0} (\gamma\lambda)^l\,\delta_{t+l},\qquad R_t = \hat{A}_t + V(s_t)"),
    where("&gamma; = 0.99 is the discount, &lambda; = 0.95 the GAE parameter and R<sub>t</sub> the return target for the critic."),
)]
story += [block("3.3 Clipped value loss",
    eq(r"L^{V} = \mathbb{E}_t\!\left[\max\!\left((V(s_t) - R_t)^2,\ "
       r"\left(V_{\mathrm{old}} + \mathrm{clip}(V - V_{\mathrm{old}},\ -\epsilon,\ \epsilon) - R_t\right)^2\right)\right]"),
)]
story += [block("3.4 Behaviour-cloning term",
    eq(r"L^{\mathrm{BC}} = \dfrac{1}{|B|}\sum_{(s_e,\,a_e) \in B} \left\Vert \mu_\theta(s_e) - a_e \right\Vert^2"),
    eq(r"\beta_k = \max\!\left(\beta_{\mathrm{floor}},\ 1.0 \cdot \max\!\left(0,\ 1 - \dfrac{k}{40}\right)\right)"),
    where("B is a minibatch of recorded autopilot (expert) decisions, &mu;<sub>&theta;</sub> the policy mean and k the PPO update "
          "index; &beta;<sub>floor</sub> = 0.05 in the first stage and 0.2 in the final stage. Before PPO the actor is "
          "pre-trained on the same loss for 60 epochs."),
)]
story += [block("3.5 Total loss and learning rate",
    eq(r"L(\theta) = -L^{\mathrm{CLIP}} + 0.5\,L^{V} - 0.005\,H[\pi_\theta] + \beta_k\,L^{\mathrm{BC}}"),
    eq(r"\eta_t = \eta_0 \cdot \max\!\left(0.05,\ 1 - \dfrac{t}{T_{\max}}\right)"),
    where("H is the policy entropy, t the number of decisions so far and T<sub>max</sub> the training budget; "
          "&eta;<sub>0</sub> = 3 &times; 10<super>-4</super> (4 &times; 10<super>-4</super> in the final stage). "
          "Gradients are clipped to a global norm of 0.5."),
)]
story += [KeepTogether([Paragraph("3.6 Hyperparameters", H2),
          table([["Setting", "Value"],
                 ["Network", "Separate actor and critic MLPs, 2 hidden layers of 256, SiLU"],
                 ["Optimiser", "Adam, eps 1e-5, learning rate 3e-4 decaying linearly (floor 5%)"],
                 ["Discount / GAE", "gamma 0.99, lambda 0.95"],
                 ["PPO clip / value coef. / entropy coef.", "0.2 / 0.5 / 0.005"],
                 ["Epochs / minibatch per update", "4 / 512"],
                 ["Rollout per update", "8,192 decisions (first stage), 4,096 (final stage)"],
                 ["Environments", "4 headless Unity players in parallel, 20x real time, about 175 decisions/s"],
                 ["Behaviour cloning", "60 pre-training epochs; weight 1.0 decaying over 40 updates to the floor"],
                 ["Expert data", "71,963 decisions from 8 demonstration files (final stage)"],
                 ["Training budget", "3 M decisions (first stage); final policy at 6.8 M decisions"]],
                [6.3 * cm, 10.7 * cm])])]

# ---------------------------------------------------------------- 4 (control)
story += [PageBreak(), Paragraph("4. Execution layer: steering, speed and safety", H1)]
story += [block("4.1 Pure-pursuit steering",
    eq(r"\delta = \arctan\!\left(\dfrac{2\,L\,\sin\alpha}{l_d}\right),\qquad "
       r"l_d = \mathrm{clip}(5 + 0.9\,v,\ 6,\ 14)\ \mathrm{m}"),
    where("L is the wheelbase, &alpha; the angle to the look-ahead point on the route (shifted by the offset o) and "
          "l<sub>d</sub> the look-ahead distance (v in m/s); while edging round an obstacle at walking pace "
          "l<sub>d</sub> = clip(2.5 + 0.6v, 3, 5) m."),
)]
story += [block("4.2 Intelligent Driver Model (car following)",
    eq([r"a = a_{\max}\left[1 - \left(\dfrac{v}{v_0}\right)^{4} - \left(\dfrac{s^{*}}{s}\right)^{2}\right]",
        r"s^{*} = s_0 + \max\!\left(0,\ vT + \dfrac{v\,\Delta v}{2\sqrt{a_{\max}\, b}}\right)"]),
    where("v<sub>0</sub> is the desired speed, s the gap to the leader and &Delta;v the closing speed; "
          "a<sub>max</sub> = 2.2 m/s&sup2;, b = 3 m/s&sup2;, T = 1.4 s, s<sub>0</sub> = 2.5 m; the result is clamped to [-8, 2.2] m/s&sup2;."),
)]
story += [block("4.3 Tactical speed controller",
    eq(r"a = \mathrm{clip}\!\left(1.2\,(v^{*} - v),\ -9,\ 4.6\right)\ \mathrm{m/s^2}"),
    where("v* is the policy's target speed, capped by the route's corner and arrival limits."),
)]
story += [block("4.4 Junction stop and safety shield",
    eq(r"\mathrm{stop\ at\ junction\ if}\ \ g_{\mathrm{junction}} < \max\!\left(2,\ \dfrac{v^2}{8} + 2\right)"),
    eq(r"\mathrm{brake\ if}\ \ g_{\mathrm{ahead}} < 1.2\ \mathrm{m}"),
    eq(r"\mathrm{stop\ reversing\ if}\ \ g_{\mathrm{rear}} < 1.5 + 0.8\,v_{\mathrm{approach}}\ \ \mathrm{or}\ \ c_{\mathrm{bumper}} < 0.8\ \mathrm{m}"),
    where("g are gaps in metres; v<sup>2</sup>/8 is the stopping distance at 4 m/s&sup2;; v<sub>approach</sub> is the speed of a "
          "road user coming up behind and c<sub>bumper</sub> the free distance behind the rear bumper."),
)]
story += [Paragraph("5. Route planning", H1)]
story += [block("5.1 A* search",
    eq(r"f(n) = g(n) + h(n)"),
    where("g(n) is the path length from the start to road node n and h(n) the straight-line distance to the goal "
          "(admissible, so the route is shortest)."),
)]
story += [block("5.2 Ramer-Douglas-Peucker simplification",
    eq(r"d_\perp(p_i) = \dfrac{\left|(p_n - p_1) \times (p_1 - p_i)\right|}{\left\Vert p_n - p_1 \right\Vert},\qquad "
       r"\mathrm{keep}\ p_i\ \mathrm{if}\ \max_i d_\perp(p_i) > \varepsilon"),
    where("the farthest point from the chord p<sub>1</sub>p<sub>n</sub> is kept and the two halves are simplified recursively; "
          "the corners that remain become lane-offset circular arcs."),
)]

# ---------------------------------------------------------------- 6 (perception)
story += [PageBreak(), Paragraph("6. Perception", H1)]
story += [block("6.1 YOLO label conversion (IDD preprocessing)",
    eq(r"x_c = \dfrac{x_0 + x_1}{2W},\quad y_c = \dfrac{y_0 + y_1}{2H},\quad w = \dfrac{x_1 - x_0}{W},\quad h = \dfrac{y_1 - y_0}{H}"),
    where("(x<sub>0</sub>, y<sub>0</sub>, x<sub>1</sub>, y<sub>1</sub>) is the Pascal VOC box in pixels and W &times; H the image size; "
          "the label is the class index followed by the normalised centre, width and height."),
)]
story += [block("6.2 Matching and detection metrics",
    eq(r"\mathrm{IoU}(A, B) = \dfrac{|A \cap B|}{|A \cup B|},\qquad \mathrm{match\ if\ IoU} \geq 0.5"),
    eq(r"P = \dfrac{TP}{TP + FP},\qquad R = \dfrac{TP}{TP + FN},\qquad F_1 = \dfrac{2PR}{P + R}"),
    eq(r"AP = \int_0^1 p(r)\,dr,\qquad mAP = \dfrac{1}{C}\sum_{c=1}^{C} AP_c"),
    where("p(r) is precision as a function of recall over the ranked detections of one class and C the number of classes."),
    note("Results: YOLOv8 on IDD (Phase 1), mAP@0.5 = 0.713, P = 0.727, R = 0.669. "
         "YOLOv8-L on 914 simulator frames at the server thresholds, P = 83.9%, R = 67.8%."),
)]

# ---------------------------------------------------------------- 7 (evaluation)
story += [Paragraph("7. Benchmark evaluation", H1)]
story += [block("7.1 Episode time limit",
    eq(r"T = 40 + \dfrac{d_{\mathrm{route}}}{3}\ \ \mathrm{s}"),
    where("d<sub>route</sub> is the route length in metres."),
)]
story += [block("7.2 Metrics",
    eq([r"\mathrm{Reached} = \dfrac{N_{\mathrm{reach}}}{N},\qquad "
        r"\mathrm{Clean} = \dfrac{N_{\mathrm{reach,\ no\ collision}}}{N}",
        r"\mathrm{Collisions\ per\ km} = \dfrac{1000\, N_{\mathrm{coll}}}{\sum_j d_j}"]),
    where("d<sub>j</sub> is the distance driven in episode j (m); contacts in which a moving road user struck the "
          "stationary car are not counted."),
)]
story += [block("7.3 McNemar's exact test (paired completion)",
    eq([r"p = \min(1,\ p_2),\qquad p_2 = 2\sum_{i=0}^{\min(b,\,c)} C(n,\,i)\; 0.5^{\,n}",
        r"n = b + c,\qquad C(n,\,i) = \dfrac{n!}{i!\,(n-i)!}"]),
    where("b is the number of seeds only driver A completed and c the number only driver B completed; "
          "C(n, i) is the binomial coefficient; a difference is called significant when p &lt; 0.05."),
)]
story += [block("7.4 Exact comparison of collision rates",
    eq(r"k_1 \mid (k_1 + k_2 = n)\ \sim\ \mathrm{Binomial}\!\left(n,\ \dfrac{d_1}{d_1 + d_2}\right)"),
    where("k<sub>1</sub>, k<sub>2</sub> are the two drivers' collision counts over distances d<sub>1</sub>, d<sub>2</sub>; "
          "under equal per-km rates the split of the n collisions follows this binomial, which gives the exact p-value."),
)]


def footer(canvas, doc):
    canvas.saveState()
    canvas.setFont("Helvetica", 8)
    canvas.setFillColor(colors.HexColor("#777777"))
    canvas.drawString(2 * cm, 1.2 * cm, "Project 174 - Simulating ML-based Autonomous Vehicles Environment for India")
    canvas.drawRightString(A4[0] - 2 * cm, 1.2 * cm, f"Page {doc.page}")
    canvas.restoreState()


doc = SimpleDocTemplate(OUT, pagesize=A4, leftMargin=2 * cm, rightMargin=2 * cm, topMargin=1.8 * cm,
                        bottomMargin=2 * cm, title="Project 174: Key Formulas", author="Project 174 team")
doc.build(story, onFirstPage=footer, onLaterPages=footer)
print("wrote", OUT, "equations:", _eqno[0])
