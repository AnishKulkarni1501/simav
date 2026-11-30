#!/usr/bin/env bash
# Repeated headless trials for the rule-based autopilot and the LLM planner.
# Needs the server running (run_server.bat) for the planner. Usage, from the project root:
#   [MODES="planner heuristic rl"] [ROUTE=single|narrow|full] bash DetectionServer/run_single_road_trials.sh <trials> [first-index]
# ROUTE=single (default): the single-road test; narrow: the whole residential street;
# full: the whole A->B route of the drive check. MODES: heuristic, planner (LLM), rl (PPO policy).
# Results: results/planner/{heuristic,planner,rl}_{single,narrow,full}_rN/ (telemetry, report, plan log).
set -u
UNITY="/c/Program Files/Unity/Hub/Editor/6000.3.10f1/Editor/Unity.exe"
PROJECT="$(pwd)"
TRIALS="${1:-3}"
FIRST="${2:-1}"
ROUTE="${ROUTE:-single}"
for ((i = FIRST; i < FIRST + TRIALS; i++)); do
  for mode in ${MODES:-heuristic planner}; do
    case "$ROUTE" in
      full) report=$([ "$mode" = heuristic ] && echo play_check.txt || echo "play_check_${mode}.txt") ;;
      *) report="play_check_${mode}_${ROUTE}.txt" ;;
    esac
    out="results/planner/${mode}_${ROUTE}_r$i"
    mkdir -p "$out"
    rm -f DetectionServer/plan_log.jsonl
    "$UNITY" -batchmode -projectPath "$PROJECT" -executeMethod TestTownPlayCheck.RunFromArgs -driver "$mode" -route "$ROUTE" -logFile "$PROJECT/$out/unity.log"
    cp "TestTownPreviews/${mode}_telemetry.jsonl" "TestTownPreviews/$report" "$out/"
    [ -f DetectionServer/plan_log.jsonl ] && cp DetectionServer/plan_log.jsonl "$out/"
    # Labelled detection-camera frames from this run (the next run wipes them).
    [ -d TestTownPreviews/detection_set ] && cp -r TestTownPreviews/detection_set "$out/"
    echo "$mode $ROUTE r$i: $(grep RESULT "$out/$report")"
  done
done
