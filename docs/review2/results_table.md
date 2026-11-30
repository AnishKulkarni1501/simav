# Project results (as of 5 Nov 2026)

## A. Perception (object detection)

| Model / setting | Data | Result | Notes |
|---|---|---|---|
| YOLOv5m fine-tuned on IDD | IDD validation split | mAP@0.5 0.422, mAP@0.5:0.95 0.226, P 0.559, R 0.342 | 50 epochs, 640 px, 6 classes |
| YOLOv8-L (COCO), deployed | 106 simulated frames | precision 80.5%, recall 62.8% | class-compatible matching, IoU 0.5 |
| YOLOv8-L, exact classes | 106 simulated frames | precision 50.3%, recall 39.2% | label must match exactly |
| YOLOv8-L, confidence ≥ 0.5 | 106 simulated frames | precision 89.2%, recall 49.6% | fewer false alarms, more misses |
| Recall by distance | 106 simulated frames | 68.9% / 57.4% / 53.8% | 0–20 m / 20–40 m / 40 m+ |
| Recall by class | 106 simulated frames | car 91%, bus 100%, autorickshaw 83% | motorcycle 73%, cow 55%, person 42% |

## B. RL training: outcomes of the last 300k decisions (% of episodes)

| Outcome | PPO tactical (offset + speed) | PPO direct (steer + accel) | Meaning |
|---|---|---|---|
| Reached B | 35.0% | 29.7% | completed the route segment |
| Passed a parked car | 60.5% | 31.9% | got fully round a parked or broken-down car |
| Stuck behind parked car | 0.8% | 29.0% | waited > 12 s instead of passing |
| Hit road user / object | 19.4% / 4.8% | 20.3% / 4.5% | episode ends on contact |
| Stalled / time limit | 13.5% / 26.5% | 0.4% / 15.6% | stopped 20 s with the way clear / 6,000-step limit |
| Off road | 0.0% | 0.4% | more than 4 m off the road |

## C. Closed-loop drive tests in Unity (headless)

| Driver | Route | Reached B | Time (mean ± sd) / distance | Collisions | Notes |
|---|---|---|---|---|---|
| **PPO + overtaking rule (current)** | Single road (168 m) | **3 / 3** | 48 ± 1 s | 0 | rule took over once per run |
| **PPO + overtaking rule (current)** | Narrow street (204 m) | **3 / 3** | 71 ± 10 s | 0 | rule took over once per run |
| **PPO + overtaking rule (current)** | Full route (1,317 m) | **3 / 3** | 474 ± 68 s | 0 | rule took over 9–23 times per run |
| PPO tactical policy alone | Single road (168 m) | 0 / 3 | 52 m driven | 0 | stops at the first parked car |
| PPO tactical policy alone | Narrow street (204 m) | 0 / 3 | 40 m driven | 0 | stops at the first parked car |
| PPO tactical policy alone | Full route (1,317 m) | 0 / 2 | 54 m driven | 0 | stops at the first parked car |
| Rule-based autopilot (expert) | Single road (168 m) | 2 / 2 | 48 s | 0 | same code as the PPO executor |
| Rule-based autopilot (expert) | Narrow street (204 m) | 2 / 2 | 61 ± 2 s | 0 | street lined with parked cars |
| Rule-based autopilot (expert) | Full route (1,317 m) | 2 / 2 | 427 ± 29 s | 0 | 8 goals, 56 traffic agents |
| LLM tactical planner | Single road (168 m) | 4 / 4 | 69 ± 12 s | 0 | Groq gpt-oss-20b |
| LLM tactical planner | Full route (1,317 m) | 1 / 2 | 564 s | 0 | other run stopped 208 m short |

## D. System performance

| Component | Measure | Value | Notes |
|---|---|---|---|
| DetectionServer `/detect` | latency per frame | ~170 ms | YOLOv8-L FP16 on RTX 3050 6 GB |
| LLM planner `/plan` | latency per decision | ~2 s (Groq) | Gemini timed out at ~11 s, kept as fallback |
| PPO training | throughput | ~175 decisions/s | 4 headless Unity players; 3M decisions in ~5 h |
| Behaviour cloning | expert data | 35,986 steps | 4 demo files from the rule-based autopilot |
