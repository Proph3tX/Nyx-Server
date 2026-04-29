"""
Quick manual test for Nyx-Server.

Usage:
    python test_ws.py
    python test_ws.py "Tell me a short story."
    python test_ws.py --interrupt

Connects to ws://localhost:8000/ws, sends a text-input message, prints
every payload received until backend-synth-complete arrives.
Run with --interrupt to send a second text-input mid-stream to verify
the interrupt/cancel path.
"""

import asyncio
import json
import sys

try:
    import websockets
except ImportError:
    print("pip install websockets")
    sys.exit(1)


WS_URL = "ws://localhost:8000/ws"
DEFAULT_TEXT = "Hello! How are you feeling today?"


async def _run(user_text: str, do_interrupt: bool) -> None:
    print(f"Connecting to {WS_URL} …")
    async with websockets.connect(WS_URL) as ws:
        print(f"→ Sending: {user_text!r}")
        await ws.send(json.dumps({"type": "text-input", "text": user_text}))

        interrupted = False
        async for raw in ws:
            msg = json.loads(raw)
            mtype = msg.get("type")

            if mtype == "audio":
                display = msg.get("display_text", {})
                emb = msg.get("embodiment") or {}
                affect = (emb.get("affect") or {}).get("primary", "—")
                gesture = (emb.get("gesture") or {}).get("name", "—")
                audio_len = len(msg.get("audio") or "")
                volumes = msg.get("volumes", [])
                print(
                    f"  [audio] '{display.get('text', '')[:60]}' | "
                    f"affect={affect} gesture={gesture} | "
                    f"audio_b64_len={audio_len} volumes={len(volumes)}"
                )

                # Optionally send interrupt after the first payload
                if do_interrupt and not interrupted:
                    interrupted = True
                    print("→ Sending interrupt …")
                    await ws.send(json.dumps({"type": "interrupt"}))
                    await asyncio.sleep(0.2)
                    print("→ Sending second text-input after interrupt …")
                    await ws.send(
                        json.dumps({"type": "text-input", "text": "What is 2 + 2?"})
                    )

            elif mtype == "backend-synth-complete":
                print("  [done] backend-synth-complete received")
                if not do_interrupt or interrupted:
                    break

            else:
                print(f"  [??] {mtype}: {msg}")


def main() -> None:
    args = sys.argv[1:]
    do_interrupt = "--interrupt" in args
    args = [a for a in args if a != "--interrupt"]
    text = args[0] if args else DEFAULT_TEXT
    asyncio.run(_run(text, do_interrupt))


if __name__ == "__main__":
    main()
