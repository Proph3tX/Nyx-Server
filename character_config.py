from __future__ import annotations

import logging
from dataclasses import dataclass, field
from pathlib import Path

logger = logging.getLogger(__name__)

_CHARACTERS_DIR = Path(__file__).parent / "characters"
_FALLBACK_PROMPT_FILE = Path(__file__).parent / "system_prompt.txt"


@dataclass
class CharacterConfig:
    character_name: str = "Nyx"
    human_name: str = "User"
    persona_prompt: str = ""
    embodiment: dict = field(default_factory=dict)


def load_character(name: str) -> CharacterConfig:
    yaml_path = _CHARACTERS_DIR / f"{name}.yaml"
    if not yaml_path.exists():
        logger.warning("[character] %s not found; falling back to system_prompt.txt", yaml_path)
        return _fallback_config()
    try:
        import yaml

        with open(yaml_path, encoding="utf-8") as f:
            data = yaml.safe_load(f) or {}
        cc = data.get("character_config") or {}
        persona_prompt = (cc.get("persona_prompt") or "").strip()
        character_name = (cc.get("character_name") or "Nyx").strip()
        human_name = (cc.get("human_name") or "User").strip()
        embodiment = cc.get("embodiment") or {}
        if not persona_prompt:
            logger.warning(
                "[character] %s has no persona_prompt; using system_prompt.txt", yaml_path.name
            )
            persona_prompt = _read_fallback_prompt()
        logger.info(
            "[character] loaded '%s': character_name=%r prompt_len=%d embodiment_keys=%s",
            yaml_path.name,
            character_name,
            len(persona_prompt),
            list(embodiment.keys()),
        )
        return CharacterConfig(
            character_name=character_name,
            human_name=human_name,
            persona_prompt=persona_prompt,
            embodiment=embodiment,
        )
    except Exception as exc:
        logger.error("[character] failed to load %s: %r; using fallback", yaml_path, exc)
        return _fallback_config()


def _fallback_config() -> CharacterConfig:
    return CharacterConfig(persona_prompt=_read_fallback_prompt())


def _read_fallback_prompt() -> str:
    if _FALLBACK_PROMPT_FILE.exists():
        text = _FALLBACK_PROMPT_FILE.read_text(encoding="utf-8").strip()
        if text:
            logger.info("[character] using system_prompt.txt (%d chars)", len(text))
            return text
    logger.info("[character] no persona_prompt found; system message will be empty")
    return ""
