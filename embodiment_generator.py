"""
Rule-based embodiment generator for Nyx-Server.

Adapted from src/open_llm_vtuber/agent/embodiment_generator.py.
Simplified signature: takes a plain raw sentence string instead of
SentenceWithTags / DisplayText objects.  Logic and constants are otherwise
identical to the upstream implementation.

Bracket tags in the raw LLM output ([happy], [sad], etc.) drive affect;
lexical patterns on the clean text drive stance, gaze, and gesture.
"""

from __future__ import annotations

import logging
import re
from typing import Any

from embodiment_types import (
    EmbodimentAffect,
    EmbodimentCommand,
    EmbodimentGaze,
    EmbodimentGesture,
    EmbodimentPolicy,
    EmbodimentStance,
    EmbodimentTiming,
    GestureName,
)

logger = logging.getLogger(__name__)

# ---------------------------------------------------------------------------
# Lexical pattern matchers (operate on clean text — brackets stripped)
# ---------------------------------------------------------------------------

QUESTION_RE = re.compile(
    r"\?|^(what|why|how|when|where|who|which|could|would|should|do|does|did|is|are|can)\b",
    re.IGNORECASE,
)
REFLECTIVE_RE = re.compile(
    r"\b(i think|maybe|it seems|probably|i wonder|perhaps|it feels like|my sense is)\b",
    re.IGNORECASE,
)
AGREEMENT_RE = re.compile(
    r"\b(yes|yeah|yep|right|exactly|that should work|sounds good|makes sense)\b",
    re.IGNORECASE,
)
UNCERTAIN_RE = re.compile(
    r"\b(not sure|uncertain|hard to say|might be|could be|I don't know)\b",
    re.IGNORECASE,
)
WARM_RE = re.compile(
    r"\b(nice|good|glad|happy to|thank you|thanks|lovely|funny|heh|haha)\b",
    re.IGNORECASE,
)
EXPLAINING_RE = re.compile(
    r"\b(first|second|because|so the|this means|in practice|for example)\b",
    re.IGNORECASE,
)

# ---------------------------------------------------------------------------
# Bracket-tag affect map  (operates on raw text — brackets intact)
# Extended beyond upstream to cover tags Nyx commonly emits.
# ---------------------------------------------------------------------------

BRACKET_TAG_RE = re.compile(r"\[([a-zA-Z0-9_-]+)\]")

TAG_AFFECT_MAP: dict[str, str] = {
    # upstream entries
    "joy": "warm",
    "smirk": "amused",
    "love": "warm",
    "surprise": "surprised",
    "surprised": "surprised",
    "sad": "sad",
    "sadness": "sad",
    "angry": "angry",
    "anger": "angry",
    "neutral": "composed",
    "confused": "confused",
    "thinking": "focused",
    "fear": "concerned",
    "disgust": "concerned",
    "shy": "warm",
    "awkward": "confused",
    # extended for Nyx
    "happy": "warm",
    "blush": "warm",
    "tease": "amused",
    "playful": "amused",
    "excited": "surprised",
    "worry": "concerned",
    "hurt": "sad",
    "serious": "focused",
}

NON_NEUTRAL_TAGS = {
    tag for tag, affect in TAG_AFFECT_MAP.items() if affect != "composed"
}

TAG_MIN_INTENSITY: dict[str, float] = {
    "joy": 0.58,
    "smirk": 0.55,
    "love": 0.58,
    "surprise": 0.62,
    "surprised": 0.62,
    "sad": 0.58,
    "sadness": 0.58,
    "angry": 0.62,
    "anger": 0.62,
    "confused": 0.55,
    "thinking": 0.50,
    "fear": 0.58,
    "disgust": 0.55,
    "shy": 0.55,
    "awkward": 0.55,
    "happy": 0.55,
    "blush": 0.52,
    "tease": 0.55,
    "playful": 0.55,
    "excited": 0.62,
    "worry": 0.55,
    "hurt": 0.55,
    "serious": 0.50,
}

# ---------------------------------------------------------------------------
# Internal helpers
# ---------------------------------------------------------------------------

_STRIP_BRACKET_RE = re.compile(r"\[.*?\]")


def _strip_brackets(text: str) -> str:
    return re.sub(r"\s+", " ", _STRIP_BRACKET_RE.sub("", text)).strip()


def _extract_affect_tag(raw_text: str) -> tuple[str, str] | None:
    """Return (tag, affect) for the first non-neutral tag, or the first neutral tag."""
    neutral_tag: str | None = None
    for match in BRACKET_TAG_RE.finditer(raw_text):
        tag = match.group(1).lower()
        if tag not in TAG_AFFECT_MAP:
            continue
        if tag in NON_NEUTRAL_TAGS:
            return tag, TAG_AFFECT_MAP[tag]
        neutral_tag = neutral_tag or tag
    if neutral_tag:
        return neutral_tag, TAG_AFFECT_MAP[neutral_tag]
    return None


def _get_default(config: Any, field_name: str, fallback: str) -> str:
    defaults = getattr(config, "defaults", None)
    return getattr(defaults, field_name, fallback)


def _get_policy(config: Any, field_name: str, fallback: Any) -> Any:
    policy = getattr(config, "policy", None)
    return getattr(policy, field_name, fallback)


def _is_enabled(config: Any) -> bool:
    return bool(
        config
        and getattr(config, "enabled", False)
        and getattr(config, "attach_to_payload", True)
        and getattr(config, "generator", "rule_based") == "rule_based"
    )


# ---------------------------------------------------------------------------
# Public API
# ---------------------------------------------------------------------------


def generate_embodiment(raw_sentence: str, config: Any = None) -> EmbodimentCommand | None:
    """
    Generate a conservative, renderer-agnostic embodiment command.

    Args:
        raw_sentence: Raw LLM output including any bracket tags like [happy].
        config:       EmbodimentSettings instance (or any object with matching
                      attributes).  Must have enabled=True for generation to run.

    Returns:
        EmbodimentCommand, or None if disabled / empty / error.
    """
    if not _is_enabled(config):
        logger.debug("Embodiment generation skipped (disabled in config).")
        return None

    try:
        stripped = raw_sentence.strip()
        if not stripped:
            logger.debug("Embodiment omitted: empty sentence.")
            return None

        # Bracket tags are read from raw text; lexical patterns from clean text.
        clean = _strip_brackets(stripped)

        density = _get_policy(config, "gesture_density", "low")
        gestures_allowed = density != "none"

        affect = _get_default(config, "affect_primary", "composed")
        stance = _get_default(config, "stance_mode", "attentive")
        posture = _get_default(config, "posture_bias", "neutral")
        gaze = _get_default(config, "gaze_target", "user")
        gesture = GestureName.NONE.value
        intensity = 0.0
        speed = 0.5
        duration_ms = 760
        engagement = 0.75
        wander = 0.08

        affect_tag = _extract_affect_tag(stripped)
        if affect_tag:
            tag, affect = affect_tag
            stance = "attentive"
            gaze = "user"
            intensity = max(intensity, TAG_MIN_INTENSITY.get(tag, 0.55))
            logger.debug(f"[embodiment] tag [{tag}] → affect={affect!r}")
        elif QUESTION_RE.search(clean):
            affect = "curious"
            stance = "attentive"
            posture = "forward"
            gaze = "user"
            if gestures_allowed:
                gesture = GestureName.HEAD_TILT_SMALL.value
                intensity = 0.32
                speed = 0.55
                duration_ms = 900
        elif REFLECTIVE_RE.search(clean):
            affect = "thoughtful"
            stance = "thinking"
            gaze = "internal"
            engagement = 0.55
            wander = 0.10
            if gestures_allowed:
                gesture = GestureName.LOOK_ASIDE_BRIEF.value
                intensity = 0.26
                speed = 0.45
                duration_ms = 850
        elif UNCERTAIN_RE.search(clean):
            affect = "uncertain"
            stance = "thinking"
            gaze = "away"
            engagement = 0.48
            wander = 0.12
            if gestures_allowed and density == "medium":
                gesture = GestureName.LOOK_ASIDE_BRIEF.value
                intensity = 0.22
                speed = 0.42
                duration_ms = 780
        elif AGREEMENT_RE.search(clean):
            affect = "warm"
            stance = "attentive"
            gaze = "user"
            if gestures_allowed:
                gesture = GestureName.MICRO_NOD.value
                intensity = 0.24
                speed = 0.58
                duration_ms = 620
        elif WARM_RE.search(clean):
            affect = "warm"
            stance = "attentive"
            gaze = "user"
            engagement = 0.80
        elif EXPLAINING_RE.search(clean):
            affect = "attentive"
            stance = "explaining"
            gaze = "user"

        command = EmbodimentCommand(
            character_id=getattr(config, "character_id", None),
            affect=EmbodimentAffect(primary=affect, intensity=max(0.28, intensity)),
            stance=EmbodimentStance(
                mode=stance,
                posture_bias=posture,
                composure=0.82 if affect != "uncertain" else 0.68,
            ),
            gesture=EmbodimentGesture(
                name=gesture,
                intensity=intensity,
                speed=speed,
                duration_ms=duration_ms,
                interruptible=True,
            ),
            gaze=EmbodimentGaze(
                target=gaze,
                engagement=engagement,
                offset_x=0.0,
                offset_y=0.0,
                wander=wander,
            ),
            timing=EmbodimentTiming(start_anchor="speech_start"),
            policy=EmbodimentPolicy(
                priority=1,
                return_to_baseline=_get_policy(config, "return_to_baseline", True),
                allow_fallback=_get_policy(config, "allow_fallback", True),
            ),
        ).normalized(config)

        logger.info(
            f"[embodiment] affect={command.affect.primary!r} "
            f"gesture={command.gesture.name!r} "
            f"gaze={command.gaze.target!r} "
            f"intensity={command.affect.intensity:.2f}"
        )
        if getattr(config, "debug", False):
            logger.debug(f"[embodiment] full command: {command.to_dict()}")

        return command

    except Exception as exc:
        logger.warning(f"[embodiment] generation failed, omitting: {exc}")
        return None
