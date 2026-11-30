"""Validate the YOLO detector against ground truth exported from the Unity simulation.

The Test Town drive check (Capstone > Run Test Town Drive Check, or
TestTownPlayCheck.RunFromCommandLine) saves the detection camera's frames plus the true
screen box of every vehicle, person and animal to TestTownPreviews/detection_set/.
This script runs the same model and settings as the server (detector.py) on those frames
and reports precision / recall per class, by distance, and at several confidence
thresholds, and writes annotated examples.

Usage (from DetectionServer/, in venv-gpu):
    python evaluate_detection.py
    python evaluate_detection.py --set ../TestTownPreviews/detection_set --examples 12

Ground-truth objects that are mostly hidden (visibility < --min-visibility) or tiny
(box height < --min-height px) are "ignored": missing them is not counted, and detections
on them are not false positives.
"""

import argparse
import json
import os
import shutil
from collections import Counter, defaultdict

from PIL import Image, ImageDraw

import detector

# Detector classes accepted for each ground-truth label. COCO has no auto-rickshaw, so any
# small-vehicle label counts; an ambulance (van) may come out as car or truck.
COMPATIBLE = {
    "car": {"car", "truck", "bus"},
    "bus": {"bus", "truck"},
    "truck": {"truck", "bus", "car"},
    "autorickshaw": {"autorickshaw", "rickshaw", "car", "motorcycle", "motorbike", "truck", "bicycle", "bus"},
    "motorcycle": {"motorcycle", "motorbike", "bicycle"},
    "person": {"person"},
    "cow": {"cow", "horse", "sheep", "dog"},
    "dog": {"dog", "sheep", "cow", "horse"},
}
# Exact class wanted (for the "label correct" column).
EXACT = {"car": {"car"}, "bus": {"bus"}, "truck": {"truck"}, "autorickshaw": {"autorickshaw", "rickshaw"},
         "motorcycle": {"motorcycle", "motorbike"}, "person": {"person"}, "cow": {"cow"}, "dog": {"dog"}}


def iou(a, b):
    ix1, iy1 = max(a[0], b[0]), max(a[1], b[1])
    ix2, iy2 = min(a[2], b[2]), min(a[3], b[3])
    inter = max(0.0, ix2 - ix1) * max(0.0, iy2 - iy1)
    union = (a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - inter
    return inter / union if union > 0 else 0.0


def raw_detections(image):
    """Single-frame YOLO output with the server's settings (no tracker), down to conf 0.05."""
    width, height = image.size
    result = detector.model(
        image, device=detector.DEVICE, imgsz=detector.YOLO_IMGSZ, conf=0.05, iou=detector.YOLO_IOU,
        classes=detector._class_filter, quantize=detector._quantize, agnostic_nms=True, max_det=100, verbose=False,
    )[0]
    out = []
    for box in result.boxes:
        xyxy = [float(v) for v in box.xyxy[0].tolist()]
        if detector._is_ego_hood(xyxy, width, height):
            continue
        out.append({"class": detector._names[int(box.cls[0])], "conf": float(box.conf[0]), "box": xyxy})
    return out


def match_frame(gts, dets, threshold, match_iou):
    """Greedy matching by confidence. Returns per-detection outcome and per-GT matched detection.
    threshold None = the server's own thresholds (YOLO_CONF plus per-class YOLO_CLASS_CONF)."""
    def keep(d):
        if threshold is None:
            return d["conf"] >= detector.CLASS_CONF.get(d["class"], detector.YOLO_CONF)
        return d["conf"] >= threshold
    dets = sorted((d for d in dets if keep(d)), key=lambda d: -d["conf"])
    gt_match = [None] * len(gts)
    outcomes = []
    for det in dets:
        best, best_iou = None, match_iou
        for i, gt in enumerate(gts):
            if gt_match[i] is not None or det["class"] not in COMPATIBLE.get(gt["label"], ()):
                continue
            overlap = iou(det["box"], gt["box"])
            if overlap >= best_iou:
                best, best_iou = i, overlap
        if best is not None:
            gt_match[best] = det
            outcomes.append((det, "ignored" if gts[best]["ignore"] else "tp", gts[best]))
            continue
        # On a hidden/tiny object (any class), or a duplicate of a matched one: not a false positive.
        near = max((iou(det["box"], gt["box"]) for gt in gts), default=0.0)
        outcomes.append((det, "ignored" if near >= 0.3 else "fp", None))
    return outcomes, gt_match


def distance_bin(d):
    return "0-20 m" if d < 20 else "20-40 m" if d < 40 else "40+ m"


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--set", default=os.path.join(here, "..", "TestTownPreviews", "detection_set"))
    parser.add_argument("--min-visibility", type=float, default=0.4)
    parser.add_argument("--min-height", type=float, default=14.0)
    parser.add_argument("--iou", type=float, default=0.5)
    parser.add_argument("--examples", type=int, default=10, help="annotated frames to save")
    args = parser.parse_args()

    labels_path = os.path.join(args.set, "labels.jsonl")
    with open(labels_path, encoding="utf-8") as f:
        frames = [json.loads(line) for line in f if line.strip()]
    print(f"Model: {detector.describe()}")
    print(f"Frames: {len(frames)} from {args.set}")

    data = []
    for frame in frames:
        image = Image.open(os.path.join(args.set, frame["file"])).convert("RGB")
        gts = []
        for b in frame["boxes"]:
            x1, y1, x2, y2 = b["box"]
            b["ignore"] = b["visibility"] < args.min_visibility or (y2 - y1) < args.min_height
            gts.append(b)
        data.append((frame, image, gts, raw_detections(image)))

    lines = [f"Detector validation on {len(frames)} simulated frames", f"Model: {detector.describe()}",
             f"Ground truth: visibility >= {args.min_visibility}, height >= {args.min_height:.0f} px counted; "
             f"match IoU >= {args.iou}", ""]
    total_gt = sum(1 for _, _, gts, _ in data for g in gts if not g["ignore"])
    ignored_gt = sum(1 for _, _, gts, _ in data for g in gts if g["ignore"])
    lines.append(f"Objects in view: {total_gt} counted, {ignored_gt} ignored (hidden or tiny)")

    server_conf = None
    for threshold in (0.25, detector.YOLO_CONF, None, 0.5):
        tp = fp = 0
        exact = 0
        per_label = defaultdict(lambda: [0, 0, 0])      # found, total, exact label
        per_distance = defaultdict(lambda: [0, 0])
        fp_classes = Counter()
        for frame, image, gts, dets in data:
            outcomes, gt_match = match_frame(gts, dets, threshold, args.iou)
            for det, outcome, gt in outcomes:
                if outcome == "tp":
                    tp += 1
                    exact += det["class"] in EXACT[gt["label"]]
                elif outcome == "fp":
                    fp += 1
                    fp_classes[det["class"]] += 1
            for gt, det in zip(gts, gt_match):
                if gt["ignore"]:
                    continue
                stats = per_label[gt["label"]]
                stats[1] += 1
                per_distance[distance_bin(gt["distance"])][1] += 1
                if det is not None:
                    stats[0] += 1
                    stats[2] += det["class"] in EXACT[gt["label"]]
                    per_distance[distance_bin(gt["distance"])][0] += 1
        precision = tp / (tp + fp) if tp + fp else 0.0
        recall = tp / total_gt if total_gt else 0.0
        title = ("server thresholds: " + ", ".join([f"{detector.YOLO_CONF:.2f}"] + [f"{k} {v:.2f}" for k, v in detector.CLASS_CONF.items()])
                 if threshold is None else f"confidence >= {threshold:.2f}")
        lines += ["", f"== {title} ==",
                  f"precision {precision:.1%} ({tp} TP, {fp} FP)   recall {recall:.1%} ({tp}/{total_gt})   "
                  f"exact class {exact / tp if tp else 0:.1%} of matches"]
        for label in sorted(per_label):
            found, total, right = per_label[label]
            lines.append(f"  {label:<13} recall {found / total:6.1%} ({found}/{total})   exact class {right}/{found}")
        for bin_name in ("0-20 m", "20-40 m", "40+ m"):
            found, total = per_distance[bin_name]
            if total:
                lines.append(f"  distance {bin_name:<8} recall {found / total:6.1%} ({found}/{total})")
        if fp_classes:
            lines.append("  false positives by class: " + ", ".join(f"{k} {v}" for k, v in fp_classes.most_common()))

    # Annotated examples at the server's threshold: the frames with the most counted objects.
    out_dir = os.path.join(args.set, "..", "detection_eval")
    shutil.rmtree(out_dir, ignore_errors=True)
    os.makedirs(out_dir)
    ranked = sorted(data, key=lambda item: -sum(not g["ignore"] for g in item[2]))[: args.examples]
    for frame, image, gts, dets in ranked:
        outcomes, gt_match = match_frame(gts, dets, server_conf, args.iou)
        canvas = image.copy()
        draw = ImageDraw.Draw(canvas)
        for gt, det in zip(gts, gt_match):
            colour = (150, 150, 150) if gt["ignore"] else (40, 220, 40) if det is not None else (255, 150, 0)
            draw.rectangle(gt["box"], outline=colour, width=1)
            draw.text((gt["box"][0] + 2, gt["box"][3] - 11), gt["label"], fill=colour)
        for det, outcome, _ in outcomes:
            colour = (255, 40, 40) if outcome == "fp" else (60, 140, 255)
            draw.rectangle(det["box"], outline=colour, width=2)
            draw.text((det["box"][0] + 2, det["box"][1] + 1), f"{det['class']} {det['conf']:.2f}", fill=colour)
        canvas.save(os.path.join(out_dir, frame["file"].replace(".jpg", "_eval.jpg")))
    lines += ["", f"Annotated examples: {os.path.normpath(out_dir)}",
              "  green = ground truth found, orange = missed, grey = ignored, blue = detection, red = false positive"]

    report = "\n".join(lines)
    print(report)
    with open(os.path.join(args.set, "..", "detection_eval.txt"), "w", encoding="utf-8") as f:
        f.write(report + "\n")


if __name__ == "__main__":
    main()
