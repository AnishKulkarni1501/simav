"""Builds Capstone174_RL_Formulas.pdf: every reinforcement-learning formula of Project 174, with explanations, typeset with matplotlib
mathtext (no LaTeX needed) and laid out with reportlab.

    python make_rl_formulas_pdf.py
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
OUT = os.path.join(HERE, "Capstone174_RL_Formulas.pdf")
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


MEANING = ParagraphStyle("Meaning", parent=BODY, fontSize=9.3, leading=12.6, backColor=colors.HexColor("#F2F6FC"),
                         borderColor=colors.HexColor("#9DB3D6"), borderWidth=0, borderPadding=(5, 6, 5, 6),
                         leftIndent=6, rightIndent=6, spaceBefore=6, spaceAfter=10)


def meaning(text):
    """The plain-language explanation of a formula."""
    return Paragraph("<b>What it means.</b> " + text, MEANING)


def para(text):
    return Paragraph(text, BODY)


story = [
    Paragraph("Project 174: Reinforcement-Learning Formulas", TITLE),
    Paragraph("Simulating ML-based Autonomous Vehicles Environment for India", SUB),
    Paragraph("Every formula used to define, train and evaluate the RL driving policy, each with an explanation. "
              "Taken from the code: Assets/Scripts/CarRLAgent.cs, Assets/Scripts/CarController.cs and RL/ppo_train.py.", SUB),
    Spacer(1, 10),
]

# ---------------------------------------------------------------- 0 overview
story += [Paragraph("0. How the pieces fit together", H1),
    para("The ego car in the Unity simulator is controlled by a neural-network policy trained with reinforcement "
         "learning (RL). Four headless copies of the simulator run in parallel. Every 0.1 s each car sends its "
         "<b>observation</b> (43 numbers describing its motion, route, road and surroundings) to the Python trainer. "
         "The <b>policy</b> answers with a two-number <b>tactical action</b>: where to sit across the road and how fast to go. "
         "Pure-pursuit steering and a speed controller turn that into steering and pedals. While the car drives, the "
         "<b>reward function</b> scores it. The trainer (our own PPO implementation) collects these experiences and "
         "improves the policy with <b>Proximal Policy Optimisation</b>, helped by <b>behaviour cloning</b> from "
         "recorded drives of the rule-based autopilot, which acts as the expert."),
    Spacer(1, 4),
    table([["Stage", "What happens", "Section"],
           ["Observe", "43-number state s_t from the simulator", "1.3"],
           ["Act", "policy samples a_t = (offset, speed); controller executes it", "1.4, 2"],
           ["Score", "reward r_t from progress, lane keeping, safety and events", "3"],
           ["Learn", "PPO with GAE plus a behaviour-cloning term", "4, 5"],
           ["Evaluate", "fixed seeds: reached, clean runs, collisions per km", "7"]],
          [2.4 * cm, 11.0 * cm, 2.6 * cm]),
]

# ---------------------------------------------------------------- 1 formulation
story += [Paragraph("1. The problem as a Markov decision process", H1)]
story += [block("1.1 Objective",
    eq(r"J(\theta) = \mathbb{E}_{\tau \sim \pi_\theta}\!\left[\sum_{t=0}^{T} \gamma^{t}\, r_t\right],\qquad \gamma = 0.99"),
    where("&tau; is one episode (a drive from start A to goal B), &pi;<sub>&theta;</sub> the policy with network weights "
          "&theta;, r<sub>t</sub> the reward after decision t and &gamma; the discount factor."),
    meaning("Training looks for the weights &theta; that make the expected sum of rewards over a drive as large as possible. "
            "The discount &gamma; makes a reward k decisions in the future count &gamma;<super>k</super> as much as one now. "
            "With &gamma; = 0.99 the effective planning horizon is about 1/(1 - &gamma;) = 100 decisions, i.e. about 10 s of "
            "driving, long enough to plan braking for a junction or getting round a parked car."),
)]
story += [block("1.2 Decision timing",
    eq(r"r_t = \sum_{j=1}^{n} r^{\mathrm{phys}}_{t,j},\qquad n = \dfrac{0.1\ \mathrm{s}}{\Delta t_{\mathrm{physics}}}"),
    where("r<super>phys</super><sub>t,j</sub> is the reward added on physics step j inside decision t and "
          "&Delta;t<sub>physics</sub> the physics time step."),
    meaning("The policy decides 10 times per second, but the physics runs faster. The last action is repeated on every "
            "physics step until the next decision, and the reward of all those steps is added up into one reward per "
            "decision. Training therefore sees one (state, action, reward) triple every 0.1 s of simulated time."),
)]
story += [block("1.3 Observation vector (state)",
    eq([r"s_t = [\,s^{\mathrm{motion}}_{3},\ s^{\mathrm{route}}_{9},\ s^{\mathrm{road}}_{2},\ s^{\mathrm{situation}}_{10},\ s^{\mathrm{rays}}_{7},",
        r"s^{\mathrm{edges}}_{3},\ s^{\mathrm{lanes}}_{6},\ s^{\mathrm{leader}}_{2},\ s^{\mathrm{plan}}_{1}\,] \in \mathbb{R}^{43}"]),
    meaning("The state is a list of 43 numbers, grouped as below (the subscript is the size of each group). Every "
            "number is divided by a typical scale and clipped, so all inputs are of order 1; this keeps the network's "
            "inputs comparable and stops one large value (a 200 m distance, say) from swamping the others. "
            "The previous action is deliberately <i>not</i> observed: with it, behaviour cloning learns to copy its last "
            "action (the \"copycat\" problem) instead of reading the road."),
)]
story += [KeepTogether([
    table([["Group (size)", "Contents and normalisation"],
           ["Motion (3)", "forward speed v_z/20, sideways speed v_x/5, yaw rate w_y/2 (clipped)"],
           ["Route (9)", "route present; lateral error / lane width; sin and cos of heading error; bearing to the\n"
                         "route points 6, 12 and 24 m ahead; turn angle in the next 25 m / 90 deg; remaining distance / 200 m"],
           ["Road (2)", "distance from road centre / road half-width; inside a junction (0/1)"],
           ["Situation (10)", "speed limit / 50 km/h; leader present; gap / 45 m; closing speed / 15 m/s; leader is a\n"
                              "vehicle / person or animal / parked obstacle; junction ahead; junction gap / 40 m;\n"
                              "emergency vehicle behind (0/1)"],
           ["Rays (7)", "free distance along 7 rays at -90, -45, -20, 0, 20, 45, 90 deg / sensor range"],
           ["Edges (3)", "clearance to the kerb / 4 m; clearance to the centre line / 4 m; road half-width ahead / 8 m"],
           ["Lanes (6)", "for the left and right lane: gap ahead / 45 m, closing speed / 15 m/s, room beside us (0/1)"],
           ["Leader (2)", "leader's sideways position / 3 m; leader's half-width / 2 m"],
           ["Plan (1)", "the current sideways-offset command / maximum offset"]],
          [3.0 * cm, 14.0 * cm], size=8.4),
    Spacer(1, 6),
    eq([r"x^{\mathrm{ray}}_i = \dfrac{d_i}{R_{\mathrm{sensor}}},\qquad \theta_i \in \{-90^\circ, -45^\circ, -20^\circ, 0^\circ, 20^\circ, 45^\circ, 90^\circ\}",
        r"x^{\mathrm{head}} = (\sin e_{\psi},\ \cos e_{\psi}),\qquad x^{\mathrm{lat}} = \mathrm{clip}\!\left(\dfrac{e_{\mathrm{lat}}}{w_{\mathrm{lane}}},\ -3,\ 3\right)"]),
    where("d<sub>i</sub> is the free distance along ray i, R<sub>sensor</sub> the sensor range, e<sub>&psi;</sub> the signed "
          "heading error to the route and e<sub>lat</sub> the signed lateral error from the lane centre."),
    meaning("Each ray reads 1 when nothing is in range and approaches 0 as an obstacle gets close. The heading error is given as "
            "a sine and cosine pair rather than an angle so that the input is smooth: -179&deg; and +179&deg; are almost the "
            "same direction and get almost the same numbers."),
])]
story += [block("1.4 Tactical action space",
    eq([r"a_t = (a_1, a_2) \in [-1, 1]^2",
        r"o = \mathrm{clamp}_{\mathrm{road}}\!\left(a_1 \cdot 1.1\, w_{\mathrm{lane}}\right)",
        r"v^{*} = \min\!\left(\max(0,\ a_2)\, v_{\mathrm{cruise}},\ v_{\mathrm{route}}\right),\qquad a_2 < -0.6\ \Rightarrow\ \mathrm{reverse}"]),
    where("o is the sideways offset from the lane centre (m), w<sub>lane</sub> the lane width, v* the target speed, "
          "v<sub>cruise</sub> the cruise speed and v<sub>route</sub> the route's corner and arrival speed limit."),
    meaning("The policy does not steer the wheels directly. Its first output says where to sit across the road, up to 1.1 "
            "lane widths left or right of the lane centre (enough to pull out round a parked car), limited to stay on the road. "
            "Its second output is a fraction of the cruise speed; zero or below means stop and a firm negative value "
            "means back up. Pure-pursuit steering and a speed controller then do the low-level driving. Learning "
            "<i>what</i> to do rather than <i>how</i> to turn the wheel makes the problem far easier to learn."),
)]
story += [block("1.5 Expert actions (for behaviour cloning)",
    eq([r"a^{e}_1 = \mathrm{clip}\!\left(\dfrac{o_{\mathrm{expert}}}{1.1\, w_{\mathrm{lane}}},\ -1,\ 1\right)",
        r"a^{e}_2 = -0.85\ \ \mathrm{if\ reversing};\qquad a^{e}_2 = -0.3\ \ \mathrm{if}\ v_{\mathrm{cmd}} < 0.5\ \mathrm{km/h}",
        r"a^{e}_2 = \mathrm{clip}\!\left(\dfrac{v_{\mathrm{cmd}}}{v_{\mathrm{cruise}}},\ 0,\ 1\right)\ \ \mathrm{otherwise}"]),
    where("o<sub>expert</sub> and v<sub>cmd</sub> are the rule-based autopilot's own offset and speed command."),
    meaning("To learn from the autopilot, its decisions are written in the same action language as the policy's: "
            "this is simply the inverse of Section 1.4. Every recorded (state, expert action) pair is one training "
            "example for behaviour cloning (Section 5)."),
)]

# ---------------------------------------------------------------- 2 networks
story += [Paragraph("2. Policy and value networks", H1)]
story += [block("2.1 Actor and critic",
    eq([r"\mu_\theta(s):\ \mathbb{R}^{43} \to 256 \to 256 \to \mathbb{R}^{2},\qquad "
        r"V_\phi(s):\ \mathbb{R}^{43} \to 256 \to 256 \to \mathbb{R}",
        r"h_{\ell+1} = \mathrm{SiLU}(W_\ell\, h_\ell + b_\ell),\qquad \mathrm{SiLU}(x) = \dfrac{x}{1 + e^{-x}}"]),
    where("&mu;<sub>&theta;</sub> is the actor (policy mean), V<sub>&phi;</sub> the critic (value function), "
          "W<sub>l</sub>, b<sub>l</sub> the weights and biases of layer l."),
    meaning("Two separate multilayer perceptrons, each with two hidden layers of 256 units. The actor proposes the "
            "action; the critic estimates how much reward is still to come from a state, which PPO uses to judge whether an "
            "action turned out better or worse than expected. SiLU is a smooth version of ReLU."),
)]
story += [block("2.2 Gaussian policy",
    eq(r"\pi_\theta(a \mid s) = \mathcal{N}\!\left(a;\ \mu_\theta(s),\ \mathrm{diag}(\sigma^2)\right),\qquad "
       r"\sigma = e^{\log\sigma}"),
    eq(r"\log \pi_\theta(a \mid s) = \sum_{i=1}^{2}\left[-\dfrac{(a_i - \mu_i)^2}{2\sigma_i^2} - \log\sigma_i - \dfrac{1}{2}\log 2\pi\right]"),
    where("log &sigma; is a learned vector, the same in every state: -0.5 at the start, set to -1.2 after behaviour cloning. "
          "Sampled actions are clipped to [-1, 1] before they are sent to the car."),
    meaning("During training the policy does not always pick its best guess &mu;: it samples around it with spread &sigma;. "
            "This randomness is how it explores and discovers better behaviour. The log-probability formula is what PPO "
            "differentiates to make good actions more likely. At test time the mean &mu; is used."),
)]
story += [block("2.3 Policy entropy",
    eq(r"H[\pi_\theta] = \sum_{i=1}^{2}\left(\dfrac{1}{2} + \dfrac{1}{2}\log 2\pi + \log\sigma_i\right)"),
    meaning("Entropy measures how random the policy is. Because &sigma; does not depend on the state, it depends only on "
            "log &sigma;: with log &sigma; = -1.2 it is 2 &times; (1.419 - 1.2) = about 0.44. A small entropy bonus in the loss "
            "(Section 4.7) stops the policy from becoming certain too early and ceasing to explore."),
)]
story += [block("2.4 Observation normalisation (running mean and variance)",
    eq([r"\delta = \bar{x}_B - \hat{\mu},\qquad N = c + n",
        r"\hat{\mu} \leftarrow \hat{\mu} + \delta\,\dfrac{n}{N},\qquad "
        r"\hat{\sigma}^2 \leftarrow \dfrac{\hat{\sigma}^2 c + \sigma_B^2\, n + \delta^2\, \dfrac{c\,n}{N}}{N},\qquad c \leftarrow N"]),
    eq(r"\tilde{x} = \mathrm{clip}\!\left(\dfrac{x - \hat{\mu}}{\sqrt{\hat{\sigma}^2 + 10^{-8}}},\ -5,\ 5\right)"),
    where("x-bar<sub>B</sub> and &sigma;<sub>B</sub><super>2</super> are the mean and variance of a new batch of n observations, "
          "c the number of observations seen so far (starting at 10<super>-4</super>), and mu-hat, sigma-hat<super>2</super> the running estimates."),
    meaning("Each of the 43 inputs is shifted and scaled to mean 0 and variance 1 using statistics gathered over all data "
            "seen so far (the parallel form of Welford's algorithm, which merges a whole batch at once without "
            "numerical trouble). Clipping at &plusmn;5 standard deviations keeps rare extreme values from destabilising the "
            "network. Both actor and critic see the normalised input."),
)]

# ---------------------------------------------------------------- 3 reward
story += [PageBreak(), Paragraph("3. Reward function", H1),
          para("The reward tells the agent what good driving is. It is the sum of small <b>shaping terms</b>, added on every "
               "physics step and guiding behaviour continuously, plus large <b>event rewards</b> for reaching the goal, "
               "crashing or getting stuck. No terminal penalty is applied during the first 10 physics steps after a "
               "respawn, while the car settles.")]
story += [block("3.1 Step scaling",
    eq(r"k = \dfrac{\Delta t_{\mathrm{physics}}}{0.1\ \mathrm{s}}"),
    meaning("Rate-type terms are written per 0.1 s decision. Multiplying them by k on every physics step means that "
            "their total per second is the same whatever the physics step, so changing the simulation rate does not change "
            "what the agent is taught. Distances and one-off events are not scaled."),
)]
story += [block("3.2 Total shaping reward per physics step",
    eq([r"r = -r_{\mathrm{time}} + r_{\mathrm{progress}} "
        r"- r_{\mathrm{lane}} - r_{\mathrm{head}} - r_{\mathrm{kerb}} - r_{\mathrm{centre}}",
        r"-\ r_{\mathrm{speed}} - r_{\mathrm{comfort}} - r_{\mathrm{offroad}} - r_{\mathrm{wait}} + R_{\mathrm{event}}"]),
    meaning("The individual terms are explained one by one below. Their sizes are balanced so that steady progress is "
            "clearly worth more than the small costs of normal driving, while unsafe behaviour costs more than it gains."),
)]
story += [block("3.3 Time and progress",
    eq([r"r_{\mathrm{time}} = 0.001\,k",
        r"r_{\mathrm{progress}} = 0.05\,\mathrm{clip}(\Delta d,\ -2,\ 2)"]),
    where("&Delta;d is the distance gained along the planned route since the last physics step (m); negative when moving backwards."),
    meaning("A small constant cost (0.01 per second) makes dawdling unattractive. Progress pays 0.05 per metre, so "
            "driving 100 m earns +5, as much as reaching the goal; backing up costs the same amount, so reversing is "
            "only worth it when it leads to more progress later. The clip ignores jumps of the route position "
            "(for example on a respawn)."),
)]
story += [block("3.4 Lane keeping",
    eq([r"r_{\mathrm{lane}} = k\left[\,0.004\,|e_{\mathrm{lat}}| + (0.03 + 0.03\,\tau)\,\max(0,\ |e_{\mathrm{lat}}| - 0.6)\,\right]",
        r"\tau = \mathrm{clip}\!\left(\dfrac{\theta_{15\,\mathrm{m}}}{45^\circ},\ 0,\ 1\right),\qquad |e_{\mathrm{lat}}| \leq 4\ \mathrm{m}"]),
    where("e<sub>lat</sub> is the lateral distance from the lane centre and &theta;<sub>15 m</sub> the route's turn angle over the next 15 m. "
          "Not applied while the car is getting round an obstacle."),
    meaning("Small deviations cost very little, so the car is free to drive naturally. Beyond 0.6 m, which is roughly where "
            "it starts leaving its lane, the cost rises about eight times faster, and twice that on sharp bends, "
            "which teaches the car not to cut corners. While it passes a parked car, leaving the lane is the right thing "
            "to do, so the term is switched off."),
)]
story += [block("3.5 Heading",
    eq(r"r_{\mathrm{head}} = 0.01\,k\,(1 - \cos e_{\psi})"),
    where("e<sub>&psi;</sub> is the angle between the car's heading and the route direction."),
    meaning("Zero when the car points along the route, rising smoothly as it turns away (0.01 per decision when "
            "at right angles). It discourages weaving and pointing across the road."),
)]
story += [block("3.6 Road edges",
    eq([r"r_{\mathrm{kerb}} = 0.02\,k\,\mathrm{clip}(0.3 - d_{\mathrm{kerb}},\ 0,\ 2)\qquad \mathrm{if}\ d_{\mathrm{kerb}} < 0.3\ \mathrm{m}",
        r"r_{\mathrm{centre}} = 0.01\,k\qquad \mathrm{if\ more\ than\ 0.5\ m\ over\ the\ centre\ line}"]),
    where("d<sub>kerb</sub> is the clearance from the side of the car to the kerb. Neither term applies inside a junction; "
          "the centre-line term is waived while getting round an obstacle."),
    meaning("The distance rays pass over the 20 cm kerbs, so these terms teach the car where the road actually ends: "
            "a growing cost for brushing the kerb, and a flat cost for drifting into oncoming traffic."),
)]
story += [block("3.7 Safe speed",
    eq([r"d_{\mathrm{stop}} = \min(g_{\mathrm{ahead}},\ g_{\mathrm{junction}}) - 2.5\ \mathrm{m}",
        r"v_{\mathrm{safe}} = \min\!\left(v_{\mathrm{limit}},\ \sqrt{2 \cdot 3 \cdot \max(0,\ d_{\mathrm{stop}})} + 0.5\,v_{\mathrm{lead}}\right)"]),
    eq(r"r_{\mathrm{speed}} = 0.05\,k\,\min\!\left(\dfrac{v - v_{\mathrm{safe}}}{3},\ 3\right)\qquad \mathrm{if}\ v > v_{\mathrm{safe}} + 0.5\ \mathrm{m/s}"),
    where("g<sub>ahead</sub> is the gap to the road user ahead, g<sub>junction</sub> the distance to the next junction stop, "
          "v<sub>lead</sub> the leader's forward speed and v<sub>limit</sub> the lower of the cruise speed and the situation's speed limit."),
    meaning("From v<super>2</super> = 2ad, a car braking at a = 3 m/s&sup2; can stop within d metres if its speed is at most "
            "sqrt(2 &middot; 3 &middot; d). The safe speed is that value for the free distance ahead (keeping 2.5 m spare), "
            "plus half the leader's speed since the leader is also moving away. Going faster than this is penalised in "
            "proportion to the excess, up to a cap, so the car learns to slow down early for traffic and junctions."),
)]
story += [block("3.8 Comfort, off-road and waiting",
    eq([r"r_{\mathrm{comfort}} = 0.005\,|a_{1,t} - a_{1,t-1}| + 0.002\,|a_{2,t} - a_{2,t-1}|",
        r"r_{\mathrm{offroad}} = 0.02\,k\quad \mathrm{per\ step\ off\ the\ asphalt}",
        r"r_{\mathrm{wait}} = 0.01\,k\quad \mathrm{per\ step\ stopped}\ (v < 0.5\ \mathrm{m/s})\ \mathrm{behind\ a\ parked\ obstacle}"]),
    where("a<sub>1,t</sub> - a<sub>1,t-1</sub> and a<sub>2,t</sub> - a<sub>2,t-1</sub> are the changes in the two actions since the last step; "
          "\"behind a parked obstacle\" means within 8 m of it."),
    meaning("Changing the action abruptly from one step to the next is penalised, which gives smooth steering and pedals. "
            "Leaving the asphalt costs a little on every step (and ends the episode if it goes far, see 3.9). "
            "Waiting behind a parked car is not a solution, so it slowly costs reward until the agent learns to go round."),
)]
story += [KeepTogether([Paragraph("3.9 Event rewards", H2),
    table([["Event", "Reward", "Episode"],
           ["Reaching the goal", "+5", "ends"],
           ["Collision (person, animal, scenery, or any fast impact)", "-3", "ends"],
           ["Light collision: below 3 m/s into a vehicle or parked obstacle", "-3", "continues (the 3rd ends it)"],
           ["Scraping the same object again within 3 s", "-0.2", "continues"],
           ["Recovered after a light collision (5 m further along the route)", "+1", "continues"],
           ["Not recovered within 25 s of a light collision", "-2", "ends"],
           ["Getting past a parked or broken-down vehicle", "+1.5", "continues"],
           ["Leaving the road (more than 4 m beyond the edge)", "-2", "ends"],
           ["Waiting behind a parked obstacle for more than 12 s", "-3", "ends"],
           ["Standing still for 20 s although the way is clear", "-1", "ends"],
           ["Struck by a moving road user while standing still (< 0.5 m/s)", "0", "continues"]],
          [10.0 * cm, 1.8 * cm, 5.2 * cm], size=8.6),
    meaning("Events are rare but large, and they define the task: get to B without hitting anything. A light bump does not "
            "end the episode, so the policy also learns what to do <i>after</i> a mistake (back off, go round), which it never "
            "saw while every collision ended the drive. Being hit while stopped is not the policy's fault and is not "
            "penalised, so stopping near people stays the safe choice. Getting stuck is penalised as heavily as crashing, "
            "otherwise standing still forever would be the easiest way to avoid collisions."),
])]

# ---------------------------------------------------------------- 4 PPO
story += [PageBreak(), Paragraph("4. Proximal Policy Optimisation (PPO)", H1),
          para("Training alternates between two phases: <b>collect</b> a rollout of experience with the current policy "
               "(4,096 or 8,192 decisions from the four simulators), then <b>update</b> the networks on it for 4 epochs in "
               "minibatches of 512, and repeat.")]
story += [block("4.1 Return",
    eq(r"R_t = \sum_{l=0}^{T-t-1} \gamma^{l}\, r_{t+l} \;+\; \gamma^{T-t}\, V(s_T)\,(1 - \mathrm{done}_T)"),
    meaning("The return is the discounted reward actually collected from step t onwards. When a rollout stops in the "
            "middle of an episode, the rest of the future is estimated by the critic's value of the last state "
            "(\"bootstrapping\"); when the episode really ended, there is no future and nothing is added."),
)]
story += [block("4.2 Temporal-difference error and generalised advantage estimation (GAE)",
    eq(r"\delta_t = r_t + \gamma\,V(s_{t+1})\,(1 - \mathrm{done}_t) - V(s_t)"),
    eq([r"\hat{A}_t = \delta_t + \gamma\lambda\,(1 - \mathrm{done}_t)\,\hat{A}_{t+1} \;=\; \sum_{l \geq 0} (\gamma\lambda)^{l}\,\delta_{t+l}",
        r"R_t = \hat{A}_t + V(s_t),\qquad \gamma = 0.99,\quad \lambda = 0.95"]),
    where("done<sub>t</sub> is 1 if the episode ended at step t, otherwise 0. The sum is computed backwards through each trajectory."),
    meaning("&delta;<sub>t</sub> asks: was the outcome of this one step better than the critic expected? The advantage "
            "&Acirc;<sub>t</sub> adds these surprises up over the following steps, weighting distant ones less. It says "
            "how much better action a<sub>t</sub> was than the policy's average behaviour in s<sub>t</sub>. "
            "&lambda; trades bias against variance: &lambda; = 0 trusts the critic completely (low variance, but biased if the "
            "critic is wrong), &lambda; = 1 uses the actual rewards (unbiased but noisy). R<sub>t</sub> is the critic's training target."),
)]
story += [block("4.3 Advantage normalisation",
    eq(r"\hat{A}_t \leftarrow \dfrac{\hat{A}_t - \mathrm{mean}(\hat{A})}{\mathrm{std}(\hat{A}) + 10^{-8}}"),
    meaning("Within each rollout the advantages are rescaled to mean 0 and standard deviation 1. The size of the policy "
            "update then no longer depends on the scale of the reward, and about half the actions are pushed up and half down."),
)]
story += [block("4.4 Probability ratio",
    eq(r"\rho_t(\theta) = \dfrac{\pi_\theta(a_t \mid s_t)}{\pi_{\theta_{\mathrm{old}}}(a_t \mid s_t)} "
       r"= \exp\!\left(\log\pi_\theta(a_t \mid s_t) - \log\pi_{\theta_{\mathrm{old}}}(a_t \mid s_t)\right)"),
    meaning("How much more (or less) likely the updated policy makes the action that was actually taken, compared with "
            "the policy that collected the data. &rho; = 1 means no change. It is computed from log-probabilities for "
            "numerical stability."),
)]
story += [block("4.5 Clipped surrogate objective",
    eq(r"L^{\mathrm{CLIP}}(\theta) = \mathbb{E}_t\!\left[\min\!\left(\rho_t\,\hat{A}_t,\ "
       r"\mathrm{clip}(\rho_t,\ 1-\epsilon,\ 1+\epsilon)\,\hat{A}_t\right)\right],\qquad \epsilon = 0.2"),
    meaning("This is the heart of PPO. Maximising &rho;&Acirc; makes better-than-expected actions (&Acirc; &gt; 0) more likely and "
            "worse ones (&Acirc; &lt; 0) less likely. The clip removes any gain from moving the probability of an action by more "
            "than 20 % in one update: for &Acirc; &gt; 0 the objective stops growing once &rho; &gt; 1.2, for &Acirc; &lt; 0 once "
            "&rho; &lt; 0.8. Taking the minimum keeps the pessimistic value, so the policy changes in small, safe steps and "
            "the same rollout can be reused for several epochs."),
)]
story += [block("4.6 Clipped value loss",
    eq([r"L^{V}(\phi) = \mathbb{E}_t\!\left[\max\!\left((V_\phi(s_t) - R_t)^2,\ (V^{\mathrm{clip}}_t - R_t)^2\right)\right]",
        r"V^{\mathrm{clip}}_t = V_{\mathrm{old}}(s_t) + \mathrm{clip}\!\left(V_\phi(s_t) - V_{\mathrm{old}}(s_t),\ -\epsilon,\ \epsilon\right)"]),
    meaning("The critic is trained to predict the return R<sub>t</sub> by squared error. As with the policy, its prediction "
            "is not allowed to profit from moving more than &epsilon; = 0.2 from its old value in one update (the larger of the "
            "two errors is used), which keeps value estimates stable (the same scheme as Unity ML-Agents)."),
)]
story += [block("4.7 Total loss",
    eq(r"L(\theta, \phi) = -L^{\mathrm{CLIP}}(\theta) + c_V\, L^{V}(\phi) - c_H\, H[\pi_\theta] + \beta_k\, L^{\mathrm{BC}}(\theta)"),
    where("c<sub>V</sub> = 0.5, c<sub>H</sub> = 0.005 and &beta;<sub>k</sub> the behaviour-cloning weight of Section 5.2."),
    meaning("All four goals are combined into one number that the optimiser minimises: improve the policy (the minus sign "
            "turns maximising L<super>CLIP</super> into minimising), fit the critic, keep some randomness for exploration "
            "(entropy bonus) and stay close to the expert's behaviour (behaviour-cloning term)."),
)]
story += [block("4.8 Gradient clipping",
    eq(r"g \leftarrow g \cdot \min\!\left(1,\ \dfrac{0.5}{\Vert g \Vert_2}\right)"),
    where("g is the gradient of L with respect to all network parameters together."),
    meaning("If a minibatch produces an unusually large gradient, it is scaled down to length 0.5 before the update, so a "
            "single bad batch cannot throw the networks far off."),
)]
story += [block("4.9 Adam optimiser",
    eq([r"m_t = \beta_1 m_{t-1} + (1 - \beta_1)\, g_t,\qquad v_t = \beta_2 v_{t-1} + (1 - \beta_2)\, g_t^2",
        r"\theta_t = \theta_{t-1} - \eta_t\, \dfrac{\hat{m}_t}{\sqrt{\hat{v}_t} + \varepsilon},\qquad "
        r"\hat{m}_t = \dfrac{m_t}{1 - \beta_1^t},\quad \hat{v}_t = \dfrac{v_t}{1 - \beta_2^t}"]),
    where("&beta;<sub>1</sub> = 0.9, &beta;<sub>2</sub> = 0.999 (PyTorch defaults) and &epsilon; = 10<super>-5</super>."),
    meaning("Adam keeps running averages of each parameter's gradient (m) and squared gradient (v) and moves each parameter "
            "by roughly the learning rate in the direction of its averaged gradient. This adapts the step size per "
            "parameter and copes well with noisy RL gradients."),
)]
story += [block("4.10 Learning-rate schedule",
    eq(r"\eta_t = \eta_0 \cdot \max\!\left(0.05,\ 1 - \dfrac{t}{T_{\max}}\right)"),
    where("t is the number of decisions collected so far, T<sub>max</sub> the training budget and "
          "&eta;<sub>0</sub> = 3 &times; 10<super>-4</super> (4 &times; 10<super>-4</super> in the final stage)."),
    meaning("Large steps early on, when there is a lot to learn, shrinking linearly to 5 % of the start value as training "
            "ends, so the final policy settles instead of oscillating."),
)]
story += [block("4.11 Training diagnostics",
    eq([r"\widehat{KL} = \mathbb{E}_t\!\left[(\rho_t - 1) - \log\rho_t\right]",
        r"f_{\mathrm{clip}} = \mathbb{E}_t\!\left[\mathbf{1}\!\left(|\rho_t - 1| > \epsilon\right)\right]"]),
    meaning("These are logged after every update but do not affect training. The approximate KL divergence measures how "
            "far the policy moved in one update (always 0 or more); the clip fraction is the share of samples whose ratio hit the "
            "clip. Values that grow large warn that the learning rate is too high."),
)]

# ---------------------------------------------------------------- 5 BC
story += [Paragraph("5. Behaviour cloning from the autopilot", H1),
          para("Pure RL from random behaviour would take a very long time to discover even basic lane keeping. The "
               "rule-based autopilot already drives reasonably, so its recorded decisions (71,963 state-action pairs from 8 "
               "demonstration files in the final stage) are used twice: to pre-train the policy, and as an extra loss "
               "term during PPO.")]
story += [block("5.1 Pre-training (supervised)",
    eq(r"L^{\mathrm{BC}}(\theta) = \dfrac{1}{2\,|B|}\sum_{(s_e,\, a_e) \in B}\ \sum_{i=1}^{2}\left(\mu_{\theta,i}(\tilde{s}_e) - a_{e,i}\right)^2"),
    where("B is a minibatch of 512 expert pairs, s-tilde<sub>e</sub> the normalised expert observation and a<sub>e</sub> the expert action "
          "(Section 1.5). Trained for 60 epochs with Adam at learning rate 10<super>-3</super>; afterwards log &sigma; is set to -1.2."),
    meaning("Before any RL, the actor is trained like an ordinary regression network to output what the autopilot would do "
            "(mean squared error). The policy therefore starts as an imitation of the expert. Setting a small &sigma; "
            "(e<super>-1.2</super> = about 0.3) then makes it explore <i>around</i> that behaviour rather than wildly. "
            "Part of the data is held out to check that the imitation generalises."),
)]
story += [block("5.2 Behaviour-cloning term during PPO",
    eq(r"\beta_k = \max\!\left(\beta_{\mathrm{floor}},\ \beta_0 \cdot \max\!\left(0,\ 1 - \dfrac{k}{K}\right)\right),\qquad "
       r"\beta_0 = 1,\quad K = 40"),
    where("k is the index of the PPO update; &beta;<sub>floor</sub> = 0.05 in the first stage and 0.2 in the final stage. "
          "In each minibatch the BC loss of 5.1 is evaluated on 512 randomly drawn expert pairs."),
    meaning("Early in training, staying close to the expert is weighted as strongly as the RL objective, so the policy cannot "
            "forget what it learned in pre-training while the critic is still inaccurate. The weight then decays linearly "
            "over 40 updates, letting reward take over and the policy improve beyond the expert. It never goes to zero: the "
            "floor keeps rare but important expert skills, such as overtaking a parked car, that the reward alone seldom "
            "reinforces."),
)]

# ---------------------------------------------------------------- 6 procedure
story += [KeepTogether([Paragraph("6. Training procedure and hyperparameters", H1), Paragraph("6.1 Algorithm", H2),
    para("1. Load the expert demonstrations, update the observation normaliser with them and pre-train the actor (5.1)."),
    para("2. Start 4 headless simulators (20&times; real time, about 175 decisions per second in total)."),
    para("3. Run the policy, sampling a<sub>t</sub> ~ &pi;<sub>&theta;</sub>(&middot;|s<sub>t</sub>), and store "
         "(s<sub>t</sub>, a<sub>t</sub>, log &pi;, V(s<sub>t</sub>), r<sub>t</sub>, done<sub>t</sub>) until the rollout is full."),
    para("4. Compute advantages and returns with GAE (4.2), bootstrapping unfinished episodes with the critic (4.1)."),
    para("5. For 4 epochs over shuffled minibatches of 512, minimise the total loss (4.7) with gradient clipping and Adam."),
    para("6. Lower the learning rate (4.10) and the BC weight (5.2), log the diagnostics (4.11), save a checkpoint, and go back to step 3."),
    Spacer(1, 6),
])]
story += [KeepTogether([Paragraph("6.2 Hyperparameters", H2),
    table([["Setting", "Value"],
           ["Observation / action size", "43 / 2 (tactical: offset, target speed)"],
           ["Networks", "separate actor and critic MLPs, 2 hidden layers of 256, SiLU"],
           ["Initial log sigma", "-0.5 (-1.2 after behaviour cloning)"],
           ["Optimiser", "Adam, eps 1e-5; lr 3e-4 (4e-4 final stage), linear decay to 5%"],
           ["Discount gamma / GAE lambda", "0.99 / 0.95"],
           ["PPO clip epsilon / value coef. / entropy coef.", "0.2 / 0.5 / 0.005"],
           ["Epochs / minibatch per update", "4 / 512"],
           ["Rollout per update", "8,192 decisions (first stage), 4,096 (final stage)"],
           ["Gradient clipping", "global norm 0.5"],
           ["Behaviour cloning", "60 epochs at lr 1e-3; weight 1.0 decaying over 40 updates to 0.05 / 0.2"],
           ["Expert data", "71,963 decisions from 8 demonstration files (final stage)"],
           ["Training budget", "3 M decisions (first stage); final policy at 6.8 M decisions"]],
          [6.6 * cm, 10.4 * cm], size=8.8)])]

# ---------------------------------------------------------------- 7 evaluation
story += [Paragraph("7. Evaluating the trained policy", H1),
          para("The trained policy is tested deterministically (it uses &mu;<sub>&theta;</sub>(s), without sampling) on a fixed set of "
               "seeded scenarios, and the same seeds are driven by the rule-based autopilot for comparison. In evaluation "
               "a collision does not end the drive.")]
story += [block("7.1 Episode time limit",
    eq(r"T_{\mathrm{limit}} = 40 + \dfrac{d_{\mathrm{route}}}{3}\ \ \mathrm{s}"),
    where("d<sub>route</sub> is the route length in metres."),
    meaning("Every drive gets 40 s plus the time needed at an average of 3 m/s (about 11 km/h), which is generous for city "
            "driving but rules out a car that is stuck or crawling."),
)]
story += [block("7.2 Metrics",
    eq([r"\mathrm{Reached} = \dfrac{N_{\mathrm{reach}}}{N},\qquad "
        r"\mathrm{Clean} = \dfrac{N_{\mathrm{reach,\ no\ collision}}}{N}",
        r"\mathrm{Collisions\ per\ km} = \dfrac{1000\, N_{\mathrm{coll}}}{\sum_j d_j}"]),
    where("N is the number of seeded drives and d<sub>j</sub> the distance driven in drive j (m). Contacts in which a moving "
          "road user struck the stationary car are not counted."),
    meaning("Reached measures whether the car gets to its goal; Clean whether it gets there without touching anything. "
            "Collisions per kilometre divides by distance so that a driver that covers more ground is not penalised simply "
            "for being on the road longer."),
)]
story += [block("7.3 McNemar's exact test (paired completion)",
    eq([r"p = \min(1,\ p_2),\qquad p_2 = 2\sum_{i=0}^{\min(b,\,c)} C(n,\,i)\; 0.5^{\,n}",
        r"n = b + c,\qquad C(n,\,i) = \dfrac{n!}{i!\,(n-i)!}"]),
    where("b is the number of seeds only the RL policy completed and c the number only the autopilot completed."),
    meaning("Because both drivers face exactly the same seeds, only the seeds where they disagree carry information. If the "
            "two were equally good, each disagreement would go either way with probability 0.5; p is the chance of a split "
            "at least as lopsided as the one observed. A difference is called significant when p &lt; 0.05."),
)]
story += [block("7.4 Exact comparison of collision rates",
    eq(r"k_1 \mid (k_1 + k_2 = n)\ \sim\ \mathrm{Binomial}\!\left(n,\ \dfrac{d_1}{d_1 + d_2}\right)"),
    where("k<sub>1</sub>, k<sub>2</sub> are the two drivers' collision counts over distances d<sub>1</sub>, d<sub>2</sub>."),
    meaning("If both drivers had the same collision rate per kilometre, each of the n collisions would belong to driver 1 "
            "with probability equal to driver 1's share of the distance. Comparing the observed k<sub>1</sub> with this "
            "binomial distribution gives an exact p-value without assuming large counts."),
)]


def footer(canvas, doc):
    canvas.saveState()
    canvas.setFont("Helvetica", 8)
    canvas.setFillColor(colors.HexColor("#777777"))
    canvas.drawString(2 * cm, 1.2 * cm, "Project 174 - Reinforcement-learning formulas")
    canvas.drawRightString(A4[0] - 2 * cm, 1.2 * cm, f"Page {doc.page}")
    canvas.restoreState()


doc = SimpleDocTemplate(OUT, pagesize=A4, leftMargin=2 * cm, rightMargin=2 * cm, topMargin=1.8 * cm,
                        bottomMargin=2 * cm, title="Project 174: Reinforcement-Learning Formulas", author="Project 174 team")
doc.build(story, onFirstPage=footer, onLaterPages=footer)
print("wrote", OUT, "equations:", _eqno[0])
