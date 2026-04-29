"""
Renderer-agnostic embodiment types.

Direct port of src/open_llm_vtuber/agent/embodiment_types.py with loguru
replaced by stdlib logging. Schema and enum values are identical so Unity
drivers expecting the upstream payload shape continue to work.
"""

from __future__ import annotations

import logging
from dataclasses import asdict, dataclass, field
from enum import Enum
from typing import Any

logger = logging.getLogger(__name__)


class AffectPrimary(str, Enum):
    NEUTRAL = "neutral"
    COMPOSED = "composed"
    ATTENTIVE = "attentive"
    CURIOUS = "curious"
    SURPRISED = "surprised"
    THOUGHTFUL = "thoughtful"
    FOCUSED = "focused"
    WARM = "warm"
    AMUSED = "amused"
    CONCERNED = "concerned"
    CONFUSED = "confused"
    SAD = "sad"
    ANGRY = "angry"
    UNCERTAIN = "uncertain"


class StanceMode(str, Enum):
    IDLE = "idle"
    ATTENTIVE = "attentive"
    EXPLAINING = "explaining"
    LISTENING = "listening"
    THINKING = "thinking"


class PostureBias(str, Enum):
    NEUTRAL = "neutral"
    FORWARD = "forward"
    RELAXED = "relaxed"
    RESERVED = "reserved"


class GestureName(str, Enum):
    NONE = "none"
    MICRO_NOD = "micro_nod"
    HEAD_TILT_SMALL = "head_tilt_small"
    LOOK_ASIDE_BRIEF = "look_aside_brief"
    SMALL_HAND_RAISE = "small_hand_raise"
    SMALL_POINT = "small_point"
    SOFT_SHRUG = "soft_shrug"


class GazeTarget(str, Enum):
    USER = "user"
    SCREEN = "screen"
    INTERNAL = "internal"
    AWAY = "away"
    NONE = "none"


class StartAnchor(str, Enum):
    IMMEDIATE = "immediate"
    SPEECH_START = "speech_start"
    SPEECH_MIDPOINT = "speech_midpoint"
    SPEECH_END = "speech_end"


def _enum_value(enum_type: type[Enum], value: Any, default: Enum) -> str:
    try:
        return enum_type(value).value
    except ValueError:
        logger.debug(f"Embodiment validation fallback: {value!r} -> {default.value!r}")
        return default.value


def _clamp(value: Any, minimum: float, maximum: float, default: float) -> float:
    try:
        return max(minimum, min(maximum, float(value)))
    except (TypeError, ValueError):
        logger.debug(f"Embodiment numeric fallback: {value!r} -> {default}")
        return default


def _clamp_int(value: Any, minimum: int, maximum: int, default: int) -> int:
    try:
        return max(minimum, min(maximum, int(value)))
    except (TypeError, ValueError):
        logger.debug(f"Embodiment integer fallback: {value!r} -> {default}")
        return default


@dataclass
class EmbodimentAffect:
    primary: str = AffectPrimary.COMPOSED.value
    secondary: str | None = None
    intensity: float = 0.35

    def normalized(self) -> "EmbodimentAffect":
        return EmbodimentAffect(
            primary=_enum_value(AffectPrimary, self.primary, AffectPrimary.COMPOSED),
            secondary=(
                _enum_value(AffectPrimary, self.secondary, AffectPrimary.NEUTRAL)
                if self.secondary
                else None
            ),
            intensity=_clamp(self.intensity, 0.0, 1.0, 0.35),
        )


@dataclass
class EmbodimentStance:
    mode: str = StanceMode.ATTENTIVE.value
    posture_bias: str = PostureBias.NEUTRAL.value
    composure: float = 0.82

    def normalized(self) -> "EmbodimentStance":
        return EmbodimentStance(
            mode=_enum_value(StanceMode, self.mode, StanceMode.ATTENTIVE),
            posture_bias=_enum_value(PostureBias, self.posture_bias, PostureBias.NEUTRAL),
            composure=_clamp(self.composure, 0.0, 1.0, 0.82),
        )


@dataclass
class EmbodimentGesture:
    name: str = GestureName.NONE.value
    intensity: float = 0.0
    speed: float = 0.5
    duration_ms: int = 800
    interruptible: bool = True

    def normalized(self, max_intensity: float = 0.55) -> "EmbodimentGesture":
        return EmbodimentGesture(
            name=_enum_value(GestureName, self.name, GestureName.NONE),
            intensity=_clamp(self.intensity, 0.0, max_intensity, 0.0),
            speed=_clamp(self.speed, 0.0, 1.0, 0.5),
            duration_ms=_clamp_int(self.duration_ms, 300, 1600, 800),
            interruptible=bool(self.interruptible),
        )


@dataclass
class EmbodimentGaze:
    target: str = GazeTarget.USER.value
    engagement: float = 0.75
    offset_x: float = 0.0
    offset_y: float = 0.0
    wander: float = 0.08

    def normalized(self, max_wander: float = 0.18, allow_screen_gaze: bool = False) -> "EmbodimentGaze":
        target = _enum_value(GazeTarget, self.target, GazeTarget.USER)
        if target == GazeTarget.SCREEN.value and not allow_screen_gaze:
            logger.debug("Embodiment validation fallback: screen gaze -> user")
            target = GazeTarget.USER.value
        return EmbodimentGaze(
            target=target,
            engagement=_clamp(self.engagement, 0.0, 1.0, 0.75),
            offset_x=_clamp(self.offset_x, -1.0, 1.0, 0.0),
            offset_y=_clamp(self.offset_y, -1.0, 1.0, 0.0),
            wander=_clamp(self.wander, 0.0, max_wander, 0.08),
        )


@dataclass
class EmbodimentTiming:
    start_anchor: str = StartAnchor.SPEECH_START.value
    attack_ms: int = 180
    release_ms: int = 600

    def normalized(self) -> "EmbodimentTiming":
        return EmbodimentTiming(
            start_anchor=_enum_value(StartAnchor, self.start_anchor, StartAnchor.SPEECH_START),
            attack_ms=_clamp_int(self.attack_ms, 80, 400, 180),
            release_ms=_clamp_int(self.release_ms, 200, 1000, 600),
        )


@dataclass
class EmbodimentPolicy:
    priority: int = 1
    return_to_baseline: bool = True
    allow_fallback: bool = True

    def normalized(self) -> "EmbodimentPolicy":
        return EmbodimentPolicy(
            priority=_clamp_int(self.priority, 0, 3, 1),
            return_to_baseline=bool(self.return_to_baseline),
            allow_fallback=bool(self.allow_fallback),
        )


@dataclass
class EmbodimentCommand:
    schema_version: str = "1.0"
    source: str = "rule_based"
    character_id: str | None = None
    sequence_hint: str | None = None
    affect: EmbodimentAffect = field(default_factory=EmbodimentAffect)
    stance: EmbodimentStance = field(default_factory=EmbodimentStance)
    gesture: EmbodimentGesture = field(default_factory=EmbodimentGesture)
    gaze: EmbodimentGaze = field(default_factory=EmbodimentGaze)
    timing: EmbodimentTiming = field(default_factory=EmbodimentTiming)
    policy: EmbodimentPolicy = field(default_factory=EmbodimentPolicy)

    def normalized(self, config: Any = None) -> "EmbodimentCommand":
        policy_config = getattr(config, "policy", None)
        max_intensity = _clamp(
            getattr(policy_config, "max_gesture_intensity", 0.55), 0.0, 1.0, 0.55
        )
        max_wander = _clamp(
            getattr(policy_config, "max_gaze_wander", 0.18), 0.0, 1.0, 0.18
        )
        allow_screen_gaze = bool(getattr(policy_config, "allow_screen_gaze", False))
        return EmbodimentCommand(
            schema_version="1.0",
            source=self.source or "rule_based",
            character_id=self.character_id,
            sequence_hint=self.sequence_hint,
            affect=self.affect.normalized(),
            stance=self.stance.normalized(),
            gesture=self.gesture.normalized(max_intensity=max_intensity),
            gaze=self.gaze.normalized(max_wander=max_wander, allow_screen_gaze=allow_screen_gaze),
            timing=self.timing.normalized(),
            policy=self.policy.normalized(),
        )

    def to_dict(self) -> dict[str, Any]:
        return asdict(self.normalized())
