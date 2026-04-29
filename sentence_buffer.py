import re
from typing import AsyncIterator

END_PUNCTUATIONS = [".", "!", "?", "。", "！", "？", "...", "。。。"]
COMMAS = [",", "，", "、", ";", "；"]
ABBREVIATIONS = [
    "Mr.", "Mrs.", "Dr.", "Prof.", "Inc.", "Ltd.",
    "Jr.", "Sr.", "e.g.", "i.e.", "vs.", "St.", "Rd.",
]

# Pre-built regex: matches text ending at any END_PUNCTUATION character
_PUNCT_CHARS = re.escape("".join(dict.fromkeys("".join(END_PUNCTUATIONS))))
_SENTENCE_RE = re.compile(rf".*?[{_PUNCT_CHARS}]", re.DOTALL)


def _contains_end_punct(text: str) -> bool:
    return any(p in text for p in END_PUNCTUATIONS)


def _contains_comma(text: str) -> bool:
    return any(c in text for c in COMMAS)


def _segment_by_regex(text: str) -> tuple[list[str], str]:
    """Extract all complete sentences; return (sentences, leftover)."""
    complete = []
    remaining = text
    while remaining:
        m = _SENTENCE_RE.match(remaining)
        if not m:
            break
        candidate = m.group(0).strip()
        # Advance past this match regardless (avoids infinite loop on abbreviations)
        remaining = remaining[m.end():].lstrip()
        if any(candidate.endswith(a) for a in ABBREVIATIONS):
            # Treat abbreviation as part of the next sentence fragment
            remaining = candidate + " " + remaining
            break
        if candidate:
            complete.append(candidate)
    return complete, remaining


async def stream_sentences(
    token_stream: AsyncIterator[str],
) -> AsyncIterator[str]:
    """
    Consume a stream of LLM tokens and yield TTS-ready sentences.

    - Faster first response: if the first sentence hasn't ended yet but a
      comma arrives, split there and yield the fragment immediately.
    - Standard boundary detection: yield on sentence-ending punctuation.
    - Flush: yield whatever remains when the token stream ends.
    """
    buffer = ""
    is_first = True

    async for token in token_stream:
        buffer += token

        # Faster first response: comma-split before any end punctuation arrives
        if is_first and _contains_comma(buffer) and not _contains_end_punct(buffer):
            for c in COMMAS:
                if c in buffer:
                    parts = buffer.split(c, 1)
                    sentence = (parts[0].strip() + c).strip()
                    if sentence:
                        yield sentence
                        is_first = False
                        buffer = parts[1].strip()
                    break

        # Standard sentence boundary detection
        if _contains_end_punct(buffer):
            sentences, buffer = _segment_by_regex(buffer)
            if sentences:
                is_first = False
                for s in sentences:
                    if s.strip():
                        yield s

    # Flush remaining text (incomplete sentence at end of stream)
    if buffer.strip():
        yield buffer.strip()
