import pandas as pd
import matplotlib.pyplot as plt
import os


# ============================================================
# FILES
# ============================================================

CSV_FILE = "results.csv"
OUTPUT_DIR = "results_graphs"

os.makedirs(OUTPUT_DIR, exist_ok=True)


# ============================================================
# HELPER FUNCTION
# ============================================================

def save_and_display(filename):
    """
    Save the current matplotlib figure and keep it open
    so it is displayed on screen.
    """

    path = os.path.join(
        OUTPUT_DIR,
        filename
    )

    plt.savefig(
        path,
        dpi=150
    )

    # Display without immediately closing
    plt.show(block=False)
    plt.pause(0.2)

    print(
        f"Generated and displayed: {filename}"
    )


# ============================================================
# LOAD DATA
# ============================================================

if not os.path.exists(CSV_FILE):

    print(
        "ERROR: results.csv not found."
    )

    exit()


df = pd.read_csv(CSV_FILE)


print()
print("========================================")
print("LOADING RESULTS")
print("========================================")

print()
print("Available data:")

print(
    ", ".join(df.columns)
)

print()

print(
    "Total records:",
    len(df)
)


if "time" in df.columns:

    print(
        "Simulation duration:",
        round(
            df["time"].max(),
            2
        ),
        "seconds"
    )


# ============================================================
# 1. YOLO INFERENCE TIME
# ============================================================

if (
    "inference_ms" in df.columns
    and "time" in df.columns
):

    # Ignore first 5 seconds for steady-state performance
    steady_state = df[
        df["time"] >= 5
    ].copy()


    if len(steady_state) > 0:

        average_inference = (
            steady_state["inference_ms"].mean()
        )


        plt.figure(
            figsize=(12, 6)
        )


        plt.plot(
            steady_state["time"],
            steady_state["inference_ms"],
            label="Inference Time"
        )


        plt.axhline(
            average_inference,
            linestyle="--",
            label=(
                f"Average: "
                f"{average_inference:.2f} ms"
            )
        )


        plt.xlabel(
            "Time (seconds)"
        )

        plt.ylabel(
            "Inference Time (ms)"
        )

        plt.title(
            "YOLO Steady-State Inference Performance"
        )

        plt.legend()

        plt.grid(
            True,
            alpha=0.3
        )

        plt.tight_layout()


        save_and_display(
            "01_inference_time.png"
        )


# ============================================================
# 2. OBJECTS DETECTED
# ============================================================

if (
    "object_count" in df.columns
    and "time" in df.columns
):

    plt.figure(
        figsize=(12, 6)
    )


    plt.step(
        df["time"],
        df["object_count"],
        where="post"
    )


    plt.xlabel(
        "Time (seconds)"
    )

    plt.ylabel(
        "Objects Detected"
    )

    plt.title(
        "Detected Objects Over Time"
    )


    plt.grid(
        True,
        alpha=0.3
    )


    plt.tight_layout()


    save_and_display(
        "02_objects_detected.png"
    )


# ============================================================
# 3. OBJECT CLASS COUNTS
# ============================================================

class_columns = [

    "person_count",

    "car_count",

    "bus_count",

    "truck_count"

]


available_classes = [

    column

    for column in class_columns

    if column in df.columns

]


if len(available_classes) > 0:

    totals = (
        df[available_classes]
        .sum()
    )


    plt.figure(
        figsize=(10, 6)
    )


    plt.bar(
        totals.index,
        totals.values
    )


    labels = [

        column
        .replace(
            "_count",
            ""
        )
        .title()

        for column in totals.index

    ]


    plt.xticks(
        range(len(totals)),
        labels
    )


    plt.xlabel(
        "Object Class"
    )

    plt.ylabel(
        "Detection Count"
    )

    plt.title(
        "Total Object Class Detections"
    )


    plt.grid(
        axis="y",
        alpha=0.3
    )


    plt.tight_layout()


    save_and_display(
        "03_object_classes.png"
    )


# ============================================================
# 4. OBJECT CLASSES OVER TIME
# ============================================================

if (
    len(available_classes) > 0
    and "time" in df.columns
):

    plt.figure(
        figsize=(12, 6)
    )


    for column in available_classes:

        label = (
            column
            .replace(
                "_count",
                ""
            )
            .title()
        )


        plt.plot(
            df["time"],
            df[column],
            label=label
        )


    plt.xlabel(
        "Time (seconds)"
    )

    plt.ylabel(
        "Objects"
    )

    plt.title(
        "Detected Object Classes Over Time"
    )


    plt.legend()

    plt.grid(
        True,
        alpha=0.3
    )


    plt.tight_layout()


    save_and_display(
        "04_object_classes_over_time.png"
    )


# ============================================================
# 5. UNITY FPS OVER TIME
# ============================================================

if (
    "fps" in df.columns
    and "time" in df.columns
):

    # Remove the initial zero values because
    # CarsController only calculates FPS after
    # approximately one second.

    fps_df = df[
        df["fps"] > 0
    ].copy()


    if len(fps_df) > 0:

        average_fps = (
            fps_df["fps"].mean()
        )

        minimum_fps = (
            fps_df["fps"].min()
        )

        maximum_fps = (
            fps_df["fps"].max()
        )


        plt.figure(
            figsize=(12, 6)
        )


        plt.plot(
            fps_df["time"],
            fps_df["fps"],
            label="Unity FPS"
        )


        plt.axhline(
            average_fps,
            linestyle="--",
            label=(
                f"Average: "
                f"{average_fps:.2f} FPS"
            )
        )


        plt.xlabel(
            "Time (seconds)"
        )

        plt.ylabel(
            "FPS"
        )

        plt.title(
            "Unity Simulation FPS Over Time"
        )


        plt.legend()

        plt.grid(
            True,
            alpha=0.3
        )


        plt.tight_layout()


        save_and_display(
            "05_simulation_fps.png"
        )


        print()
        print("UNITY FPS SUMMARY")
        print("------------------")

        print(
            f"Average FPS: "
            f"{average_fps:.2f}"
        )

        print(
            f"Minimum FPS: "
            f"{minimum_fps:.2f}"
        )

        print(
            f"Maximum FPS: "
            f"{maximum_fps:.2f}"
        )


    else:

        print(
            "WARNING: FPS column exists "
            "but contains no values greater than 0."
        )


else:

    print(
        "WARNING: 'fps' column not found."
    )


# ============================================================
# 6. COLLISION EVENTS OVER TIME
# ============================================================

if (
    "collision_event" in df.columns
    and "time" in df.columns
):

    plt.figure(
        figsize=(12, 5)
    )


    plt.step(
        df["time"],
        df["collision_event"],
        where="post"
    )


    plt.xlabel(
        "Time (seconds)"
    )

    plt.ylabel(
        "Collision Event"
    )


    plt.title(
        "Collision Events Over Time"
    )


    plt.yticks(
        [0, 1],
        [
            "No Collision",
            "Collision"
        ]
    )


    plt.ylim(
        -0.1,
        1.2
    )


    plt.grid(
        True,
        alpha=0.3
    )


    plt.tight_layout()


    save_and_display(
        "06_collision_events.png"
    )


    collision_events = int(
        df["collision_event"].sum()
    )


    print()
    print("COLLISION SUMMARY")
    print("------------------")

    print(
        f"Collision events: "
        f"{collision_events}"
    )


else:

    print(
        "WARNING: "
        "'collision_event' column not found."
    )


# ============================================================
# 7. CUMULATIVE COLLISIONS
# ============================================================

if (
    "collision_count" in df.columns
    and "time" in df.columns
):

    plt.figure(
        figsize=(12, 6)
    )


    plt.step(
        df["time"],
        df["collision_count"],
        where="post"
    )


    total_collisions = int(
        df["collision_count"].max()
    )


    plt.xlabel(
        "Time (seconds)"
    )

    plt.ylabel(
        "Cumulative Collisions"
    )


    plt.title(
        "Cumulative Collisions Over Time"
    )


    plt.grid(
        True,
        alpha=0.3
    )


    plt.tight_layout()


    save_and_display(
        "07_cumulative_collisions.png"
    )


    print(
        f"Total collisions: "
        f"{total_collisions}"
    )


else:

    print(
        "WARNING: "
        "'collision_count' column not found."
    )


# ============================================================
# FUTURE METRICS
# ============================================================

print()
print("========================================")
print("FUTURE METRICS")
print("========================================")


future_metrics = [

    ("Vehicle Speed", "ego_speed"),

    ("Steering", "steering"),

    ("Brake", "brake"),

    (
        "Distance to Pedestrian",
        "distance_to_pedestrian"
    ),

    (
        "Time to Collision",
        "ttc"
    ),

    (
        "RL Reward",
        "rl_reward"
    )

]


for name, column in future_metrics:

    if column in df.columns:

        print(
            f"{name}: AVAILABLE"
        )

    else:

        print(
            f"{name}: NOT AVAILABLE YET"
        )


# ============================================================
# FINISHED
# ============================================================

print()
print("========================================")
print("RESULT GENERATION COMPLETE")
print("========================================")

print()
print(
    "Graphs saved in:",
    OUTPUT_DIR
)

print()
print(
    "All generated graphs are displayed."
)

print(
    "Close the graph windows when finished."
)

print()


# ============================================================
# KEEP WINDOWS OPEN
# ============================================================

plt.show()