"""Proximal Policy Optimization (PPO) for the Test Town ego car, written out in PyTorch.

The Unity side (Assets/Scripts/CarRLAgent.cs) supplies 43 observations and takes 2 continuous
actions (tactical mode, the default: sideways offset from the lane and speed command; direct mode:
steering and acceleration); this script runs --num-envs Unity players in parallel through the
ML-Agents low-level API (mlagents_envs), collects experience, and improves the policy with PPO:

  Policy      pi_theta(a|s) = N(mu_theta(s), diag(sigma^2))      (Gaussian, state-independent sigma)
  Value       V_phi(s)

  Advantages (GAE, Schulman et al. 2016):
      delta_t = r_t + gamma * V(s_{t+1}) * (1 - done_t) - V(s_t)
      A_t     = delta_t + gamma * lambda * (1 - done_t) * A_{t+1}
      R_t     = A_t + V(s_t)                                       (value target)

  Probability ratio:
      rho_t(theta) = pi_theta(a_t|s_t) / pi_theta_old(a_t|s_t) = exp(log pi_theta - log pi_old)

  Clipped surrogate objective (Schulman et al. 2017):
      L_CLIP(theta) = E_t[ min( rho_t * A_t, clip(rho_t, 1 - eps, 1 + eps) * A_t ) ]

  Value loss (clipped like ML-Agents):
      L_VF = E_t[ max( (V(s_t) - R_t)^2, (V_old + clip(V - V_old, -eps, eps) - R_t)^2 ) ]

  Total loss minimised:
      L = -L_CLIP + c_v * L_VF - c_e * H[pi_theta]  (+ beta_k * L_BC)   (H = entropy bonus)

  Optional warm start (--bc-demos): behaviour cloning on the heuristic autopilot's recorded
  demonstrations, L_BC = E[(mu_theta(s) - a_expert)^2], first on its own, then added to the PPO
  loss with a weight beta_k that decays over --bc-decay-updates updates to a small floor (--bc-floor).

Usage (Unity closed; from the project folder, in .venv-mlagents):
    .venv-mlagents\\Scripts\\python RL\\ppo_train.py --run-id ppo_v1             # trains in Builds/TestTownTrain
    .venv-mlagents\\Scripts\\python RL\\ppo_train.py --env editor --run-id dbg   # then press Play in Unity
    .venv-mlagents\\Scripts\\python RL\\ppo_train.py --run-id ppo_v1 --resume    # continue a run
    .venv-mlagents\\Scripts\\python RL\\ppo_train.py --run-id ppo_bc --bc-demos Demos   # warm start from demos
Outputs go to results/<run-id>/: checkpoint.pt, CarDriving.onnx (drop into Unity), metrics.csv
and TensorBoard logs (tensorboard --logdir results).
"""

import argparse
import csv
import math
import os
import time

import numpy as np
import torch
import torch.nn as nn

from export_onnx import export_policy

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_ENV = os.path.join(ROOT, "Builds", "TestTownTrain", "TestTown.exe")


# ---------------------------------------------------------------------------------------------
# Networks
# ---------------------------------------------------------------------------------------------

class RunningNorm(nn.Module):
    """Running mean / variance of observations (Welford), applied as (x - mean) / std, clipped."""

    def __init__(self, size):
        super().__init__()
        self.register_buffer("mean", torch.zeros(size))
        self.register_buffer("var", torch.ones(size))
        self.register_buffer("count", torch.tensor(1e-4))

    def update(self, x):
        batch_mean, batch_var, n = x.mean(0), x.var(0, unbiased=False), x.shape[0]
        delta = batch_mean - self.mean
        total = self.count + n
        self.mean += delta * n / total
        self.var = (self.var * self.count + batch_var * n + delta.pow(2) * self.count * n / total) / total
        self.count = total

    def forward(self, x):
        return torch.clamp((x - self.mean) / torch.sqrt(self.var + 1e-8), -5.0, 5.0)


def mlp(inputs, outputs, hidden, layers):
    modules, size = [], inputs
    for _ in range(layers):
        modules += [nn.Linear(size, hidden), nn.SiLU()]
        size = hidden
    modules.append(nn.Linear(size, outputs))
    return nn.Sequential(*modules)


class ActorCritic(nn.Module):
    def __init__(self, obs_dim, act_dim, hidden=256, layers=2):
        super().__init__()
        self.norm = RunningNorm(obs_dim)
        self.actor = mlp(obs_dim, act_dim, hidden, layers)
        self.critic = mlp(obs_dim, 1, hidden, layers)
        self.log_std = nn.Parameter(torch.full((act_dim,), -0.5))
        # Small final layer: start with near-zero actions (coasting straight).
        nn.init.orthogonal_(self.actor[-1].weight, 0.01)
        nn.init.zeros_(self.actor[-1].bias)

    def distribution(self, obs):
        mean = self.actor(self.norm(obs))
        return torch.distributions.Normal(mean, self.log_std.exp().expand_as(mean))

    def value(self, obs):
        return self.critic(self.norm(obs)).squeeze(-1)


# ---------------------------------------------------------------------------------------------
# Environment
# ---------------------------------------------------------------------------------------------

def open_env(args, index=0):
    from mlagents_envs.environment import UnityEnvironment
    from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel
    from mlagents_envs.side_channel.stats_side_channel import StatsSideChannel

    channel = EngineConfigurationChannel()
    stats_channel = StatsSideChannel()   # CarRLAgent reports why episodes end (end/<reason>)
    file_name = None if args.env == "editor" else args.env
    if file_name and not os.path.exists(file_name):
        raise SystemExit(f"Training player not found: {file_name}\n"
                         "Build it first: Unity menu Capstone > Build RL Training Player (Unity closed for "
                         "the command-line build), or pass --env editor and press Play.")
    if index == 0:
        print("Connecting to", file_name or "the Unity Editor (press Play now)...")
    env = UnityEnvironment(file_name=file_name, worker_id=args.worker_id + index, no_graphics=args.no_graphics,
                           side_channels=[channel, stats_channel], timeout_wait=180, seed=args.seed + index)
    channel.set_configuration_parameters(time_scale=args.time_scale, width=640, height=360, quality_level=0)
    env.reset()
    behavior = list(env.behavior_specs)[0]
    spec = env.behavior_specs[behavior]
    obs_dim = int(np.prod(spec.observation_specs[0].shape))
    act_dim = spec.action_spec.continuous_size
    if index == 0:
        print(f"Behavior {behavior}: {obs_dim} observations, {act_dim} continuous actions")
    return env, behavior, obs_dim, act_dim, stats_channel


def env_worker(conn, args, index):
    """One Unity player in its own process, so several simulate in parallel.

    Protocol: ("peek", None) returns the current steps; ("step", actions) applies actions to the
    agents of the last decision and advances; ("close", None) shuts down. Each reply is
    (decision ids, decision obs, decision rewards, terminal ids, terminal obs, terminal rewards,
    terminal interrupted, {stat key: [values]}).
    """
    from mlagents_envs.base_env import ActionTuple
    env, behavior, obs_dim, act_dim, stats_channel = open_env(args, index)
    conn.send((obs_dim, act_dim))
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
            stats = {key: [v for v, _ in values] for key, values in stats_channel.get_and_reset_stats().items()}
            conn.send((np.array(decision.agent_id), decision.obs[0], np.array(decision.reward),
                       np.array(terminal.agent_id), terminal.obs[0], np.array(terminal.reward),
                       np.array(terminal.interrupted), stats))
    finally:
        env.close()


# ---------------------------------------------------------------------------------------------
# PPO
# ---------------------------------------------------------------------------------------------

def gae(rewards, values, dones, last_value, gamma, lam):
    """Generalised Advantage Estimation over one agent's trajectory segment."""
    advantages = np.zeros_like(rewards)
    next_value, running = last_value, 0.0
    for t in reversed(range(len(rewards))):
        not_done = 1.0 - dones[t]
        delta = rewards[t] + gamma * next_value * not_done - values[t]
        running = delta + gamma * lam * not_done * running
        advantages[t] = running
        next_value = values[t]
    return advantages, advantages + values


def ppo_update(model, optimizer, batch, args, lr, demos=(None, None, 0.0)):
    for group in optimizer.param_groups:
        group["lr"] = lr
    obs, actions, old_logp, old_values, advantages, returns = batch
    advantages = (advantages - advantages.mean()) / (advantages.std() + 1e-8)
    n = obs.shape[0]
    stats = {"policy_loss": 0.0, "value_loss": 0.0, "entropy": 0.0, "approx_kl": 0.0, "clip_fraction": 0.0}
    updates = 0
    for _ in range(args.epochs):
        for idx in torch.randperm(n).split(args.minibatch):
            dist = model.distribution(obs[idx])
            logp = dist.log_prob(actions[idx]).sum(-1)
            entropy = dist.entropy().sum(-1).mean()

            # rho_t = pi_theta / pi_old ; L_CLIP = E[min(rho*A, clip(rho, 1-eps, 1+eps)*A)]
            ratio = torch.exp(logp - old_logp[idx])
            surrogate = ratio * advantages[idx]
            clipped = torch.clamp(ratio, 1.0 - args.clip, 1.0 + args.clip) * advantages[idx]
            policy_loss = -torch.min(surrogate, clipped).mean()

            # Clipped value loss.
            value = model.value(obs[idx])
            value_clipped = old_values[idx] + torch.clamp(value - old_values[idx], -args.clip, args.clip)
            value_loss = torch.max((value - returns[idx]).pow(2), (value_clipped - returns[idx]).pow(2)).mean()

            loss = policy_loss + args.value_coef * value_loss - args.entropy_coef * entropy
            demo_obs, demo_actions, bc_weight = demos
            if bc_weight > 0.0:
                pick = torch.randint(0, demo_obs.shape[0], (len(idx),))
                bc_loss = (model.actor(model.norm(demo_obs[pick])) - demo_actions[pick]).pow(2).mean()
                loss = loss + bc_weight * bc_loss
            optimizer.zero_grad()
            loss.backward()
            nn.utils.clip_grad_norm_(model.parameters(), 0.5)
            optimizer.step()

            with torch.no_grad():
                stats["policy_loss"] += policy_loss.item()
                stats["value_loss"] += value_loss.item()
                stats["entropy"] += entropy.item()
                stats["approx_kl"] += ((ratio - 1) - torch.log(ratio)).mean().item()
                stats["clip_fraction"] += ((ratio - 1).abs() > args.clip).float().mean().item()
            updates += 1
    return {k: v / max(updates, 1) for k, v in stats.items()}


def load_demos(path):
    """(observations, actions) from ML-Agents .demo files (a file or a folder of them)."""
    import glob
    from mlagents.trainers.demo_loader import load_demonstration

    files = sorted(glob.glob(os.path.join(path, "*.demo"))) if os.path.isdir(path) else [path]
    obs, actions = [], []
    for file in files:
        _, pairs, _ = load_demonstration(file)
        for pair in pairs:
            o = pair.agent_info.observations[0].float_data.data
            a = pair.action_info.continuous_actions
            if len(o) and len(a):
                obs.append(list(o))
                actions.append(list(a))
    if not obs:
        raise SystemExit(f"No demonstrations found in {path}")
    print(f"Loaded {len(obs)} expert steps from {len(files)} demo file(s)")
    return torch.as_tensor(obs, dtype=torch.float32), torch.as_tensor(actions, dtype=torch.float32).clamp(-1, 1)


def behaviour_clone(model, demo_obs, demo_actions, epochs, batch=512, lr=1e-3):
    """Supervised pre-training of the policy mean on expert (s, a) pairs: min E[(mu(s) - a)^2]."""
    model.norm.update(demo_obs)
    optimizer = torch.optim.Adam(model.actor.parameters(), lr=lr)
    for epoch in range(epochs):
        total = 0.0
        for idx in torch.randperm(demo_obs.shape[0]).split(batch):
            loss = (model.actor(model.norm(demo_obs[idx])) - demo_actions[idx]).pow(2).mean()
            optimizer.zero_grad()
            loss.backward()
            optimizer.step()
            total += loss.item() * len(idx)
        if epoch % 10 == 0 or epoch == epochs - 1:
            print(f"  BC epoch {epoch:3d}: MSE {total / demo_obs.shape[0]:.4f}")
    with torch.no_grad():
        model.log_std.fill_(-1.2)   # explore around the expert, not wildly


def train(args):
    run_dir = os.path.join(ROOT, "results", args.run_id)
    os.makedirs(run_dir, exist_ok=True)
    torch.manual_seed(args.seed)
    np.random.seed(args.seed)

    import multiprocessing as mp
    pipes, processes = [], []
    for index in range(args.num_envs):
        parent, child = mp.Pipe()
        process = mp.Process(target=env_worker, args=(child, args, index), daemon=True)
        process.start()
        pipes.append(parent)
        processes.append(process)
    obs_dim, act_dim = pipes[0].recv()
    for pipe in pipes[1:]:
        pipe.recv()
    print(f"{args.num_envs} Unity player(s) running in parallel")
    end_reasons, end_totals = {}, {}
    model = ActorCritic(obs_dim, act_dim, args.hidden, args.layers)
    optimizer = torch.optim.Adam(model.parameters(), lr=args.lr, eps=1e-5)
    step, update_index = 0, 0
    checkpoint_path = os.path.join(run_dir, "checkpoint.pt")
    if args.resume and os.path.exists(checkpoint_path):
        state = torch.load(checkpoint_path, map_location="cpu")
        model.load_state_dict(state["model"])
        optimizer.load_state_dict(state["optimizer"])
        step, update_index = state["step"], state["update"]
        print(f"Resumed {args.run_id} at step {step}")

    demo_obs = demo_actions = None
    if args.bc_demos:
        demo_obs, demo_actions = load_demos(args.bc_demos)
        if demo_obs.shape[1] != obs_dim or demo_actions.shape[1] != act_dim:
            raise SystemExit(f"Demos have {demo_obs.shape[1]} obs / {demo_actions.shape[1]} actions, "
                             f"the environment {obs_dim} / {act_dim}: record them again.")
        if update_index == 0:
            # Hold out the last 10% (in time order: neighbouring frames are near-duplicates).
            split = int(demo_obs.shape[0] * 0.9)
            print("Behaviour cloning warm start...")
            behaviour_clone(model, demo_obs[:split], demo_actions[:split], args.bc_epochs)
            with torch.no_grad():
                held_obs, held_act = demo_obs[split:], demo_actions[split:]
                mse = (model.actor(model.norm(held_obs)).clamp(-1, 1) - held_act).pow(2).mean(0)
                base = (held_act - demo_actions[:split].mean(0)).pow(2).mean(0)
            print(f"  held-out MSE steer {mse[0]:.4f} accel {mse[1]:.4f} "
                  f"(predicting the mean: {base[0]:.4f} / {base[1]:.4f})")

    writer = None
    try:
        from torch.utils.tensorboard import SummaryWriter
        writer = SummaryWriter(run_dir)
    except Exception:
        pass
    metrics_path = os.path.join(run_dir, "metrics.csv")
    new_metrics = not os.path.exists(metrics_path)
    metrics_file = open(metrics_path, "a", newline="")
    metrics = csv.writer(metrics_file)
    if new_metrics:
        metrics.writerow(["step", "episodes", "mean_return", "mean_length", "policy_loss", "value_loss",
                          "entropy", "approx_kl", "clip_fraction", "lr", "steps_per_sec"])

    # Per-agent rollout storage: the transition awaiting its reward, and the trajectory so far.
    pending = {}
    trajectories = {}
    finished_segments = []
    episode_return, episode_length = {}, {}
    finished_returns, finished_lengths = [], []
    collected = 0
    started, start_step = time.time(), step
    last_obs = {}

    def store(agent, reward, done):
        if agent not in pending:
            return
        o, a, lp, v = pending.pop(agent)
        trajectories.setdefault(agent, []).append((o, a, lp, v, reward, float(done)))
        episode_return[agent] = episode_return.get(agent, 0.0) + reward
        episode_length[agent] = episode_length.get(agent, 0) + 1

    try:
        for pipe in pipes:
            pipe.send(("peek", None))
        results = [pipe.recv() for pipe in pipes]
        while step < args.max_steps:
            batch_obs_rows, owners, counts = [], [], []
            for e, (d_ids, d_obs, d_rew, t_ids, t_obs, t_rew, t_int, unity_stats) in enumerate(results):
                # Unity sends running counts (end/<reason>, passed_obstacle); count the increase.
                for key, values in unity_stats.items():
                    if not values:
                        continue
                    latest = max(values)
                    name = key[4:] if key.startswith("end/") else key
                    delta = max(0.0, latest - end_totals.get((e, key), 0.0))
                    end_totals[(e, key)] = max(latest, end_totals.get((e, key), 0.0))
                    end_reasons[name] = end_reasons.get(name, 0) + delta

                # Episode ends: the last action's reward arrives here.
                for i, agent_id in enumerate(t_ids):
                    agent = (e, int(agent_id))
                    interrupted = bool(t_int[i])
                    if interrupted:
                        end_reasons["timeout"] = end_reasons.get("timeout", 0) + 1
                    store(agent, float(t_rew[i]), done=not interrupted)
                    segment = trajectories.pop(agent, [])
                    if segment:
                        # A time-limit cut is not a real terminal state: bootstrap from V(s_T).
                        bootstrap = 0.0
                        if interrupted:
                            with torch.no_grad():
                                bootstrap = model.value(torch.as_tensor(t_obs[i], dtype=torch.float32).unsqueeze(0)).item()
                        finished_segments.append((segment, bootstrap))
                    finished_returns.append(episode_return.pop(agent, 0.0))
                    finished_lengths.append(episode_length.pop(agent, 0))

                for i, agent_id in enumerate(d_ids):
                    agent = (e, int(agent_id))
                    store(agent, float(d_rew[i]), done=False)
                    batch_obs_rows.append(d_obs[i])
                    owners.append(agent)
                counts.append(len(d_ids))

            # One forward pass for every player's decisions.
            actions_per_env = [None] * len(pipes)
            if batch_obs_rows:
                obs = torch.as_tensor(np.stack(batch_obs_rows), dtype=torch.float32)
                with torch.no_grad():
                    dist = model.distribution(obs)
                    action = dist.sample()
                    logp = dist.log_prob(action).sum(-1)
                    value = model.value(obs)
                for row, agent in enumerate(owners):
                    pending[agent] = (obs[row].numpy(), action[row].numpy(), logp[row].item(), value[row].item())
                    last_obs[agent] = obs[row]
                clipped = np.clip(action.numpy(), -1.0, 1.0)
                offset = 0
                for e, count in enumerate(counts):
                    actions_per_env[e] = clipped[offset:offset + count]
                    offset += count
                collected += len(owners)
                step += len(owners)
            for e, pipe in enumerate(pipes):
                pipe.send(("step", actions_per_env[e]))
            results = [pipe.recv() for pipe in pipes]

            if collected < args.rollout:
                continue

            # ---- Build the batch: finished episodes plus the open part of running ones ----
            segments = list(finished_segments)
            for agent, segment in trajectories.items():
                if segment:
                    with torch.no_grad():
                        bootstrap = model.value(last_obs[agent].unsqueeze(0)).item() if agent in last_obs else 0.0
                    segments.append((segment, bootstrap))
            trajectories = {agent: [] for agent in trajectories}
            finished_segments = []

            obs_list, act_list, logp_list, val_list, adv_list, ret_list = [], [], [], [], [], []
            for segment, bootstrap in segments:
                o, a, lp, v, r, d = map(np.array, zip(*segment))
                adv, ret = gae(r.astype(np.float32), v.astype(np.float32), d.astype(np.float32),
                               bootstrap, args.gamma, args.lam)
                obs_list.append(o); act_list.append(a); logp_list.append(lp)
                val_list.append(v); adv_list.append(adv); ret_list.append(ret)
            batch_obs = torch.as_tensor(np.concatenate(obs_list), dtype=torch.float32)
            batch = (batch_obs,
                     torch.as_tensor(np.concatenate(act_list), dtype=torch.float32),
                     torch.as_tensor(np.concatenate(logp_list), dtype=torch.float32),
                     torch.as_tensor(np.concatenate(val_list), dtype=torch.float32),
                     torch.as_tensor(np.concatenate(adv_list), dtype=torch.float32),
                     torch.as_tensor(np.concatenate(ret_list), dtype=torch.float32))

            lr = args.lr * max(0.05, 1.0 - step / args.max_steps)   # linear decay
            bc_weight = max(args.bc_floor, args.bc_weight * max(0.0, 1.0 - update_index / max(args.bc_decay_updates, 1)))                 if demo_obs is not None else 0.0
            stats = ppo_update(model, optimizer, batch, args, lr, (demo_obs, demo_actions, bc_weight))
            # Normalisation statistics change only between updates, so the stored log-probs
            # always match the network they were computed with.
            model.norm.update(batch_obs)
            update_index += 1
            collected = 0

            sps = (step - start_step) / max(time.time() - started, 1e-6)
            mean_return = float(np.mean(finished_returns[-20:])) if finished_returns else float("nan")
            mean_length = float(np.mean(finished_lengths[-20:])) if finished_lengths else float("nan")
            print(f"update {update_index:4d} step {step:8d} | episodes {len(finished_returns):4d} "
                  f"return {mean_return:8.2f} len {mean_length:6.0f} | pi {stats['policy_loss']:+.3f} "
                  f"v {stats['value_loss']:.3f} H {stats['entropy']:.2f} kl {stats['approx_kl']:.4f} "
                  f"clip {stats['clip_fraction']:.2f} | {sps:.0f} steps/s"
                  + (" | events " + ", ".join(f"{k} {int(v)}" for k, v in sorted(end_reasons.items())) if end_reasons else ""))
            if writer:
                for key, value in end_reasons.items():
                    writer.add_scalar(f"episode_end/{key}", value, step)
            end_reasons.clear()
            metrics.writerow([step, len(finished_returns), mean_return, mean_length, stats["policy_loss"],
                              stats["value_loss"], stats["entropy"], stats["approx_kl"], stats["clip_fraction"],
                              lr, sps])
            metrics_file.flush()
            if writer:
                for key, value in stats.items():
                    writer.add_scalar(f"loss/{key}", value, step)
                if not math.isnan(mean_return):
                    writer.add_scalar("episode/return", mean_return, step)
                    writer.add_scalar("episode/length", mean_length, step)

            if update_index % args.save_every == 0:
                save(model, optimizer, step, update_index, run_dir)
    finally:
        save(model, optimizer, step, update_index, run_dir)
        metrics_file.close()
        for pipe in pipes:
            try:
                pipe.send(("close", None))
            except Exception:
                pass
        for process in processes:
            process.join(timeout=30)


def save(model, optimizer, step, update_index, run_dir):
    torch.save({"model": model.state_dict(), "optimizer": optimizer.state_dict(), "step": step,
                "update": update_index}, os.path.join(run_dir, "checkpoint.pt"))
    onnx_path = os.path.join(run_dir, "CarDriving.onnx")
    export_policy(model, onnx_path)
    print(f"Saved checkpoint and {onnx_path} at step {step}")


def parse_args():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--env", default=DEFAULT_ENV, help="path to the training player, or 'editor'")
    p.add_argument("--run-id", default="ppo_car")
    p.add_argument("--resume", action="store_true")
    p.add_argument("--max-steps", type=int, default=2_000_000, help="agent decisions in total")
    p.add_argument("--rollout", type=int, default=4096, help="decisions collected per PPO update")
    p.add_argument("--epochs", type=int, default=4)
    p.add_argument("--minibatch", type=int, default=512)
    p.add_argument("--lr", type=float, default=3e-4)
    p.add_argument("--gamma", type=float, default=0.99)
    p.add_argument("--lam", type=float, default=0.95)
    p.add_argument("--clip", type=float, default=0.2, help="PPO epsilon")
    p.add_argument("--value-coef", type=float, default=0.5)
    p.add_argument("--entropy-coef", type=float, default=0.005)
    p.add_argument("--hidden", type=int, default=256)
    p.add_argument("--layers", type=int, default=2)
    p.add_argument("--time-scale", type=float, default=20.0)
    p.add_argument("--no-graphics", action="store_true", default=True)
    p.add_argument("--graphics", dest="no_graphics", action="store_false", help="render the player window")
    p.add_argument("--worker-id", type=int, default=0, help="base port offset; player i uses worker-id + i")
    p.add_argument("--num-envs", type=int, default=4, help="Unity players simulated in parallel (one process each)")
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--save-every", type=int, default=10, help="updates between checkpoints")
    p.add_argument("--bc-demos", default=None, help="ML-Agents .demo file or folder for a behaviour-cloning warm start")
    p.add_argument("--bc-epochs", type=int, default=60)
    p.add_argument("--bc-weight", type=float, default=1.0, help="initial weight of the BC term in the PPO loss")
    p.add_argument("--bc-decay-updates", type=int, default=40, help="updates over which the BC weight decays")
    p.add_argument("--bc-floor", type=float, default=0.05, help="BC weight kept after the decay (keeps expert skills such as overtaking)")
    return p.parse_args()


if __name__ == "__main__":
    train(parse_args())
