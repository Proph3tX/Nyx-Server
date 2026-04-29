import base64
import io
import logging

from pydub import AudioSegment
from pydub.utils import make_chunks

logger = logging.getLogger(__name__)

CHUNK_MS = 20
SPEAKER_NAME = "Nyx"


def _get_volumes(audio: AudioSegment) -> list[float]:
    chunks = make_chunks(audio, CHUNK_MS)
    volumes = [chunk.rms for chunk in chunks]
    if not volumes:
        return []
    max_vol = max(volumes)
    if max_vol == 0:
        return [0.0] * len(volumes)
    return [v / max_vol for v in volumes]


def build_audio_payload(
    wav_bytes: bytes,
    display_text: str,
    embodiment: dict | None = None,
    speaker_name: str = SPEAKER_NAME,
) -> dict | None:
    """
    Convert raw WAV bytes + sentence text into the JSON payload shape
    expected by Unity's audio driver.

    Returns None (and logs a warning) when wav_bytes is empty or cannot be
    decoded as a valid RIFF WAV — callers must not send a None payload to Unity.

    The ``embodiment`` dict (already serialized via EmbodimentCommand.to_dict())
    is attached as-is; Unity's embodiment driver reads it alongside audio.
    Pass None to omit the field entirely (Unity drivers must tolerate absence).
    """
    if not wav_bytes:
        logger.warning(
            "[audio] dropping empty WAV payload: text=%r", display_text[:80]
        )
        return None

    try:
        audio = AudioSegment.from_file(io.BytesIO(wav_bytes), format="wav")
        # Re-export to guarantee a clean RIFF WAV header
        clean_wav = audio.export(format="wav").read()
        audio_b64 = base64.b64encode(clean_wav).decode("utf-8")
        volumes = _get_volumes(audio)
    except Exception as exc:
        logger.warning(
            "[audio] dropping invalid WAV payload: text=%r — %s",
            display_text[:80],
            exc,
        )
        return None

    return {
        "type": "audio",
        "audio": audio_b64,
        "display_text": {
            "text": display_text,
            "name": speaker_name,
            "avatar": None,
        },
        "actions": None,
        "volumes": volumes,
        "embodiment": embodiment,
    }
