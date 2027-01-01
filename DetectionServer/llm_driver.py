"""LLM driving decisions for the Unity car.

Unity posts a state snapshot to /drive; this module asks the model for the next
keyboard-like controls and then applies local safety guards that always win
over the model output. Unity applies its own, real-time guards as well.

DRIVE_LLM_PROVIDER selects the backend:
  "ollama"    (default) free local model via Ollama's OpenAI-compatible API
  "groq"      free-tier cloud API (needs GROQ_API_KEY; rate limited)
  "gemini"    free-tier cloud API (needs GEMINI_API_KEY; rate limited)
  "anthropic" Claude Messages API (paid; needs ANTHROPIC_API_KEY)
  "openai"    OpenAI Responses API (paid; needs OPENAI_API_KEY)
"""

import base64
import json
import os
import threading
import time
import urllib.error
import urllib.request

try:
    import anthropic  # only needed when DRIVE_LLM_PROVIDER=anthropic
except ImportError:
    anthropic = None


class DriveConfigError(RuntimeError):
    """The server is missing configuration (e.g. an API key); maps to HTTP 503."""


def _load_dotenv(path):
    """Load KEY=value lines from a local .env file (gitignored) into os.environ.

    Variables already set in the shell take precedence over the file.
    """
    if not os.path.exists(path):
        return
    with open(path, encoding="utf-8-sig") as env_file:
        for line in env_file:
            line = line.strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            name, value = line.split("=", 1)
            name = name.strip()
            if name.lower().startswith("set "):
                name = name[4:].strip()
            os.environ.setdefault(name, value.strip().strip('"').strip("'"))


_load_dotenv(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".env"))

DRIVE_LLM_PROVIDER = os.getenv("DRIVE_LLM_PROVIDER", "ollama").strip().lower()

# Free providers that speak the OpenAI Chat Completions protocol. Model names and
# rate limits change over time, so every value can be overridden by env var.
# min_interval_s is returned to Unity so it never polls faster than the free tier allows.
FREE_PROVIDERS = {
    "ollama": {
        "label": "Ollama",
        "base_url": os.getenv("OLLAMA_BASE_URL", "http://localhost:11434/v1"),
        "key_env": None,
        "model": os.getenv("OLLAMA_DRIVE_MODEL", "llama3.2:3b"),
        "min_interval_s": 0.0,
        "json_mode": "json_schema",
        # The first call after `ollama serve` loads the model into VRAM.
        "timeout_s": 9.0,
    },
    "groq": {
        "label": "Groq",
        "base_url": "https://api.groq.com/openai/v1",
        "key_env": "GROQ_API_KEY",
        "model": os.getenv("GROQ_DRIVE_MODEL", "openai/gpt-oss-20b"),
        "min_interval_s": 2.5,
        "json_mode": "json_schema",
        # gpt-oss models reason before answering; keep that short for latency.
        "reasoning_effort": "low",
        "timeout_s": 8.0,
    },
    "gemini": {
        "label": "Gemini",
        "base_url": "https://generativelanguage.googleapis.com/v1beta/openai",
        "key_env": "GEMINI_API_KEY",
        # gemini-2.5-flash-lite was retired from the API (HTTP 404) by Oct 2026.
        "model": os.getenv("GEMINI_DRIVE_MODEL", "gemini-3.5-flash-lite"),
        "min_interval_s": 2.0,
        "json_mode": "json_schema",
        # Low thinking: ~1.3 s per text decision instead of ~2 s (measured 2026-10-31).
        "reasoning_effort": "low",
        "timeout_s": 8.0,
    },
}
_min_interval_override = os.getenv("DRIVE_MIN_INTERVAL_SECONDS", "").strip()
_json_mode_override = os.getenv("DRIVE_JSON_MODE", "").strip()  # json_schema | json_object | none
# Cloudflare-fronted APIs (e.g. Groq) block urllib's default "Python-urllib/x.y"
# user agent with "error code: 1010", so identify the client explicitly.
HTTP_USER_AGENT = "Capstone174-DetectionServer/1.0"

# Send the (YOLO-annotated) camera frame with each /drive request: "auto" = only for
# providers/models that accept images, "on" = always, "off" = never.
DRIVE_VISION = os.getenv("DRIVE_VISION", "auto").strip().lower()
_VISION_MODEL_HINTS = ("vision", "-vl", "vl-", "llava", "scout", "maverick", "gemma3", "qwen2.5vl", "minicpm-v")


def vision_enabled():
    if DRIVE_VISION in ("on", "1", "true", "yes"):
        return True
    if DRIVE_VISION in ("off", "0", "false", "no"):
        return False
    if DRIVE_LLM_PROVIDER in ("anthropic", "openai", "gemini"):
        return True
    preset = FREE_PROVIDERS.get(DRIVE_LLM_PROVIDER)
    model = (preset or {}).get("model", "").lower()
    return any(hint in model for hint in _VISION_MODEL_HINTS)
# Reasoning models count their hidden reasoning toward this cap; the JSON answer is ~40 tokens.
FREE_DRIVE_MAX_TOKENS = int(os.getenv("FREE_DRIVE_MAX_TOKENS", "1000"))
# Overrides a preset's reasoning_effort (e.g. low/medium/high); "none" omits the field.
_reasoning_effort_override = os.getenv("FREE_DRIVE_REASONING_EFFORT", "").strip()

CLAUDE_DRIVE_MODEL = os.getenv("CLAUDE_DRIVE_MODEL", "claude-opus-5-5")
# Thinking is always on for Claude Opus 5.5; effort is the latency/depth control.
CLAUDE_DRIVE_EFFORT = os.getenv("CLAUDE_DRIVE_EFFORT", "low")
# Thinking tokens count toward this cap; the JSON answer itself is ~40 tokens.
CLAUDE_DRIVE_MAX_TOKENS = int(os.getenv("CLAUDE_DRIVE_MAX_TOKENS", "2000"))
CLAUDE_DRIVE_TIMEOUT_SECONDS = float(os.getenv("CLAUDE_DRIVE_TIMEOUT_SECONDS", "8"))

OPENAI_RESPONSES_URL = "https://api.openai.com/v1/responses"
OPENAI_DRIVE_MODEL = os.getenv("OPENAI_DRIVE_MODEL", "gpt-6-astra")
# Optional; only set this for reasoning models (e.g. "low" or "minimal").
OPENAI_DRIVE_REASONING_EFFORT = os.getenv("OPENAI_DRIVE_REASONING_EFFORT", "").strip()
# Reasoning tokens count toward this limit, so keep headroom above the ~40
# tokens the JSON answer itself needs.
OPENAI_DRIVE_MAX_OUTPUT_TOKENS = int(os.getenv("OPENAI_DRIVE_MAX_OUTPUT_TOKENS", "600"))
OPENAI_DRIVE_TIMEOUT_SECONDS = float(os.getenv("OPENAI_DRIVE_TIMEOUT_SECONDS", "8"))

ALLOWED_KEYS = {"W", "A", "S", "D", "SPACE"}

# Keep these in step with the CarsController "LLM Driving Safety" defaults.
MAX_FORWARD_SPEED_KPH = 18.0
MAX_REVERSE_SPEED_KPH = 6.0
STOP_DISTANCE_M = 6.0
SIDE_STOP_DISTANCE_M = 3.0
VEHICLE_STOP_DISTANCE_M = 8.0
REVERSE_STOP_DISTANCE_M = 3.0

DRIVE_SCHEMA = {
    "type": "object",
    "properties": {
        "keys": {
            "type": "array",
            "items": {"type": "string", "enum": sorted(ALLOWED_KEYS)},
            "minItems": 0,
            "maxItems": 3,
        },
        "target_speed_kph": {"type": "number"},
        "lane": {"type": "string", "enum": ["keep", "inner", "outer"]},
        "reason": {"type": "string"},
    },
    "required": ["keys", "target_speed_kph", "lane", "reason"],
    "additionalProperties": False,
}

DRIVE_INSTRUCTIONS = (
    "You are a cautious controller for a low-speed Unity car simulation. Choose the "
    "keyboard-like controls to hold for about the next second. W = throttle forward, "
    "A = steer left, D = steer right, S = reverse, SPACE = brake.\n"
    "Input JSON fields: speed_kph / signed_speed_kph (negative = moving backward); "
    "waypoint_distance_m (distance left along the road route to the destination) and "
    "waypoint_bearing_degrees (bearing to the steering target ahead on the route; positive = "
    "right; distance -1 = no active route); route_complete; obstacle_ranges_m = raycast "
    "distances at angles [-60,-30,0,30,60] degrees (30 = nothing within range); "
    "rear_obstacle_m; nearest_vehicle_in_path_m (vehicle ahead in our lane corridor, "
    "-1 = none); nearest_vehicle_ahead_m / nearest_vehicle_distance_m / bearing; lane_found, "
    "lane_confidence, lane_offset (positive = car is right of lane centre), "
    "lane_heading_error; on_road / surface_material; detections (YOLO objects with "
    "normalized centre x/y, box height fraction and distance_m, -1 if unknown; only when "
    "detection_fresh is true; a person or vehicle near the centre within ~15 m means slow or stop).\n"
    "Steering: if steering_assist is true, the car steers toward the waypoint by itself "
    "every frame; A/D are then ignored except while reversing, so focus on W / SPACE / S and "
    "keep pressing W when the waypoint is to the side or behind (the car turns on its own; "
    "never brake just because the bearing is large). If steering_assist is false, steer "
    "toward the waypoint with A or D when |bearing| > ~5 degrees, otherwise go straight, and "
    "use lane_offset only as a small correction when lane_found and lane_confidence >= 0.5.\n"
    "Rules: use W to move forward while below about 15 km/h; release W "
    "above that. Press SPACE for obstacles or vehicles close ahead, a person ahead, "
    "route_complete, or no active waypoint. Use S only when nearly stopped, blocked ahead, "
    "and rear_obstacle_m is clear. Never output both A and D, or both W and S. "
    "on_road and surface_material are unreliable sensors: never brake or keep driving "
    "based on them alone.\n"
    "Road situation (Indian roads): signal_ahead is the light for us at the next junction "
    "(green/amber/red, \"broken signal\" = blinking amber, \"uncontrolled junction\"; none if no "
    "junction within 40 m) with signal_distance_m; junction_status is non-empty when the car is "
    "holding at a junction (red light or yielding) - press SPACE then. zone (Market, Residential, "
    "Road works) means crowds or workers: drive at 8-12 km/h. hazard_ahead lists a speed breaker or "
    "pothole: slow to about 8 km/h for speed breakers. emergency_vehicle_behind: slow right down "
    "(the car pulls over by itself). Expect jaywalkers, stray cows and dogs, vehicles cutting in, "
    "autos stopping suddenly, two-wheelers passing on the left, wrong-way riders.\n"
    "Camera: when camera_image_attached is true, an image from the forward cabin camera is "
    "attached, with YOLO detections drawn as labelled boxes (the bottom edge is the car's own "
    "bonnet). Use it to judge what the numbers cannot: whether the lane ahead is clear, a "
    "vehicle stopped or slowing ahead, a person or animal near the road, road edges and "
    "junctions. Trust the obstacle ranges over the image for exact distances.\n"
    "Decisions: target_speed_kph is the speed to drive at (0-18; 0 when braking; about 8-10 "
    "for junctions, turns, or busy scenes; up to 18 on a clear straight road). lane is "
    "\"keep\" normally; \"outer\" or \"inner\" moves one lane over on the same side of the "
    "road (outer = towards the kerb, inner = towards the centre line), only to pass a stopped "
    "or very slow vehicle when the image shows that lane is clear.\n"
    "Return the keys, target_speed_kph, lane, and a reason of at most 12 words.\n"
    'Respond with only a JSON object, for example {"keys": ["W"], "target_speed_kph": 15, '
    '"lane": "keep", "reason": "clear road ahead"}. '
    'Allowed keys: "W", "A", "S", "D", "SPACE".'
)


class LLMTask:
    """A prompt plus the JSON schema its answer must follow."""

    def __init__(self, name, instructions, schema):
        self.name = name
        self.instructions = instructions
        self.schema = schema


DRIVE_TASK = LLMTask("unity_drive_command", DRIVE_INSTRUCTIONS, DRIVE_SCHEMA)

def _number(state, key, default):
    try:
        value = float(state.get(key, default))
    except (TypeError, ValueError):
        return default
    return value if value == value else default  # reject NaN


def _range(state, key):
    """Distance field where -1 (or missing/invalid) means 'nothing detected'."""
    value = _number(state, key, -1.0)
    return value if value >= 0.0 else float("inf")


def apply_safety_guards(keys, state):
    """Make the key set self-consistent and override it for near hazards.

    Returns (keys, guard_reason). guard_reason is empty when nothing overrode the model.
    """
    keys = set(keys) & ALLOWED_KEYS
    if "A" in keys and "D" in keys:
        keys -= {"A", "D"}
    if "W" in keys and "S" in keys:
        keys -= {"W", "S"}
        keys.add("SPACE")
    if "SPACE" in keys:
        keys -= {"W", "S"}

    ranges = state.get("obstacle_ranges_m") or []
    try:
        ranges = [float(value) for value in ranges]
    except (TypeError, ValueError):
        ranges = []
    center = ranges[2] if len(ranges) > 2 else float("inf")
    side = min(ranges[1], ranges[3]) if len(ranges) > 3 else float("inf")
    vehicle_in_path = _range(state, "nearest_vehicle_in_path_m")
    rear = _number(state, "rear_obstacle_m", 0.0)  # unknown rear => treat as blocked
    signed_speed = _number(state, "signed_speed_kph", 0.0)

    guard = ""
    if state.get("route_complete"):
        keys = {"SPACE"}
        guard = "route complete"
    elif center < STOP_DISTANCE_M or side < SIDE_STOP_DISTANCE_M or vehicle_in_path < VEHICLE_STOP_DISTANCE_M:
        # Blocked ahead: no forward throttle. A slow reverse is allowed only when
        # nearly stopped with a clear rear; otherwise brake.
        keys.discard("W")
        if "S" in keys and abs(signed_speed) < 2.0 and rear >= REVERSE_STOP_DISTANCE_M:
            guard = "blocked ahead; reversing"
        else:
            keys.discard("S")
            keys.add("SPACE")
            guard = "blocked ahead"

    if "S" in keys and rear < REVERSE_STOP_DISTANCE_M:
        keys.discard("S")
        keys.add("SPACE")
        guard = guard or "obstacle behind"

    if signed_speed > MAX_FORWARD_SPEED_KPH:
        keys.discard("W")
    if -signed_speed > MAX_REVERSE_SPEED_KPH:
        keys.discard("S")

    return keys, guard


def _extract_output_text(result):
    for item in result.get("output", []):
        if item.get("type") != "message":
            continue
        for content in item.get("content", []):
            if content.get("type") == "output_text" and content.get("text"):
                return content["text"]
            if content.get("type") == "refusal":
                raise RuntimeError(f"Model refused: {content.get('refusal', '')[:200]}")
    return result.get("output_text")


def provider_min_interval_s():
    """Minimum seconds between /drive requests that the active provider tolerates."""
    if _min_interval_override:
        return max(0.0, float(_min_interval_override))
    preset = FREE_PROVIDERS.get(DRIVE_LLM_PROVIDER)
    return preset["min_interval_s"] if preset else 0.0


def request_llm_drive(state, image_jpeg=None):
    compact_state = _compact(state)
    compact_state["camera_image_attached"] = image_jpeg is not None
    if DRIVE_LLM_PROVIDER in FREE_PROVIDERS:
        command, model = _request_compat_command(compact_state, FREE_PROVIDERS[DRIVE_LLM_PROVIDER], image_jpeg=image_jpeg)
    elif DRIVE_LLM_PROVIDER == "openai":
        command, model = _request_openai_command(compact_state, image_jpeg=image_jpeg)
    elif DRIVE_LLM_PROVIDER == "anthropic":
        command, model = _request_claude_command(compact_state, image_jpeg=image_jpeg)
    else:
        names = ", ".join([*FREE_PROVIDERS, "anthropic", "openai"])
        raise DriveConfigError(f"Unknown DRIVE_LLM_PROVIDER '{DRIVE_LLM_PROVIDER}'; use one of: {names}.")

    keys, guard = apply_safety_guards(_normalize_keys(command.get("keys")), state)
    reason = str(command.get("reason", ""))[:180]
    if guard:
        reason = f"[guard: {guard}] {reason}"

    return {
        "keys": sorted(keys),
        "has_targets": True,
        "target_speed_kph": _target_speed(command, keys, state),
        "lane": command.get("lane") if command.get("lane") in ("keep", "inner", "outer") else "keep",
        "vision": image_jpeg is not None,
        "reason": reason,
        "model": model,
        "min_interval_s": provider_min_interval_s(),
    }


def _target_speed(command, keys, state):
    """Speed the model wants, clamped to the low-speed envelope; 0 when braking or done."""
    if "SPACE" in keys or state.get("route_complete"):
        return 0.0
    try:
        speed = float(command.get("target_speed_kph", MAX_FORWARD_SPEED_KPH))
    except (TypeError, ValueError):
        speed = MAX_FORWARD_SPEED_KPH
    if speed != speed:  # NaN
        speed = MAX_FORWARD_SPEED_KPH
    return round(min(max(speed, 0.0), MAX_FORWARD_SPEED_KPH), 1)


def _normalize_keys(raw_keys):
    """Coerce a model's keys field to a list of upper-case key names.

    Small models sometimes return "SPACE" instead of ["SPACE"]; iterating that
    string would yield S/P/A/C/E, so a bare string is wrapped first.
    """
    if isinstance(raw_keys, str):
        raw_keys = [raw_keys]
    if not isinstance(raw_keys, list):
        return []
    return [key.strip().upper() for key in raw_keys if isinstance(key, str)]


def _compact(value):
    """Round floats so the state costs fewer tokens (free tiers meter tokens per minute)."""
    if isinstance(value, float):
        return round(value, 2)
    if isinstance(value, list):
        return [_compact(item) for item in value]
    if isinstance(value, dict):
        return {key: _compact(item) for key, item in value.items()}
    return value


def _parse_command(output_text):
    text = output_text.strip()
    # Some models wrap JSON in markdown fences or add a sentence around it.
    start, end = text.find("{"), text.rfind("}")
    if start != -1 and end > start:
        text = text[start:end + 1]
    try:
        command = json.loads(text)
    except json.JSONDecodeError as error:
        raise RuntimeError(f"Model returned invalid JSON: {output_text[:200]}") from error
    if not isinstance(command, dict):
        raise RuntimeError(f"Model returned non-object JSON: {output_text[:200]}")
    return command


def _state_text(state):
    return json.dumps(state, separators=(",", ":"))


def _image_b64(image_jpeg):
    return base64.b64encode(image_jpeg).decode("ascii")


def _compat_user_content(state, image_jpeg):
    if image_jpeg is None:
        return _state_text(state)
    return [
        {"type": "text", "text": _state_text(state)},
        {"type": "image_url", "image_url": {"url": "data:image/jpeg;base64," + _image_b64(image_jpeg)}},
    ]


def _claude_user_content(state, image_jpeg):
    if image_jpeg is None:
        return _state_text(state)
    return [
        {"type": "image", "source": {"type": "base64", "media_type": "image/jpeg", "data": _image_b64(image_jpeg)}},
        {"type": "text", "text": _state_text(state)},
    ]


def _openai_input(state, image_jpeg):
    if image_jpeg is None:
        return _state_text(state)
    return [{
        "role": "user",
        "content": [
            {"type": "input_text", "text": _state_text(state)},
            {"type": "input_image", "image_url": "data:image/jpeg;base64," + _image_b64(image_jpeg)},
        ],
    }]


_rate_limit_lock = threading.Lock()
# Back-off deadline per provider label (time.monotonic()): one provider's 429 must not block another.
_rate_limited_until = {}


def rate_limit_wait(label=None):
    """Seconds until `label` (or any provider, if None) may be called again."""
    with _rate_limit_lock:
        deadlines = [_rate_limited_until.get(label, 0.0)] if label else list(_rate_limited_until.values()) or [0.0]
    return max(0.0, max(deadlines) - time.monotonic())


def _request_compat_command(state, preset, task=None, image_jpeg=None):
    task = task or DRIVE_TASK
    """Call an OpenAI-compatible Chat Completions endpoint (Ollama, Groq, Gemini)."""
    label = preset["label"]

    with _rate_limit_lock:
        wait = _rate_limited_until.get(label, 0.0) - time.monotonic()
    if wait > 0:
        # Don't spend quota while the provider has told us to back off.
        raise RuntimeError(f"{label} rate limit; retrying in {wait:.0f} s")

    headers = {"Content-Type": "application/json", "User-Agent": HTTP_USER_AGENT}
    if preset["key_env"]:
        api_key = os.getenv(preset["key_env"])
        if not api_key:
            raise DriveConfigError(f"{preset['key_env']} is not set in the DetectionServer environment.")
        headers["Authorization"] = f"Bearer {api_key}"

    payload = {
        "model": preset["model"],
        "messages": [
            {"role": "system", "content": task.instructions},
            {"role": "user", "content": _compat_user_content(state, image_jpeg)},
        ],
        "temperature": 0.2,
        "max_tokens": FREE_DRIVE_MAX_TOKENS,
    }
    reasoning_effort = _reasoning_effort_override or preset.get("reasoning_effort", "")
    if reasoning_effort and reasoning_effort != "none":
        payload["reasoning_effort"] = reasoning_effort
    json_mode = _json_mode_override or preset["json_mode"]
    if json_mode == "json_schema":
        payload["response_format"] = {
            "type": "json_schema",
            "json_schema": {"name": task.name, "strict": True, "schema": task.schema},
        }
    elif json_mode == "json_object":
        payload["response_format"] = {"type": "json_object"}

    request = urllib.request.Request(
        f"{preset['base_url'].rstrip('/')}/chat/completions",
        data=json.dumps(payload).encode("utf-8"),
        headers=headers,
        method="POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=preset["timeout_s"]) as response:
            result = json.loads(response.read().decode("utf-8"))
    except urllib.error.HTTPError as error:
        detail = error.read().decode("utf-8", errors="replace")[:400]
        if error.code == 429:
            try:
                retry_after = float(error.headers.get("retry-after", "10"))
            except ValueError:
                retry_after = 10.0
            with _rate_limit_lock:
                _rate_limited_until[label] = time.monotonic() + min(max(retry_after, 1.0), 120.0)
            raise RuntimeError(f"{label} free-tier rate limit hit; backing off {retry_after:.0f} s: {detail[:200]}") from error
        if error.code == 403 and "1010" in detail:
            raise DriveConfigError(
                f"{label} blocked the request at its firewall (Cloudflare 1010), not a key problem: {detail}"
            ) from error
        if error.code in (401, 403):
            raise DriveConfigError(f"{label} rejected the API key (HTTP {error.code}): {detail}") from error
        if error.code == 404:
            raise DriveConfigError(f"{label} model '{preset['model']}' not found (HTTP 404): {detail}") from error
        raise RuntimeError(f"{label} HTTP {error.code}: {detail}") from error
    except urllib.error.URLError as error:
        if isinstance(error.reason, TimeoutError):
            raise RuntimeError(f"{label} timed out after {preset['timeout_s']:.0f} s") from error
        if DRIVE_LLM_PROVIDER == "ollama":
            raise DriveConfigError(
                f"Cannot reach Ollama at {preset['base_url']}; install it and run `ollama serve`."
            ) from error
        raise RuntimeError(f"{label} connection failed: {error.reason}") from error
    except TimeoutError as error:
        raise RuntimeError(f"{label} timed out after {preset['timeout_s']:.0f} s") from error

    choices = result.get("choices") or []
    if not choices:
        raise RuntimeError(f"{label} returned no choices.")
    choice = choices[0]
    if choice.get("finish_reason") == "length":
        raise RuntimeError(f"{label} hit max_tokens; raise FREE_DRIVE_MAX_TOKENS.")
    output_text = (choice.get("message") or {}).get("content")
    if not output_text:
        raise RuntimeError(f"{label} returned no driving command.")
    return _parse_command(output_text), result.get("model") or preset["model"]


_claude_client = None


def _get_claude_client():
    global _claude_client
    if _claude_client is None:
        # No SDK retries: a late command is useless, and Unity brakes on staleness.
        _claude_client = anthropic.Anthropic(timeout=CLAUDE_DRIVE_TIMEOUT_SECONDS, max_retries=0)
    return _claude_client


def _request_claude_command(state, task=None, image_jpeg=None):
    task = task or DRIVE_TASK
    if anthropic is None:
        raise DriveConfigError("The 'anthropic' package is not installed; run: pip install anthropic")
    try:
        response = _get_claude_client().beta.messages.create(
            model=CLAUDE_DRIVE_MODEL,
            max_tokens=CLAUDE_DRIVE_MAX_TOKENS,
            # If a safety classifier declines, re-serve on Anthropic's recommended fallback model.
            betas=["server-side-fallback-2026-07-01"],
            fallbacks="default",
            system=task.instructions,
            messages=[{"role": "user", "content": _claude_user_content(state, image_jpeg)}],
            output_config={
                "effort": CLAUDE_DRIVE_EFFORT,
                "format": {"type": "json_schema", "schema": task.schema},
            },
        )
    except anthropic.AuthenticationError as error:
        raise DriveConfigError(
            "Claude API rejected the credentials; set ANTHROPIC_API_KEY in the DetectionServer environment."
        ) from error
    except anthropic.NotFoundError as error:
        raise DriveConfigError(f"Claude model '{CLAUDE_DRIVE_MODEL}' not found: {error.message}") from error
    except anthropic.APIStatusError as error:
        raise RuntimeError(f"Claude API HTTP {error.status_code}: {error.message}") from error
    except anthropic.APIConnectionError as error:
        raise RuntimeError(f"Claude API connection failed or timed out: {error}") from error
    except anthropic.AnthropicError as error:
        raise DriveConfigError(f"Claude client is not configured: {error}") from error
    except TypeError as error:
        # The SDK raises TypeError before sending when no credentials resolve.
        if "authentication method" not in str(error):
            raise
        raise DriveConfigError(
            "No Claude credentials found; set ANTHROPIC_API_KEY in the DetectionServer environment."
        ) from error

    if response.stop_reason == "refusal":
        raise RuntimeError("Claude declined to produce a driving command (refusal).")
    if response.stop_reason == "max_tokens":
        raise RuntimeError("Claude hit max_tokens; raise CLAUDE_DRIVE_MAX_TOKENS or lower CLAUDE_DRIVE_EFFORT.")

    output_text = next((block.text for block in response.content if block.type == "text"), None)
    if not output_text:
        raise RuntimeError("Claude returned no structured driving command.")
    return _parse_command(output_text), response.model


def _request_openai_command(state, task=None, image_jpeg=None):
    task = task or DRIVE_TASK
    api_key = os.getenv("OPENAI_API_KEY")
    if not api_key:
        raise DriveConfigError("OPENAI_API_KEY is not set in the DetectionServer environment.")

    payload = {
        "model": OPENAI_DRIVE_MODEL,
        "store": False,
        "instructions": task.instructions,
        "input": _openai_input(state, image_jpeg),
        "text": {
            "format": {
                "type": "json_schema",
                "name": task.name,
                "strict": True,
                "schema": task.schema,
            }
        },
        "max_output_tokens": OPENAI_DRIVE_MAX_OUTPUT_TOKENS,
    }
    if OPENAI_DRIVE_REASONING_EFFORT:
        payload["reasoning"] = {"effort": OPENAI_DRIVE_REASONING_EFFORT}

    request = urllib.request.Request(
        OPENAI_RESPONSES_URL,
        data=json.dumps(payload).encode("utf-8"),
        headers={
            "Authorization": f"Bearer {api_key}",
            "Content-Type": "application/json",
            "User-Agent": HTTP_USER_AGENT,
        },
        method="POST",
    )

    try:
        with urllib.request.urlopen(request, timeout=OPENAI_DRIVE_TIMEOUT_SECONDS) as response:
            result = json.loads(response.read().decode("utf-8"))
    except urllib.error.HTTPError as error:
        detail = error.read().decode("utf-8", errors="replace")[:600]
        raise RuntimeError(f"OpenAI API HTTP {error.code}: {detail}") from error

    if result.get("status") == "incomplete":
        why = (result.get("incomplete_details") or {}).get("reason", "unknown")
        raise RuntimeError(
            f"OpenAI response incomplete ({why}); raise OPENAI_DRIVE_MAX_OUTPUT_TOKENS "
            "or lower OPENAI_DRIVE_REASONING_EFFORT."
        )

    output_text = _extract_output_text(result)
    if not output_text:
        raise RuntimeError("OpenAI returned no structured driving command.")
    return _parse_command(output_text), OPENAI_DRIVE_MODEL
