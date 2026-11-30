"""Applies the review fixes (items 2-31 of the review list) to the report's content files. Run once."""
import io, re, sys

def patch(path, pairs, regex=()):
    s = io.open(path, encoding='utf8').read()
    for a, b in pairs:
        n = s.count(a)
        if n != 1:
            sys.exit('%s: expected 1 match, found %d: %s' % (path, n, a[:90]))
        s = s.replace(a, b)
    for pat, repl in regex:
        s2, n = re.subn(pat, repl, s, flags=re.S)
        if n != 1:
            sys.exit('%s: regex matched %d times: %s' % (path, n, pat[:90]))
        s = s2
    io.open(path, 'w', encoding='utf8').write(s)
    print('ok', path, len(pairs) + len(regex))

def code_block(marker, new):
    """Regex replacing the whole ('code', '''...''') item that contains `marker`."""
    return (r"\('code', '''(?:(?!''').)*?" + re.escape(marker) + r"(?:(?!''').)*?'''\)", lambda m: "('code', '''" + new.strip('\n') + "''')")

# ------------------------------------------------------------------ content.py
(lambda *a, **k: None)('content.py', [
    ("    'designation': 'Assistant Professor',\n}",
     "    'designation': 'Assistant Professor',\n"
     "    # PES2UG23AM062 is in CSE (AI & ML): name both programmes where the template names the degree.\n"
     "    'degree_cover_from': 'Computer Science &amp; Engineering<',\n"
     "    'degree_cover_to': 'Computer Science &amp; Engineering / CSE (AI &amp; ML)<',\n"
     "    'degree_cert_from': 'in Computer Science and Engineering under rules',\n"
     "    'degree_cert_to': 'in Computer Science and Engineering / Computer Science and Engineering (AI &amp; ML) under rules',\n"
     "    'degree_decl_from': '>Computer Science and Engineering<',\n"
     "    'degree_decl_to': '>Computer Science and Engineering / Computer Science and Engineering (AI &amp; ML)<',\n}"),
    ('for organizing, managing', 'for organising, managing'),
    ('Over three phases we prepared the India Driving Dataset', 'We prepared the India Driving Dataset'),
])

# ------------------------------------------------------------------ chapters 1-3
(lambda *a, **k: None)('ch1_3.py', [
    ('Indian city roads break most of them at once [@idd].', 'Indian city roads break most of them at once [@idd] ({fig:iddscene}).'),
    ('We fine-tuned YOLO models on IDD and deploy a COCO-pretrained', 'We fine-tuned YOLO models on IDD and deployed a COCO-pretrained'),
])

# ------------------------------------------------------------------ chapters 4-5
(lambda *a, **k: None)('ch4_5.py', [
    ("], [2200, 3400, 4000], 20),\n('fig', os.path.join(FIG, 'use_case.png')",
     "], [2200, 3400, 4000], 20, 'tab:users'),\n('fig', os.path.join(FIG, 'use_case.png')"),
    ("('h2', '4.3 User Classes and Characteristics'),",
     "('h2', '4.3 User Classes and Characteristics'),\n('p', '{tab:users} lists the four classes of user and how each uses the system.'),"),
    ("('h2', '4.4 Operating Environment'),",
     "('h2', '4.4 Operating Environment'),\n('p', '{tab:env} lists the hardware and software on which the system was developed and evaluated.'),"),
    ("('h2', '4.6 Functional Requirements'),",
     "('h2', '4.6 Functional Requirements'),\n('p', '{tab:fr} lists the functional requirements; Chapter 7 describes how each is implemented.'),"),
    ('about 3.5 m elsewhere', 'about 3.5 m elsewhere'),
    ("('chapter', 5, 'System Design'),\n('h2', '5.1 High-Level Architecture'),",
     "('chapter', 5, 'System Design'),\n"
     "('p', 'This chapter gives the high-level design (HLD) in Sections 5.1 to 5.3 — the architecture, the design decisions and the complete pipeline — and the low-level design (LLD) in Sections 5.4 to 5.8: the classes, the sequence and deployment diagrams, the data and the scenarios.'),\n"
     "('h2', '5.1 High-Level Design (HLD): System Architecture'),"),
    ("('h2', '5.4 Master Class Diagram'),", "('h2', '5.4 Low-Level Design (LLD): Master Class Diagram'),"),
    ("whose drive mode selects which decision module is in charge.'),",
     "whose drive mode selects which decision module is in charge. {tab:classes} describes the responsibility of each class.'),"),
    ("validates the reply against the allowed manoeuvres and returns it.",
     "validates the reply against the allowed manoeuvres and returns it as JSON (fields `maneuver`, `target_speed_kph` and `reason`; the code uses the American spelling for the field name)."),
    ("After every 4096 decisions the trainer runs the PPO update and sends the new policy back.",
     "After every 8,192 decisions (4,096 in the final training stage) the trainer runs the PPO update and sends the new policy back."),
    ("'Observation–action pairs from the autopilot (about 36,000 decisions)'",
     "'Observation–action pairs from the autopilot (71,963 decisions in eight files)'"),
])

# ------------------------------------------------------------------ chapters 6-7
patch('ch6_7.py', [
    ("Only front-facing images were retained to match the ego-vehicle viewpoint, images were resized to 640 × 640 pixels for training,",
     "Only front-facing images were retained to match the ego-vehicle viewpoint; the Phase 1 YOLOv8 run used an input size of 768 pixels ({fig:colab}) and the Phase 2 YOLOv5m run 640 pixels;"),
    ("in Phase 2 a YOLOv5m model was fine-tuned on the full IDD validation protocol for 50 epochs at 640 pixels,",
     "in Phase 2 a YOLOv5m model was fine-tuned on the IDD training split for 50 epochs at 640 pixels and evaluated on the full IDD validation split,"),
    ("where *L*^{V} is the value loss, *H* the policy entropy and *L*^{BC} the negative log-likelihood of the expert’s actions; the weight β_{k} decays from 1.0 to a floor of 0.2.",
     "where *L*^{V} is the value loss, *H* the policy entropy and *L*^{BC} the mean squared error between the policy’s mean action and the expert’s action. The weight β_{k} decayed from 1.0 to a floor of 0.05 in the first training stage; the final stage, which produced the evaluated policy, kept a floor of 0.2."),
    ("+ β_{k}·L^{BC}(θ) ,    β_{k}: 1.0 → 0.2'", "+ β_{k}·L^{BC}(θ)'"),
    ("The narrow residential street is excluded from training altogether and used only for testing,",
     "When a start is drawn on the A-to-B route, 30% of the draws place the car 15–40 m before a parked obstacle, a small overtaking curriculum. The narrow residential street is excluded from training altogether and used only for testing,"),
    ("('h2', '7.1 Technology Stack'),", "('h2', '7.1 Technology Stack'),\n('p', '{tab:tech} lists the technologies used in each part of the system.'),"),
    ("('fig', os.path.join(P2, 'p24_2.png'), 3.8, 'YOLOv8 training on IDD in Google Colab: per-epoch losses and validation precision, recall and mAP', 'fig:colab'),",
     "('p', '{fig:colab} shows part of the Phase 1 YOLOv8 training log: the training losses of epochs 40–44 and the validation precision, recall and mAP@0.5 on 425 images.'),\n"
     "('fig', os.path.join(OWN, 'colab_log_light.png'), 4.6, 'Phase 1 YOLOv8 training on IDD in Google Colab (input size 768): losses and validation precision, recall and mAP@0.5 for epochs 40–44', 'fig:colab'),"),
    ("with a confidence threshold of 0.35 (0.20 for people, who are small in the frame)",
     "with a confidence threshold of 0.35 (0.25 for motorcycles and 0.20 for people, who are small in the frame)"),
    ("and Blender-generated shop rows, tea stalls and vendor carts, and `TestTownLook` sets the sky, haze and post-processing.",
     "and Blender-generated shop rows, tea stalls and vendor carts ({fig:models}), and `TestTownLook` sets the sky, haze and post-processing. {fig:market} shows the market street."),
    ("or wait hidden in front of a stopped bus and step out as the ego car approaches;",
     "or wait hidden behind a stopped bus and step out as the ego car approaches;"),
    ("where *v* is the speed, *v*_{0} the desired speed, *s* the gap to the leader,",
     "where *v* is the speed, *v*_{0} the desired speed, *s* the gap to the leader, *s*∗ the desired gap,"),
    ("Demonstrations are recorded from the autopilot driving the randomised scenarios (`RLDemoRecorder`: four files, about 36,000 decisions, no collisions).",
     "Demonstrations are recorded from the autopilot (`RLDemoRecorder`): the final training stage used 71,963 decisions from eight files, four on the fixed route and four on the randomised scenarios, in which the expert had no collision."),
], regex=[
    (r"\('eq', 'x̂ = .*?', 'eq:yolo'\),",
     lambda m: "('eq', 'x̂ = (x_{min} + x_{max}) / (2W) ,    ŵ = (x_{max} − x_{min}) / W', 'eq:yolo'),\n"
               "('p', 'and likewise ŷ and ĥ with *y* and the image height *H*.'),"),
    (r"\('eq', 'a = a_\{max\}.*?', 'eq:idm'\),",
     lambda m: "('eq', 'a = a_{max} · [ 1 − (v / v_{0})^{4} − ( s∗(v, Δv) / s )^{2} ] ,    s∗(v, Δv) = s_{0} + v·T + v·Δv / (2√(a_{max}·b))', 'eq:idm'),"),
    code_block('for split in (train, val):', '''
for split in (train, val):
    for image_id in read_list(split + ".txt"):
        if "frontFar" not in image_id: continue
        tree = parse_xml(Annotations / image_id + ".xml")
        W, H = tree.size
        lines = []
        for obj in tree.objects:
            # kept: car, truck, bus, motorcycle, autorickshaw, person
            if obj.name not in CLASSES: continue
            x0, y0, x1, y1 = obj.bbox
            xc, yc = (x0 + x1) / 2 / W, (y0 + y1) / 2 / H
            w, h = (x1 - x0) / W, (y1 - y0) / H
            lines.append(f"{CLASSES[obj.name]} {xc} {yc} {w} {h}")
        if lines:
            copy(JPEGImages / image_id + ".jpg", out / "images" / split)
            write(out / "labels" / split / image_id + ".txt", lines)'''),
    code_block('function PLAN_LATERAL(route, leader, gap):', '''
function PLAN_LATERAL(route, leader, gap):
    if leader is not parked/static or gap > 25 m: return own lane
    candidates = [ smallest shift that clears the leader,
                   squeeze between two parked vehicles,
                   return to own lane if already past,
                   full lane over the centre line ]          # last resort
    for offset in candidates:
        if |offset| > road half width: continue
        # oncoming half must be clear: 8 m behind, 50 m + 2.5 s x oncoming speed ahead
        if not CORRIDOR_CLEAR(offset, behind, ahead): continue
        if next parked object at this offset is too close: continue
        return offset
    if gap < 3 m and wedged: back up straight, at most 1.2 m sideways
    return WAIT
every step while passing:
    if stalled behind something parked for 4 s: cancel pass and re-plan
    if stuck alongside at the offset for 2 s: widen offset by 0.5 m if clear'''),
    code_block('trigger = first of [ run start', '''
every frame:
    if in_flight or now < next_allowed: continue
    trigger = first of [ run start, held up 1.5 s, person/animal within 20 m,
                         junction within 35 m, ambulance behind, pass finished,
                         overtake not started after 10 s, 10 s since last call ]
    if trigger is None: continue
    scene = { speed, leader{kind, gap, stopped_for, hazard_lights},
              left_lane, right_lane, pass_option, junction{distance, signal},
              zone, hazards, trigger }
    reply = POST /plan (scene)                       # Gemini, then Groq on failure
    if reply ok:
        car.SetPlannerDecision(reply.maneuver, reply.target_speed_kph)
        retry = 0
    else:
        retry = min(retry * 2 or 2 s, 16 s)          # keep last decision
    next_allowed = now + max(1 s, retry)
autopilot:
    speed target = min(route speed, planner speed)
    start a pass only if maneuver == overtake
        and the pass planner finds the lane clear
    deadlock guard: stopped 20 s behind a stopped vehicle without approval
        -> the overtaking rule passes'''),
    code_block('policy = ActorCritic(obs=43', '''
policy = ActorCritic(obs=43, act=2, hidden=256, layers=2)
behaviour_clone(policy, demos, epochs=E)        # warm start: MSE to expert actions
envs = start_unity_players(4, time_scale=20)
while step < max_steps:
    batch = collect(envs, policy, n=rollout)    # 8192; 4096 in the final stage
    A, R = gae(batch.r, batch.V, batch.done, gamma=0.99, lam=0.95)
    beta = max(bc_floor, 1.0 - update / bc_decay_updates)   # floor 0.05, final 0.2
    for epoch in 1..4:
        for mb in minibatches(batch, size=512):
            ratio = exp(policy.logp(mb.s, mb.a) - mb.logp)
            l_clip = min(ratio * mb.A, clip(ratio, 0.8, 1.2) * mb.A).mean()
            l_bc = mse(policy.mean(demo.s), demo.a)
            loss = -l_clip + c_v * mse(policy.V(mb.s), mb.R)
            loss = loss - c_e * entropy + beta * l_bc
            adam_step(loss)
    step += rollout; save checkpoint; log outcomes
export_onnx(policy)'''),
    code_block('WEDGE RECOVERY (ego car):', '''
WEDGE RECOVERY (ego car):
    if (drove into something and still 2.5 s) or (nose against static 5 s)
            or (still 20 s):
        target = own lane centre if heading back into the lane
                 else current offset
        reverse about 4.5 m
        steer only if moving away from the lane, at most 1.2 m sideways
        never leave the asphalt; then hand back to the driver

GIVE-WAY (traffic agent, every physics step):
    ego = ego car within 30 m ahead, facing us
    if giving way:
        if ego is gone: stop giving way
        speed = 0
        if backed off < 10 m and gap behind >= 2 m: reverse at 1.5 m/s
        tuck in to own kerb
    else if leader is a giving-way agent within 8 m and ego present:
        start giving way
    else if leader parked within 5 m, we are stopped,
            and ego stopped within 25 m, for 5 s:
        start giving way for up to 25 s'''),
    code_block('launch TestTown.exe -batchmode', '''
for each player i in 0..3:
    launch TestTown.exe -batchmode -rlValidate out
        -rlValSeed (seed + i*100000) -rlValSet set
        [-rlValSystem] [-rlValDriver d]
in each player, for episode e:
    # route, start and obstacles depend on the seed only
    scenario = randomiser(seed_i + e, deterministic=True)
    clear moving traffic from the start and obstacle spots
    drive until reached / off-road / time limit
    count collisions without ending the episode
    write row(seed, outcome, metres, collisions by type,
              still time, hand-overs, recoveries)
merge rows -> reached, clean, collisions per km, end reasons'''),
])

# ------------------------------------------------------------------ chapter 8, 9 and appendices
patch('ch8_end.py', [
    ("give an mAP@0.5 of 0.713 over the six classes,",
     "give an mAP@0.5 of 0.713 over the six classes, with a precision of 0.727 and a recall of 0.669 at that epoch ({fig:colab}),"),
    ("['YOLOv8 (Phase 1)', '425 images, 797 objects', '—', '—', '0.713', '—'],",
     "['YOLOv8 (Phase 1)', '425 images, 797 objects', '0.727', '0.669', '0.713', '—'],"),
    ("Most false positives (168 of 287) are traffic lights detected on signal poles, which are not counted as road users in the ground truth.'),",
     "Most false positives (168 of 287) are traffic lights detected on signal poles, which are not counted as road users in the ground truth. {fig:deteval} shows an evaluated frame.'),"),
    ("almost never stayed stuck behind one (0.8%).'),",
     "almost never stayed stuck behind one (0.8%). {fig:tacdirect} shows how these outcomes developed during training, and {fig:learning} the mean return and episode length.'),"),
    ("('p', 'All drivers completed the fixed routes without collisions once the overtaking rule was available to the PPO policy; on its own, the first PPO policy stopped at the first parked car after the pavement was put off limits.",
     "('p', 'None of these drives had a collision. The rule-based autopilot and the PPO policy with the overtaking rule completed every drive; the LLM planner completed all four single-road drives but only one of its two full-route drives; and the first PPO policy on its own stopped at the first parked car on every route once the pavement was put off limits."),
    ("The PPO policy reaches the goal about as often as the autopilot (56.7% against 62.7% on the seen set, *p* = 0.08; 60.5% against 55.0% held-out, *p* = 0.24) and drives faster (15.2 against 12.4 km/h on completed seen routes), so it carries over to the street it never trained on.",
     "The PPO policy reaches the goal about as often as the autopilot (56.7% against 62.7% on the seen set, *p* = 0.08; 60.5% against 55.0% held-out, *p* = 0.24). Its completion on the held-out street (60.5%) is as high as on the training streets (56.7%), so it carries over to the street it never trained on. It also drives faster (15.2 against 12.4 km/h on completed seen routes)."),
    ("On the held-out street it raises completion from 60.5% to 79.5% and reduces episodes ending stuck from 35% to 6% (*p* < 0.001); on the seen set completion rises from 56.7% to 71.7% (*p* < 0.001). The clean share does not improve significantly (48.0% to 44.0% held-out, 48.7% to 54.7% seen, *p* = 0.08),",
     "On the held-out street it raises completion from 60.5% to 79.5% (*p* < 0.001) and reduces episodes ending stuck from 35% to 6%; on the seen set completion rises from 56.7% to 71.7% (*p* < 0.001). The clean share does not improve significantly (48.0% to 44.0% held-out, *p* = 0.40; 48.7% to 54.7% seen, *p* = 0.08),"),
    ("and the clean share rises from 48.7% to 56.0% (*p* = 0.03) and from 48.0% to 56.5% (*p* = 0.05).",
     "and the clean share rises from 48.7% to 56.0% on the seen set (*p* = 0.03) and from 48.0% to 56.5% on the held-out street, a borderline difference (*p* = 0.053)."),
    ("raised the full system (with recovery) from 53.7% to 64.0% on the seen set (*p* = 0.0004) and from 46.5% to 54.5% on the held-out set (*p* = 0.05), with collisions unchanged. The give-way on its own was not significant (54.0% to 54.5% held-out; 59.3% to 64.0% seen, *p* = 0.12).",
     "raised the full system (with recovery) from 53.7% to 64.0% on the seen set (*p* = 0.0004) and from 46.5% to 54.5% on the held-out set, a borderline difference that is not significant at the 0.05 level (*p* = 0.052), with collisions unchanged. The give-way on its own was not significant (54.0% to 54.5% held-out, *p* = 1.0; 59.3% to 64.0% seen, *p* = 0.12)."),
    ("('table', 'Paired comparisons of completion (McNemar exact test)',",
     "('table', 'Paired comparisons of completion and clean share (McNemar exact test)',"),
    ("('h2', '8.7 System Performance'),", "('h2', '8.7 System Performance'),\n('p', '{tab:perf} summarises the speed and cost of the main components.'),"),
    ("['Behaviour cloning', 'Expert data', 'About 36,000 decisions from 4 demonstration files'],",
     "['Behaviour cloning', 'Expert data', '71,963 decisions from 8 demonstration files (final stage)'],"),
    ("Diagnosing failures on fixed seeds raised the full system’s held-out completion from 46.5% to 54.5%.",
     "Diagnosing failures on fixed seeds raised the full system’s completion from 53.7% to 64.0% on the seen streets (*p* = 0.0004) and from 46.5% to 54.5% on the held-out street (borderline, *p* = 0.052)."),
    ("['Shield / safety layer', 'Checks that override a decision to avoid a collision or leaving the road'],",
     "['Shield / safety layer', 'Checks that override a decision to avoid a collision or the car leaving the road'],"),
    ("('h2', 'A.1 Definitions'),", "('p', '{tab:defs} defines the terms used in this report and {tab:acr} expands the acronyms and abbreviations.'),\n('h2', 'A.1 Definitions'),"),
    ("], [2800, 6800], 20),", "], [2800, 6800], 20, 'tab:defs'),"),
    ("'Drive manually with W (accelerate), S (brake, then reverse), A and D (steer) and Space (brake). Holding a key overrides any automated driver.',",
     "'Drive manually with W (accelerate), S (brake, then reverse), A and D (steer) and Space (brake). Holding a key overrides any automated driver ({fig:manual}).',"),
], regex=[
    (r"\('table', 'Acronyms and abbreviations', \['Acronym', 'Expansion'\], \[.*?\], \[2000, 7600\], 20\),",
     lambda m: "('table', 'Acronyms and abbreviations', ['Acronym', 'Expansion'], " + repr(sorted([
        ['A3C', 'Asynchronous Advantage Actor-Critic'], ['API', 'Application Programming Interface'], ['AV', 'Autonomous Vehicle'],
        ['BC', 'Behaviour Cloning'], ['COCO', 'Common Objects in Context'], ['CPU', 'Central Processing Unit'],
        ['CSV', 'Comma-Separated Values'], ['CUDA', 'Compute Unified Device Architecture'], ['DAPG', 'Demo Augmented Policy Gradient'],
        ['DQN', 'Deep Q-Network'], ['DRL', 'Deep Reinforcement Learning'], ['FP16', '16-bit floating point (half precision)'],
        ['FR', 'Functional Requirement'], ['GAE', 'Generalised Advantage Estimation'], ['GPS', 'Global Positioning System'],
        ['GPU', 'Graphics Processing Unit'], ['HLD', 'High-Level Design'], ['HTTP', 'Hypertext Transfer Protocol'],
        ['HTTPS', 'Hypertext Transfer Protocol Secure'], ['IDD', 'India Driving Dataset'], ['IDM', 'Intelligent Driver Model'],
        ['IoU', 'Intersection over Union'], ['JPEG', 'Joint Photographic Experts Group (image format)'], ['JSON', 'JavaScript Object Notation'],
        ['JSONL', 'JSON Lines (one JSON object per line)'], ['LLD', 'Low-Level Design'], ['LLM', 'Large Language Model'],
        ['mAP', 'mean Average Precision'], ['ML', 'Machine Learning'], ['MLP', 'Multilayer Perceptron'],
        ['NPC', 'Non-Player Character'], ['ONNX', 'Open Neural Network Exchange'], ['PPO', 'Proximal Policy Optimisation'],
        ['RAM', 'Random Access Memory'], ['RDP', 'Ramer–Douglas–Peucker algorithm'], ['RGB', 'Red, Green, Blue (colour image)'],
        ['RL', 'Reinforcement Learning'], ['URP', 'Universal Render Pipeline'], ['VOC', 'Visual Object Classes (PASCAL VOC annotation format)'],
        ['XML', 'Extensible Markup Language'], ['YOLO', 'You Only Look Once'],
     ], key=lambda r: r[0].lower())) + ", [2000, 7600], 20, 'tab:acr'),"),
    code_block('# rebuild the town after changing', '''
# rebuild the town after changing any Assets/Editor/TestTown*.cs file
# (note: a rebuild changes the A-to-B start points of the seeded benchmark)
Unity.exe -batchmode -projectPath . \\
    -executeMethod TestTownBuilder.BuildFromCommandLine
# fixed-route trials (drivers: heuristic, planner, rl; routes: single, narrow, full)
MODES="planner heuristic" ROUTE=full \\
    bash DetectionServer/run_single_road_trials.sh 4 1
python DetectionServer/evaluate_drive.py --summary results/planner/*_full_r*
# score the detector on saved frames
python DetectionServer/evaluate_detection.py \\
    --set results/planner/<run>/detection_set'''),
    code_block('# build the headless training player', '''
# build the headless training player, then train with demonstrations
Unity.exe -batchmode -projectPath . \\
    -executeMethod RLTrainingBuild.BuildFromCommandLine
PY=.venv-mlagents/Scripts/python.exe
$PY RL/ppo_train.py --run-id my_run --num-envs 4 --bc-demos Demos
$PY RL/export_onnx.py --run-id my_run
# seeded benchmark: policy, system, autopilot or LLM driver; optional recovery
$PY RL/ppo_validate.py --run-id my_run --set heldout --episodes 200 \\
    --system --recover
$PY RL/ppo_validate.py --run-id my_run --set seen --episodes 300 \\
    --driver autopilot'''),
])
