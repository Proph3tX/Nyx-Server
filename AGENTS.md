# AGENTS.md — Nyx VRM System

## Purpose

This file is for Codex, Claude Code, and future AI coding sessions. It documents the current architecture, project boundaries, payload contracts, and rules that should not be broken.

The project is a lightweight replacement for the useful core of Open-LLM-VTuber. It keeps the parts that matter for this use case — LLM streaming, sentence chunking, Azure TTS, audio payload delivery, embodiment, and Unity VRM rendering — while discarding plugin sprawl, Live2D assumptions, extra frontends, and unnecessary framework glue.

---

## Current Architecture

The system has three main pieces:

```text
Browser UI
  ↓ text input / interrupt
Nyx-Server
  ↓ audio payloads + embodiment
Unity VRM Client
```

### Browser UI

The browser UI is the user-facing chat/control panel. It sends text input to the backend and can request interrupts.

It is served by Nyx-Server at:

```text
http://localhost:8000
```

The browser communicates with the server over:

```text
ws://localhost:8000/chat-ws
```

### Nyx-Server

Nyx-Server is the authoritative brain/orchestrator.

It owns:

- Character/persona prompt loading
- Conversation history
- LLM streaming through LM Studio or another OpenAI-compatible endpoint
- Sentence buffering/chunking
- Text sanitation for display and TTS
- Azure TTS calls
- Parallel TTS task execution
- Ordered audio delivery
- Base64 WAV payload construction
- RMS volume extraction for lipsync
- Embodiment generation
- Browser transcript/status updates
- WebSocket routing to Unity renderer clients

Nyx-Server should remain small, readable, and direct. Do not recreate the old OpenLLM plugin/provider architecture unless explicitly requested.

### Unity VRM Client

Unity is output-only.

It owns:

- WebSocket connection to Nyx-Server
- Audio playback queue
- Lipsync driven by volume chunks
- VRM expression driving
- Blink driver
- Presence/motion driver
- Avatar rendering and scene presentation

Unity should not own:

- LLM calls
- TTS calls
- Conversation state
- Persona/system prompt
- Browser/chat UI responsibilities

Unity connects to:

```text
ws://localhost:8000/ws
```

---

## Main Runtime Flow

```text
1. User types into browser chat UI.
2. Browser sends {"type":"text-input","text":"..."} to /chat-ws.
3. Nyx-Server appends the user message to in-memory conversation history.
4. Nyx-Server sends full history plus server-owned system prompt to LM Studio.
5. LLM streams tokens back.
6. Sentence buffer emits TTS-sized chunks.
7. For each raw chunk:
   - embodiment_generator sees the raw chunk
   - clean_for_display creates browser/Unity display text
   - clean_for_tts creates Azure-safe speech text
   - should_speak decides whether the chunk is speakable
8. Speakable chunks are submitted to the TTS pipeline.
9. TTS tasks run concurrently.
10. Completed TTS payloads are delivered to Unity in original sentence order.
11. Unity plays audio, drives lipsync, and applies embodiment/expression data.
12. After all valid/skipped chunks drain, server sends backend-synth-complete.
```

---

## Critical Payload Contracts

### Browser → Server

Browser sends text input to `/chat-ws`:

```json
{
  "type": "text-input",
  "text": "Hello Nyx"
}
```

Browser sends interrupt:

```json
{
  "type": "interrupt"
}
```

### Server → Unity Renderer

Unity receives audio payloads on `/ws`:

```json
{
  "type": "audio",
  "audio": "<base64 RIFF WAV>",
  "display_text": {
    "text": "The sentence text",
    "name": "Nyx",
    "avatar": null
  },
  "actions": null,
  "volumes": [0.0, 0.12, 0.45, 0.88, 1.0],
  "embodiment": {
    "schema_version": "1.0",
    "source": "rule_based",
    "character_id": "nyx",
    "sequence_hint": null,
    "affect": {
      "primary": "composed",
      "secondary": null,
      "intensity": 0.28
    },
    "stance": {
      "mode": "attentive",
      "posture_bias": "neutral",
      "composure": 0.82
    },
    "gesture": {
      "name": "none",
      "intensity": 0.0,
      "speed": 0.5,
      "duration_ms": 0,
      "interruptible": true
    },
    "gaze": {
      "target": "user",
      "engagement": 0.75,
      "offset_x": 0.0,
      "offset_y": 0.0,
      "wander": 0.08
    },
    "timing": {
      "start_anchor": "speech_start",
      "attack_ms": 180,
      "release_ms": 600
    },
    "policy": {
      "priority": 1,
      "return_to_baseline": true,
      "allow_fallback": true
    }
  }
}
```

When a turn is complete, Unity receives:

```json
{
  "type": "backend-synth-complete"
}
```

Do not change this payload shape unless the Unity client is updated at the same time.

---

## Text Sanitation Rules

The sanitation flow is critical. Do not sanitize before embodiment.

```text
raw sentence from LLM
        │
        ├──► embodiment_generator(raw)
        │      sees tags, tone, stage-like cues, and raw wording
        │
        ├──► clean_for_display(raw)
        │      used for display_text.text and browser transcript
        │      strips: [tags], <xml>, *actions*, parenthetical stage directions
        │      keeps: normal prose, punctuation, and usually emojis
        │
        └──► clean_for_tts(raw)
               used for Azure TTS
               strips: [tags], <xml>, *actions*, parenthetical stage directions, emojis
               │
               └──► should_speak(tts_text)?
                      NO  → log [sanitize], skip entirely
                      YES → submit to TTS pipeline
```

Examples:

| Raw input | TTS text | Display text | Speak? |
|---|---|---|---|
| `[smirk] Of course 😏` | `Of course` | `Of course 😏` | yes |
| `🤖💭` | empty | `🤖💭` | no |
| `.` | `.` | `.` | no |
| `(tilts head)` | empty | empty | no |
| `*sighs* I see.` | `I see.` | `I see.` | yes |
| `[joy] That's great! 🎉` | `That's great!` | `That's great! 🎉` | yes |

---

## TTS Pipeline Rules

The TTS pipeline uses parallel synthesis with ordered delivery.

Rules:

1. Every submitted sentence receives a monotonically increasing sequence number.
2. TTS tasks may finish out of order.
3. Sender loop must only deliver payloads in sequence order.
4. If a chunk is dropped or audio payload construction returns `None`, sequence still advances.
5. A skipped/invalid chunk must never block later valid payloads.
6. `backend-synth-complete` sends only after all submitted/skipped payloads drain.

Do not regress this behavior. It is one of the main latency wins over the old OpenLLM stack.

---

## Audio Payload Rules

Azure TTS should output RIFF WAV PCM bytes.

`audio_utils.build_audio_payload(...)` must:

- Reject empty WAV bytes
- Reject invalid/undecodable WAV bytes
- Return `None` instead of sending broken audio
- Base64-encode valid WAV data
- Compute RMS volume chunks for Unity lipsync

Never send 0-byte audio payloads to Unity.

---

## Interrupt Rules

Interrupts must be safe and aggressive.

When interrupt is received:

- Cancel current LLM generation task
- Cancel in-flight TTS tasks
- Clear pending queues
- Prevent stale payloads from being sent after interrupt
- Avoid corrupting conversation history with orphaned user messages
- Still leave the server ready for the next user input

Known historical bug: cancelling after a queue item was popped but before `task_done()` caused `queue.join()` deadlocks. Do not reintroduce this.

---

## Conversation History Rules

The server maintains in-memory conversation history.

Important:

- A user message should not remain in history if the turn is cancelled before the assistant response is committed.
- Avoid consecutive orphaned `role: user` entries caused by interrupted turns.
- LLM requests should include the server-owned system prompt first, then history.

Expected message layout:

```json
[
  {"role": "system", "content": "<persona prompt from characters/nyx.yaml>"},
  {"role": "user", "content": "..."},
  {"role": "assistant", "content": "..."}
]
```

---

## Character System

Character config should live in:

```text
Nyx-Server/characters/nyx.yaml
```

Expected high-level shape:

```yaml
character_config:
  conf_name: nyx
  conf_uid: nyx_001
  character_name: Nyx
  human_name: Anthony
  persona_prompt: |
    ...
  embodiment:
    enabled: true
```

Nyx-Server should use:

- `character_config.persona_prompt` as the authoritative system prompt
- `character_config.character_name` for `display_text.name`
- Optional embodiment defaults if already cleanly supported

LM Studio should be treated as an inference engine only. Do not rely on LM Studio's own system prompt.

---

## Configuration

Environment variables are loaded from `.env`.

Important values:

```env
AZURE_TTS_KEY=...
AZURE_TTS_REGION=...
AZURE_TTS_VOICE=...

LLM_API_URL=http://localhost:1234/v1
LLM_MODEL=

CHARACTER_FILE=characters/nyx.yaml
EMBODIMENT_ENABLED=true
```

If LM Studio is on another machine or bridge address, update `LLM_API_URL`, for example:

```env
LLM_API_URL=http://192.168.50.160:1234/v1
```

---

## Python Version

Use Python 3.11 or 3.12.

Avoid Python 3.13 for now because audio libraries such as pydub/audioop compatibility can break.

---

## Logging Conventions

The server uses bracketed log prefixes. Preserve or extend these conventions.

Important prefixes:

```text
[ws]          Unity renderer connection/events
[browser]     Browser UI websocket events
[llm]         LLM stream lifecycle
[sentence]    Sentence buffer output
[sanitize]    Dropped unspeakable chunks
[embodiment]  Embodiment generation summary
[tts]         TTS queue/start/done/failure
[audio]       Audio payload validation/build errors
[send]        Payload delivery to Unity
[done]        backend-synth-complete sent
[interrupt]   Interrupt lifecycle
[gen]         Generation lifecycle/errors
```

---

## Existing Unity Components

The Unity project has separate driver responsibilities:

- `OpenLLMVtuberWebSocketClient.cs`
  - Connects to Nyx-Server
  - Receives audio payloads
  - Queues audio playback
  - Dispatches volumes/embodiment/display text as needed

- `OpenLLMVtuberVrmExpressionDriver.cs`
  - Maps embodiment/affect/expression data to UniVRM expression keys

- `OpenLLMVtuberVrmLipSyncDriver.cs`
  - Uses RMS `volumes` data for mouth movement

- `OpenLLMVtuberVrmBlinkDriver.cs`
  - Autonomous blinking

- `OpenLLMVtuberVrmPresenceDriver.cs`
  - Idle sway, breath, nods, head tilt, recoil, smoothing, and presence motion

Unity should not need text input UI for the current architecture. Temporary TMP input code may exist from testing, but the intended product shape is browser input + Unity output.

---

## Repository Layout Notes

The project root may contain both backend and Unity-support files:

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

`Scripts/` is a root-level location/copy for the current working Unity scripts being used by the Unity client. Treat these scripts as the Unity-side source of truth when Codex or another agent is asked to review or patch Unity behavior.

`README-UNITY.md` contains Unity-specific setup/usage notes. Prefer it for Unity scene/component setup details, while this `AGENTS.md` remains the high-level architecture and agent-guidance file.

---

## Current Preferred Presence Defaults

For the Unity VRM presence driver, the current tuned baseline is:

```text
Idle Sway Amount: 1.8
Idle Breath Amount: 0.0038
Idle Speed: 0.75
Motion Intensity Multiplier: 4.0
Max Head Tilt Degrees: 12
Max Nod Degrees: 7
Max Recoil Distance: 0.02
Motion Smooth Time: 0.25
```

Treat these as the current baseline unless the user explicitly changes them.

---

## Current TTS Provider

The current TTS provider is Azure TTS.

Do not refer to edge_tts as current. It may appear in old OpenLLM context, but this project currently uses Azure TTS.

---

## Things Not To Add Unless Asked

Do not add:

- Plugin/provider architecture
- Database
- User authentication
- Multi-character routing system
- Full OpenLLM config normalization
- Live2D code
- Browser frontend framework/build pipeline
- Complex session persistence
- New Unity input UI as a required path

Keep the system small and focused.

---

## Recommended Next Feature Areas

After the current system is stable, likely next steps are:

1. Microphone input / ASR
2. Better sentence cadence and chunking
3. Action schema for Unity scene control
4. Better embodiment classifier or hybrid tag/lexicon model
5. Scene state injection into LLM context
6. Long-term memory system

---

## Project Philosophy

Prefer:

```text
clarity over abstraction
low latency over framework purity
direct contracts over generic plugin systems
Unity as body, server as brain
small working loops over large speculative architecture
```

This project succeeded because it stripped OpenLLM down to the useful core. Preserve that advantage.
