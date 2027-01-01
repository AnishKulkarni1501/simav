"""Export the PPO actor to an ONNX file Unity ML-Agents (com.unity.ml-agents 4.x) can run.

ML-Agents reads these tensors (Runtime/Inference/TensorNames.cs): input "obs_0" [batch, obs];
outputs "version_number" (3 = MLAgents2_0), "memory_size" (0), "continuous_actions",
"continuous_action_output_shape" and "deterministic_continuous_actions". Observation
normalisation is folded into the graph, and the action is the policy mean clipped to [-1, 1].

Usage:  python RL/export_onnx.py results/<run-id>/checkpoint.pt   (writes CarDriving.onnx next to it)
Then copy it into Assets/ML-Agents/Models/ and assign it to the ego's Behavior Parameters > Model
(or rebuild Test Town, which picks it up automatically).
"""

import os
import sys

import torch
import torch.nn as nn


class _InferencePolicy(nn.Module):
    def __init__(self, model):
        super().__init__()
        self.norm = model.norm
        self.actor = model.actor
        act_dim = model.log_std.shape[0]
        self.version_number = nn.Parameter(torch.tensor([3.0]), requires_grad=False)
        self.memory_size = nn.Parameter(torch.tensor([0.0]), requires_grad=False)
        self.action_shape = nn.Parameter(torch.tensor([float(act_dim)]), requires_grad=False)

    def forward(self, obs_0):
        action = torch.clamp(self.actor(self.norm(obs_0)), -1.0, 1.0)
        return self.version_number, self.memory_size, action, self.action_shape, action


def export_policy(model, path):
    obs_dim = model.norm.mean.shape[0]
    policy = _InferencePolicy(model).eval()
    dummy = torch.zeros(1, obs_dim)
    torch.onnx.export(
        policy, (dummy,), path,
        input_names=["obs_0"],
        output_names=["version_number", "memory_size", "continuous_actions",
                      "continuous_action_output_shape", "deterministic_continuous_actions"],
        dynamic_axes={"obs_0": {0: "batch"}, "continuous_actions": {0: "batch"},
                      "deterministic_continuous_actions": {0: "batch"}},
        opset_version=13,
        dynamo=False,
    )


if __name__ == "__main__":
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    from ppo_train import ActorCritic

    checkpoint = sys.argv[1]
    state = torch.load(checkpoint, map_location="cpu")["model"]
    obs_dim, act_dim = state["norm.mean"].shape[0], state["log_std"].shape[0]
    hidden = state["actor.0.weight"].shape[0]
    layers = sum(1 for k in state if k.startswith("actor.") and k.endswith(".weight")) - 1
    model = ActorCritic(obs_dim, act_dim, hidden, layers)
    model.load_state_dict(state)
    out = os.path.join(os.path.dirname(checkpoint), "CarDriving.onnx")
    export_policy(model, out)
    print("Wrote", out)
