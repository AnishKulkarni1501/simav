from content import FIG, FIG2, IMG, OWN, PREV, CAP
import os
PAPERFIG = os.path.join(CAP, 'paper', 'ieee', 'figures')
P2 = os.path.join(IMG, 'p2')
DK = os.path.join(IMG, 'deck')

DOC = [
('chapter', 6, 'Proposed Methodology'),
('h2', '6.1 Overall Approach'),
('p', 'The project followed an iterative, experiment-driven methodology. Each phase produced a working component that was measured before the next was built on it, and every design that failed a measurement was replaced rather than tuned indefinitely. Four strands run through the work: perception (Section 6.2), LLM-based decision making (Section 6.3), reinforcement learning (Section 6.4) and the safety layer that all decision makers share (Section 6.5). A single evaluation method, the seeded benchmark of Section 6.6, compares them.'),
('h2', '6.2 Perception Methodology'),
('h3', '6.2.1 Data Preparation (Phase 1)'),
('p', 'The IDD detection split stores front-camera images with Pascal VOC XML annotations, organised by drive sequence, with separate lists of training and validation images. Six classes relevant to driving decisions were kept: car, truck, bus, motorcycle, autorickshaw and person. Each XML box was converted to the YOLO format, in which a label line holds the class index and the box centre, width and height normalised by the image size:'),
('eq', 'x̂ = (x_{min} + x_{max}) / (2W) ,    ŵ = (x_{max} − x_{min}) / W', 'eq:yolo'),
('p', 'and likewise ŷ and ĥ with *y* and the image height *H*.'),
('p', 'Only front-facing images were retained to match the ego-vehicle viewpoint; the Phase 1 YOLOv8 run used an input size of 768 pixels ({fig:colab}) and the Phase 2 YOLOv5m run 640 pixels; corrupted or inconsistent samples were removed, and the result was arranged in the images/labels and train/val structure that YOLO training expects.'),
('h3', '6.2.2 Detector Training (Phases 1 and 2)'),
('p', 'Detectors were trained on Google Colab GPUs from COCO-pretrained weights. In Phase 1 a YOLOv8 model was trained and validated with precision, recall, mAP and a confusion matrix; in Phase 2 a YOLOv5m model was fine-tuned on the IDD training split for 50 epochs at 640 pixels and evaluated on the full IDD validation split, with hyperparameter and data adjustments to address class imbalance and small objects. Both are reported in Section 8.1.'),
('h3', '6.2.3 Evaluation Against Simulator Ground Truth (Phase 3)'),
('p', 'A detector that does well on IDD may still behave differently on rendered frames. Because the simulator knows where every road user is, it can label its own frames: the `DetectionGroundTruth` component saves each detection-camera frame together with the projected box, class, distance and visible fraction of every road user in view. A ground-truth object counts if its box is at least 14 pixels tall and at least 40% visible. A detection matches it at an intersection-over-union of 0.5 or more and a compatible class; an autorickshaw may be matched by car or truck, since COCO has no autorickshaw class. Precision, recall and exact-class accuracy are then computed overall, by class and by distance.'),
('h2', '6.3 LLM Decision-Making Methodology'),
('p', 'The LLM strand began in Phase 3 as an *agentic* driver: a vision-capable model received a screenshot of the Unity window and a short state description and answered with key presses, which a keyboard driver injected into the game. This tested whether a general model could drive end to end. It could not do so on free tiers: each decision cost about 3,400 tokens against a limit of 8,000 tokens per minute, which allowed roughly two decisions a minute.'),
('p', 'The approach was therefore changed to **tactical planning**. The model is asked only when something changes, receives a compact text summary of the scene and returns one of five manoeuvres — follow, overtake, wait, creep or yield — and a target speed. The autopilot executes the manoeuvre. This reduces each request to a few hundred tokens, keeps the model away from control loops it is too slow for, and preserves safety, because the model can only lower the speed or authorise a pass that the autopilot independently checks.'),
('h2', '6.4 Reinforcement-Learning Methodology'),
('h3', '6.4.1 Problem Formulation'),
('p', 'Driving is modelled as a Markov decision process. Every 0.1 s of simulated time the agent observes a 43-dimensional state *s*_{t}, chooses an action *a*_{t} and receives a reward *r*_{t}. The state contains the speed, heading and lane error, route curvature ahead, seven distance rays, the gap, speed and lateral placement of the vehicle ahead, gaps and free space in the neighbouring lanes, the distances to both road edges and the state of the next junction. The action has two continuous components: a sideways offset of up to 1.1 lane widths and a speed command, where a command below −0.6 means reverse.'),
('h3', '6.4.2 Reward Design'),
('p', 'The reward pays for progress along the route and for reaching the goal and penalises unsafe or uncomfortable driving:'),
('eq', 'r_{t} = k_{p}·Δd_{t} − k_{l}·|e_{lat}| − k_{h}·|e_{head}| − k_{k}·c_{kerb} − k_{v}·max(0, v − v_{safe}) − k_{j}·|Δa_{t}| + R_{event}', 'eq:reward'),
('p', 'where Δ*d*_{t} is the distance gained along the route, *e*_{lat} and *e*_{head} are the lane and heading errors, *c*_{kerb} grows near the kerb, *v*_{safe} is the highest speed from which the car can still stop within the free distance ahead, and |Δ*a*_{t}| penalises jerky actions. The event reward *R*_{event} is +5 for reaching the goal, −2 for leaving the road, −3 for a collision and −3 for waiting behind a parked car until time runs out. Rate-based terms are scaled by the physics step so that the reward does not depend on how often the agent is queried.'),
('h3', '6.4.3 Proximal Policy Optimisation'),
('p', 'The policy π_{θ} and value function *V*_{φ} are trained with PPO [@ppo]. With probability ratio ρ_{t}(θ) = π_{θ}(*a*_{t}|*s*_{t}) / π_{θold}(*a*_{t}|*s*_{t}), the clipped objective is'),
('eq', 'L^{CLIP}(θ) = E_{t} [ min( ρ_{t}(θ)·Â_{t} ,  clip(ρ_{t}(θ), 1 − ε, 1 + ε)·Â_{t} ) ]', 'eq:ppo'),
('p', 'with ε = 0.2. Advantages are estimated with GAE [@gae] using γ = 0.99 and λ = 0.95:'),
('eq', 'δ_{t} = r_{t} + γ·V(s_{t+1}) − V(s_{t}) ,      Â_{t} = Σ_{l≥0} (γλ)^{l} · δ_{t+l}', 'eq:gae'),
('h3', '6.4.4 Behaviour-Cloning Warm Start'),
('p', 'Learning to pass a parked car from random exploration is slow, so the policy is first trained to imitate the rule-based autopilot on recorded demonstrations, following the approach of [@dapg]. During PPO a behaviour-cloning term keeps the policy close to the demonstrations early on and fades out:'),
('eq', 'L(θ) = −L^{CLIP}(θ) + c_{v}·L^{V}(φ) − c_{e}·H(π_{θ}) + β_{k}·L^{BC}(θ)', 'eq:loss'),
('p', 'where *L*^{V} is the value loss, *H* the policy entropy and *L*^{BC} the mean squared error between the policy’s mean action and the expert’s action. The weight β_{k} decayed from 1.0 to a floor of 0.05 in the first training stage; the final stage, which produced the evaluated policy, kept a floor of 0.2.'),
('h3', '6.4.5 Generalisation and the Held-Out Street'),
('p', 'To avoid a policy that memorises one route, training episodes are randomised: 60% drive between two random junctions (120–450 m), the rest use the fixed route from A to B, and 80% contain one to three obstacles copied from the town (parked car, broken-down car, parked two-wheeler) placed kerbside, half in the lane or blocking it. When a start is drawn on the A-to-B route, 30% of the draws place the car 15–40 m before a parked obstacle, a small overtaking curriculum. The narrow residential street is excluded from training altogether and used only for testing, so the benchmark measures generalisation to an unseen street.'),
('h2', '6.5 Hierarchical Control and Safety'),
('p', 'Every decision maker drives through the same control loop ({fig:loop}). The decision module proposes a sideways offset and a speed; pure pursuit and IDM turn them into steering and acceleration; and the safety layer can override both. In the full RL system the overtaking rule takes over from the policy when something parked is within 25 m, when the car has waited 6 s behind a vehicle, when it is nose to nose with a vehicle, or when the shield has held it still for 3 s; control returns to the policy once the car is back in its lane.'),
('fig', os.path.join(PAPERFIG, 'control_loop.png'), 3.3, 'Control loop of the RL system', 'fig:loop'),
('h2', '6.6 Evaluation Methodology'),
('h3', '6.6.1 Seeded Benchmark'),
('p', 'Each validation episode is generated from a seed: a random route between two junctions or the fixed A-to-B route, a start point, and up to three obstacles. The scenario generator ignores moving traffic, so a seed produces exactly the same scenario for every driver. The **seen** set has 300 episodes on the training streets and the **held-out** set has 200 episodes whose routes pass through the residential street. Collisions are counted and the episode continues; it ends on reaching the goal, leaving the road or running out of time (40 s plus 1 s for every 3 m of route).'),
('h3', '6.6.2 Metrics'),
('bullets', [
    '**Reached:** share of episodes that reach the goal within the time limit.',
    '**Clean:** share of episodes that reach the goal without any collision.',
    '**Collisions per km:** contacts per kilometre driven, not counting contacts in which a moving road user struck the stationary car.',
    '**End reasons:** stuck (standing still for the last 20 s), too slow, off-road; and the number of rule hand-overs and recoveries.',
]),
('h3', '6.6.3 Paired Statistical Test'),
('p', 'Because two drivers face the same seeds, their outcomes are paired. McNemar’s exact test [@mcnemar] uses only the discordant episodes: *b* episodes that driver A completed and B did not, and *c* the other way round. Under the null hypothesis that both drivers are equally good, *b* follows a binomial distribution with *n* = *b* + *c* and probability 0.5, giving the two-sided p-value'),
('eq', 'p = min( 1 , 2 · Σ_{i=0}^{min(b,c)} C(n, i) · 0.5^{n} )', 'eq:mcnemar'),
('p', 'A difference is called significant when *p* < 0.05.'),

('chapter', 7, 'Implementation and Pseudocode'),
('h2', '7.1 Technology Stack'),
('p', '{tab:tech} lists the technologies used in each part of the system.'),
('table', 'Technologies used', ['Area', 'Technology', 'Purpose'], [
    ['Simulation', 'Unity 6, C#, URP, MB Road System', 'Town, vehicles, physics, rendering'],
    ['Assets', 'Blender 4 (headless Python), Sketchfab models', 'Indian buildings, shops, stalls, poles, trees, vehicles'],
    ['Perception', 'PyTorch, Ultralytics YOLOv8 / YOLOv5, OpenCV', 'Detector training and inference'],
    ['Service', 'FastAPI, Uvicorn, Pydantic', 'HTTP endpoints for detection and planning'],
    ['LLM', 'Gemini Flash-Lite, Groq gpt-oss-20b', 'Tactical decisions'],
    ['RL', 'Custom PPO in PyTorch, mlagents-envs, ONNX', 'Policy training, export to Unity'],
    ['Analysis', 'Python, NumPy, Matplotlib', 'Scoring, statistics, figures'],
    ['Training data', 'Google Colab GPUs', 'Detector training in Phases 1 and 2'],
], [1700, 3700, 4200], 20, 'tab:tech'),
('h2', '7.2 Dataset Preprocessing'),
('p', 'A preprocessing script walks the IDD detection split, keeps front-camera images listed in the training and validation files, parses each XML annotation and writes a YOLO label file next to a copy of the image. Objects of other classes are dropped, and images without any kept object are skipped.'),
('code', '''for split in (train, val):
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
('p', '{fig:colab} shows part of the Phase 1 YOLOv8 training log: the training losses of epochs 40–44 and the validation precision, recall and mAP@0.5 on 425 images.'),
('fig', os.path.join(OWN, 'colab_log_light.png'), 4.6, 'Phase 1 YOLOv8 training on IDD in Google Colab (input size 768): losses and validation precision, recall and mAP@0.5 for epochs 40–44', 'fig:colab'),
('h2', '7.3 Detection Service and Unity Integration (Phase 2)'),
('p', 'The FastAPI service loads the detector once at start-up on the GPU in half precision. A forward camera behind the windscreen of the ego car (`CameraCapture`) renders a 640 × 360 frame every 0.15 s with post-processing off, and `DetectionClient` posts it as JPEG to `/detect`. The service runs inference with a confidence threshold of 0.35 (0.25 for motorcycles and 0.20 for people, who are small in the frame) and returns class, confidence and a normalised box per detection; inference takes about 170 ms per frame on the RTX 3050. `DetectionVisualizer` maps the normalised boxes to the Unity canvas and draws them with class and confidence ({fig:unitydet}). Making this loop work required configuring a CUDA-enabled PyTorch environment, decoupling detection from the frame rate, and matching the camera resolution to the detector’s input.'),
('fig', os.path.join(DK, 'r1_image8.png'), 4.6, 'Live YOLO detections drawn on the ego camera view in Unity', 'fig:unitydet'),
('h2', '7.4 Test Town Generation (Phase 3)'),
('p', 'The town is generated by editor scripts on top of the MB Road System package. `TestTownBuilder` lays out a 3 × 3 grid of junctions 120 m apart joined by four-lane roads, adds narrow two-lane residential streets on the western edge, a market street and a construction zone, and places kerbs, stop lines, signals and buildings. It measures the real road cross-section by ray casting and rebuilds junction geometry to match, so every point can be queried for lane width, road half width and whether it lies in a junction. `TestTownScenarios` places the scenario props and road users, `TestTownDressing` replaces plain boxes with 18 Sketchfab models (Indian houses, apartment towers, shops, electric poles, coconut trees, kiosks) and Blender-generated shop rows, tea stalls and vendor carts ({fig:models}), and `TestTownLook` sets the sky, haze and post-processing. {fig:market} shows the market street. {fig:route} shows the ego car’s evaluation route, which tours every scenario over 1.3 km and eight goal points.'),
('fig', os.path.join(FIG, 'ego_route.png'), 4.6, 'The ego car on a four-lane road with its planned route (cyan, keep-left) and the traffic lane loops (yellow)', 'fig:route'),
('fig', os.path.join(FIG, 'scene_market.png'), 4.6, 'The market street: stalls spilling into the lane, shoppers crossing, autorickshaws and two-wheelers', 'fig:market'),
('fig', os.path.join(FIG, 'new_models_sheet.png'), 5.2, 'Indian buildings, shops and street furniture used to dress the town', 'fig:models'),
('h2', '7.5 Traffic Agents, Pedestrians and Junctions'),
('p', 'All road users register in `TrafficWorld`. Two primitives serve every agent: a *corridor leader search*, which returns the nearest actor whose footprint overlaps a corridor ahead (pedestrians, animals and cutting-in vehicles are predicted up to 1.5 s ahead), and a *corridor-clear* test used before moving sideways. The 56 traffic agents — cars, taxis, vans, autorickshaws, motorcycles, scooters, buses, trucks and ambulances — drive lane loops baked onto the road network and set their acceleration with IDM [@idm]:'),
('eq', 'a = a_{max} · [ 1 − (v / v_{0})^{4} − ( s∗(v, Δv) / s )^{2} ] ,    s∗(v, Δv) = s_{0} + v·T + v·Δv / (2√(a_{max}·b))', 'eq:idm'),
('p', 'where *v* is the speed, *v*_{0} the desired speed, *s* the gap to the leader, *s*∗ the desired gap, Δ*v* the approach rate, *s*_{0} the minimum gap, *T* the time headway and *b* the comfortable deceleration. On top of IDM the agents stop for red, take turns informally at uncontrolled and broken-signal junctions with per-driver assertiveness, move sideways to pass blocked lanes and use the oncoming lane on narrow streets when it is clear, swerve round potholes, and — for two-wheelers — filter between lanes and overtake on the kerb side. Triggered behaviours include sudden stops, pulling over anywhere, cut-ins and emergency runs. Pedestrians wander market areas, cross carelessly or after waiting for a gap, stand as vendors or road workers, or wait hidden behind a stopped bus and step out as the ego car approaches; cows may stop in the road.'),
('p', 'Each junction admits one approach direction at a time. Signalled junctions also require green; broken signals and uncontrolled junctions are negotiated informally — earlier arrivals first, assertive drivers push in sooner, and anyone who has waited long enough goes once the box is clear ({fig:junction}).'),
('fig', os.path.join(FIG, 'junction_top.png'), 3.8, 'Top view of a junction with the ego route and the traffic lane loops', 'fig:junction'),
('h2', '7.6 Rule-Based Autopilot'),
('h3', '7.6.1 Routing and Steering'),
('p', 'Routes are planned with A* [@astar] on the road graph, simplified with the Ramer–Douglas–Peucker algorithm [@rdp], and given lane-offset circular arcs that start at the junction edge, which removed the corner cutting of an earlier moving-average smoothing. Pure pursuit [@purepursuit] steers towards a look-ahead point on the lane-offset route:'),
('eq', 'δ = arctan( 2·L·sin α / l_{d} ) ,    l_{d} ∈ [6 m, 14 m] growing with speed', 'eq:pp'),
('p', 'where δ is the steering angle, *L* the wheelbase and α the angle between the car’s heading and the look-ahead point. IDM, with the leader found by the corridor search, sets the acceleration, and the target speed is lowered before corners, in zones and near hazards.'),
('h3', '7.6.2 Overtaking Planner'),
('p', 'The overtaking planner chooses a sideways offset round parked or slow vehicles. It evaluates candidates in order of preference and accepts the first that has room and no conflict with oncoming traffic. After a diagnosis of stalled episodes in Phase 3 (Section 8.6) it was extended with the smallest clearing shift on every road, re-planning of a pass that stalls, and straight reversing when returning to the lane.'),
('code', '''function PLAN_LATERAL(route, leader, gap):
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
('h2', '7.7 LLM Tactical Planner'),
('p', '`LLMPlannerClient` decides when to ask, builds the scene summary and applies the reply; `llm_planner.py` on the server builds the prompt, calls Gemini Flash-Lite and falls back to Groq’s gpt-oss-20b, and validates the JSON reply. A plain `pass_option` field states whether passing is possible on the left, through the oncoming lane, or not at all; it was added after the model misread an oncoming lane as no lane and waited behind a parked car for 400 s.'),
('code', '''every frame:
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
('h2', '7.8 PPO Policy and Training Pipeline'),
('p', 'The agent (`CarRLAgent`) uses ML-Agents only as a communication channel; the trainer is our own PPO implementation in PyTorch (`ppo_train.py`). The network is an actor–critic multilayer perceptron with two hidden layers of 256 units, a running normaliser on the observations and a Gaussian policy over the two actions. Four headless Unity players run in parallel at 20 times real time and produce about 175 decisions per second. Demonstrations are recorded from the autopilot (`RLDemoRecorder`): the final training stage used 71,963 decisions from eight files, four on the fixed route and four on the randomised scenarios, in which the expert had no collision. The final policy was trained for 6.8 million decisions in stages over roughly 10 hours of CPU time and exported to ONNX for Unity ({fig:rlpipe}).'),
('fig', os.path.join(FIG2, 'pipeline.png'), 6.4, 'RL pipeline: driving loop in Unity and the training pipeline in Python', 'fig:rlpipe'),
('code', '''policy = ActorCritic(obs=43, act=2, hidden=256, layers=2)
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
('h2', '7.9 Safety Layer, Wedge Recovery and Give-Way'),
('p', 'The shield brakes fully when the gap ahead falls below 1.2 m and clamps every sideways command so the car stays on the asphalt. Two further behaviours were added in Phase 3 after analysing failed episodes. The **wedge recovery** handles a car that has driven into something and sits against it: the RL policy was trained with episodes ending at a collision, so it has never seen what to do after one. The **give-way** resolves narrow-street standoffs in which an oncoming traffic agent waits behind a car parked on its side while the ego car waits facing it.'),
('code', '''WEDGE RECOVERY (ego car):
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
('h2', '7.10 Headless Trials and Validation Tools'),
('p', 'Every experiment runs in Unity batch mode without a window, so the computer stays usable. `TestTownPlayCheck` drives a chosen route with a chosen driver and writes a report, telemetry every 0.2 s and the planner’s decision log; `evaluate_drive.py` scores runs and summarises them per driver. For the benchmark, `ppo_validate.py` starts four training players in validation mode with per-player seeds, collects one CSV row per episode and prints the summary of {tab:drive}; options select the driver (policy, system, autopilot or LLM) and enable the wedge recovery. `evaluate_detection.py` scores the detector on saved detection frames.'),
('code', '''for each player i in 0..3:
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
]
