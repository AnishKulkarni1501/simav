# Car reinforcement learning

The `FINAL_MODEL` car includes a Unity ML-Agents PPO agent. The `Map` scene uses this prefab variant. Its behavior name is `CarDriving`, with 64 vector observations and three continuous actions: steering, throttle, and braking. Observations are relative to the planned road route (lane error, heading versus the road, bearings to points 6/12/24 m ahead, the next turn, distance left), plus motion, five obstacle rays, nearest-vehicle data, up to three recent object detections, OpenCV lane estimates, and the geometric on-road distance.

The capture camera in `Map` uses the car's forward-facing cabin camera. Train a new policy after changing observations: checkpoints from the old 54-input agent (`results/car_ppo*`) do not match the current 64-input agent.

Lane centering reward is enabled only when the lane detector finds markings and the car's wheel contacts confirm that at least three wheels are on the drivable road. In the `Map` scene, the road mesh material slots are named `road` and `Concrete`; the classifier maps those plus the package's `RS_Road_mat` and `RS_Sidewalk_mat` variants. Each WheelCollider contact is raycast against the hit MeshCollider to resolve the hit triangle's submesh material. Concrete/sidewalk, mixed, and unknown contacts do not qualify as road.

The diagnostics panel has four mode buttons: **MANUAL**, **HEURISTIC**, **LLM** and **RL**. Exactly one mode drives the car; holding W/A/S/D/Space overrides it. HEURISTIC, LLM and RL plan a route along the MB Road System network through the `CarRLAgent.waypoints` (the last one is the destination) and keep to a lane on the side set by `CarsController.keepLeft`. The heuristic follows that route with pure-pursuit steering, slows before corners, keeps a gap to the vehicle ahead, and stops at the destination. The RL agent only drives in RL mode and only resets the car while a trainer is connected.

W accelerates, S brakes while moving forward and reverses after stopping, A/D steer, and Space applies the brake. Keyboard input temporarily overrides the agent or autopilot while a key is held.

## LLM driving

The diagnostics panel also has an **LLM DRIVER** toggle. Unity sends a compact state snapshot to the local FastAPI `/drive` endpoint; the server requests structured WASD/Space commands from the OpenAI Responses API. The model/API key stay server-side. Set the key in the same Command Prompt used to start FastAPI, then restart the server:

```cmd
set "OPENAI_API_KEY=your-api-key"
set "OPENAI_DRIVE_MODEL=gpt-6-astra"
uvicorn server:app
```

The LLM mode requests a new command about every 1.25 seconds. Unity applies a 4-second command timeout, an 18 km/h speed cap, and local obstacle/vehicle braking. If the API call fails or becomes stale, the car brakes. API access and usage are required; the LLM toggle reports missing-key or request errors in the diagnostics panel and Unity Console.

## Lane metrics

`DetectionServer/results.csv` records the raw vision result (`lane_found`), the road-gated result (`lane_valid`), wheel surface material, nearest-vehicle center range and bearing, offset, heading, and confidence. These runtime values are not precision or accuracy: those scores need ground-truth labels. To keep a bounded set of review images, set `LANE_EVAL_DIR=lane_eval_frames` before starting the server; it saves at most 300 frames by default (change with `LANE_EVAL_MAX_FRAMES`). The image names include the CSV frame number. Create a `lane_ground_truth.csv` with one row per reviewed frame and columns `frame,lane_present,lane_offset`. Set `lane_present` to `1` only when lane markings are actually visible and usable; leave `lane_offset` blank when no lane is present. The Unity diagnostics panel reads `/metrics` and displays lane precision, recall, F1, accuracy, and offset MAE after labels are available. You can also run from `DetectionServer`: `python evaluate_lanes.py results.csv lane_ground_truth.csv`. Object-detection precision/accuracy likewise needs labeled bounding boxes and an object-detection evaluator; YOLO confidence is not accuracy.

## Train

1. Open the project in Unity 6000.3.10f1 and allow Package Manager to resolve `com.unity.ml-agents` 4.0.0.
2. Install the matching trainer in a Python 3.10 environment: `python -m pip install mlagents==1.1.0`.
3. From the project root, start training: `mlagents-learn Training/car_ppo.yaml --run-id=car_ppo --time-scale=20`.
4. Start the FastAPI detection service from `DetectionServer` so Unity can supply fresh detections to the agent, then press Play while the trainer is waiting for the environment.
5. Training outputs are written under `results/car_ppo`. Copy the exported `CarDriving.onnx` into `Assets/Models` and assign it to the agent's Behavior Parameters model field for inference.

The detector does not use that policy model: object detection runs in the FastAPI service and Unity passes its latest detections into the agent's observations. The exported `CarDriving.onnx` is only the trained driving policy for running the agent without a connected trainer.

The task rewards progress along the road route and staying in the lane, penalises leaving the road, close following and collisions (which end the episode), and gives a completion reward at the destination. To teach a different route, assign ordered waypoint Transforms to the car's `Waypoints` field.

With no trainer and no model assigned, RL mode only has the keyboard heuristic (the panel says NO TRAINED MODEL). Outside training an RL safety shield applies the same obstacle braking and a speed cap as the LLM mode.
