import asyncio
import logging

import azure.cognitiveservices.speech as speechsdk

from config import settings

logger = logging.getLogger(__name__)


def _build_ssml(text: str, voice: str) -> str:
    # Escape XML entities in user text
    text = (
        text.replace("&", "&amp;")
        .replace("<", "&lt;")
        .replace(">", "&gt;")
        .replace('"', "&quot;")
        .replace("'", "&apos;")
    )
    return (
        f'<speak version="1.0" xmlns="http://www.w3.org/2001/10/synthesis" xml:lang="en-US">'
        f'<voice name="{voice}">{text}</voice>'
        f"</speak>"
    )


def _synthesize_sync(text: str) -> bytes:
    config = speechsdk.SpeechConfig(
        subscription=settings.AZURE_TTS_KEY,
        region=settings.AZURE_TTS_REGION,
    )
    config.speech_synthesis_voice_name = settings.AZURE_TTS_VOICE
    config.set_speech_synthesis_output_format(
        speechsdk.SpeechSynthesisOutputFormat.Riff24Khz16BitMonoPcm
    )

    # audio_config=None routes audio to result.audio_data in memory
    synthesizer = speechsdk.SpeechSynthesizer(
        speech_config=config,
        audio_config=None,
    )

    ssml = _build_ssml(text, settings.AZURE_TTS_VOICE)
    result = synthesizer.speak_ssml(ssml)

    if result.reason == speechsdk.ResultReason.SynthesizingAudioCompleted:
        return result.audio_data

    if result.reason == speechsdk.ResultReason.Canceled:
        details = result.cancellation_details
        raise RuntimeError(
            f"Azure TTS canceled: {details.reason} — {details.error_details}"
        )

    raise RuntimeError(f"Azure TTS failed with reason: {result.reason}")


async def synthesize_tts(text: str) -> bytes:
    """Run Azure TTS in a thread pool and return RIFF WAV PCM bytes."""
    loop = asyncio.get_running_loop()
    return await loop.run_in_executor(None, _synthesize_sync, text)