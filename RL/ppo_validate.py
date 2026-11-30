"""Standard validation of a PPO driving policy: seeded episodes that are not cut short.

Runs a trained policy (results/<run-id>/checkpoint.pt, the policy mean, as the exported ONNX does) in
the training player started in validation mode (CarRLAgent, "-rlValidate"):

  * every episode's route, start point and obstacles come from a seed, so each policy is validated
    on the same list of scenarios (traffic is not seeded: it reacts to the car anyway);
  * a collision is counted and the drive goes on, as in the game; an episode ends only on reaching
    the goal, leaving the road, or running out of time (40 s + route length at 3 m/s, at least 60 s);
  * --set seen     the training mix (random routes between junctions and the A-to-B route, random
                   obstacles) on the streets used in training;
    --set heldout  random routes through the held-out street (Residential St), with random obstacles
                   there as well as its own parked cars;
  * --system       overtaking rule and safety shield on (the whole system) instead of the policy alone.
  * --recover      the game's scripted wedge recovery on (CarsController.rlWedgeRecovery): results go to
                   <run-id>_<set>_<policy|system>_recover.

Usage (Unity editor closed):
  python RL/ppo_validate.py --run-id ppo_tac_gen --set seen --episodes 300
  python RL/ppo_validate.py --run-id ppo_tac_gen --set heldout --episodes 200 --system
  python RL/ppo_validate.py --report            (table of everything validated so far)

Episodes go to results/validation/<run-id>_<set>_<policy|system>/episodes_<pid>.csv, columns:
episode, seed, set, mode, route kind, route metres, obstacles placed, start x, start z, outcome,
seconds, metres left, collisions, struck while stopped, hits (what@second), seconds still at the end,
blocked by, obstacles passed, rule hand-overs, vehicles that could not be moved off the start/obstacles,
times the recovery script backed the car off (absent in older results).
"""

import argparse
import glob
import math
import os
import shutil
import sys
import time

import numpy as np
import torch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ppo_train import ActorCritic, DEFAULT_ENV, ROOT  # noqa: E402

VALIDATION_DIR = os.path.join(ROOT, "results", "validation")
COLUMNS = ["episode", "seed", "set", "mode", "route", "metres", "obstacles", "x", "z", "outcome", "seconds",
           "left", "collisions", "struck", "hits", "still", "blocked_by", "passed", "handovers", "traffic_left"]


def load_policy(run_id):
    state = torch.load(os.path.join(ROOT, "results", run_id, "checkpoint.pt"), map_location="cpu")
    weights = state["model"]
    obs_dim, act_dim = weights["norm.mean"].shape[0], weights["log_std"].shape[0]
    hidden = weights["actor.0.weight"].shape[0]
    layers = sum(1 for k in weights if k.startswith("actor.") and k.endswith(".weight")) - 1
    model = ActorCritic(obs_dim, act_dim, hidden, layers)
    model.load_state_dict(weights)
    model.eval()
    return model, state.get("step", 0)


def worker(conn, args, index, folder):
    """One Unity player; replies (decision ids, decision obs, number of episodes that just ended)."""
    from mlagents_envs.base_env import ActionTuple
    from mlagents_envs.environment import UnityEnvironment
    from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel

    channel = EngineConfigurationChannel()
    extra = ["-rlValidate", folder, "-rlValSeed", str(args.seed + index * 100000), "-rlValSet", args.set]
    if args.system:
        extra.append("-rlValSystem")
    if args.recover:
        extra.append("-rlValRecover")
    if args.driver:
        extra += ["-rlValDriver", args.driver]
    env = UnityEnvironment(file_name=args.env, worker_id=args.worker_id + index, no_graphics=True,
                           side_channels=[channel], timeout_wait=180, seed=args.seed + index,
                           additional_args=extra)
    channel.set_configuration_parameters(time_scale=args.time_scale, width=640, height=360, quality_level=0)
    env.reset()
    behavior = list(env.behavior_specs)[0]
    conn.send("ready")
    try:
        while True:
            command, actions = conn.recv()
            if command == "close":
                break
            if command == "step":
                if actions is not None and len(actions) > 0:
                    env.set_actions(behavior, ActionTuple(continuous=actions))
                env.step()
            decision, terminal = env.get_steps(behavior)
            conn.send((np.array(decision.agent_id), decision.obs[0], len(terminal.agent_id)))
    finally:
        env.close()


def validate(args):
    import multiprocessing as mp
    model, step = load_policy(args.run_id)
    mode = args.driver or ('system' if args.system else 'policy')
    name = f"{args.run_id}_{args.set}_{mode}{'_recover' if args.recover else ''}"
    folder = os.path.join(VALIDATION_DIR, name)
    if os.path.isdir(folder):
        shutil.rmtree(folder)
    os.makedirs(folder)
    per_player = math.ceil(args.episodes / args.num_envs)
    print(f"Validating {args.run_id} (step {step}) on set '{args.set}', "
          f"{'rule and shield on' if args.system else 'policy alone'}: "
          f"{per_player} episodes x {args.num_envs} players, first seed {args.seed}", flush=True)

    pipes, processes = [], []
    for index in range(args.num_envs):
        parent, child = mp.Pipe()
        process = mp.Process(target=worker, args=(child, args, index, folder), daemon=True)
        process.start()
        pipes.append(parent)
        processes.append(process)
    for pipe in pipes:
        pipe.recv()
    done = [0] * len(pipes)
    started, last_print = time.time(), 0
    try:
        for pipe in pipes:
            pipe.send(("peek", None))
        results = [pipe.recv() for pipe in pipes]
        active = list(range(len(pipes)))
        while active:
            for e in list(active):
                ids, obs, ended = results[e]
                done[e] += ended
                if done[e] >= per_player:
                    active.remove(e)
                    continue
                actions = None
                if len(ids) > 0:
                    with torch.no_grad():
                        mean = model.actor(model.norm(torch.as_tensor(obs, dtype=torch.float32)))
                    actions = np.clip(mean.numpy(), -1.0, 1.0)
                pipes[e].send(("step", actions))
            for e in active:
                results[e] = pipes[e].recv()
            if sum(done) >= last_print + 20:
                last_print = sum(done)
                print(f"  {sum(done)} episodes, {time.time() - started:.0f} s", flush=True)
    finally:
        for pipe in pipes:
            try:
                pipe.send(("close", None))
            except Exception:
                pass
        for process in processes:
            process.join(timeout=20)
    with open(os.path.join(folder, "info.txt"), "w") as f:
        f.write(f"run {args.run_id} step {step} set {args.set} mode {'system' if args.system else 'policy'} "
                f"seed {args.seed} players {args.num_envs} per_player {per_player}\n")
    print(f"Finished in {time.time() - started:.0f} s")
    report([name])


# ---------------------------------------------------------------------------------------------
# Report
# ---------------------------------------------------------------------------------------------

def read_episodes(name):
    folder = os.path.join(VALIDATION_DIR, name)
    per_player = None
    info = os.path.join(folder, "info.txt")
    if os.path.exists(info):
        words = open(info).read().split()
        per_player = int(words[words.index("per_player") + 1])
    rows = []
    for path in sorted(glob.glob(os.path.join(folder, "episodes_*.csv"))):
        for line in open(path, encoding="utf-8", errors="replace"):
            parts = line.rstrip("\r\n").split(",")
            if len(parts) not in (len(COLUMNS), len(COLUMNS) + 1):
                continue
            row = dict(zip(COLUMNS, parts))
            row["recoveries"] = parts[len(COLUMNS)] if len(parts) > len(COLUMNS) else "0"
            if per_player is not None and int(row["episode"]) >= per_player:
                continue   # a player that finished early kept driving: not part of the set
            rows.append(row)
    return rows


def wilson(k, n, z=1.96):
    if n == 0:
        return 0.0, 0.0
    p = k / n
    centre = (p + z * z / (2 * n)) / (1 + z * z / n)
    half = z * math.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / (1 + z * z / n)
    return max(0.0, centre - half), min(1.0, centre + half)


def summarise(rows):
    n = len(rows)
    reached = [r for r in rows if r["outcome"] == "reached_B"]
    clean = [r for r in reached if int(r["collisions"]) == 0]
    timeouts = [r for r in rows if r["outcome"] == "timeout"]
    stuck = [r for r in timeouts if float(r["still"]) >= 20]
    driven = sum(max(0.0, float(r["metres"]) - float(r["left"])) for r in rows)
    collisions = sum(int(r["collisions"]) for r in rows)
    hits = {}
    for r in rows:
        for hit in filter(None, r["hits"].split(";")):
            kind = hit.split("@")[0]
            hits[kind] = hits.get(kind, 0) + 1
    speeds = [(float(r["metres"]) - float(r["left"])) / max(1.0, float(r["seconds"])) * 3.6 for r in reached]
    return {
        "n": n, "reached": len(reached), "clean": len(clean), "off_road": sum(r["outcome"] == "off_road" for r in rows),
        "stuck": len(stuck), "slow": len(timeouts) - len(stuck), "km": driven / 1000.0, "collisions": collisions,
        "struck": sum(int(r["struck"]) for r in rows), "hits": hits,
        "kph": sum(speeds) / len(speeds) if speeds else 0.0,
        "handovers": sum(int(r["handovers"]) for r in rows),
        "recoveries": sum(int(r["recoveries"]) for r in rows),
    }


def report(names=None):
    if not names:
        names = sorted(os.path.basename(p) for p in glob.glob(os.path.join(VALIDATION_DIR, "*")) if os.path.isdir(p))
    for name in names:
        rows = read_episodes(name)
        if not rows:
            print(f"{name}: no episodes")
            continue
        s = summarise(rows)
        n = s["n"]
        lo, hi = wilson(s["reached"], n)
        clo, chi = wilson(s["clean"], n)
        print(f"\n{name}: {n} episodes, {s['km']:.1f} km driven")
        print(f"  reached goal            {s['reached']:4d}  {100 * s['reached'] / n:5.1f}%  (95% CI {100 * lo:.0f}-{100 * hi:.0f}%)")
        print(f"  reached, no collision   {s['clean']:4d}  {100 * s['clean'] / n:5.1f}%  (95% CI {100 * clo:.0f}-{100 * chi:.0f}%)")
        print(f"  out of time, stuck      {s['stuck']:4d}  {100 * s['stuck'] / n:5.1f}%   (standing still for the last 20 s or more)")
        print(f"  out of time, too slow   {s['slow']:4d}  {100 * s['slow'] / n:5.1f}%")
        print(f"  left the road           {s['off_road']:4d}  {100 * s['off_road'] / n:5.1f}%")
        print(f"  collisions              {s['collisions']:4d}  {s['collisions'] / max(0.001, s['km']):5.2f} per km"
              f"   (+ {s['struck']} times struck while standing still)")
        print(f"  mean speed when reached {s['kph']:.1f} km/h; rule hand-overs {s['handovers']}; recoveries {s['recoveries']}")
        print("  what was hit: " + ", ".join(f"{k} {v}" for k, v in sorted(s["hits"].items(), key=lambda kv: -kv[1])))


def parse_args():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--run-id", default="ppo_tac_gen")
    p.add_argument("--set", choices=["seen", "heldout"], default="seen")
    p.add_argument("--system", action="store_true", help="overtaking rule and safety shield on")
    p.add_argument("--recover", action="store_true", help="scripted wedge recovery on")
    p.add_argument("--driver", choices=["autopilot", "llm"], help="validate the rule-based autopilot or the LLM planner on the same scenarios (the policy is loaded but not used)")
    p.add_argument("--episodes", type=int, default=300)
    p.add_argument("--seed", type=int, default=7000000, help="seed of the first episode (the standard set uses the default)")
    p.add_argument("--num-envs", type=int, default=4)
    p.add_argument("--worker-id", type=int, default=20)
    p.add_argument("--time-scale", type=float, default=20.0)
    p.add_argument("--env", default=DEFAULT_ENV)
    p.add_argument("--report", action="store_true", help="only print the table of existing results")
    return p.parse_args()


if __name__ == "__main__":
    arguments = parse_args()
    if arguments.report:
        report()
    else:
        validate(arguments)
