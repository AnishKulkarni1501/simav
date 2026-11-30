"""Evaluate lane-presence and lane-offset predictions against reviewed frames.

Ground-truth CSV columns: frame,lane_present,lane_offset
Prediction CSV: the results.csv produced by server.py.
"""

import argparse
import csv
import math


def read_csv(path):
    with open(path, newline="", encoding="utf-8-sig") as handle:
        return list(csv.DictReader(handle))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("predictions", help="DetectionServer results.csv")
    parser.add_argument("ground_truth", help="Reviewed lane_ground_truth.csv")
    args = parser.parse_args()

    predictions = {
        int(row["frame"]): row
        for row in read_csv(args.predictions)
        if row.get("frame", "").strip()
    }
    labels = read_csv(args.ground_truth)

    tp = fp = tn = fn = 0
    offset_errors = []
    unmatched = 0

    for label in labels:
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
            offset_errors.append(
                abs(float(prediction["lane_offset"]) - float(expected_offset))
            )

    total = tp + fp + tn + fn
    precision = tp / (tp + fp) if tp + fp else 0.0
    recall = tp / (tp + fn) if tp + fn else 0.0
    f1 = 2 * precision * recall / (precision + recall) if precision + recall else 0.0
    accuracy = (tp + tn) / total if total else 0.0
    offset_mae = sum(offset_errors) / len(offset_errors) if offset_errors else math.nan

    print(f"Reviewed matched frames: {total}")
    print(f"Unmatched ground-truth frames: {unmatched}")
    print(f"TP={tp}  FP={fp}  TN={tn}  FN={fn}")
    print(f"Precision: {precision:.3f}")
    print(f"Recall:    {recall:.3f}")
    print(f"F1:        {f1:.3f}")
    print(f"Accuracy:  {accuracy:.3f}")
    if offset_errors:
        print(f"Lane offset MAE: {offset_mae:.4f} (normalized image units)")
    else:
        print("Lane offset MAE: unavailable (no matched positive labels with offsets)")


if __name__ == "__main__":
    main()
