from content import FIG, IMG, OWN, PREV, CAP
import os
P2 = os.path.join(IMG, 'p2')
DK = os.path.join(IMG, 'deck')
DET = os.path.join(CAP, 'results', 'detection_eval', 'detection_eval')

DOC = [
('chapter', 8, 'Results and Discussion'),
('p', 'This chapter reports the results in the order the components were built: the detectors on IDD (Phases 1 and 2), the deployed detector on simulator frames, RL training, closed-loop drives on the fixed evaluation routes, and finally the seeded benchmark that compares all drivers. It closes with a discussion, a comparison with existing work and the limitations.'),
('h2', '8.1 Object Detection on the India Driving Dataset'),
('p', 'The YOLOv8 model trained in Phase 1 was validated on a held-back subset of 425 IDD images with 797 labelled objects. Its precision–recall curves ({fig:pr}) give an mAP@0.5 of 0.713 over the six classes, with a precision of 0.727 and a recall of 0.669 at that epoch ({fig:colab}), with trucks (0.846), cars (0.797) and motorcycles (0.787) detected best and buses (0.495) worst. The normalised confusion matrix ({fig:confusion}) shows the main confusions: trucks with buses, motorcycles with persons (riders), and missed objects counted as background, particularly for persons.'),
('fig', os.path.join(P2, 'p25_1.png'), 3.8, 'Precision–recall curves of the Phase 1 YOLOv8 model on the IDD validation subset (mAP@0.5 = 0.713)', 'fig:pr'),
('fig', os.path.join(DK, 'r1_image11.png'), 3.6, 'Normalised confusion matrix of the YOLOv8 model on IDD', 'fig:confusion'),
('p', 'In Phase 2 a YOLOv5m model was fine-tuned for 50 epochs at 640 pixels on the six classes and evaluated on the full IDD validation split, the stricter protocol. {tab:iddres} compares the two. The YOLOv5m checkpoint stores an mAP@0.5 of 0.422 and an mAP@0.5:0.95 of 0.226, with precision 0.559 and recall 0.342. The two numbers are not directly comparable — the Phase 1 figure comes from a small validation subset reported by the training run, the Phase 2 figure from the full split — but together they show that Indian scenes are hard for detectors trained elsewhere, and that recall, not precision, is the weak point.'),
('table', 'Detector results on IDD', ['Model', 'Validation data', 'Precision', 'Recall', 'mAP@0.5', 'mAP@0.5:0.95'], [
    ['YOLOv8 (Phase 1)', '425 images, 797 objects', '0.727', '0.669', '0.713', '—'],
    ['YOLOv5m fine-tuned (Phase 2)', 'Full IDD validation split', '0.559', '0.342', '0.422', '0.226'],
], [2600, 2600, 1100, 1000, 1100, 1300], 20, 'tab:iddres'),
('h2', '8.2 Detector Performance in the Simulator'),
('p', 'The deployed detector is the COCO-pretrained YOLOv8-L. {tab:det} scores it against simulator ground truth on 914 frames from 25 drives through the dressed town, containing 2,208 countable objects. At the server’s thresholds precision is 83.9% and recall 67.8%. Raising the threshold to 0.5 lifts precision to 91.2% but drops recall to 55.3% ({fig:detpr}).'),
('table', 'YOLOv8-L on 914 simulator frames (2,208 objects, IoU 0.5)', ['Confidence threshold', 'Precision', 'Recall', 'Exact class'], [
    ['0.25', '78.9%', '69.2%', '51.1%'],
    ['0.35', '86.1%', '65.8%', '51.4%'],
    ['Server (0.35; person 0.20; motorcycle 0.25)', '83.9%', '67.8%', '52.8%'],
    ['0.50', '91.2%', '55.3%', '52.2%'],
], [4400, 1700, 1700, 1800], 20, 'tab:det'),
('fig', os.path.join(OWN, 'det_pr.png'), 3.8, 'Precision and recall of YOLOv8-L on simulator frames at different confidence thresholds', 'fig:detpr'),
('p', 'Recall depends strongly on the class and the distance ({fig:detrecall}). Cars (92.8%) and dogs (96.3%) are found reliably; motorcycles (79.5%), autorickshaws (74.1%) and buses (72.0%) less so; cows (46.4%) and pedestrians (37.3%) poorly. Recall falls from 78.4% within 20 m to 58.8% at 20–40 m and 38.0% beyond 40 m. Autorickshaws are always matched through a compatible class, because COCO has no autorickshaw label, and only about half of all matches carry the exact class. Most false positives (168 of 287) are traffic lights detected on signal poles, which are not counted as road users in the ground truth. {fig:deteval} shows an evaluated frame.'),
('fig', os.path.join(OWN, 'det_recall.png'), 6.3, 'Recall of YOLOv8-L on simulator frames by class and by distance', 'fig:detrecall'),
('fig', os.path.join(DET, 'rl_full_r1_frame_0083_eval.jpg'), 4.6, 'Detector evaluation frame: green ground truth found, orange missed, grey ignored, blue detections, red false positives', 'fig:deteval'),
('p', 'Pedestrians are the most safety-relevant class and the weakest. Many of them are small, partly hidden market shoppers; others are rendered characters whose appearance differs from COCO photographs. This result is the main reason the drivers use ground truth: closing the loop with this detector would make pedestrian handling much worse than the decision makers themselves.'),
('h2', '8.3 RL Training Results'),
('p', 'Two action spaces were trained for 3 million decisions each with the same observations, rewards and demonstrations. {tab:tacdirect} compares the outcomes of the last 300,000 decisions. The direct policy (steering and acceleration) learned to stay on the road and reached the goal almost as often, but it got round a parked car in only 31.9% of episodes and waited behind one until time ran out in 29.0%. The tactical policy (sideways offset and speed) passed parked cars in 60.5% of episodes and almost never stayed stuck behind one (0.8%). {fig:tacdirect} shows how these outcomes developed during training, and {fig:learning} the mean return and episode length.'),
('table', 'Outcomes of the last 300,000 training decisions (% of episodes)', ['Outcome', 'PPO tactical', 'PPO direct'], [
    ['Reached goal', '35.0', '29.7'],
    ['Passed a parked car', '60.5', '31.9'],
    ['Stuck behind parked car', '0.8', '29.0'],
    ['Hit road user / object', '19.4 / 4.8', '20.3 / 4.5'],
    ['Stalled / time limit', '13.5 / 26.5', '0.4 / 15.6'],
    ['Off road', '0.0', '0.4'],
], [4200, 2700, 2700], 20, 'tab:tacdirect'),
('fig', os.path.join(FIG, 'graph_tactical_vs_direct.png'), 5.6, 'Training curves of the tactical and direct action spaces: stuck behind a parked car, passed a parked car, reached the goal', 'fig:tacdirect'),
('fig', os.path.join(FIG, 'graph_learning_curve.png'), 5.6, 'Mean episode return and episode length during training', 'fig:learning'),
('p', 'The tactical policy was then trained further on randomised scenarios up to 6.8 million decisions. Over this run the share of episodes reaching the goal rose from 33% to 48%, getting stuck behind a parked car fell from 11% to 2%, hitting a placed obstacle fell from 11% to 6%, and passes per episode rose from 0.38 to 0.60. Two later attempts to teach recovery after a collision — by continuing episodes after light contacts, and by adding demonstrations that start wedged against an obstacle — did not improve the policy and were discarded; the 6.8-million-decision policy is the one evaluated below.'),
('h2', '8.4 Closed-Loop Drives on the Fixed Routes'),
('p', 'Before the benchmark, every driver was tested in headless closed-loop drives on three fixed routes through the town: a single road past the broken-down car (168 m), the narrow residential street lined with parked cars (204 m), and the full evaluation route through all scenarios (1,317 m, eight goals, 56 traffic agents). {tab:fixed} summarises these drives.'),
('table', 'Closed-loop drives on the fixed routes', ['Driver', 'Route', 'Reached', 'Time / distance', 'Collisions'], [
    ['Rule-based autopilot', 'Single road', '2 / 2', '48 s', '0'],
    ['Rule-based autopilot', 'Narrow street', '6 / 6', '64 ± 7 s', '0'],
    ['Rule-based autopilot', 'Full route', '2 / 2', '427 ± 29 s', '0'],
    ['LLM tactical planner', 'Single road', '4 / 4', '69 ± 12 s', '0'],
    ['LLM tactical planner', 'Full route', '1 / 2', '564 s', '0'],
    ['PPO policy alone (first policy)', 'Single road', '0 / 3', '52 m driven', '0'],
    ['PPO policy alone (first policy)', 'Full route', '0 / 2', '54 m driven', '0'],
    ['PPO + overtaking rule', 'Single road', '3 / 3', '48 ± 1 s', '0'],
    ['PPO + overtaking rule', 'Narrow street', '3 / 3', '71 ± 10 s', '0'],
    ['PPO + overtaking rule', 'Full route', '3 / 3', '474 ± 68 s', '0'],
], [3100, 1800, 1300, 2000, 1400], 20, 'tab:fixed'),
('p', 'None of these drives had a collision. The rule-based autopilot and the PPO policy with the overtaking rule completed every drive; the LLM planner completed all four single-road drives but only one of its two full-route drives; and the first PPO policy on its own stopped at the first parked car on every route once the pavement was put off limits. The rule controlled about 40% of the full route, 58% of the single road and 83% of the narrow street. These drives are few and use one fixed scenario per route, so the seeded benchmark of the next section is the basis for comparing drivers.'),
('h2', '8.5 Seeded Benchmark'),
('p', '{tab:drive} gives the results of every driver on the same seeds, and {fig:benchreach}, {fig:benchcoll} and {fig:benchends} show them graphically. The LLM planner ran in real time on the first 40 seeds of each set because of free-tier limits; all other drivers ran the full 300 seen and 200 held-out episodes.'),
('table', 'Driving results on the seeded benchmark', ['Driver', 'Seen: reached', 'Seen: clean', 'Seen: coll/km', 'Held-out: reached', 'Held-out: clean', 'Held-out: coll/km'], [
    ['Autopilot', '62.7%', '59.3%', '0.95', '55.0%', '55.0%', '0.20'],
    ['LLM planner (40 + 40)', '35.0%', '35.0%', '0.46', '30.0%', '30.0%', '0.00'],
    ['Policy', '56.7%', '48.7%', '2.72', '60.5%', '48.0%', '2.35'],
    ['Policy + recovery', '71.7%', '54.7%', '3.15', '79.5%', '44.0%', '2.71'],
    ['System', '59.0%', '56.0%', '1.07', '56.5%', '56.5%', '0.14'],
    ['System + recovery', '64.0%', '61.0%', '0.77', '54.5%', '54.5%', '0.11'],
], [2300, 1200, 1100, 1150, 1300, 1250, 1300], 19, 'tab:drive'),
('fig', os.path.join(OWN, 'bench_reach.png'), 6.5, 'Share of episodes reaching the goal, with and without collisions, per driver', 'fig:benchreach'),
('fig', os.path.join(OWN, 'bench_coll.png'), 5.8, 'Collisions per kilometre driven, per driver', 'fig:benchcoll'),
('fig', os.path.join(OWN, 'bench_ends.png'), 6.5, 'How episodes end: reached, out of time while standing still, or out of time while moving', 'fig:benchends'),
('h3', '8.5.1 Policy Alone'),
('p', 'The PPO policy reaches the goal about as often as the autopilot (56.7% against 62.7% on the seen set, *p* = 0.08; 60.5% against 55.0% held-out, *p* = 0.24). Its completion on the held-out street (60.5%) is as high as on the training streets (56.7%), so it carries over to the street it never trained on. It also drives faster (15.2 against 12.4 km/h on completed seen routes). It is much less careful: it collides 2.72 times per km on the seen set and 2.35 times held-out, against 0.95 and 0.20 for the autopilot, and its clean share on the seen set is 10.6 points lower (*p* = 0.0014). On the narrow street most contacts are with kerbside scenery and the parked obstacles themselves, because the policy squeezes past with too little clearance. About a third of its episodes (35% held-out, 34% seen) end standing still, usually nose-in against something it has touched.'),
('h3', '8.5.2 Wedge Recovery'),
('p', 'The scripted recovery turns those long waits into progress. On the held-out street it raises completion from 60.5% to 79.5% (*p* < 0.001) and reduces episodes ending stuck from 35% to 6%; on the seen set completion rises from 56.7% to 71.7% (*p* < 0.001). The clean share does not improve significantly (48.0% to 44.0% held-out, *p* = 0.40; 48.7% to 54.7% seen, *p* = 0.08), and collisions per km rise to 2.71 and 3.15, because the policy still makes contact first and then tries again.'),
('h3', '8.5.3 Overtaking Rule and Shield'),
('p', 'Handing parked-car situations to the overtaking rule and adding the shield (*System*) mainly removes collisions. They fall from 2.72 to 1.07 per km on the seen set and from 2.35 to 0.14 held-out, and the clean share rises from 48.7% to 56.0% on the seen set (*p* = 0.03) and from 48.0% to 56.5% on the held-out street, a borderline difference (*p* = 0.053). Completion does not change significantly. The rule took over 687 times in 300 seen episodes and 221 times in 200 held-out episodes. With the wedge recovery as well, the system reaches the goal in 64.0% of seen episodes at 0.77 collisions per km and in 54.5% of held-out episodes at 0.11 per km. Neither version differs significantly from the autopilot in completion (*p* ≥ 0.23 for all four pairings), and on these seeds the full system collides less than the autopilot per km on both sets, although this did not hold on a fresh seed range (Section 8.5.6). Kerbside scenery and pedestrians cause most of the system’s remaining collisions on the seen set (25 and 24 of 62), and people walked into the stationary car another 32 times.'),
('h3', '8.5.4 LLM Planner'),
('p', 'On the 40 paired seeds of each set the LLM planner reaches the goal in 35.0% of seen episodes against 60.0% for the autopilot on the same seeds (*p* = 0.006), and in 30.0% of held-out episodes against 55.0% (*p* = 0.002). It is the most cautious driver: three contacts in 6.5 km on the seen set and none in 6.1 km held-out. It fails by being slow: it averages 8–9 km/h on completed routes, and 35% (seen) and 42.5% (held-out) of its episodes run out of time while still moving, typically waiting or creeping behind a parked car instead of authorising a pass. Of its 950 planner requests, 301 (32%) failed because both free tiers were rate-limited, and the car then kept its last manoeuvre. These figures are therefore a lower bound for the planner with an unthrottled model.'),
('h3', '8.5.5 Paired Comparisons'),
('p', '{tab:pairs} collects the main paired comparisons. Each compares two drivers on the same seeds; the discordant counts are the episodes that only one of the two completed (or completed cleanly), and the p-value is from McNemar’s exact test.'),
('table', 'Paired comparisons of completion and clean share (McNemar exact test)', ['Set', 'Comparison', 'Reached (A vs B)', 'Discordant (A only / B only)', 'p'], [
    ['Seen', 'Policy + recovery vs policy', '71.7% vs 56.7%', '66 / 21', '< 0.0001'],
    ['Seen', 'System vs policy (clean)', '56.0% vs 48.7%', '58 / 36', '0.030'],
    ['Seen', 'System + recovery vs system', '64.0% vs 59.0%', '41 / 26', '0.086'],
    ['Seen', 'System + recovery vs autopilot', '64.0% vs 62.7%', '37 / 33', '0.72'],
    ['Seen', 'Policy vs autopilot (clean)', '48.7% vs 59.3%', '32 / 64', '0.0014'],
    ['Seen', 'LLM vs autopilot (40 seeds)', '35.0% vs 60.0%', '1 / 11', '0.0063'],
    ['Held-out', 'Policy + recovery vs policy', '79.5% vs 60.5%', '54 / 16', '< 0.0001'],
    ['Held-out', 'System vs policy (clean)', '56.5% vs 48.0%', '43 / 26', '0.053'],
    ['Held-out', 'System + recovery vs autopilot', '54.5% vs 55.0%', '24 / 25', '1.00'],
    ['Held-out', 'Policy vs autopilot', '60.5% vs 55.0%', '42 / 31', '0.24'],
    ['Held-out', 'LLM vs autopilot (40 seeds)', '30.0% vs 55.0%', '0 / 10', '0.0020'],
], [1100, 3300, 1900, 2100, 1200], 19, 'tab:pairs'),
('h3', '8.5.6 Replication on Fresh Seeds'),
('p', 'To check that these results are not tied to one draw of scenarios, every driver except the LLM planner was run again on a new range of seeds (300 seen and 200 held-out scenarios), with the same trained policy and the same built simulator, so that only the scenarios changed. Moving traffic is not seeded in either run. {tab:rep} sets the two runs side by side.'),
('table', 'Replication on a fresh seed range (original run → new seeds)', ['Driver', 'Seen: reached', 'Seen: clean', 'Seen: coll/km', 'Held-out: reached', 'Held-out: clean', 'Held-out: coll/km'], [
    ['Autopilot', '62.7 → 58.3%', '59.3 → 54.0%', '0.95 → 0.95', '55.0 → 59.5%', '55.0 → 59.5%', '0.20 → 0.10'],
    ['Policy', '56.7 → 62.3%', '48.7 → 50.7%', '2.72 → 3.09', '60.5 → 62.0%', '48.0 → 53.0%', '2.35 → 1.54'],
    ['Policy + recovery', '71.7 → 74.0%', '54.7 → 57.7%', '3.15 → 3.00', '79.5 → 79.0%', '44.0 → 50.5%', '2.71 → 1.96'],
    ['System', '59.0 → 60.7%', '56.0 → 56.3%', '1.07 → 0.74', '56.5 → 60.5%', '56.5 → 59.5%', '0.14 → 0.21'],
    ['System + recovery', '64.0 → 57.7%', '61.0 → 53.7%', '0.77 → 1.24', '54.5 → 59.5%', '54.5 → 59.5%', '0.11 → 0.08'],
], [1800, 1320, 1320, 1250, 1320, 1320, 1250], 19, 'tab:rep'),
('p', 'Three findings replicate. The policy alone again completes about as often as the autopilot (62.3% against 58.3% seen, *p* = 0.26; 62.0% against 59.5% held-out, *p* = 0.64) but collides far more. The wedge recovery again raises the policy’s completion (62.3% to 74.0% seen, *p* = 0.0003; 62.0% to 79.0% held-out, *p* = 0.0001) without a reliable gain in the clean share. The overtaking rule and shield again remove most of the policy’s collisions (3.09 to 0.74 per km seen, 1.54 to 0.21 held-out) without changing completion, and neither system variant differs from the autopilot in completion (*p* ≥ 0.48 for all four pairings).'),
('p', 'Two findings do not replicate. The full system with recovery reached 57.7% of the new seen scenarios rather than 64.0%, and collided 1.24 times per km, against 0.95 for the autopilot (*p* = 0.14, exact Poisson test on the counts) and 0.74 for the system without recovery (*p* = 0.006). Its lower collision rate against the autopilot in {tab:drive} is therefore not a stable result: on the new seeds the system without recovery is the lower one on the seen set (0.74 against 0.95, *p* = 0.23), and on the held-out street the counts (3 to 8 collisions) are too small to separate the drivers. The 64.0% of the first run was a favourable draw. Across both runs the hierarchical system matches the autopilot’s completion at a collision rate similar to the autopilot’s, and the autopilot itself moved by up to 4.5 points between seed ranges, which is the size of many of the differences between configurations.'),
('h2', '8.6 Diagnosing and Fixing the Overtaking Rule'),
('p', 'An early version of the full system completed only 53.7% of seen and 46.5% of held-out episodes. A diagnostic log written for every unfinished episode (the controller’s final status and the statuses in which it spent most time) showed that almost all stalls happened with the overtaking rule holding the car, in three situations:'),
('bullets', [
    'On four-lane roads its only candidate was a full lane towards the kerb, which is where the obstacle itself was.',
    'On the narrow street a second parked car on the other side, or an oncoming vehicle, closed the gap, and staggered parking was never passed.',
    'Its own back-up manoeuvre swung the car towards the far kerb instead of straightening it.',
]),
('p', 'The fixes — trying the smallest clearing shift on every road, re-planning a pass that stalls for 4 s, reversing straight when returning to the lane, and the give-way of oncoming traffic agents — raised the full system (with recovery) from 53.7% to 64.0% on the seen set (*p* = 0.0004) and from 46.5% to 54.5% on the held-out set, a borderline difference that is not significant at the 0.05 level (*p* = 0.052), with collisions unchanged. The give-way on its own was not significant (54.0% to 54.5% held-out, *p* = 1.0; 59.3% to 64.0% seen, *p* = 0.12). After the fixes, held-out failures mostly end as “too slow” (32.5%) rather than stuck (13%).'),
('h2', '8.7 System Performance'),
('p', '{tab:perf} summarises the speed and cost of the main components.'),
('table', 'Performance of the system components', ['Component', 'Measure', 'Value'], [
    ['Detection service (/detect)', 'Latency per 640 × 360 frame', 'About 170 ms (YOLOv8-L, FP16, RTX 3050)'],
    ['LLM planner (/plan)', 'Latency per decision', 'About 1.5 s (Gemini Flash-Lite), about 2 s (Groq)'],
    ['LLM planner', 'Free daily quota', 'About 8 full-route runs per day on Gemini'],
    ['PPO training', 'Throughput', 'About 175 decisions/s with 4 headless players'],
    ['Benchmark', 'Speed', 'About 7 s per episode with 4 players at 20× real time'],
    ['Behaviour cloning', 'Expert data', '71,963 decisions from 8 demonstration files (final stage)'],
], [3000, 2800, 3800], 20, 'tab:perf'),
('h2', '8.8 Discussion'),
('h3', '8.8.1 Learning Against Rules'),
('p', 'The PPO policy alone completes about as many routes as the autopilot and keeps that rate on a street it never saw, but it collides an order of magnitude more often per km. The hierarchical system keeps most of the policy’s driving and lets the rule handle the hardest case, passing parked vehicles. It then matches the autopilot’s completion, collides far less than the policy and about as often as the autopilot; the lower rate of the first seed range did not replicate on fresh seeds. On this benchmark learning has not yet produced more completions than well-tuned rules; its value lies in being one of several interchangeable decision modules over a shared, safe execution layer.'),
('h3', '8.8.2 Deadlocks, Not Crashes'),
('p', 'Most unfinished episodes of every driver end standing still or crawling, not in a crash. The largest single gain in the full system came from diagnosing these episodes on fixed seeds and fixing the overtaking rule and the behaviour of oncoming agents. A standoff in a narrow street involves both parties, so a benchmark for Indian traffic needs road users that cooperate as well as drivers that react.'),
('h3', '8.8.3 What to Measure'),
('p', 'The wedge recovery raises completion by 15 to 19 points without improving the clean share, because it turns a stuck car into one that hits something and carries on. Completion alone would rank it best. Completion without collision and collisions per km should always be reported alongside it. Differences of a few points also moved by up to 6 points between seed ranges, so comparisons between configurations should be repeated on fresh seeds before they are trusted.'),
('h3', '8.8.4 LLM Planning'),
('p', 'The LLM is the safest driver but too hesitant for routes with a time limit, and on free tiers a third of its requests fail. The tactical interface is sound, since the same controllers execute its decisions, but it needs a faster, locally hosted model and a prompt that authorises passing more readily.'),
('h3', '8.8.5 Comparison with Existing Work'),
('p', 'The results agree with earlier findings in structured settings. In CARLA [@carla] the RL agent was the weakest of three driver types; here too the learned policy alone is the least safe, and only a hierarchy with classical controllers and a safety layer brings it level with rules, as suggested by the survey of Kiran et al. [@kiran]. LLM drivers in highway simulators [@drivelikehuman] were reported to reason well but slowly; our benchmark quantifies the cost of that slowness under time limits. Unlike these studies, all our drivers are compared on identical, seeded scenarios of unstructured Indian traffic, with a held-out street and paired significance tests.'),
('h2', '8.9 Limitations'),
('bullets', [
    'The drivers use simulator ground truth rather than detections; with a pedestrian recall of 37%, closing the perception loop is the main step towards realism.',
    'Traffic agents are scripted, so their reactions are more predictable than those of real drivers.',
    'LLM results cover only 40 episodes per set and were limited by free-tier rate limits.',
    'Pedestrians and kerbside scenery cause most collisions on the busy training streets, and on the held-out street many failed episodes still run out of time while crawling round obstacles.',
    'Moving traffic is not seeded, and results moved by up to 6 points between two seed ranges; small differences between configurations are within this variation.',
    'Every result is from simulation; transfer to real roads is untested.',
]),

('chapter', 9, 'Conclusion and Future Work'),
('h2', '9.1 Conclusion'),
('p', 'This project set out to build a simulation environment for autonomous driving on Indian roads and to use it to compare different kinds of drivers fairly. Over three phases it delivered the following.'),
('bullets', [
    '**Phase 1:** a preprocessing pipeline that converts the India Driving Dataset to YOLO format for six Indian road-user classes, and a YOLOv8 detector trained and validated on it (mAP@0.5 of 0.713 on a validation subset).',
    '**Phase 2:** a first Unity simulation with vehicle physics, keyboard control and traffic; a fine-tuned YOLOv5m (mAP@0.5 of 0.422 on the full IDD validation split); and a FastAPI detection service on the GPU whose detections appear live in Unity at about 170 ms per frame.',
    '**Phase 3:** Test Town, a code-generated Indian town with 56 behaviour-driven traffic agents, pedestrians, animals, parked and broken-down vehicles, a market, a construction zone, varied junctions and a narrow residential street; a rule-based autopilot; an LLM driver that evolved from a screenshot-and-keyboard agent into a tactical planner; a PPO policy trained with a custom trainer and behaviour cloning; a shared safety layer with wedge recovery and give-way; and a seeded benchmark of 500 scenarios with paired statistical tests.',
]),
('p', 'The main findings are that a COCO-trained detector sees cars well but only about a third of pedestrians in the simulator; that a tactical action space makes passing parked vehicles learnable where direct control does not; that the PPO policy alone generalises to an unseen street but collides far more than rules; that the hierarchical system matches the autopilot’s completion (64.0% seen and 54.5% held-out in the first run, 57.7% and 59.5% on fresh seeds) at a collision rate similar to the autopilot’s, the lower rate of the first run (0.77 and 0.11 per km) not replicating; and that a free LLM is safe but too slow as a tactical planner. Diagnosing failures on fixed seeds raised the full system’s completion from 53.7% to 64.0% on the seen streets (*p* = 0.0004) and from 46.5% to 54.5% on the held-out street (borderline, *p* = 0.052).'),
('p', 'The simulator and benchmark are useful beyond this project: any decision module that outputs a sideways offset and a speed can be plugged into the same execution layer and compared on the same seeds, and the scenario code can be extended with new Indian traffic situations. The work has been written up as a research paper in the IEEE conference format.'),
('h2', '9.2 Future Work'),
('bullets', [
    '**Close the perception loop:** drive from detector output instead of ground truth, and fine-tune the detector on Indian road users and on simulator frames to raise pedestrian and autorickshaw recall.',
    '**Better learning:** train the policy with the overtaking rule and the shield in the loop, penalise contacts more strongly, and expose it to post-contact situations so that recovery is learned rather than scripted.',
    '**Faster LLM planning:** run the planner on a locally hosted model to remove rate limits and latency, and tune the prompt so that passing is authorised more readily.',
    '**Richer traffic:** learned or data-driven traffic agents calibrated on Indian trajectory data, night and rain conditions, and more vehicle types.',
    '**Towards real roads:** test the perception stack on recorded Indian drives and study sim-to-real transfer.',
]),

('unnumbered', 'References/Bibliography', 'R'),
('refs',),

('unnumbered', 'Appendix A: Definitions, Acronyms and Abbreviations', 'A'),
('p', '{tab:defs} defines the terms used in this report and {tab:acr} expands the acronyms and abbreviations.'),
('h2', 'A.1 Definitions'),
('table', 'Definitions', ['Term', 'Definition'], [
    ['Ego car', 'The vehicle controlled by the driver under test'],
    ['Traffic agent', 'A scripted vehicle that drives a lane path and reacts to other road users'],
    ['Drive mode', 'Which decision maker is in charge of the ego car: manual, heuristic (autopilot), LLM or RL'],
    ['Tactical action', 'A sideways offset and a speed command, executed by pure pursuit and IDM'],
    ['Overtaking rule', 'The autopilot’s pass planner, which the RL system hands control to near parked vehicles'],
    ['Shield / safety layer', 'Checks that override a decision to avoid a collision or the car leaving the road'],
    ['Wedge recovery', 'A scripted back-off when the car sits against something it has driven into'],
    ['Give-way', 'Behaviour by which an oncoming traffic agent backs off to resolve a narrow-street standoff'],
    ['Seen / held-out set', 'Benchmark episodes on the training streets / through the residential street excluded from training'],
    ['Reached / clean', 'Episode reached the goal / reached it without any collision'],
    ['Intersection over union (IoU)', 'Overlap of two boxes divided by the area of their union'],
    ['mAP@0.5', 'Mean over classes of the average precision at an IoU threshold of 0.5'],
], [2800, 6800], 20, 'tab:defs'),
('h2', 'A.2 Acronyms and Abbreviations'),
('table', 'Acronyms and abbreviations', ['Acronym', 'Expansion'], [['A3C', 'Asynchronous Advantage Actor-Critic'], ['API', 'Application Programming Interface'], ['AV', 'Autonomous Vehicle'], ['BC', 'Behaviour Cloning'], ['COCO', 'Common Objects in Context'], ['CPU', 'Central Processing Unit'], ['CSV', 'Comma-Separated Values'], ['CUDA', 'Compute Unified Device Architecture'], ['DAPG', 'Demo Augmented Policy Gradient'], ['DQN', 'Deep Q-Network'], ['DRL', 'Deep Reinforcement Learning'], ['FP16', '16-bit floating point (half precision)'], ['FR', 'Functional Requirement'], ['GAE', 'Generalised Advantage Estimation'], ['GPS', 'Global Positioning System'], ['GPU', 'Graphics Processing Unit'], ['HLD', 'High-Level Design'], ['HTTP', 'Hypertext Transfer Protocol'], ['HTTPS', 'Hypertext Transfer Protocol Secure'], ['IDD', 'India Driving Dataset'], ['IDM', 'Intelligent Driver Model'], ['IoU', 'Intersection over Union'], ['JPEG', 'Joint Photographic Experts Group (image format)'], ['JSON', 'JavaScript Object Notation'], ['JSONL', 'JSON Lines (one JSON object per line)'], ['LLD', 'Low-Level Design'], ['LLM', 'Large Language Model'], ['mAP', 'mean Average Precision'], ['ML', 'Machine Learning'], ['MLP', 'Multilayer Perceptron'], ['NPC', 'Non-Player Character'], ['ONNX', 'Open Neural Network Exchange'], ['PPO', 'Proximal Policy Optimisation'], ['RAM', 'Random Access Memory'], ['RDP', 'Ramer–Douglas–Peucker algorithm'], ['RGB', 'Red, Green, Blue (colour image)'], ['RL', 'Reinforcement Learning'], ['URP', 'Universal Render Pipeline'], ['VOC', 'Visual Object Classes (PASCAL VOC annotation format)'], ['XML', 'Extensible Markup Language'], ['YOLO', 'You Only Look Once']], [2000, 7600], 20, 'tab:acr'),

('unnumbered', 'Appendix B: User Manual', 'B'),
('h2', 'B.1 Installation'),
('numbered', [
    'Install Unity Hub and Unity 6000.3.10f1, and open the project folder; the Package Manager resolves MB Road System and ML-Agents.',
    'Create the detection environment: Python 3.11 with CUDA-enabled PyTorch, `ultralytics`, `fastapi` and `uvicorn` (folder `DetectionServer/venv-gpu`).',
    'Create the training environment: Python 3.10 with `mlagents-envs` 1.1 and PyTorch (folder `.venv-mlagents`).',
    'For the LLM planner, put the API keys in `DetectionServer/.env` (`GEMINI_API_KEY`, `GROQ_API_KEY`).',
], 3),
('h2', 'B.2 Running the Simulator'),
('numbered', [
    'Start the service: run `DetectionServer/run_server.bat`. It listens on 127.0.0.1:8000.',
    'Open `Assets/Scenes/TestTown.unity` and press Play.',
    'Choose a drive mode on the diagnostics panel: MANUAL, HEURISTIC, LLM or RL. Press H to show or hide the panel.',
    'Drive manually with W (accelerate), S (brake, then reverse), A and D (steer) and Space (brake). Holding a key overrides any automated driver ({fig:manual}).',
], 4),
('fig', os.path.join(DK, 'r1_image14.png'), 4.2, 'The simulator during a drive, with detections and the status overlay', 'fig:manual'),
('h2', 'B.3 Rebuilding the Town and Running Trials'),
('p', 'Close the Unity Editor first; batch mode cannot open a project that is already open.'),
('code', '''# rebuild the town after changing any Assets/Editor/TestTown*.cs file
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
('h2', 'B.4 Training and Validating the PPO Policy'),
('code', '''# build the headless training player, then train with demonstrations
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
('p', 'Results are written to `results/validation/<run>_<set>_<driver>/`, one CSV row per episode, and the script prints the reached, clean and collisions-per-km summary.'),
]
