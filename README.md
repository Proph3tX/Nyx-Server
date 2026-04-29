<<<<<<< HEAD
# Nyx VRM System

Nyx is a lightweight real-time AI character system that connects a browser chat UI, a local/open OpenAI-compatible LLM endpoint, Azure TTS, and a Unity-rendered VRM avatar.

The goal is to preserve the useful core of Open-LLM-VTuber while removing unneeded complexity. Unity acts as the body/renderer. Nyx-Server acts as the brain/orchestrator. The browser UI acts as the chat/control surface.

---

## Architecture

```text
Browser Chat UI
  ↓
Nyx-Server FastAPI Backend
  ↓
LM Studio / OpenAI-compatible LLM
  ↓
Sentence Buffer
  ↓
Azure TTS + Embodiment Generator
  ↓
Base64 WAV + RMS Volumes + Embodiment Payload
  ↓
Unity VRM Client
```

---

## What Works Now

- Browser-based chat input
- WebSocket communication
- LM Studio/OpenAI-compatible streaming chat completion
- In-memory conversation history
- Character prompt loaded from YAML
- Sentence-sized response chunking
- Azure TTS per chunk
- Parallel TTS synthesis with ordered delivery
- Base64 RIFF WAV audio payloads
- RMS volume arrays for lipsync
- TTS sanitation for emojis/tags/stage directions
- Empty/invalid audio hardening
- Rule-based embodiment payloads
- Unity VRM audio playback, lipsync, expression, blink, and presence drivers
- Interrupt support

---

## Runtime Roles

### Browser UI

Used for text input and control.

Open it at:

```text
http://localhost:8000
```

### Nyx-Server

The Python FastAPI backend. It owns the LLM call, character prompt, TTS, embodiment, and routing.

### Unity VRM Client

The renderer. It receives audio/embodiment payloads from Nyx-Server and drives the avatar.

Unity connects to:

```text
ws://localhost:8000/ws
```

---

## Requirements

- Python 3.11 or 3.12
- LM Studio or another OpenAI-compatible LLM server
- Azure TTS key and region
- Unity project with the Nyx/OpenLLM VRM client scripts
- A VRM model configured in Unity

Avoid Python 3.13 for now because audio library compatibility can break.

---

## Server Setup

From the `Nyx-Server` directory:

```bash
python -m venv .venv
```

Activate the environment.

On Windows PowerShell:

```powershell
.\.venv\Scripts\Activate.ps1
```

On Windows cmd:

```cmd
.venv\Scripts\activate.bat
```

On macOS/Linux:

```bash
source .venv/bin/activate
```

Install dependencies:

```bash
pip install -r requirements.txt
```

Copy the environment template:

```bash
cp .env.example .env
```

On Windows PowerShell, if `cp` is unavailable:

```powershell
Copy-Item .env.example .env
```

---

## Environment Configuration

Edit `.env`:

```env
AZURE_TTS_KEY=your_azure_key
AZURE_TTS_REGION=your_azure_region
AZURE_TTS_VOICE=en-US-AvaMultilingualNeural

LLM_API_URL=http://localhost:1234/v1
LLM_MODEL=

CHARACTER_FILE=characters/nyx.yaml
EMBODIMENT_ENABLED=true
```

If LM Studio is hosted on another machine or address, set `LLM_API_URL` accordingly:

```env
LLM_API_URL=http://192.168.50.160:1234/v1
```

---

## Character Prompt

Character configuration lives at:

```text
Nyx-Server/characters/nyx.yaml
```

Expected structure:

```yaml
character_config:
  conf_name: nyx
  conf_uid: nyx_001
  character_name: Nyx
  human_name: Anthony
  persona_prompt: |
    Your character prompt goes here.
  embodiment:
    enabled: true
```

Nyx-Server uses `character_config.persona_prompt` as the authoritative system prompt.

LM Studio should be treated as an inference endpoint only. Avoid relying on LM Studio's own system prompt.

---

## Running the Server

From inside `Nyx-Server`:

```bash
uvicorn server:app --host 0.0.0.0 --port 8000
```

Then open:

```text
http://localhost:8000
```

---

## Unity Setup

In Unity, the WebSocket client should connect to:

```text
ws://localhost:8000/ws
```

The intended architecture is browser input and Unity output. Unity does not need to provide the chat input UI.

Unity-side scripts are also tracked in the root `Scripts/` directory for easier review/patching outside the Unity project. See `README-UNITY.md` for Unity-specific setup notes.

Unity should receive payloads shaped like:

```json
{
  "type": "audio",
  "audio": "<base64 RIFF WAV>",
  "display_text": {
    "text": "Hello there.",
    "name": "Nyx",
    "avatar": null
  },
  "actions": null,
  "volumes": [0.0, 0.12, 0.45],
  "embodiment": {
    "schema_version": "1.0",
    "source": "rule_based",
    "character_id": "nyx",
    "affect": {
      "primary": "composed",
      "secondary": null,
      "intensity": 0.28
    }
  }
}
```

After all audio for a turn has been sent, Unity receives:

```json
{
  "type": "backend-synth-complete"
}
```

---

## Testing

### 1. Start LM Studio

Load a model and start the OpenAI-compatible server.

Confirm the base URL matches `.env`, for example:

```text
http://localhost:1234/v1
```

or:

```text
http://192.168.50.160:1234/v1
```

### 2. Start Nyx-Server

```bash
uvicorn server:app --host 0.0.0.0 --port 8000
```

### 3. Start Unity

Confirm Unity logs show connection to:

```text
ws://localhost:8000/ws
```

### 4. Open Browser UI

Go to:

```text
http://localhost:8000
```

Send a short message like:

```text
Hello Nyx, say one short sentence.
```

Expected server log flow:

```text
[browser] text-input
[llm] stream starting
[embodiment]
[tts] seq=0 queued
[tts] seq=0 done
[send] seq=0 audio payload delivered
[done] backend-synth-complete sent
```

Expected Unity behavior:

- Audio plays
- Mouth/lipsync moves
- Expression/presence drivers react if embodiment is wired

---

## Text Sanitation

Raw model text is split into three paths:

```text
raw LLM sentence
  ├─ embodiment_generator(raw)
  ├─ clean_for_display(raw)
  └─ clean_for_tts(raw) → should_speak(...)
```

This prevents Azure TTS from trying to speak emojis, bracket tags, XML-like tags, stage directions, or punctuation-only chunks.

Examples:

| Raw input | TTS text | Display text | Result |
|---|---|---|---|
| `[smirk] Of course 😏` | `Of course` | `Of course 😏` | spoken |
| `🤖💭` | empty | `🤖💭` | dropped |
| `.` | `.` | `.` | dropped |
| `(tilts head)` | empty | empty | dropped |
| `*sighs* I see.` | `I see.` | `I see.` | spoken |

---

## Important Implementation Notes

### Parallel TTS, Ordered Delivery

Each sentence receives a sequence number before TTS starts. TTS tasks run in parallel, but the sender loop delivers payloads in the original sequence order.

If a chunk is dropped or produces invalid audio, the sequence still advances so later valid payloads are not blocked.

### Interrupts

Interrupts should cancel:

- Active LLM stream
- In-flight TTS tasks
- Pending audio queue

Interrupted turns should not corrupt conversation history.

### Audio

Audio payloads must be valid RIFF WAV data. Empty or invalid WAVs are dropped and must not be sent to Unity.

---

## Troubleshooting

### Server fails with `No module named pyaudioop`

You are probably using Python 3.13. Use Python 3.11 or 3.12.

### Browser sends message but no LLM response

Check:

- LM Studio is running
- Model is loaded
- `LLM_API_URL` is correct
- LM Studio server is reachable from the Python environment

### TTS fails

Check:

- `AZURE_TTS_KEY`
- `AZURE_TTS_REGION`
- `AZURE_TTS_VOICE`
- Azure voice name is exact and supported in the region

### Unity connects but does not speak

Check:

- Unity WebSocket URL is `ws://localhost:8000/ws`
- Browser UI is sending text
- Server logs show `[send] audio payload delivered`
- Unity receive path is parsing `type: audio`
- AudioSource exists and is not muted

### Broken RIFF / invalid audio errors

The sanitation and audio hardening should drop bad chunks. If this returns, inspect logs for:

```text
[sanitize]
[audio]
[tts]
```

---

## Project Structure

Typical project layout:

```text
project-root/
  Nyx-Server/
    server.py
    config.py
    tts.py
    audio_utils.py
    sentence_buffer.py
    text_utils.py
    embodiment_generator.py
    embodiment_types.py
    character_config.py
    test_ws.py
    requirements.txt
    .env.example
    system_prompt.txt
    characters/
      nyx.yaml

  Scripts/
    OpenLLMVtuberWebSocketClient.cs
    OpenLLMVtuberVrmExpressionDriver.cs
    OpenLLMVtuberVrmLipSyncDriver.cs
    OpenLLMVtuberVrmBlinkDriver.cs
    OpenLLMVtuberVrmPresenceDriver.cs
    ...

  README-UNITY.md
  README.md
  AGENTS.md
```

`Scripts/` contains the current working Unity scripts used by the Unity client. `README-UNITY.md` contains Unity-specific notes and setup details.

---

## Future Work

Likely next steps:

1. Microphone input / ASR
2. Better sentence cadence and chunking
3. Action schema for Unity scene control
4. Scene state injection into the LLM prompt
5. Improved embodiment classification
6. Persistent memory
7. Multi-character support, only if actually needed

---

## Design Philosophy

This project works because it is smaller and more direct than OpenLLM for this use case.

Prefer:

```text
clarity over abstraction
low latency over generic architecture
server-owned intelligence
Unity as renderer/body
browser as control panel
```

## Credits
Check out https://github.com/Proph3tX/Open-LLM-plus
=======
# Nyx-Server
A lightweight FastAPI server that bridges LLM inference and TTS into a single websocket endpoint for real-time VRM avatar rendering in Unity.
>>>>>>> 3f35c3b855e3ab602fc34b6f0ab48a8a23f9dc44
