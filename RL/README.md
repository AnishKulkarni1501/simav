# PPO training for the Test Town ego car

`ppo_train.py` is a from-scratch PPO (clipped surrogate objective, GAE, clipped value loss,
entropy bonus, running observation normalisation) that drives Unity through the ML-Agents
low-level API, with several Unity players simulating in parallel. `export_onnx.py` turns a
checkpoint into an ONNX policy Unity can run.

Agent (Assets/Scripts/CarRLAgent.cs): 43 observations (motion, route, road, perceived
situation: leader gap/closing speed/kind, junction stop, speed limit; 7 obstacle rays; road
edges; gaps in the neighbouring lanes; leader placement; the current sideways-offset command),
2 actions. Tactical mode (`CarsController.rlTactical`, the default): sideways offset from the lane
(about one lane either way) and a speed command (0..1 = 0..cruise, below -0.6 = creep backwards);
pure pursuit and a speed controller execute them. Direct mode: steering and acceleration.
Training episodes start at random clear points along the A-to-B route; rewards: progress, lane
keeping (relaxed while getting round a parked vehicle), kerb/centre-line penalties, staying under
a safe speed, smoothness, +1.5 for getting past a parked or broken-down vehicle, -3 for a
collision or waiting 12 s behind something parked, -2 for leaving the road, +5 for reaching B.

1. Build the training player (Unity closed): Unity menu Capstone > Build RL Training Player, or
   `Unity.exe -batchmode -quit -projectPath . -executeMethod RLTrainingBuild.BuildFromCommandLine`
2. Optional demonstrations for a behaviour-cloning warm start (the autopilot's actions in the
   current action space): `-executeMethod RLDemoRecorder.RecordFromCommandLine` writes Demos/.
   Re-record whenever the observations or actions change.
3. Train: `.venv-mlagents\Scripts\python RL\ppo_train.py --run-id ppo_tac --bc-demos Demos`
   (`--num-envs 4` players by default; `--env editor` to train inside the Editor instead: run it,
   then press Play; `--resume` to continue)
4. Watch: `.venv-mlagents\Scripts\tensorboard --logdir results` or results/<run-id>/metrics.csv
5. Use: copy results/<run-id>/CarDriving.onnx to Assets/ML-Agents/Models/CarDriving.onnx and
   rebuild Test Town (or assign it to the ego's Behavior Parameters > Model), then press the RL button.
   A model with a different observation count crashes Unity: move old ones out of Assets first.
6. Evaluate: `-executeMethod TestTownPlayCheck.RunRLFromCommandLine` (or
   `RunRLNoShieldFromCommandLine`); the log shows what the policy saw and did each line.
