"""YOLO object detection with filtering and temporal confirmation for the Unity car.

Improvements over a single raw YOLO call:
  * 640 px inference in FP16 on CUDA (320 px missed or mislabelled distant objects).
  * Only road-relevant classes are reported (no "airplane" on an empty road).
  * The car's own bonnet at the bottom of the cabin-camera frame is ignored.
  * A small IoU tracker gives each object an id, smooths its box, and only reports it
    once it has been seen in DETECTION_CONFIRM_FRAMES frames (or with high confidence),
    which removes single-frame flicker.

Every setting can be overridden with an environment variable (or DetectionServer/.env).
"""

import os
import threading

import numpy as np
import torch
from ultralytics import YOLO

YOLO_MODEL = os.getenv("YOLO_MODEL", "models/yolov8l.pt")
YOLO_IMGSZ = int(os.getenv("YOLO_IMGSZ", "640"))
YOLO_CONF = float(os.getenv("YOLO_CONF", "0.35"))
# Lower thresholds for small, vulnerable road users (validated on simulated frames: distant
# pedestrians typically score 0.2-0.35). Format: "person=0.2,motorcycle=0.25".
CLASS_CONF = {
    name.strip(): float(value)
    for name, _, value in (item.partition("=") for item in os.getenv(
        "YOLO_CLASS_CONF", "person=0.2,motorcycle=0.25,bicycle=0.25").split(",") if item.strip())
}
YOLO_IOU = float(os.getenv("YOLO_IOU", "0.5"))
# Bottom fraction of the frame where the ego car's bonnet appears in the cabin camera.
EGO_HOOD_FRACTION = float(os.getenv("EGO_HOOD_FRACTION", "0.22"))
CONFIRM_FRAMES = max(1, int(os.getenv("DETECTION_CONFIRM_FRAMES", "2")))
INSTANT_CONFIDENCE = float(os.getenv("DETECTION_INSTANT_CONF", "0.6"))
TRACK_MAX_MISSES = 2
TRACK_MATCH_IOU = 0.2

# COCO classes that matter on a road; custom models with few classes are used as-is.
ROAD_CLASSES = {
    "person", "bicycle", "car", "motorcycle", "motorbike", "bus", "truck", "train",
    "traffic light", "stop sign", "cow", "dog", "horse", "sheep",
    "ambulance", "autorickshaw", "rickshaw",
}

DEVICE = 0 if torch.cuda.is_available() else "cpu"
DEVICE_NAME = torch.cuda.get_device_name(0) if torch.cuda.is_available() else "CPU"

model = YOLO(YOLO_MODEL)
model.to(DEVICE)
_names = {int(k): str(v) for k, v in model.names.items()}
_keep_all_classes = len(_names) <= 10
_class_filter = None if _keep_all_classes else sorted(
    class_id for class_id, name in _names.items() if name.lower() in ROAD_CLASSES
)
_quantize = 16 if DEVICE != "cpu" else None

_lock = threading.Lock()
_tracks = []
_next_track_id = 1

# Warm up so the first real frame is not slowed by CUDA kernel compilation.
model(np.zeros((360, 640, 3), dtype=np.uint8), imgsz=YOLO_IMGSZ, quantize=_quantize, verbose=False)


def describe():
    return (
        f"{os.path.basename(YOLO_MODEL)} on {DEVICE_NAME}, imgsz {YOLO_IMGSZ}, conf {YOLO_CONF} "
        f"({', '.join(f'{k} {v}' for k, v in CLASS_CONF.items())}), "
        f"{'all' if _keep_all_classes else len(_class_filter)} classes, confirm {CONFIRM_FRAMES} frames"
    )


def _iou(a, b):
    ix1, iy1 = max(a[0], b[0]), max(a[1], b[1])
    ix2, iy2 = min(a[2], b[2]), min(a[3], b[3])
    inter = max(0.0, ix2 - ix1) * max(0.0, iy2 - iy1)
    union = (a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - inter
    return inter / union if union > 0 else 0.0


def _is_ego_hood(box, width, height):
    x1, y1, x2, y2 = box
    touches_bottom = y2 >= height * 0.97
    wide = (x2 - x1) >= width * 0.45
    starts_low = y1 >= height * (1.0 - EGO_HOOD_FRACTION)
    return touches_bottom and wide and starts_low


def detect(image):
    """Run detection on a PIL RGB image. Returns (detections, width, height)."""
    width, height = image.size
    result = model(
        image,
        device=DEVICE,
        imgsz=YOLO_IMGSZ,
        conf=min([YOLO_CONF, *CLASS_CONF.values()]),
        iou=YOLO_IOU,
        classes=_class_filter,
        quantize=_quantize,
        # One label per object: without this a bus is reported as both "bus" and "truck".
        agnostic_nms=True,
        max_det=50,
        verbose=False,
    )[0]

    raw = []
    for box in result.boxes:
        xyxy = [float(v) for v in box.xyxy[0].tolist()]
        if _is_ego_hood(xyxy, width, height):
            continue
        name, confidence = _names[int(box.cls[0])], float(box.conf[0])
        if confidence < CLASS_CONF.get(name, YOLO_CONF):
            continue
        raw.append((name, confidence, xyxy))

    with _lock:
        return _update_tracks(raw), width, height


def _update_tracks(raw):
    global _next_track_id
    matched = set()
    reported = []

    for class_name, confidence, box in sorted(raw, key=lambda item: -item[1]):
        best, best_iou = None, TRACK_MATCH_IOU
        for track in _tracks:
            if track["id"] in matched or track["class"] != class_name:
                continue
            overlap = _iou(track["box"], box)
            if overlap >= best_iou:
                best, best_iou = track, overlap
        if best is None:
            best = {"id": _next_track_id, "class": class_name, "box": box, "hits": 0, "misses": 0}
            _next_track_id += 1
            _tracks.append(best)
        else:
            # Light smoothing keeps boxes steady without lagging far behind.
            best["box"] = [0.4 * old + 0.6 * new for old, new in zip(best["box"], box)]
        best["hits"] += 1
        best["misses"] = 0
        best["confidence"] = confidence
        matched.add(best["id"])

        if best["hits"] >= CONFIRM_FRAMES or confidence >= INSTANT_CONFIDENCE:
            x1, y1, x2, y2 = best["box"]
            reported.append({
                "class": class_name,
                "confidence": round(confidence, 4),
                "x1": round(x1, 1), "y1": round(y1, 1), "x2": round(x2, 1), "y2": round(y2, 1),
                "track_id": best["id"],
                "hits": best["hits"],
            })

    for track in _tracks:
        if track["id"] not in matched:
            track["misses"] += 1
    _tracks[:] = [track for track in _tracks if track["misses"] <= TRACK_MAX_MISSES]
    return reported
