"""
Text sanitation helpers for the Nyx-Server TTS/display pipeline.

All three functions are pure (no side effects) and safe to call on any string.

Sanitation order matters:
  1. embodiment_generator receives the raw sentence (bracket tags intact)
  2. clean_for_display  → browser transcript (tags stripped, emojis kept)
  3. clean_for_tts      → Azure TTS text    (tags + emojis + stage directions stripped)
  4. should_speak       → gate before submitting to TTS
"""

import re

# [happy], [smirk], [neutral] — allow letters, digits, spaces inside brackets
_BRACKET_TAG_RE = re.compile(r"\[[\w ]+\]")

# <think>, <br/>, etc.
_XML_TAG_RE = re.compile(r"<[^>]+>", re.DOTALL)

# *sighs softly*, *nods* — asterisk stage directions
_ASTERISK_ACTION_RE = re.compile(r"\*[^*]+\*", re.DOTALL)

# (tilts head), (a slight pause), (looks away) — parenthetical stage directions.
# Limited to 120 chars so genuine parenthetical grammar "(see note 3)" is also stripped,
# which is acceptable for a spoken VTuber context.
_PAREN_ACTION_RE = re.compile(r"\([^)]{0,120}\)")

# Emoji and pictograph ranges.  Covers the vast majority of Unicode emoji including
# emoticons, misc symbols, transport, supplemental, flags, zero-width joiners, and
# variation selectors that would produce silence or garbage in Azure TTS.
_EMOJI_RE = re.compile(
    "["
    "\U0001F600-\U0001F64F"   # Emoticons
    "\U0001F300-\U0001F5FF"   # Misc symbols & pictographs
    "\U0001F680-\U0001F6FF"   # Transport & map
    "\U0001F700-\U0001F77F"   # Alchemical symbols
    "\U0001F780-\U0001F7FF"   # Geometric shapes extended
    "\U0001F800-\U0001F8FF"   # Supplemental arrows-C
    "\U0001F900-\U0001F9FF"   # Supplemental symbols & pictographs
    "\U0001FA00-\U0001FA6F"   # Chess symbols
    "\U0001FA70-\U0001FAFF"   # Symbols & pictographs extended-A
    "\U00002702-\U000027B0"   # Dingbats (partial)
    "\U00002600-\U000026FF"   # Misc symbols (sun, moon, stars, etc.)
    "\U0001F1E0-\U0001F1FF"   # Regional indicator symbols (flag sequences)
    "\U0000200D"              # Zero-width joiner (used in multi-part emoji)
    "\U0000FE0F"              # Variation selector-16 (emoji presentation)
    "]+",
    flags=re.UNICODE,
)

_MULTI_SPACE_RE = re.compile(r"[ \t]+")

# Gate: at least one ASCII letter or digit must remain after cleaning.
_HAS_ALNUM_RE = re.compile(r"[a-zA-Z0-9]")


def clean_for_tts(text: str) -> str:
    """Return text suitable for Azure TTS — no tags, parens, emojis, or whitespace runs."""
    text = _BRACKET_TAG_RE.sub("", text)
    text = _XML_TAG_RE.sub("", text)
    text = _ASTERISK_ACTION_RE.sub("", text)
    text = _PAREN_ACTION_RE.sub("", text)
    text = _EMOJI_RE.sub("", text)
    text = _MULTI_SPACE_RE.sub(" ", text)
    return text.strip()


def clean_for_display(text: str) -> str:
    """Return text suitable for the browser transcript — tags and stage directions stripped,
    emojis preserved for readability."""
    text = _BRACKET_TAG_RE.sub("", text)
    text = _XML_TAG_RE.sub("", text)
    text = _ASTERISK_ACTION_RE.sub("", text)
    text = _PAREN_ACTION_RE.sub("", text)
    text = _MULTI_SPACE_RE.sub(" ", text)
    return text.strip()


def should_speak(text: str) -> bool:
    """Return True only if text contains at least one letter or digit.

    Rejects empty strings, emoji-only chunks, punctuation-only chunks,
    and single-character garbage like ".", "..", ")", "…".
    """
    return bool(text and _HAS_ALNUM_RE.search(text))
