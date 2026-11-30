"""One-off: corrects labels in make_figures.py (a copy of docs/review2/make_figures.py) so the report's
diagrams agree with the code and the text. Run once from this folder."""
import io, re

p = 'make_figures.py'
s = io.open(p, encoding='utf8').read()
rep = [
    ('("Groq / Gemini", 8.35)', '("Gemini / Groq", 8.35)'),
    ('"trigger: new leader, stopped\\n> 3 s, junction, or 10 s tick"', '"trigger: held up 1.5 s, person or\\nanimal < 20 m, junction, 10 s tick"'),
    ('"decision (~2 s)"', '"decision (~1.5 s)"'),
    ('box(ax, 10.45, 4.55, 3.1, 1.4, "Groq API", ["openai/gpt-oss-20b", "primary, ~2 s"], "white")',
     'box(ax, 10.45, 4.55, 3.1, 1.4, "Google Gemini API", ["gemini-3.5-flash-lite", "primary, ~1.5 s"], "white")'),
    ('box(ax, 10.45, 2.75, 3.1, 1.4, "Google Gemini API", ["gemini-3.5-flash-lite", "fallback"], "white")',
     'box(ax, 10.45, 2.75, 3.1, 1.4, "Groq API", ["openai/gpt-oss-20b", "fallback, ~2 s"], "white")'),
    ('"random start;\\n30% before a parked car"', '"random route or start,\\n1-3 obstacles"'),
    ('"P 80.5%, R 62.8%\\n(106 frames)"', '"P 83.9%, R 67.8%\\n(914 frames)"'),
    ('"rule-based autopilot,\\n36k steps"', '"rule-based autopilot,\\n72k steps"'),
    ('"warm start,\\nweight 1.0 → 0.05"', '"warm start; weight\\n1.0 → 0.05, final 0.2"'),
    ('["rule-based autopilot drives", "36k recorded steps (.demo)"]', '["rule-based autopilot drives", "72k recorded steps (8 .demo)"]'),
    ('["MSE to expert actions", "warm start; weight 1.0 → 0.05"]', '["MSE to expert actions", "weight 1.0 → 0.05 (final 0.2)"]'),
    ('"rollout 8192, GAE (γ 0.99, λ 0.95)"', '"rollout 8192 (final 4096), GAE"'),
    ('"clip ε 0.2, 4 epochs, minibatch 512"', '"γ 0.99, λ 0.95, clip 0.2, 4 epochs"'),
    ('["random start points on route", "30% start before a parked car"]', '["60% random routes, 1-3 obstacles", "30% of A-to-B starts near one"]'),
    ('"BC warm start on\\n36k expert steps"', '"BC warm start on\\n72k expert steps"'),
    ('"every 8192 decisions:\\nGAE + 4 PPO epochs"', '"every 8192 (final 4096)\\ndecisions: GAE + PPO"'),
]
for a, b in rep:
    if a not in s:
        raise SystemExit('missing: ' + a[:70])
    s = s.replace(a, b)
s = re.sub(r'^OUT\s*=.*$', 'OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "figures")', s, count=1, flags=re.M)
s = s.replace('if __name__ == "__main__":\n    architecture_flow()\n    pipeline()\n    rl_sequence_diagram()\n    architecture()\n    class_diagram()\n    use_case_diagram()\n    sequence_diagram()\n    deployment_diagram()',
              'if __name__ == "__main__":\n    os.makedirs(OUT, exist_ok=True)\n    architecture_flow()\n    pipeline()\n    rl_sequence_diagram()\n    sequence_diagram()\n    deployment_diagram()')
io.open(p, 'w', encoding='utf8').write(s)
print('patched', len(rep), 'labels')
