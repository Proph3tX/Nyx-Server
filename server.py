"""
Nyx-Server: FastAPI server with split Unity renderer / browser chat UI.

Endpoints:
  GET  /          — browser chat UI
  WS   /ws        — Unity renderer (receives audio payloads, embodiment, synth-complete)
  WS   /chat-ws   — browser (sends text-input/interrupt, receives status updates)

Start with: uvicorn server:app --host 0.0.0.0 --port 8000
"""

import asyncio
import json
import logging
from dataclasses import dataclass, field
from pathlib import Path
from typing import AsyncIterator, Optional

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
logger = logging.getLogger(__name__)

from fastapi import FastAPI, WebSocket, WebSocketDisconnect  # noqa: E402
from fastapi.responses import FileResponse  # noqa: E402
from openai import AsyncOpenAI  # noqa: E402

from audio_utils import build_audio_payload  # noqa: E402
from config import character, embodiment_settings, settings  # noqa: E402
from embodiment_generator import generate_embodiment  # noqa: E402
from sentence_buffer import stream_sentences  # noqa: E402
from text_utils import clean_for_display, clean_for_tts, should_speak  # noqa: E402
from tts import synthesize_tts  # noqa: E402

app = FastAPI()

_STATIC_DIR = Path(__file__).parent / "static"

llm_client = AsyncOpenAI(
    base_url=settings.LLM_API_URL,
    api_key="lm-studio",  # LM Studio ignores the key but the SDK requires a non-empty value
)

# ---------------------------------------------------------------------------
# Connected-client registries
# ---------------------------------------------------------------------------

_unity_renderers: set[WebSocket] = set()   # receive audio/embodiment/synth-complete
_browser_clients: set[WebSocket] = set()   # receive status; send text-input/interrupt

# ---------------------------------------------------------------------------
# Broadcast helpers
# ---------------------------------------------------------------------------


async def _broadcast_unity(msg: str) -> None:
    """Send a JSON string to every connected Unity renderer; silently drop dead ones."""
    dead: list[WebSocket] = []
    for ws in list(_unity_renderers):
        try:
            await ws.send_text(msg)
        except Exception:
            dead.append(ws)
    for ws in dead:
        _unity_renderers.discard(ws)


async def _broadcast_browser(msg: dict) -> None:
    """Send a status dict to every connected browser client; silently drop dead ones."""
    text = json.dumps(msg)
    dead: list[WebSocket] = []
    for ws in list(_browser_clients):
        try:
            await ws.send_text(text)
        except Exception:
            dead.append(ws)
    for ws in dead:
        _browser_clients.discard(ws)


def _get_embodiment(raw_sentence: str) -> dict | None:
    cmd = generate_embodiment(raw_sentence, config=embodiment_settings)
    if cmd is None:
        return None
    return cmd.to_dict()


# ---------------------------------------------------------------------------
# LLM token stream
# ---------------------------------------------------------------------------


async def _llm_token_stream(history: list[dict]) -> AsyncIterator[str]:
    messages = []
    if character.persona_prompt:
        messages.append({"role": "system", "content": character.persona_prompt})
    messages.extend(history)

    logger.info(f"[llm] stream starting — history_len={len(messages)}")
    stream = await llm_client.chat.completions.create(
        model=settings.LLM_MODEL or "local-model",
        messages=messages,
        stream=True,
    )
    token_count = 0
    async for chunk in stream:
        if not chunk.choices:          # some models emit a trailing empty chunk
            continue
        delta = chunk.choices[0].delta.content
        if delta:
            token_count += 1
            yield delta
    logger.info(f"[llm] stream complete — {token_count} tokens")


# ---------------------------------------------------------------------------
# TTS pipeline: parallel synthesis, sequential delivery
# ---------------------------------------------------------------------------


class TTSPipeline:
    """
    Fire TTS tasks concurrently (asyncio.create_task per sentence) while
    delivering payloads to Unity renderers in sentence order.
    """

    def __init__(self, send_fn, speaker_name: str = "Nyx"):
        self._send = send_fn          # async (str) -> None — broadcasts to Unity
        self._speaker_name = speaker_name
        self._queue: asyncio.Queue = asyncio.Queue()
        self._seq = 0                 # next sequence number to assign
        self._next = 0                # next sequence number to send
        self._tasks: list[asyncio.Task] = []
        self._sender: Optional[asyncio.Task] = None
        self._cancelled = False

    def start(self) -> None:
        self._sender = asyncio.create_task(self._sender_loop())

    async def submit(
        self,
        tts_text: str,
        display_text: str,
        embodiment: dict | None = None,
    ) -> None:
        if self._cancelled:
            return
        seq = self._seq
        self._seq += 1
        logger.info(f"[tts] seq={seq} queued: '{tts_text[:60]}'")
        t = asyncio.create_task(self._tts_task(tts_text, display_text, embodiment, seq))
        self._tasks.append(t)

    async def _tts_task(
        self,
        tts_text: str,
        display_text: str,
        embodiment: dict | None,
        seq: int,
    ) -> None:
        if self._cancelled:
            return
        logger.debug(f"[tts] seq={seq} synthesis starting")
        payload: dict | None = None
        try:
            audio_bytes = await synthesize_tts(tts_text)
            payload = build_audio_payload(audio_bytes, display_text, embodiment, self._speaker_name)
            if payload is not None:
                logger.info(f"[tts] seq={seq} done — {len(audio_bytes)} bytes")
            # build_audio_payload already logs a warning when it returns None
        except asyncio.CancelledError:
            logger.debug(f"[tts] seq={seq} cancelled")
            raise
        except Exception as exc:
            logger.error(f"[tts] seq={seq} FAILED: {exc}")
            # payload stays None — do not send a broken frame to Unity
        if not self._cancelled:
            await self._queue.put((payload, seq))

    async def _sender_loop(self) -> None:
        buf: dict[int, dict] = {}
        while True:
            # Separate get() so task_done() is always called regardless of send errors.
            try:
                payload, seq = await self._queue.get()
            except asyncio.CancelledError:
                break

            try:
                buf[seq] = payload
                while self._next in buf:
                    p = buf.pop(self._next)
                    if p is not None:
                        await self._send(json.dumps(p))
                        logger.info(f"[send] seq={self._next} audio payload delivered")
                    else:
                        logger.debug(f"[send] seq={self._next} skipped (None payload)")
                    self._next += 1
            except asyncio.CancelledError:
                self._queue.task_done()
                raise
            except Exception as exc:
                logger.error(f"[send] seq={seq} error: {exc}")
            else:
                self._queue.task_done()

    async def finish(self) -> None:
        """Wait for all TTS tasks, drain the queue, stop sender."""
        await asyncio.gather(*self._tasks, return_exceptions=True)
        await self._queue.join()
        if self._sender:
            self._sender.cancel()
            try:
                await self._sender
            except asyncio.CancelledError:
                pass

    def cancel(self) -> None:
        self._cancelled = True
        for t in self._tasks:
            t.cancel()
        if self._sender:
            self._sender.cancel()
        self._queue = asyncio.Queue()
        self._seq = 0
        self._next = 0
        self._tasks.clear()
        self._sender = None


# ---------------------------------------------------------------------------
# Global conversation state (shared across all browser sessions)
# ---------------------------------------------------------------------------


@dataclass
class ClientState:
    history: list = field(default_factory=list)
    gen_task: Optional[asyncio.Task] = None


_state = ClientState()


# ---------------------------------------------------------------------------
# Generation coroutine
# ---------------------------------------------------------------------------


async def _run_generation(state: ClientState, user_text: str) -> None:
    if not _unity_renderers:
        logger.warning("[gen] no Unity renderer connected — audio will be discarded")
        await _broadcast_browser(
            {"type": "warning", "message": "No Unity renderer connected — audio will be discarded."}
        )

    # Append now; roll back on cancel so the next turn isn't corrupted.
    state.history.append({"role": "user", "content": user_text})

    async def send_fn(msg: str) -> None:
        # Deliver audio payload to every Unity renderer.
        await _broadcast_unity(msg)
        # Mirror the display text back to browser as a transcript chunk.
        try:
            p = json.loads(msg)
            if p.get("type") == "audio":
                dt = p.get("display_text") or {}
                text = dt.get("text", "") if isinstance(dt, dict) else ""
                if text:
                    await _broadcast_browser({"type": "transcript", "text": text})
        except Exception:
            pass

    pipeline = TTSPipeline(send_fn, speaker_name=character.character_name)
    pipeline.start()
    response_parts: list[str] = []
    sentence_count = 0

    try:
        token_gen = _llm_token_stream(state.history)
        async for sentence in stream_sentences(token_gen):
            response_parts.append(sentence)
            logger.debug(f"[sentence] #{sentence_count}: '{sentence[:80]}'")
            sentence_count += 1

            tts_text = clean_for_tts(sentence)
            display_text = clean_for_display(sentence)

            if not should_speak(tts_text):
                logger.info(f"[sanitize] dropped unspeakable chunk: raw={sentence[:80]!r}")
                continue

            # Embodiment sees the raw sentence so bracket tags like [smirk] are intact.
            embodiment = _get_embodiment(sentence)
            await pipeline.submit(tts_text, display_text, embodiment)

        logger.info(f"[gen] all {sentence_count} sentence(s) submitted to TTS")
        await pipeline.finish()

        state.history.append({"role": "assistant", "content": " ".join(response_parts)})

        await _broadcast_unity(json.dumps({"type": "backend-synth-complete"}))
        await _broadcast_browser({"type": "done"})
        logger.info("[done] backend-synth-complete sent")

    except asyncio.CancelledError:
        if state.history and state.history[-1] == {"role": "user", "content": user_text}:
            state.history.pop()
        pipeline.cancel()
        raise
    except Exception as exc:
        logger.error(f"[gen] error: {exc}", exc_info=True)
        pipeline.cancel()
        await _broadcast_browser({"type": "error", "message": str(exc)})


# ---------------------------------------------------------------------------
# Cancel helper
# ---------------------------------------------------------------------------


async def _cancel_gen(state: ClientState) -> None:
    if state.gen_task and not state.gen_task.done():
        state.gen_task.cancel()
        try:
            await state.gen_task
        except asyncio.CancelledError:
            pass
        state.gen_task = None
        logger.info("[interrupt] cancel complete — pipeline cleared")


# ---------------------------------------------------------------------------
# WebSocket: Unity renderer  (output only — receives payloads, sends nothing)
# ---------------------------------------------------------------------------


@app.websocket("/ws")
async def unity_ws(ws: WebSocket) -> None:
    await ws.accept()
    logger.info(f"[unity] renderer connected: {ws.client}")
    _unity_renderers.add(ws)
    try:
        while True:
            # Drain any frames Unity sends (keepalives, legacy text-input) so
            # the connection stays alive; content is intentionally ignored.
            await ws.receive_text()
    except WebSocketDisconnect:
        logger.info(f"[unity] renderer disconnected: {ws.client}")
    except Exception as exc:
        logger.error(f"[unity] ws error: {exc}", exc_info=True)
    finally:
        _unity_renderers.discard(ws)


# ---------------------------------------------------------------------------
# WebSocket: browser chat UI  (input / status only — sends payloads to Unity)
# ---------------------------------------------------------------------------


@app.websocket("/chat-ws")
async def chat_ws(ws: WebSocket) -> None:
    await ws.accept()
    logger.info(f"[browser] connected: {ws.client}")
    _browser_clients.add(ws)
    try:
        while True:
            data = await ws.receive_json()
            msg_type = data.get("type")

            if msg_type == "text-input":
                text = data.get("text", "").strip()
                if not text:
                    continue
                logger.info(f"[browser] text-input: '{text[:80]}{'...' if len(text) > 80 else ''}'")
                await _cancel_gen(_state)
                await _broadcast_browser({"type": "user-message", "text": text})
                _state.gen_task = asyncio.create_task(_run_generation(_state, text))

            elif msg_type == "interrupt":
                logger.info("[browser] interrupt received — cancelling in-flight generation")
                await _cancel_gen(_state)
                await _broadcast_browser({"type": "interrupted"})

            else:
                logger.debug(f"[browser] unhandled message type: '{msg_type}'")

    except WebSocketDisconnect:
        logger.info(f"[browser] disconnected: {ws.client}")
    except Exception as exc:
        logger.error(f"[browser] ws error: {exc}", exc_info=True)
    finally:
        _browser_clients.discard(ws)


# ---------------------------------------------------------------------------
# Web UI
# ---------------------------------------------------------------------------


@app.get("/")
async def index() -> FileResponse:
    return FileResponse(_STATIC_DIR / "index.html")
