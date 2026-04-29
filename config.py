import os
from pathlib import Path

from dotenv import load_dotenv

load_dotenv(Path(__file__).parent / ".env")

from character_config import CharacterConfig, load_character  # noqa: E402

# ---------------------------------------------------------------------------
# Character
# ---------------------------------------------------------------------------

character: CharacterConfig = load_character(os.getenv("CHARACTER_NAME", "nyx"))


# ---------------------------------------------------------------------------
# Core server settings
# ---------------------------------------------------------------------------


class Settings:
    AZURE_TTS_KEY: str = os.environ["AZURE_TTS_KEY"]
    AZURE_TTS_REGION: str = os.environ["AZURE_TTS_REGION"]
    AZURE_TTS_VOICE: str = os.getenv("AZURE_TTS_VOICE", "en-US-AvaMultilingualNeural")
    LLM_API_URL: str = os.getenv("LLM_API_URL", "http://localhost:1234/v1")
    LLM_MODEL: str = os.getenv("LLM_MODEL", "")


settings = Settings()


# ---------------------------------------------------------------------------
# Embodiment configuration
# Precedence for each value: env var → characters/nyx.yaml → hardcoded default
# ---------------------------------------------------------------------------

_emb_yaml: dict = character.embodiment
_emb_defaults: dict = _emb_yaml.get("defaults") or {}
_emb_policy: dict = _emb_yaml.get("policy") or {}


def _e_str(env: str, yaml_val, fallback: str) -> str:
    v = os.getenv(env)
    if v is not None:
        return v
    if yaml_val is not None:
        return str(yaml_val)
    return fallback


def _e_bool(env: str, yaml_val, fallback: bool) -> bool:
    v = os.getenv(env)
    if v is not None:
        return v.lower() == "true"
    if yaml_val is not None:
        return bool(yaml_val)
    return fallback


def _e_float(env: str, yaml_val, fallback: float) -> float:
    v = os.getenv(env)
    if v is not None:
        return float(v)
    if yaml_val is not None:
        return float(yaml_val)
    return fallback


class _EmbodimentDefaults:
    affect_primary: str = _e_str(
        "EMBODIMENT_AFFECT_PRIMARY", _emb_defaults.get("affect_primary"), "composed"
    )
    stance_mode: str = _e_str(
        "EMBODIMENT_STANCE_MODE", _emb_defaults.get("stance_mode"), "attentive"
    )
    posture_bias: str = _e_str(
        "EMBODIMENT_POSTURE_BIAS", _emb_defaults.get("posture_bias"), "neutral"
    )
    gaze_target: str = _e_str(
        "EMBODIMENT_GAZE_TARGET", _emb_defaults.get("gaze_target"), "user"
    )


class _EmbodimentPolicy:
    gesture_density: str = _e_str(
        "EMBODIMENT_GESTURE_DENSITY", _emb_policy.get("gesture_density"), "low"
    )
    allow_screen_gaze: bool = _e_bool(
        "EMBODIMENT_ALLOW_SCREEN_GAZE", _emb_policy.get("allow_screen_gaze"), False
    )
    allow_fallback: bool = _e_bool(
        "EMBODIMENT_ALLOW_FALLBACK", _emb_policy.get("allow_fallback"), True
    )
    return_to_baseline: bool = _e_bool(
        "EMBODIMENT_RETURN_TO_BASELINE", _emb_policy.get("return_to_baseline"), True
    )
    max_gesture_intensity: float = _e_float(
        "EMBODIMENT_MAX_GESTURE_INTENSITY", _emb_policy.get("max_gesture_intensity"), 0.55
    )
    max_gaze_wander: float = _e_float(
        "EMBODIMENT_MAX_GAZE_WANDER", _emb_policy.get("max_gaze_wander"), 0.18
    )


class EmbodimentSettings:
    enabled: bool = _e_bool(
        "EMBODIMENT_ENABLED", _emb_yaml.get("enabled"), True
    )
    attach_to_payload: bool = _e_bool(
        "EMBODIMENT_ATTACH_TO_PAYLOAD", _emb_yaml.get("attach_to_payload"), True
    )
    generator: str = _e_str(
        "EMBODIMENT_GENERATOR", _emb_yaml.get("generator"), "rule_based"
    )
    character_id: str = _e_str(
        "EMBODIMENT_CHARACTER_ID", None, character.character_name.lower()
    )
    debug: bool = _e_bool(
        "EMBODIMENT_DEBUG", _emb_yaml.get("debug"), False
    )
    defaults: _EmbodimentDefaults = _EmbodimentDefaults()
    policy: _EmbodimentPolicy = _EmbodimentPolicy()


embodiment_settings = EmbodimentSettings()
