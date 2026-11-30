from fastapi import FastAPI, File, UploadFile, Form
from fastapi import Body, HTTPException
from ultralytics import YOLO
from PIL import Image
import io
import time
import torch
import csv
import os
import subprocess
import sys
import signal
import cv2
import numpy as np
import asyncio


app = FastAPI()


# LLM driving is opt-in from Unity and uses an API key held only by this server.
# See llm_driver.py for the prompt, schema, and safety guards.
from llm_driver import DRIVE_LLM_PROVIDER, DriveConfigError, request_llm_drive, vision_enabled
from llm_planner import request_plan


# ============================================================
# GPU SETUP
# ============================================================

# ============================================================
# LOAD YOLO MODEL (see detector.py; imported after llm_driver so .env is loaded)
# ============================================================

import detector

DEVICE_NAME = detector.DEVICE_NAME


print("========================================")
print("YOLO Detection Server")
print("========================================")
print("Device:", DEVICE_NAME)
print("CUDA available:", torch.cuda.is_available())
print("Detector:", detector.describe())
print("Drive LLM provider:", DRIVE_LLM_PROVIDER, "| camera frames to the model:", "yes" if vision_enabled() else "no (text-only model)")
print("========================================")


# ============================================================
# RESULTS CSV
# ============================================================

CSV_FILE = "results.csv"
LANE_GROUND_TRUTH_FILE = os.getenv("LANE_GROUND_TRUTH_CSV", "lane_ground_truth.csv")
LANE_EVAL_DIR = os.getenv("LANE_EVAL_DIR", "")
LANE_EVAL_MAX_FRAMES = max(0, int(os.getenv("LANE_EVAL_MAX_FRAMES", "300")))
if LANE_EVAL_DIR:
    os.makedirs(LANE_EVAL_DIR, exist_ok=True)


def initialize_csv():

    # Start a NEW experiment every time the server starts.
    # This prevents old runs from being mixed with the new run.

    with open(
        CSV_FILE,
        "w",
        newline="",
        encoding="utf-8"
    ) as file:

        writer = csv.writer(file)

        writer.writerow([
            "time",
            "frame",
            "inference_ms",
            "object_count",
            "person_count",
            "car_count",
            "bus_count",
            "truck_count",
            "lane_found",
            "lane_valid",
            "on_road",
            "surface_material",
            "nearest_vehicle_distance_m",
            "nearest_vehicle_bearing_degrees",
            "nearest_vehicle_name",
            "lane_offset",
            "lane_heading_error",
            "lane_confidence",
            "fps",
            "collision_count",
            "collision_event"
        ])


initialize_csv()


def detect_lane_lines(image):
    """Estimate lane center and heading from a forward-facing RGB frame."""
    frame = np.asarray(image)
    height, width = frame.shape[:2]

    def no_lane(left=False, right=False):
        return {
            "lane_found": False,
            "lane_offset": 0.0,
            "lane_heading_error": 0.0,
            "lane_confidence": 0.0,
            "left_lane_detected": left,
            "right_lane_detected": right,
        }

    if height < 40 or width < 40:
        return no_lane()

    hsv = cv2.cvtColor(frame, cv2.COLOR_RGB2HSV)
    white = cv2.inRange(hsv, np.array([0, 0, 175]), np.array([180, 90, 255]))
    yellow = cv2.inRange(hsv, np.array([12, 65, 100]), np.array([42, 255, 255]))
    lane_pixels = cv2.bitwise_or(white, yellow)

    roi = np.zeros((height, width), dtype=np.uint8)
    roi_top = int(height * 0.52)
    polygon = np.array([[
        (int(width * 0.04), height - 1),
        (int(width * 0.36), roi_top),
        (int(width * 0.64), roi_top),
        (int(width * 0.96), height - 1),
    ]], dtype=np.int32)
    cv2.fillPoly(roi, polygon, 255)

    lane_pixels = cv2.bitwise_and(lane_pixels, roi)
    edges = cv2.Canny(cv2.GaussianBlur(lane_pixels, (5, 5), 0), 50, 150)
    segments = cv2.HoughLinesP(
        edges,
        rho=1,
        theta=np.pi / 180,
        threshold=18,
        minLineLength=max(18, int(width * 0.035)),
        maxLineGap=max(12, int(width * 0.04)),
    )

    left_points = []
    right_points = []
    left_segments = 0
    right_segments = 0

    if segments is not None:
        # OpenCV versions return HoughLinesP as either (N, 1, 4) or (N, 4).
        # Normalize both forms to one row per (x1, y1, x2, y2) segment.
        for segment in np.asarray(segments).reshape(-1, 4):
            x1, y1, x2, y2 = (int(value) for value in segment)
            dx = x2 - x1
            if abs(dx) < 2:
                continue

            slope = (y2 - y1) / dx
            midpoint_x = (x1 + x2) * 0.5
            if midpoint_x < width * 0.5 and slope < -0.12:
                left_points.extend(((x1, y1), (x2, y2)))
                left_segments += 1
            elif midpoint_x >= width * 0.5 and slope > 0.12:
                right_points.extend(((x1, y1), (x2, y2)))
                right_segments += 1

    def fit_boundary(points):
        if len(points) < 4:
            return None
        points = np.asarray(points, dtype=np.float32)
        slope, intercept = np.polyfit(points[:, 1], points[:, 0], 1)
        return slope, intercept

    left = fit_boundary(left_points)
    right = fit_boundary(right_points)
    if left is None and right is None:
        return no_lane()

    near_y = height * 0.92
    lookahead_y = height * 0.64
    expected_lane_width = width * 0.42

    def x_at(boundary, y):
        return float(boundary[0] * y + boundary[1])

    left_near = x_at(left, near_y) if left else None
    right_near = x_at(right, near_y) if right else None

    if left_near is not None and right_near is not None:
        lane_width = right_near - left_near
        if lane_width < width * 0.12 or lane_width > width * 0.95:
            return no_lane(bool(left_segments), bool(right_segments))
        lane_center_near = (left_near + right_near) * 0.5
        lane_center_lookahead = (x_at(left, lookahead_y) + x_at(right, lookahead_y)) * 0.5
        confidence = min(1.0, 0.45 + 0.08 * min(left_segments + right_segments, 6))
    elif left_near is not None:
        lane_width = expected_lane_width
        lane_center_near = left_near + lane_width * 0.5
        lane_center_lookahead = x_at(left, lookahead_y) + lane_width * 0.5
        confidence = min(0.55, 0.25 + 0.06 * left_segments)
    else:
        lane_width = expected_lane_width
        lane_center_near = right_near - lane_width * 0.5
        lane_center_lookahead = x_at(right, lookahead_y) - lane_width * 0.5
        confidence = min(0.55, 0.25 + 0.06 * right_segments)

    offset = (width * 0.5 - lane_center_near) / max(lane_width * 0.5, 1.0)
    heading_error = (lane_center_near - lane_center_lookahead) / max(width * 0.16, 1.0)

    return {
        "lane_found": True,
        "lane_offset": round(float(np.clip(offset, -1.0, 1.0)), 4),
        "lane_heading_error": round(float(np.clip(heading_error, -1.0, 1.0)), 4),
        "lane_confidence": round(float(confidence), 4),
        "left_lane_detected": bool(left_segments),
        "right_lane_detected": bool(right_segments),
    }


def calculate_lane_metrics():
    """Compare lane_found in results.csv with reviewed frame labels."""
    if not os.path.exists(LANE_GROUND_TRUTH_FILE):
        return {"available": False, "evaluated_frames": 0, "offset_samples": 0}

    with open(CSV_FILE, newline="", encoding="utf-8-sig") as prediction_file:
        predictions = {
            int(row["frame"]): row
            for row in csv.DictReader(prediction_file)
            if row.get("frame", "").strip()
        }

    tp = fp = tn = fn = unmatched = 0
    offset_errors = []
    with open(LANE_GROUND_TRUTH_FILE, newline="", encoding="utf-8-sig") as label_file:
        for label in csv.DictReader(label_file):
            frame = int(label["frame"])
            prediction = predictions.get(frame)
            if prediction is None:
                unmatched += 1
                continue

            truth = label["lane_present"].strip().lower() in {"1", "true", "yes"}
            found = prediction.get("lane_found", "0").strip().lower() in {"1", "true", "yes"}
            if truth and found:
                tp += 1
            elif found:
                fp += 1
            elif truth:
                fn += 1
            else:
                tn += 1

            expected_offset = label.get("lane_offset", "").strip()
            if truth and found and expected_offset:
                offset_errors.append(abs(float(prediction["lane_offset"]) - float(expected_offset)))

    total = tp + fp + tn + fn
    precision = tp / (tp + fp) if tp + fp else 0.0
    recall = tp / (tp + fn) if tp + fn else 0.0
    return {
        "available": total > 0,
        "evaluated_frames": total,
        "unmatched_frames": unmatched,
        "true_positive": tp,
        "false_positive": fp,
        "true_negative": tn,
        "false_negative": fn,
        "precision": precision,
        "recall": recall,
        "f1": 2 * precision * recall / (precision + recall) if precision + recall else 0.0,
        "accuracy": (tp + tn) / total if total else 0.0,
        "offset_mae": sum(offset_errors) / len(offset_errors) if offset_errors else 0.0,
        "offset_samples": len(offset_errors),
    }


# ============================================================
# FRAME COUNTER
# ============================================================

frame_counter = 0

simulation_start_time = time.time()

# Used to detect when a NEW collision occurs.
previous_collision_count = 0

# Latest camera frame and its detections, attached to /drive requests for vision models.
latest_frame = {"image": None, "detections": [], "time": 0.0}
VISION_FRAME_MAX_AGE_SECONDS = 1.5


def annotated_frame_jpeg():
    """The latest frame with YOLO boxes drawn on it, as JPEG bytes (None if stale)."""
    image = latest_frame["image"]
    if image is None or time.time() - latest_frame["time"] > VISION_FRAME_MAX_AGE_SECONDS:
        return None
    frame = cv2.cvtColor(np.asarray(image), cv2.COLOR_RGB2BGR)
    for detection in latest_frame["detections"]:
        x1, y1, x2, y2 = (int(detection[k]) for k in ("x1", "y1", "x2", "y2"))
        cv2.rectangle(frame, (x1, y1), (x2, y2), (0, 220, 255), 2)
        label = f"{detection['class']} {detection['confidence']:.2f}"
        cv2.putText(frame, label, (x1, max(12, y1 - 4)), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (0, 220, 255), 1, cv2.LINE_AA)
    ok, encoded = cv2.imencode(".jpg", frame, [cv2.IMWRITE_JPEG_QUALITY, 80])
    return encoded.tobytes() if ok else None


# ============================================================
# LLM DRIVING ENDPOINT
# ============================================================

@app.post("/drive")
async def drive(state: dict = Body(...)):
    try:
        frame = annotated_frame_jpeg() if vision_enabled() else None
        return await asyncio.to_thread(request_llm_drive, state, frame)
    except DriveConfigError as error:
        print(f"/drive setup error: {error}")
        raise HTTPException(status_code=503, detail=str(error)) from error
    except Exception as error:
        print(f"/drive failed: {error}")
        raise HTTPException(status_code=502, detail=str(error)) from error


@app.post("/plan")
async def plan(scene: dict = Body(...)):
    """Tactical planner decision (llm_planner.py) for LLMPlannerClient.cs."""
    try:
        frame = annotated_frame_jpeg() if os.getenv("PLAN_VISION", "off").lower() in ("on", "1", "true") else None
        return await asyncio.to_thread(request_plan, scene, frame)
    except DriveConfigError as error:
        print(f"/plan setup error: {error}")
        raise HTTPException(status_code=503, detail=str(error)) from error
    except Exception as error:
        print(f"/plan failed: {error}")
        raise HTTPException(status_code=502, detail=str(error)) from error


# ============================================================
# DETECTION ENDPOINT
# ============================================================

@app.post("/detect")
async def detect(
    file: UploadFile = File(...),

    # Data coming from Unity
    fps: float = Form(0.0),

    collision_count: int = Form(0),
    on_road: int = Form(0),
    surface_material: str = Form("Unknown"),
    nearest_vehicle_distance_m: float = Form(-1.0),
    nearest_vehicle_bearing_degrees: float = Form(0.0),
    nearest_vehicle_name: str = Form("")
):

    global frame_counter
    global previous_collision_count

    frame_counter += 1

    start_time = time.time()


    # --------------------------------------------------------
    # READ IMAGE
    # --------------------------------------------------------

    image_bytes = await file.read()

    image = Image.open(
        io.BytesIO(image_bytes)
    ).convert("RGB")

    # Optional, bounded frame archive so reviewers can label the exact
    # images represented by results.csv. Disabled unless a directory is set.
    if LANE_EVAL_DIR and frame_counter <= LANE_EVAL_MAX_FRAMES:
        image.save(os.path.join(LANE_EVAL_DIR, f"frame_{frame_counter:06d}.jpg"), quality=95)

    lane = detect_lane_lines(image)
    normalized_surface = surface_material.strip().lower().replace(" (instance)", "")
    road_material_name = normalized_surface in {"rs_road_mat", "road", "asphalt"} or normalized_surface.startswith("road_")
    road_surface_confirmed = bool(on_road) and road_material_name
    lane_valid = lane["lane_found"] and road_surface_confirmed


    # --------------------------------------------------------
    # YOLO INFERENCE
    # --------------------------------------------------------

    # Run on a worker thread so a detection never blocks /drive requests.
    detections, image_width, image_height = await asyncio.to_thread(detector.detect, image)
    latest_frame.update(image=image, detections=detections, time=time.time())


    # --------------------------------------------------------
    # COUNT OBJECTS
    # --------------------------------------------------------

    class_counts = {}
    for detection in detections:
        name = detection["class"].lower()
        class_counts[name] = class_counts.get(name, 0) + 1

    person_count = class_counts.get("person", 0)
    car_count = class_counts.get("car", 0)
    bus_count = class_counts.get("bus", 0)
    truck_count = class_counts.get("truck", 0)


    # --------------------------------------------------------
    # INFERENCE TIME
    # --------------------------------------------------------

    inference_time = time.time() - start_time

    inference_ms = inference_time * 1000

    simulation_time = (
        time.time() - simulation_start_time
    )

    object_count = len(detections)


    # --------------------------------------------------------
    # DETECT NEW COLLISION EVENT
    # --------------------------------------------------------

    if collision_count > previous_collision_count:

        collision_event = 1

    else:

        collision_event = 0


    previous_collision_count = collision_count


    # --------------------------------------------------------
    # SAVE RESULT TO CSV
    # --------------------------------------------------------

    with open(
        CSV_FILE,
        "a",
        newline="",
        encoding="utf-8"
    ) as file:

        writer = csv.writer(file)

        writer.writerow([

            round(simulation_time, 3),

            frame_counter,

            round(inference_ms, 2),

            object_count,

            person_count,

            car_count,

            bus_count,

            truck_count,

            int(lane["lane_found"]),

            int(lane_valid),

            int(bool(on_road)),

            surface_material,

            nearest_vehicle_distance_m,

            nearest_vehicle_bearing_degrees,

            nearest_vehicle_name,

            lane["lane_offset"],

            lane["lane_heading_error"],

            lane["lane_confidence"],

            round(fps, 2),

            collision_count,

            collision_event

        ])


    # --------------------------------------------------------
    # TERMINAL OUTPUT
    # --------------------------------------------------------

    print(
        f"Frame {frame_counter} | "
        f"Objects: {object_count} | "
        f"Lane: {'valid' if lane_valid else ('seen off-road' if lane['lane_found'] else 'not found')} "
        f"({lane['lane_offset']:+.2f}, conf {lane['lane_confidence']:.2f}) | "
        f"Surface: {surface_material} ({'on road' if road_surface_confirmed else 'not road'}) | "
        f"Nearest vehicle: {nearest_vehicle_distance_m:.1f} m | "
        f"Inference: {inference_ms:.2f} ms | "
        f"Unity FPS: {fps:.1f} | "
        f"Collisions: {collision_count}"
    )

    if collision_event == 1:

        print(
            ">>> COLLISION EVENT DETECTED <<<"
        )


    # --------------------------------------------------------
    # RETURN JSON TO UNITY
    # --------------------------------------------------------

    return {

        "detections": detections,
        "image_width": image_width,
        "image_height": image_height,

        "frame": frame_counter,
        "lane_found": lane["lane_found"],
        "lane_valid": lane_valid,
        "on_road": bool(on_road),
        "surface_material": surface_material,
        "nearest_vehicle_distance_m": nearest_vehicle_distance_m,
        "nearest_vehicle_bearing_degrees": nearest_vehicle_bearing_degrees,
        "nearest_vehicle_name": nearest_vehicle_name,
        "lane_offset": lane["lane_offset"],
        "lane_heading_error": lane["lane_heading_error"],
        "lane_confidence": lane["lane_confidence"],
        "left_lane_detected": lane["left_lane_detected"],
        "right_lane_detected": lane["right_lane_detected"],

        "inference_time_ms": round(
            inference_ms,
            2
        )
    }


# ============================================================
# HOME
# ============================================================

@app.get("/metrics")
def metrics():
    return calculate_lane_metrics()

@app.get("/")
def home():

    return {

        "status": "running",

        "message": "YOLO Detection Server",

        "device": DEVICE_NAME,

        "frames_processed": frame_counter
    }


# ============================================================
# GENERATE RESULTS
# ============================================================

def generate_results():

    print()
    print("========================================")
    print("GENERATING RESULTS")
    print("========================================")

    try:

        script_path = os.path.join(
            os.path.dirname(
                os.path.abspath(__file__)
            ),
            "generate_results.py"
        )


        if not os.path.exists(script_path):

            print(
                "ERROR: generate_results.py "
                "was not found."
            )

            return


        subprocess.run(
            [
                sys.executable,
                script_path
            ],
            check=True
        )


        print()
        print("========================================")
        print("RESULT GRAPHS GENERATED")
        print("========================================")

        print(
            "Graphs saved in: results_graphs/"
        )

        print("========================================")


    except Exception as e:

        print()
        print(
            "ERROR while generating results:"
        )

        print(e)


# ============================================================
# CTRL+C HANDLER
# ============================================================

def shutdown_handler(
    signum,
    frame
):

    print()
    print("========================================")
    print("STOPPING YOLO SERVER")
    print("========================================")

    print(
        f"Total frames processed: "
        f"{frame_counter}"
    )

    print(
        f"Results saved to: {CSV_FILE}"
    )


    # Generate graphs

    generate_results()


    print()
    print("Server shutdown complete.")

    sys.exit(0)


# ============================================================
# REGISTER CTRL+C HANDLER
# ============================================================

signal.signal(
    signal.SIGINT,
    shutdown_handler
)
