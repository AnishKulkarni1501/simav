"""Shared facts for the Review #2 deck (build_ppt.py) and the project report (build_report.py).

Every number here comes from the project's own logs, evaluation scripts or paper draft
(paper/main.tex, TestTownPreviews/, RL/ training runs). Fields the team must supply are marked TODO.
"""

TITLE = "Simulating AI-based Autonomous Vehicle Environments for Indian Roads"
SUBTITLE = "A Unity testbed with YOLO perception, an LLM tactical planner, PPO reinforcement learning and a screen-grounded VLM driving agent"
TODO = {
    "id": "[To fill: Project ID]",
    "guide": "[To fill: Guide name, designation]",
    "team": "[To fill: other team members and SRNs]",
    "anish_srn": "[To fill: SRN]",
}

TOPICS = [
    ("Abstract and Scope", ["Problem statement", "Objectives", "In scope / out of scope"]),
    ("Suggestions from Review-1", ["Panel suggestions and action taken"]),
    ("Proposed Approach / Methodology", ["Project pipeline (end to end)", "Simulation environment (Test Town)",
                                         "RL problem formulation: observations and actions", "Reward design",
                                         "Training pipeline: demonstrations, behaviour cloning, PPO, curriculum",
                                         "RL results", "Supporting modules: YOLO perception and LLM tactical planner",
                                         "Results so far and change of approach"]),
    ("Design Approach", ["Approach and rationale", "Benefits and drawbacks", "Alternatives considered"]),
    ("Design Constraints, Assumptions and Dependencies", []),
    ("Design Description", ["System architecture", "Class diagram", "Use case diagram", "Sequence diagram (RL training and deployment)", "Packaging and deployment diagram"]),
    ("Algorithms and Pseudocode", ["PPO with GAE and behaviour cloning", "Per-step reward computation", "Executor / expert: pure pursuit + IDM"]),
    ("Project Progress So Far", ["Module-wise status", "Percentage completion"]),
    ("Project Demonstration", ["Demo plan", "Additions since Review-1"]),
    ("Timeline: Update on Pending Tasks", []),
    ("Conclusion", []),
    ("References (IEEE)", []),
    ("Any Other Information", ["Repository layout", "Reproducing the results"]),
]

OBS_GROUPS = [  # group, count, contents
    ("Ego motion", 3, "forward speed, sideways slip, yaw rate"),
    ("Route", 9, "route valid, lane error, heading error (sin, cos), bearings to points 6 / 12 / 24 m ahead, turn ahead, distance left"),
    ("Road context", 3, "on mapped road, inside junction, speed limit"),
    ("Leader ahead", 6, "present, gap, closing speed, is vehicle / pedestrian-animal / parked"),
    ("Junction", 2, "junction ahead, distance to stop line"),
    ("Emergency", 1, "ambulance behind"),
    ("Obstacle rays", 7, "distance along 7 rays across the front (35 m range)"),
    ("Road edges", 3, "distance to kerb, to centre line, free half-width ahead"),
    ("Side lanes", 6, "left and right: gap, closing speed, clear beside"),
    ("Leader placement", 2, "sideways offset and half-width of the leader"),
    ("Own command", 1, "current lateral target"),
]

REWARD_TERMS = [  # term, value, when
    ("Progress", "+0.05 per metre along the route", "every step"),
    ("Reached B", "+5 (episode ends)", "route complete"),
    ("Passed obstacle", "+1.5", "fully past a parked / broken-down car"),
    ("Time", "-0.001 per 0.1 s", "every step"),
    ("Lane error e", "-0.004 e - (0.03 + 0.03 turn) max(0, e - 0.6 m)", "not while passing an obstacle"),
    ("Heading error", "-0.01 (1 - cos)", "every step"),
    ("Kerb / centre line", "-0.02 per m inside 0.3 m of kerb; -0.01 over centre line", "outside junctions"),
    ("Over safe speed", "-0.05 min((v - v_safe)/3, 3);  v_safe = sqrt(2 a d)", "too fast for the gap or junction"),
    ("Comfort", "-0.005 |dsteer| - 0.002 |daccel|", "every step"),
    ("Off road", "-0.02 per step; -2 and end if > 4 m off", "off the road surface"),
    ("Collision", "-3 (episode ends)", "any contact"),
    ("Stuck behind parked car", "-0.01 per step; -3 and end after 12 s", "waiting instead of passing"),
    ("Stalled with way clear", "-1 (episode ends) after 20 s", "stopped for no reason"),
]

# ------------------------------------------------------------------ results
DETECTION_CLASS = [("car", 91.0, 67), ("bus", 100.0, 6), ("autorickshaw", 82.6, 23), ("motorcycle", 73.3, 15),
                   ("cow", 54.5, 11), ("dog", 100.0, 1), ("person", 41.7, 127)]
DETECTION_DIST = [("0-20 m", 68.9), ("20-40 m", 57.4), ("40+ m", 53.8)]

DRIVING_RESULTS = [  # driver, single road (168 m), narrow street (204 m), full route (1,317 m), collisions
    ("PPO tactical policy alone", "0/3 (52 m driven)", "0/3 (40 m driven)", "0/2 (54 m driven)", "0"),
    ("PPO + overtaking rule (current)", "3/3, 48 ± 1 s", "3/3, 71 ± 10 s", "3/3, 474 ± 68 s", "0"),
    ("Rule-based autopilot (expert)", "2/2, 48 s", "2/2, 61 ± 2 s", "2/2, 427 ± 29 s", "0"),
    ("LLM tactical planner (2 Nov)", "4/4, 69 ± 12 s", "not run", "1/2, 564 s", "0"),
]

RL_OUTCOMES = [  # outcome, direct %, tactical %
    ("Reached B", 30, 35), ("Passed obstacle*", 32, 60), ("Stuck behind parked", 29, 1),
    ("Hit road user", 20, 19), ("Off-road", 0, 0),
]

PPO_HPARAMS = [
    ("Learning rate", "3e-4, linear decay"), ("Clip range epsilon", "0.2"), ("GAE lambda / discount gamma", "0.95 / 0.99"),
    ("Epochs per update", "4"), ("Minibatch / rollout", "512 / 8,192 decisions"), ("Entropy / value coefficient", "0.005 / 0.5"),
    ("Network", "MLP 2 x 256, SiLU (separate policy and value heads)"), ("Observations / actions", "43 / 2 continuous (lateral offset, speed)"),
    ("Parallel players", "4 headless Unity builds, ~175 decisions/s"), ("Behaviour-cloning warm start", "36k expert steps"),
    ("Training length", "3M decisions"),
]

SCENARIOS = [
    ("S1", "Straight road, light traffic", "Reach segment end in lane", "Collision, off-road, timeout"),
    ("S2", "Curved road / junction turns", "Complete turn on route", "Off-road, wrong turn"),
    ("S3", "Dense mixed traffic (central blocks)", "Reach end, no collision", "Collision, deadlock > 60 s"),
    ("S4", "Motorcycle cut-in", "Brake / yield, no collision", "Collision, near miss"),
    ("S5", "Sudden braking ahead (autorickshaw / bus stop)", "Stop or pass safely", "Rear-end collision"),
    ("S6", "Pedestrian crossing; pedestrian behind bus", "Stop before path", "Contact, near miss"),
    ("S7", "Market road, construction zone, narrow street", "Pass obstacle or wait safely", "Collision, stuck > 60 s"),
    ("S8", "Broken-down car, potholes, speed breakers, cows", "Slow / stop / pass as required", "Collision, no slow-down"),
    ("S9", "Working, broken and no-signal junctions", "Stop on red, turn when clear", "Red-light entry, junction collision"),
]

PROGRESS = [  # module, percent, status
    ("Simulation environment and Indian traffic behaviours", 95, "Done: town generator, 56 agents, hazards, dressing, instrumentation"),
    ("RL environment: observations, actions, rewards", 90, "Done: 43 observations, tactical + direct actions, shaped reward, curriculum"),
    ("RL training pipeline (demos, BC, PPO, ONNX)", 85, "Done: custom PPO, 4 parallel players, BC warm start, ONNX export"),
    ("RL policy quality", 60, "Tactical policy at 3M decisions: passes obstacles; collisions (19%) still too high"),
    ("RL evaluation (seeded full-route tests)", 35, "Drive-test harness done; N>=10 seeded runs pending"),
    ("Expert autopilot (demos + baseline)", 90, "Done: completes the route; used for demos and as executor"),
    ("Perception (YOLO) and LLM planner", 80, "Done: YOLOv8-L server + evaluation; LLM planner works on single roads"),
    ("Paper and documentation", 60, "Draft written; RL results sections pending"),
]
OVERALL = round(sum(p for _, p, _ in PROGRESS) / len(PROGRESS))

REFERENCES = [
    'A. Dosovitskiy, G. Ros, F. Codevilla, A. López, and V. Koltun, "CARLA: An open urban driving simulator," in Proc. 1st Annu. Conf. Robot Learning (CoRL), PMLR, vol. 78, 2017, pp. 1–16.',
    'S. Shah, D. Dey, C. Lovett, and A. Kapoor, "AirSim: High-fidelity visual and physical simulation for autonomous vehicles," in Field and Service Robotics. Cham, Switzerland: Springer, 2018, pp. 621–635.',
    'G. Varma, A. Subramanian, A. Namboodiri, M. Chandraker, and C. V. Jawahar, "IDD: A dataset for exploring problems of autonomous navigation in unconstrained environments," in Proc. IEEE Winter Conf. Appl. Comput. Vis. (WACV), 2019, pp. 1743–1751.',
    'G. Jocher, A. Chaurasia, and J. Qiu, "Ultralytics YOLOv8," 2023. [Online]. Available: https://github.com/ultralytics/ultralytics',
    'G. Jocher, "Ultralytics YOLOv5," 2020, doi: 10.5281/zenodo.3908559.',
    'T.-Y. Lin et al., "Microsoft COCO: Common objects in context," in Proc. Eur. Conf. Comput. Vis. (ECCV), 2014, pp. 740–755.',
    'D. Fu et al., "Drive like a human: Rethinking autonomous driving with large language models," in Proc. IEEE/CVF Winter Conf. Appl. Comput. Vis. Workshops (WACVW), 2024, pp. 910–919.',
    'H. Sha et al., "LanguageMPC: Large language models as decision makers for autonomous driving," arXiv:2310.03026, 2023.',
    'J. Mao, Y. Qian, J. Ye, H. Zhao, and Y. Wang, "GPT-Driver: Learning to drive with GPT," arXiv:2310.01415, 2023.',
    'X. Tian et al., "DriveVLM: The convergence of autonomous driving and large vision-language models," in Proc. 8th Conf. Robot Learning (CoRL), PMLR, vol. 270, 2024, pp. 4698–4726.',
    'C. Sima et al., "DriveLM: Driving with graph visual question answering," in Proc. Eur. Conf. Comput. Vis. (ECCV), 2024.',
    'H. Shao et al., "LMDrive: Closed-loop end-to-end driving with large language models," in Proc. IEEE/CVF Conf. Comput. Vis. Pattern Recognit. (CVPR), 2024, pp. 15120–15130.',
    'Z. Xu et al., "DriveGPT4-V2: Harnessing large language model capabilities for enhanced closed-loop autonomous driving," in Proc. IEEE/CVF Conf. Comput. Vis. Pattern Recognit. (CVPR), 2025, pp. 17261–17270.',
    'S. Jiang et al., "A survey on vision-language-action models for autonomous driving," in Proc. IEEE/CVF Int. Conf. Comput. Vis. Workshops (ICCVW), 2025, pp. 4583–4595.',
    'T. Zhang et al., "Bench2ADVLM: A closed-loop benchmark for vision-language models in autonomous driving," arXiv:2508.02028, 2025.',
    'T. Xie et al., "OSWorld: Benchmarking multimodal agents for open-ended tasks in real computer environments," in Adv. Neural Inf. Process. Syst. (NeurIPS), Datasets and Benchmarks Track, 2024.',
    'W. Tan et al., "Cradle: Empowering foundation agents towards general computer control," in Proc. 42nd Int. Conf. Mach. Learn. (ICML), 2025.',
    'Anthropic, "Computer use tool," 2026. [Online]. Available: https://platform.claude.com/docs/en/agents-and-tools/tool-use/computer-use-tool (accessed Oct. 31, 2026).',
    'M. Treiber, A. Hennecke, and D. Helbing, "Congested traffic states in empirical observations and microscopic simulations," Phys. Rev. E, vol. 62, no. 2, pp. 1805–1824, 2000.',
    'R. C. Coulter, "Implementation of the pure pursuit path tracking algorithm," Robotics Inst., Carnegie Mellon Univ., Pittsburgh, PA, USA, Tech. Rep. CMU-RI-TR-92-01, 1992.',
    'J. Schulman, F. Wolski, P. Dhariwal, A. Radford, and O. Klimov, "Proximal policy optimization algorithms," arXiv:1707.06347, 2017.',
    'J. Schulman, P. Moritz, S. Levine, M. Jordan, and P. Abbeel, "High-dimensional continuous control using generalized advantage estimation," in Proc. Int. Conf. Learn. Represent. (ICLR), 2016.',
    'A. Juliani et al., "Unity: A general platform for intelligent agents," arXiv:1809.02627, 2018.',
]

PSEUDO_PPO = """initialise policy pi_theta, value V_phi (MLP 2x256)
BC warm start: minimise -log pi_theta(a_expert | s) on 36k expert steps
for iteration = 1 .. N:
    collect rollout of T = 8192 decisions from 4 Unity players
        a_t ~ pi_theta(. | s_t)          # (lateral offset, speed command)
        r_t = progress + pass bonus - lane error - collision - stuck
    compute GAE:  δ_t = r_t + γ V(s_t+1) - V(s_t)
                  A_t = Σ_l (γλ)^l δ_t+l ,   R_t = A_t + V(s_t)
    for epoch = 1 .. 4, minibatch of 512:
        ratio = π_θ(a|s) / π_old(a|s)
        L_clip = min(ratio A, clip(ratio, 1-ε, 1+ε) A)
        loss = -L_clip + 0.5 (V(s) - R)^2 - 0.005 H[pi]
        Adam step (lr 3e-4, linear decay)
export pi_theta -> ONNX -> Unity Inference Engine"""

PSEUDO_REWARD = """every physics step (k = dt / 0.1 s):
    r  = -0.001 k + 0.05 * metres_progressed
    if not passing_obstacle:
        r -= k (0.004 e + (0.03 + 0.03 turn) max(0, e - 0.6))
    r -= 0.01 k (1 - cos heading_error)
    r -= 0.05 k min((v - v_safe) / 3, 3)    if v > v_safe + 0.5
    r -= 0.005 |dsteer| + 0.002 |daccel|
    if collision:            r -= 3;  end episode
    if > 4 m off road:       r -= 2;  end episode
    if passed parked car:    r += 1.5
    if waited > 12 s behind parked car:  r -= 3;  end
    if route complete:       r += 5;  end episode
v_safe = min(limit, cruise, sqrt(2 * 3 m/s^2 * gap) + 0.5 v_leader)"""

PSEUDO_AUTOPILOT = """target <- route.LookaheadPoint(Ld = k * v + L0)
alpha  <- angle between heading and (target - position)
steer  <- atan(2 * L * sin(alpha) / Ld)          # pure pursuit
s*     <- s0 + v T + v dv / (2 sqrt(a b))        # IDM desired gap
accel  <- a [1 - (v / v0)^4 - (s* / s)^2]        # IDM acceleration
if leader stationary and CorridorClear(pass side):
    lateral target <- pass offset; restore after obstacle
if junction ahead and not JunctionControl.MayEnter(): stop at line"""
