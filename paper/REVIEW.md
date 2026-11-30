# Critical review and restructuring of the Capstone 174 paper

Reviewed draft: `paper/archive/main_v1_ppo.tex` (the PDF compiled from it). Revised draft: `paper/main.tex`.

The review checks every claim against the repository as of 2026-10-31: source code, model
checkpoints, logs, and evaluation outputs. It also re-runs the simulated-frame detection evaluation.

---

## 0. Findings that contradict the revision brief (decisions needed)

The brief asks me not to resolve contradictions silently. The repository contradicts the brief
on six points, so the revised paper follows the evidence and marks each point.

| # | Brief says | Repository evidence | Consequence for the paper |
|---|---|---|---|
| C1 | The deployed detector is an IDD-trained **YOLOv8** checkpoint called `best.pt` | `DetectionServer/models/best.pt` is Ultralytics' **stock COCO YOLOv8m** release checkpoint: 80 COCO classes, `data: coco.yaml`, `pretrained: False`, Ultralytics 8.0.0.dev0, dated 2022-12-31. The server loads `models/yolov8l.pt` (COCO YOLOv8-L) by default, and `.env` sets no `YOLO_MODEL` override. | The paper must not say the deployed model is IDD-trained. The simulation results come from COCO YOLOv8-L. |
| C2 | IDD training produced YOLOv8 | The only IDD-trained checkpoint on disk is `models/bestv5.pt`: **YOLOv5m** (Ultralytics 8.4.33), initialised from COCO `yolov5m.pt`, trained on `idd_yolo/idd.yaml` with 6 classes (car, truck, bus, motorcycle, autorickshaw, person). | The paper reports the IDD model as a YOLOv5m (Ultralytics) fine-tune. An IDD YOLOv8 run, if one exists elsewhere (e.g. Google Drive), is marked [TO BE VERIFIED]. |
| C3 | Historical IDD metrics: P 0.685, R 0.472, mAP@0.5 0.530, mAP@0.5:0.95 0.349 | No checkpoint on disk stores these values. `bestv5.pt` stores P 0.559, R 0.342, mAP50 0.422, mAP50-95 0.226. `best (2).pt` stores P 0.667, R 0.543, mAP50 0.593, mAP50-95 0.449, but it is a **5-class Kaggle "car-detection" model** (Ambulance, Bus, Car, Motorcycle, Truck), not IDD. | The historical figures are excluded until the original Ultralytics validation output is found. The paper reports the `bestv5.pt` metrics and states where they come from. |
| C4 | The LLM navigates from screenshots through a computer-use keyboard loop | **No such loop exists.** The repository has no OS-level keyboard driver (no pyautogui, pydirectinput, SendInput or pynput) and no computer-use integration. The implemented LLM driver (`llm_driver.py` + `DetectionClient.cs`) is an **API-based driver**: Unity POSTs a JSON state snapshot to `/drive`, and can attach the YOLO-annotated 640×360 cabin-camera frame. The model returns a JSON command (`keys`, `target_speed_kph`, `lane`, `reason`). `CarsController` applies that command internally, with route-following steering assist on by default, an 18 km/h cap, local braking and stale-command braking. | The screen-grounded computer-use loop is presented as the **proposed system** [IMPLEMENTATION PENDING]. The API driver is described as the implemented precursor. |
| C5 | The LLM is vision-capable | The default provider is Groq `openai/gpt-oss-20b`, which is **text-only**. With `DRIVE_VISION=auto` it receives **no image**. Images are sent only for Anthropic, OpenAI or Gemini providers, or with `DRIVE_VISION=on` and a vision model. | The paper names no model as "the" VLM. Model and version are [TO BE VERIFIED] for the experiments. |
| C6 | Claims such as the 3×3 town, 56 agents, the scenario director, the ground-truth exporter, PPO, BC and parallel training may be unsupported | **These are verified** by source code and logs (see the audit in §1.3). | The simulator claims are kept, with their evidence. PPO material leaves the main paper, as the brief directs, and moves to an appendix because the user has not decided whether it is a baseline (see D2). |

Decisions for the authors:

- **D1:** Either locate the IDD YOLOv8 run that produced 0.685/0.472/0.530/0.349, or adopt `bestv5.pt` (YOLOv5m) as the IDD model. Run `yolo val model=models/bestv5.pt data=idd.yaml` to regenerate per-class numbers.
- **D2:** Keep the PPO results as a supplementary baseline in Appendix A (current choice), or delete them entirely.
- **D3:** Decide whether the paper's experiments use (a) the existing API driver with image input, (b) the proposed computer-use loop, or (c) both as two conditions. The title depends on this (§2.1).

---

## 1. Output 1 — Critical review of the existing draft

### 1.1 Section-by-section audit

| Section | What it says | Problems | Action |
|---|---|---|---|
| **Title** ("Driving in Undesirable Environments: A Unity Simulation of Indian Roads for Perception, LLM and RL Drivers") | Frames the work as a simulator with three drivers | "Undesirable environments" is vague. It gives the three drivers equal weight, while the project direction is LLM navigation. It promises an LLM evaluation the draft does not contain. | Replace (see §2.1) |
| **Abstract** | Simulator; YOLOv8 at 80.5% P / 62.8% R; autopilot finishes the route; tactical PPO vs direct PPO | (a) Does not say the 80.5/62.8 figures are on 106 **simulated** frames under a lenient class-compatible protocol. (b) Calls the detector "YOLOv8" without saying it is COCO-only, not IDD. (c) The RL result is the headline, contradicting the LLM focus. (d) No LLM result, because none exists. | Rewrite around the LLM research question. Report only verified results. Mark LLM results pending. |
| **1 Introduction** | Indian traffic challenges; four contributions (simulator, perception, three drivers, RL action-space study) | Contribution 4 (RL) is outdated as the main contribution. No research questions. The LLM contribution is unsubstantiated. | Rewrite with RQ1–RQ4. Separate engineering contributions from research contributions. |
| **2 Related Work** | Short paragraphs on simulators, IDD, imitation and RL, two LLM papers, IDM | Too thin. No VLM or VLA driving work (DriveVLM, DriveLM, LMDrive, DriveGPT4-V2, the VLA survey), no closed-loop VLM benchmarks (Bench2ADVLM), and no computer-use or GUI agents (OSWorld, Cradle, the Anthropic computer-use tool). No comparison table. | Expand into six subsections plus a comparison table. All references verified (§3 of this file). |
| **3 Simulation Environment** | 3×3 grid, 56 agents, IDM, junction control, walkers, scenarios, headless checks | **Accurate** (verified, §1.3). Only one figure caption ("debug overlays") needs no change. | Keep, condensed. Add the camera-capture details: 640×360 JPEG every 0.3 s. |
| **4 Perception** | "YOLOv8-L (COCO-pretrained)", thresholds, tracker, ground-truth exporter | Accurate about the *simulation* detector. **Missing** the IDD training pipeline entirely (VOC→YOLO conversion, the frontFar view, splits). The reader cannot tell that the IDD model and the deployed model are different networks. | Rewrite as two models: the IDD fine-tuned YOLOv5m (from checkpoint metadata) and the deployed COCO YOLOv8-L. Keep the three evaluations separate. |
| **5 Drivers / 5.3 RL** | Heuristic, LLM (Groq gpt-oss-20b, 2.5 s polling), RL with 43 observations, reward terms, PPO equations, BC | RL dominates the methodology, which is outdated for the new direction. The LLM subsection is accurate but presents a text-only model, with no image, as the LLM driver, so it does not support any visual-reasoning claim. | Remove PPO from the methodology (Appendix A). Describe the API driver accurately, then the proposed screen-grounded computer-use loop. |
| **6 Results — Table 1 (detection)** | 157/250 matched, 80.5% P, 62.8% R, 62.4% exact class | Not an arithmetic error: the **`dog` row (1/1 matched, 1/1 exact) was omitted**, so the visible rows sum to 156/249 and 97 exact. The protocol matches a detection to ground truth if the predicted class is in a *compatible set* (e.g. car→{car, truck, bus}; autorickshaw→{car, motorcycle, truck, …}), so "recall" measures localisation with a plausible class, not correct classification. Detections near ignored objects (IoU ≥ 0.3), including duplicates, are not counted as FP, which is lenient. Precision excludes FN by definition. Results are single-frame, without the tracker. | Restore the dog row. State the protocol. Add derived strict-class figures (§1.2). |
| **6 Results — Table 2 (RL outcomes)** | % endings over the last 500k decisions | Numbers verified against the logs. Off-topic for the new framing. | Appendix A |
| **6 Results — Table 3 (closed loop)** | Autopilot reached B in 565 s with 1 collision; RL runs | Verified, but each row is **a single run (n = 1)**. No variance and no seeds. | Keep the autopilot row as a preliminary E1 result (n = 1). RL rows go to the appendix. Mark repeated trials pending. |
| **7 Discussion** | Action abstraction; engineering lessons; limitations | RL-centred. The limitations do not cover LLM latency, discrete control or window focus. | Rewrite |
| **8 Conclusion** | RL finding | Outdated | Rewrite |
| **References** | 15 entries | All 15 exist. LanguageMPC is an arXiv preprint (venue unverified), correctly cited as arXiv. Missing the key VLM, VLA and computer-use works. | Expand to IEEE style with verified entries. |

### 1.2 Detection table: recomputation and protocol

I re-ran `DetectionServer/evaluate_detection.py` on an unchanged copy of
`TestTownPreviews/detection_set_final`, with the same model and thresholds. It reproduced the
draft's numbers exactly.

| GT class | Counted GT | Matched (compatible class, IoU ≥ 0.5) | Exact class among matched |
|---|---:|---:|---:|
| car | 67 | 61 | 24 |
| bus | 6 | 6 | 4 |
| autorickshaw | 23 | 19 | 0 |
| motorcycle | 15 | 11 | 11 |
| cow | 11 | 6 | 5 |
| **dog** (omitted in draft) | **1** | **1** | **1** |
| person | 127 | 53 | 53 |
| **Total** | **250** | **157** | **98** |

- 157 TP + 38 FP = 195 kept detections, so precision = 157/195 = **80.5%** and recall = 157/250 = **62.8%**.
- Exact-class share = 98/157 = **62.4%**. The draft's totals were correct; the table body was incomplete.
- **Derived strict-class figures** (my derivation, not tool output): count a correctly localised detection with the wrong label as both an FP and an FN. This assumes greedy matching would not reassign boxes under strict matching. Then TP = 98, FP = 97, FN = 152, giving precision ≈ **50.3%** and recall ≈ **39.2%**.
- **How mislabelled detections count:** a correctly localised detection whose class is in the compatible set (e.g. "truck" on a car) counts as a TP for **detection** and is reported separately as a **classification** error (the exact-class column). It is not counted as an FP.
- **Distance bins:** 122 + 115 + 13 = 250 ✓; 84 + 66 + 7 = 157 ✓.
- **Ignored ground truth:** 2,170 objects were ignored as hidden (visibility < 0.4) or tiny (< 14 px). This must be stated, because it shapes the metric.

### 1.3 Implementation-claim audit

| Existing claim | Evidence | Status | Action |
|---|---|---|---|
| Town generated procedurally as a 3×3 grid of 4-way junctions with 4-lane roads | `Assets/Editor/TestTownBuilder.cs` (summary and `BuildFromCommandLine`) | Verified | Keep |
| 56 behaviour-driven traffic agents | Drive-check logs ("Traffic agents: 56") | Verified | Keep |
| IDM car-following, sideways moves, junction negotiation | `Assets/Scripts/Traffic/TrafficAgent.cs`, `JunctionControl.cs` | Verified (code); the behaviour's quality is not quantitatively validated | Keep, without realism claims |
| Pedestrians and animals (wander, cross, ambush) | `Traffic/StreetWalker.cs` | Verified (code) | Keep |
| Scenario set (market, construction, residential, broken signal, wrong-way scooter…) | `Assets/Editor/TestTownScenarios.cs` | Verified (code) | Keep |
| The scenario director stages events | `Traffic/ScenarioDirector.cs`; logs show staged events in some runs and "staged 0 event(s)" in others | Verified, but it fires inconsistently | Keep, and note that some runs staged no events |
| Automatic detection ground truth with visibility | `Assets/Editor/DetectionGroundTruth.cs`, `labels.jsonl` | Verified | Keep |
| YOLOv8-L COCO detector, thresholds, IoU tracker, hood mask | `DetectionServer/detector.py` | Verified | Keep, clearly labelled COCO |
| The detector is IDD-trained | Checkpoint metadata | **Incorrect** for the deployed model (C1, C2) | Rewrite |
| Historical IDD metrics 0.685 / 0.472 / 0.530 / 0.349 | None found | **Unverified** | Remove until verified |
| Custom PPO, 43 observations, tactical actions, BC, 4 parallel players, 3M decisions | `RL/ppo_train.py`, `CarRLAgent.cs`, `results/ppo_tac.log` | Verified | Appendix A (outside the current scope) |
| LLM driver via Groq gpt-oss-20b, polled every 2.5 s | `llm_driver.py` (`FREE_PROVIDERS["groq"]`), `.env` | Verified; **text-only** | Rewrite as the API driver |
| LLM receives a camera image | `llm_driver.vision_enabled()`: only for vision-capable providers | Partially verified (code path exists, not used by default) | Rewrite |
| Screenshot computer-use loop and OS keyboard driver | None | **Not implemented** | Mark [IMPLEMENTATION PENDING] |
| LLM driving performance | No logs or trials | **No results** | Mark [EXPERIMENTAL RESULTS PENDING] |
| Rule-based autopilot reaches B (565 s, 1 collision) | `TestTownPreviews/play_check_heur.txt` | Verified, n = 1 | Keep as preliminary |
| Lane-marking detection (OpenCV) | `server.py: detect_lane_lines` | Implemented; no labelled evaluation | Mention only as a telemetry feature |

### 1.4 Other numerical checks

- **RL Table 2:** recomputed from `results/*.log`. The tactical outcome percentages sum to 101% (rounding) ✓.
- **Abstract:** "covers about half of the route": 612–654 m of 1,300 m = 47–50% ✓. "Under 4%": 50/1300 = 3.8% ✓.
- **BC MSE:** 0.0267 → 0.0017 ✓ (`ppo_tac.log`).
- **Throughput claim** "175 vs 44–62 decisions/s" ✓ (`ppo_bc_v2.log`, `ppo_tac.log`).

---

## 2. Output 2 — Corrected research framing

### 2.1 Title

| Option | Assessment |
|---|---|
| A: "Evaluating Vision-Language Model-Based Driving Agents in a Unity Simulation of Heterogeneous Indian Traffic" | Accurate once VLM trials exist. "Evaluating" is a claim the paper cannot yet support. |
| B: "Screen-Grounded Computer-Use Agents for Autonomous Vehicle Navigation in Simulated Indian Traffic" | Overclaims today: the computer-use loop is not implemented. "Autonomous vehicle" suggests continuous control. |
| C: "An Experimental Study of LLM-Based Navigation in Simulated Indian Road Environments" | Honest about the LLM, but "experimental study" needs experiments. It hides the screen-grounded idea, which is the distinctive part. |
| D: "Screen-Grounded Vision-Language Agents for Autonomous Navigation in Heterogeneous Indian Traffic" | Omits "simulated", which implies real roads. It also presents the screen-grounded system as done. |

**Adopted title (authors' decision, 2026-10-31):** "Simulating AI based Autonomous Vehicle
Environments for India". The recommendation below is kept for reference.

**Recommended title (current evidence):**
**"Screen-Grounded Vision-Language Agents for Navigation in Simulated Heterogeneous Indian Traffic: System Design, Testbed and Evaluation Protocol"**

Why this title:
- It names the actual research object (a screen-grounded VLM agent) and says "simulated".
- It avoids "autonomous vehicle", so it does not imply continuous control.
- The subtitle states what is complete today: the system design, a verified testbed and a defined protocol, rather than claiming results.

Once E1–E3 have been run, change it to:
**"Screen-Grounded Vision-Language Agents for Navigation in Simulated Heterogeneous Indian Traffic: An Empirical Evaluation"**.

### 2.2 Problem statement

Heterogeneous Indian traffic combines weak lane discipline, mixed vehicle classes, frequent cut-ins
and irregular pedestrian and animal crossings. This makes scene interpretation, not low-level
control, the hard part of navigation. Vision-language models offer general visual reasoning.
It is unknown whether such a model, acting only through the rendered screen and bounded keyboard
inputs, can drive safely in such scenes at the low decision rates current models allow.

### 2.3 Research gap

- VLM/VLA driving work (DriveVLM, DriveLM, LMDrive, DriveGPT4-V2) integrates the model through
  purpose-built APIs and sensor pipelines, and is evaluated on Western-style datasets or on CARLA.
- Computer-use agents (OSWorld, Cradle) act through screens and keyboards, but on GUI tasks and
  games, not on driving with an explicit safety evaluation.
- Closed-loop VLM driving benchmarks (Bench2ADVLM) report limited closed-loop performance even
  with API access.
- No work we found evaluates a screen-grounded computer-use agent in heterogeneous, Indian-style
  traffic, or measures whether adding structured detector output helps it.
- This is a gap in *evaluation*, not a claim that LLM driving is new.

### 2.4 Research questions

- **RQ1:** Can a screen-grounded VLM agent complete simulated Indian-traffic scenarios using
  screenshot feedback and bounded keyboard actions?
- **RQ2:** Does adding YOLO detections to the screenshot improve its navigation outcomes?
- **RQ3:** How do decision latency, screenshot interval and key-hold duration affect completion
  and safety?
- **RQ4:** How does it compare with the rule-based autopilot under identical scenarios?

### 2.5 Objectives

- Specify the screen-grounded architecture and its action and safety interface.
- Implement the keyboard execution driver.
- Define scenarios and metrics.
- Run E1–E3 with repeated seeded trials.
- Report detection quality on IDD and on simulated frames, separately.

### 2.6 Contributions

**Engineering contributions (exist today):**
1. A code-generated Unity testbed of heterogeneous Indian traffic, with automatic perception
   ground truth and headless drive checks.
2. A detection service with an IDD fine-tuned model and a deployed COCO model, plus a
   simulator-ground-truth evaluation protocol.
3. An API-based LLM driver with a safety layer.

**Research contributions (once experiments are run):**
4. A closed-loop evaluation of a screen-grounded VLM agent.
5. A screenshot-only vs screenshot+YOLO ablation.
6. A latency and action-duration analysis.
7. A failure taxonomy.

### 2.7 Scope and limitations

- Simulation only. No claims about real roads.
- Discrete keyboard control at about 0.2–1 Hz.
- The results depend on the chosen VLM.
- The simulated scenes use low-poly assets.
- No formal safety guarantees.

Why this framing is more accurate:
- It puts the LLM question at the centre, as the project now intends.
- It reports only results that have evidence behind them.
- It separates three things the old draft blurred: the IDD model vs the deployed model, the API
  driver vs the computer-use agent, and detection metrics vs driving metrics.

---

## 3. Verified references used in the revision

All entries below were checked against publisher, CVF, PMLR, NeurIPS or arXiv listings on
2026-10-31.

| Work | Venue | Verified details |
|---|---|---|
| Fu et al., Drive Like a Human | WACV 2024 Workshops, pp. 910–919, doi:10.1109/WACVW60836.2024.00102 | ✓ |
| Sha et al., LanguageMPC | arXiv:2310.03026 (no venue found) | ✓ as preprint |
| Xu et al., DriveGPT4-V2 | CVPR 2025, pp. 17261–17270 (CVF open access) | ✓ authors from citing papers. **Confirm against the CVF page** [REFERENCE VERIFICATION REQUIRED for the author list] |
| Jiang et al., A Survey on VLA Models for AD | ICCV 2025 Workshops, pp. 4583–4595; arXiv:2506.24044 | ✓ |
| Zhang et al., Bench2ADVLM | arXiv:2508.02028 (2025) | ✓ (full author list to be copied from arXiv) |
| Tian et al., DriveVLM | CoRL 2024, PMLR 270:4698–4726 | ✓ |
| Sima et al., DriveLM | ECCV 2024, doi:10.1007/978-3-031-72943-0_15 | ✓ |
| Shao et al., LMDrive | CVPR 2024, pp. 15120–15130, doi:10.1109/CVPR52733.2024.01432 | ✓ |
| Mao et al., GPT-Driver | arXiv:2310.01415; NeurIPS 2023 FMDM workshop | ✓ |
| Xie et al., OSWorld | NeurIPS 2024 Datasets & Benchmarks, doi:10.52202/079017-1650 | ✓ |
| Tan et al., Cradle | ICML 2025; arXiv:2403.03186 | ✓ |
| Anthropic, computer-use tool documentation | platform.claude.com docs (the `hold_key` action takes a duration; the client executes all actions) | ✓ (accessed 2026-10-31) |
| Varma et al., IDD | WACV 2019, pp. 1743–1751, doi:10.1109/WACV.2019.00190; 10,004 images, 34 classes, 182 sequences (segmentation release) | ✓. The detection release (Pascal VOC XML, `frontFar`/`frontNear` folders, image counts) is [REFERENCE VERIFICATION REQUIRED] against the official download page |
| Dosovitskiy (CARLA), Shah (AirSim), Juliani (Unity ML-Agents), Treiber (IDM), Coulter (pure pursuit), Lin (COCO), Jocher (Ultralytics) | Standard | ✓ (unchanged from v1) |

---

## 4. Output 3 — Revised outline (implemented in `main.tex`)

1. **Abstract.** Problem, system, testbed, perception, proposed agent, protocol, and the verified
   results only. Driving-agent results are marked pending.
2. **Introduction.** Indian-traffic challenges; why scene interpretation is the bottleneck; VLMs
   and computer-use agents; RQ1–RQ4; contributions split into engineering and research.
3. **Related work.**
   - Heterogeneous traffic and IDD
   - Detection (YOLO family)
   - LLM, VLM and VLA driving
   - Computer-use agents
   - Closed-loop evaluation and safety
   - Comparison table
4. **Problem formulation.** Environment, observation *o_t* (screenshot ± detections), discrete
   action *a_t* = (keys, duration). Defined as a sequential decision loop, explicitly **not** as an
   MDP solved by learning. Objectives and constraints.
5. **Testbed and perception.**
   - Unity / MB Road System, ego vehicle, cameras, traffic, scenarios (verified)
   - IDD preprocessing and fine-tuning (from checkpoint metadata, unknowns marked)
   - Deployed detection service
   - Simulator ground-truth evaluation protocol
6. **Proposed screen-grounded agent.**
   - Architecture figure (TikZ)
   - Screenshot capture
   - VLM prompt and JSON action schema
   - Keyboard execution driver (key-down / hold / key-up, allow-list, duration cap, focus check, timeouts)
   - Optional YOLO branch
   - Safety layer: implemented safeguards vs proposed
   - Implemented precursor: the API driver
7. **Experimental methodology.**
   - E1–E3 (plus the latency sweep E4)
   - Scenario table
   - Metric definitions (equations)
   - Trials and seeds, data logging, reproducibility
   - [IMPLEMENTATION PENDING] items listed
8. **Results.**
   - 8.1 IDD validation (`bestv5.pt`)
   - 8.2 Simulated-frame detection (corrected table)
   - 8.3 Driving: E1 preliminary (n = 1); E2/E3 pending tables with placeholders
   - 8.4 Latency: pending
9. **Discussion.** Only what the evidence supports; the expected failure modes are stated as
   hypotheses.
10. **Limitations and future work.**
11. **Conclusion.**
12. **Appendix A.** Prior PPO exploration (verified data, outside the paper's main claims).

---

## 5. Output 5 — Verification checklist

| Item | Required evidence | Status |
|---|---|---|
| IDD detector architecture | Checkpoint `bestv5.pt` metadata: YOLOv5m, Ultralytics 8.4.33 | **Verified**. A YOLOv8 IDD model is **not found** |
| IDD fine-tuning hyperparameters | `train_args` in `bestv5.pt`: 50 epochs, imgsz 640, batch 16, optimizer auto, lr0 0.01, lrf 0.01, momentum 0.937, wd 5e-4, mosaic 1.0, fliplr 0.5, HSV 0.015/0.7/0.4, translate 0.1, scale 0.5, close_mosaic 10, AMP | Verified |
| Final class mapping | `bestv5.pt` names: car 0, truck 1, bus 2, motorcycle 3, autorickshaw 4, person 5 | Verified (no bicycle class) |
| IDD split sizes, frontFar filtering, conversion script | Preprocessing script, `idd.yaml` (not on this machine) | **To verify** |
| IDD validation metrics | Original `results.csv` / `yolo val` output | Partly verified (checkpoint-stored best-epoch metrics only). Per-class mAP **to verify** |
| Historical 0.685 / 0.472 / 0.530 / 0.349 | Original run directory | **Unverified; excluded** |
| Deployed simulation detector | `detector.py` default + `.env` | Verified: COCO YOLOv8-L |
| Simulated-frame detection metrics | `evaluate_detection.py` re-run | Verified (reproduced) |
| Unity testbed features | Scripts listed in §1.3 | Verified |
| Scenario-director reliability | Logs show 0 staged events in some runs | **To investigate** |
| Computer-use model and version | API configuration | **Pending (D3)** |
| Screenshot-feedback loop | Working implementation | **Implemented** (`DetectionServer/screen_agent.py`); offline-tested, not yet run against live Unity |
| Keyboard driver | Source + execution logs | **Implemented** (`DetectionServer/keyboard_driver.py`, SendInput scan codes); offline-tested; live execution logs pending |
| Window-focus / timing validation | Driver logs | Implemented (focus checked before and every 20 ms during a hold); live validation pending |
| E1 rule-based baseline, repeated | ≥ 10 seeded runs per scenario | n = 1 only: **pending** |
| E2 / E3 LLM driving evaluation | Repeated trials | **Pending** |
| Latency measurements | Timestamped logs | **Pending** |
| Near-miss / TTC metric | Telemetry logging of minimum gap / TTC | **Implemented** (Capstone > Run Drive Check (External Keyboard Agent) writes `TestTownPreviews/external_telemetry.jsonl`); thresholds provisional |
| DriveGPT4-V2 author list; Bench2ADVLM full author list; IDD detection-release details | Official pages | **Reference verification required** |
| Authors, affiliations, acknowledgements | Team | **To fill** |
