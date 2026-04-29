# Open-LLM-VTuber Unity Client Scaffold

This folder is a small Unity client kit, not a full Unity project. It contains C# scripts and sample payloads that can be copied into a Unity project manually.

Current scaffold scope is intentionally narrow:

- Connect to the Open-LLM-VTuber backend websocket.
- Receive and parse websocket messages.
- Log message types and audio payload metadata.
- Log embodiment summaries when present.
- Decode and play backend audio payloads in order.
- Observe the browser frontend's conversation/audio stream through `/renderer-ws`.
- Do not send `frontend-playback-complete` in observer mode.
- Optionally map `embodiment.affect.primary` to VRM expressions.
- Optionally drive subtle procedural VRM presence motion.
- Optionally drive simple amplitude-based VRM mouth movement during speech.
- Do not implement full gesture animation clips yet.
- Do not implement gaze/look-at yet.
- Do not control Live2D.

## Unity Setup

1. Create a new Unity project with Unity Hub.
2. Unity 2022.3 LTS or Unity 2023 LTS is a reasonable starting point. This scaffold does not require a specific render pipeline.
3. Install the NativeWebSocket package.

Recommended package:

```text
https://github.com/endel/NativeWebSocket.git
```

In Unity:

1. Open **Window > Package Manager**.
2. Select **+ > Add package from git URL...**.
3. Enter:

```text
https://github.com/endel/NativeWebSocket.git
```

NativeWebSocket is recommended because it is Unity-friendly, works with normal MonoBehaviour update loops, and is simple enough for this receive/logging prototype.

## Optional UniVRM Setup

VRM expression support requires UniVRM. The websocket/audio client can still be used without UniVRM as long as you do not add/use the VRM expression driver.

Recommended package family:

- Use the current UniVRM release line from the official VRM project.
- Prefer VRM 1.0 / UniVRM 1.x for new avatar work when your model is VRM 1.0.
- Use UniVRM 0.x compatibility only for older VRM 0.x avatars.
- Unity 2022.3 LTS is a conservative editor choice for this scaffold.

Install options:

1. Download the current UniVRM `.unitypackage` from the official UniVRM releases.
2. Import it with **Assets > Import Package > Custom Package...**.
3. Alternatively, use UniVRM's UPM installation path if you are already comfortable with Unity package manifests.

After installing UniVRM:

1. Drag your `.vrm` file into the Unity project's `Assets` folder.
2. Let UniVRM import the model.
3. Drag the imported VRM prefab/model into the scene.
4. Confirm the avatar has either a UniVRM 1.0 `Vrm10Instance` component or a UniVRM 0.x `BlendShapeProxy` component.

The expression driver uses reflection so this repository scaffold does not hard-reference UniVRM assemblies. This keeps the audio-only scripts easier to inspect, but UniVRM expression API behavior still requires Unity runtime testing.

## Import Scripts

Copy these files into your Unity project's `Assets` folder, for example:

```text
Assets/OpenLLMVtuber/Scripts/OpenLLMVtuberWebSocketClient.cs
Assets/OpenLLMVtuber/Scripts/OpenLLMVtuberPayloadModels.cs
Assets/OpenLLMVtuber/Scripts/OpenLLMVtuberVrmExpressionDriver.cs
Assets/OpenLLMVtuber/Scripts/OpenLLMVtuberVrmPresenceDriver.cs
Assets/OpenLLMVtuber/Scripts/OpenLLMVtuberVrmLipSyncDriver.cs
```

The scripts use this namespace:

```csharp
OpenLLMVtuber.UnityClient
```

## Scene Setup

1. Create an empty GameObject in your scene.
2. Name it `OpenLLMVtuberClient`.
3. Attach `OpenLLMVtuberWebSocketClient`.
4. Confirm the GameObject has an `AudioSource`. The script will add one automatically if none exists, but adding one manually makes the scene setup explicit.
5. Confirm the websocket URL:

```text
ws://127.0.0.1:12393/renderer-ws
```

The script connects automatically on `Start`.

`/renderer-ws` is a passive observer endpoint. The normal browser frontend should stay connected to `/client-ws` and remains responsible for user input, microphone behavior, and `frontend-playback-complete`.

## VRM Expression Driver Setup

This step is optional.

1. Create an empty GameObject or use the VRM avatar root.
2. Attach `OpenLLMVtuberVrmExpressionDriver`.
3. Assign the imported VRM avatar root to the driver's **Vrm Root** field. If the driver is on the VRM root itself, this can be left empty.
4. Review the default affect mappings:

```text
composed -> neutral
neutral -> neutral
curious -> surprised
warm -> happy
amused -> happy
concerned -> sad
surprised -> surprised
focused -> neutral
confused -> surprised
sad -> sad
angry -> angry
```

5. Select the GameObject with `OpenLLMVtuberWebSocketClient`.
6. Assign the expression driver to the websocket client's **Vrm Expression Driver** field.

If the field is not assigned, websocket, logging, and audio playback continue normally.

The driver currently targets UniVRM preset-style expressions:

```text
neutral
happy
surprised
sad
angry
relaxed
```

It does not require model-specific blendshape names. If a VRM model does not provide a requested expression preset, the driver logs a warning and skips that expression.

For manual expression testing:

1. Select the GameObject with `OpenLLMVtuberVrmExpressionDriver`.
2. Use the component context menu **Log Available Expressions**.
3. Pick a likely visible expression name from the console output.
4. Set **Test Expression Name** to that expression, for example `surprised`.
5. Set **Test Expression Weight** to `1`.
6. Temporarily disable **Enable Expression Decay** so the expression holds.
7. Use the component context menu **Apply Test Expression**.

If `happy` looks neutral on your model, copy a more visible expression name from **Log Available Expressions** into the **Warm Expression** and **Amused Expression** override fields.

### Expression Stabilizer

Live speech arrives in multiple audio chunks, and each chunk may carry a different `embodiment.affect.primary`. The expression driver includes a small stabilizer so the face does not twitch between emotions too quickly.

Default stabilizer behavior:

- **Minimum Emotion Hold Seconds**: `1.2`
- **Strong Emotion Interrupt Threshold**: `0.65`
- **Weak Emotion Ignore Threshold**: `0.35`
- **Same Emotion Refreshes Hold**: enabled
- **Neutral Allows Decay Only**: enabled

With these defaults, composed/neutral/focused payloads do not instantly clear the face. They allow the current expression to decay after its hold window. A different expression arriving during the hold window is ignored unless its intensity is strong enough to interrupt. Repeated instances of the same expression refresh the hold timer.

Suggested testing values:

- Increase **Minimum Emotion Hold Seconds** to `1.5` or `2.0` if expressions still feel twitchy.
- Lower **Strong Emotion Interrupt Threshold** toward `0.55` if strong emotion changes feel too sluggish.
- Raise **Weak Emotion Ignore Threshold** toward `0.45` if subtle chunk-level affects still cause noise.
- Disable **Enable Expression Decay** only for manual expression diagnosis; normal live testing should usually keep decay enabled.

The avatar may remain in a T-pose during this phase. Body animation, gestures, gaze/look-at, and lip sync are intentionally not implemented yet.

## VRM Presence Driver Setup

This step is optional. It adds subtle procedural movement so the avatar is not completely static during speech. It does not use animation clips, does not implement gaze/look-at, and does not require a model-specific rig.

1. Add `OpenLLMVtuberVrmPresenceDriver` to the VRM avatar root or to an empty scene GameObject.
2. Assign the imported VRM avatar scene instance to **Vrm Root**. If the driver is on the avatar root itself, this can be left empty.
3. If the avatar has a Humanoid `Animator`, the driver safely looks up `Head`, `Neck`, `UpperChest`, and `Chest` bones. If not, it falls back to simple child-name searches for head/chest transforms.
4. Select the GameObject with `OpenLLMVtuberWebSocketClient`.
5. Assign the presence driver to the websocket client's **Vrm Presence Driver** field.

Default procedural movement:

- Idle breathing/sway is applied to the root/chest/head when available.
- `curious`, `confused`, or `head_tilt_small` produces a small head tilt.
- `warm` and `amused` produce a tiny nod/forward lean.
- `surprised` produces a small quick recoil that settles back.

Useful tuning fields:

- **Enable Idle Motion**: enabled
- **Idle Sway Amount**: `1.8`
- **Idle Breath Amount**: `0.0038`
- **Idle Speed**: `0.75`
- **Motion Intensity Multiplier**: `3.0`
- **Max Head Tilt Degrees**: `12`
- **Max Nod Degrees**: `7`
- **Max Recoil Distance**: `0.02`
- **Motion Smooth Time**: `0.25`

These defaults reflect the first readable runtime tuning pass. Higher idle sway makes light head presence visible, while very low breath keeps the avatar from reading as floaty or bobbing. `Motion Intensity Multiplier` at `3.0` is the current readable baseline for subtle speech-linked reactions.

Keep values conservative. This driver is intended to add presence, not full body acting. It caches original local transforms and restores them when disabled or destroyed.

## Relaxed Idle Animation Setup

The VRM avatar can have a valid `Animator` component and still remain in a T-pose/rest pose if no Animator Controller and idle animation are assigned. Expression, presence, and lip sync drivers do not replace a base body animation. They layer small face/head/chest behavior on top of whatever pose the Animator provides.

Use this setup for a simple relaxed idle:

1. Import a humanoid idle animation clip into the Unity project.
2. Select the imported animation asset in the Project window.
3. In the Inspector, open the **Rig** tab.
4. Set **Animation Type** to **Humanoid**.
5. If Unity shows an avatar mapping option, choose **Create From This Model** for animation-only assets, or use a compatible humanoid avatar setup.
6. Click **Apply**.
7. Open the **Animation** tab and confirm the clip previews on a humanoid preview model.
8. Create an Animator Controller:

```text
Assets > Create > Animator Controller
```

9. Name it something like `VrmIdleController`.
10. Double-click the controller to open the Animator window.
11. Drag the idle animation clip into the Animator graph.
12. Make sure the idle state is the default orange state. If it is not, right-click the idle state and choose **Set as Layer Default State**.
13. Select the VRM avatar root in the scene.
14. On its `Animator` component:
    - assign the VRM avatar to **Avatar**
    - assign `VrmIdleController` to **Controller**
    - keep **Apply Root Motion** off
    - keep **Culling Mode** set to **Always Animate**
15. Press Play and confirm the avatar leaves the T-pose/rest pose and loops the idle.

The Animator supplies the base body pose. `OpenLLMVtuberVrmPresenceDriver` runs in `LateUpdate`, so it overlays subtle head/chest/root motion after the Animator has posed the avatar.

## VRM Lip Sync Driver Setup

This step is optional. It adds simple mouth movement from the currently playing Unity `AudioSource`. It is amplitude-based, not phoneme-aligned.

1. Add `OpenLLMVtuberVrmLipSyncDriver` to the VRM avatar root or to an empty scene GameObject.
2. Assign the imported VRM avatar scene instance to **Vrm Root**. If the driver is on the avatar root itself, this can be left empty.
3. Set **Primary Mouth Expression** to a visible VRM mouth key. The default is `aa`.
4. Select the GameObject with `OpenLLMVtuberWebSocketClient`.
5. Assign the lip sync driver to the websocket client's **Vrm Lip Sync Driver** field.

The driver writes only the configured mouth/viseme expression. It does not reset emotional expressions such as `happy`, `sad`, `angry`, or `surprised`.

Default lip sync tuning:

- **Primary Mouth Expression**: `aa`
- **Mouth Open Multiplier**: `8.0`
- **Mouth Open Max**: `0.75`
- **Mouth Open Min**: `0.0`
- **Silence Threshold**: `0.01`
- **Attack Speed**: `18.0`
- **Release Speed**: `10.0`
- **Verbose Lip Sync Logging**: disabled

Tuning notes:

- Increase **Mouth Open Multiplier** if speech barely opens the mouth.
- Lower **Mouth Open Multiplier** or **Mouth Open Max** if the mouth opens too wide.
- Raise **Silence Threshold** if background noise or quiet tails keep the mouth open.
- Increase **Attack Speed** for snappier mouth opening.
- Increase **Release Speed** for faster mouth closing between syllables.
- Keep verbose logging off during normal playback because it logs every frame.

Limitations:

- This is not phoneme-perfect lipsync.
- It currently drives one mouth expression, usually `aa`.
- Secondary mouth expressions are reserved for a later phoneme/viseme selection pass.
- It depends on Unity audio output amplitude, so mixer routing and platform audio behavior should be runtime-tested in Unity.

## Backend Audio Format

The backend sends audio in websocket messages with:

```json
{
  "type": "audio",
  "audio": "<base64 wav bytes>",
  "volumes": [],
  "slice_length": 20,
  "display_text": {},
  "actions": {},
  "embodiment": {}
}
```

The `audio` field is not a file path or URL. It is base64-encoded WAV data produced by the backend before the payload is sent.

If `audio` is `null` or empty, the Unity client logs and skips playback for that payload.

## Playback Behavior

Audio payloads are decoded into `AudioClip` objects and placed into a FIFO queue. The client plays one clip at a time through an `AudioSource`, preserving websocket payload order.

If an audio payload includes embodiment data, the payload's `embodiment.affect.primary` is kept with that queued clip. VRM expression and presence motion are applied immediately before the clip starts playing, not when the websocket payload is received. Lip sync begins when the Unity `AudioSource` starts the clip and ends when playback finishes or is interrupted. This keeps renderer behavior aligned with delayed/queued audio playback.

The primary browser frontend protocol expects:

```json
{"type":"frontend-playback-complete"}
```

In observer mode, this Unity scaffold does not send that message. The browser frontend remains responsible for conversation lifecycle completion. The `sendPlaybackComplete` inspector option defaults to `false` for this reason.

If Unity is later promoted to the primary renderer on `/client-ws`, it should send that message only after:

- the backend has sent `backend-synth-complete`, and
- the Unity audio queue is empty, and
- no current clip is playing.

This mirrors the existing frontend lifecycle more closely than sending completion after every individual clip. It prevents the backend from ending a turn before all queued speech has finished.

## Testing Against Open-LLM-VTuber

Start the backend server from the repository root:

```text
uv run run_server.py
```

Then press Play in Unity.

Expected successful Unity Console logs:

```text
[OpenLLM-VTuber] Connecting to ws://127.0.0.1:12393/renderer-ws
[OpenLLM-VTuber] WebSocket connected.
[OpenLLM-VTuber] Message type: renderer-ready
[OpenLLM-VTuber] Renderer observer ready.
[OpenLLM-VTuber] Heartbeat sent.
[OpenLLM-VTuber] Message type: heartbeat-ack
[OpenLLM-VTuber] Heartbeat acknowledged.
```

The renderer does not receive `/client-ws` setup messages such as `set-model-and-conf` or `control: start-mic` on connect. It receives mirrored conversation messages once the browser frontend drives a conversation.

When an audio payload is received:

```text
[OpenLLM-VTuber] Message type: audio
[OpenLLM-VTuber] Audio payload: hasAudio=True, displayText="...", actions=expressions=1, pictures=0, sounds=0, embodiment=affect=curious, gesture=head_tilt_small, gaze=user
[OpenLLM-VTuber] VRM expression adapter resolved: UniVRM10, component=UniVRM10.Vrm10Instance on Avatar
[OpenLLM-VTuber] UniVRM10 SetWeight: expression=surprised, key=..., weight=0.35, reason=affect:curious, applyInvoked=False
[OpenLLM-VTuber] VRM expression apply: affect=curious, expression=surprised, weight=0.35, decayEnabled=True, setSucceeded=True
[OpenLLM-VTuber] VRM presence motion applied: affect=curious, gesture=head_tilt_small, intensity=0.35
[OpenLLM-VTuber] VRM lipsync started: expression=aa, secondary=none
[OpenLLM-VTuber] Queued audio: queue=1, duration=1.234s, displayText="..."
[OpenLLM-VTuber] Started playback: duration=1.234s, remainingQueue=0, displayText="..."
[OpenLLM-VTuber] Finished playback.
[OpenLLM-VTuber] VRM lipsync ended; mouth closed.
[OpenLLM-VTuber] Message type: backend-synth-complete
[OpenLLM-VTuber] Backend synthesis complete.
```

If the backend omits embodiment:

```text
[OpenLLM-VTuber] Audio payload: hasAudio=True, displayText="...", actions=..., embodiment=none
```

If the backend sends a silent display payload:

```text
[OpenLLM-VTuber] Audio payload: hasAudio=False, displayText="...", actions=..., embodiment=...
[OpenLLM-VTuber] Skipped audio payload with no audio data.
```

## Static Implementation Note

This scaffold has not been runtime-tested in Unity in this environment. Compile behavior, NativeWebSocket behavior, and Unity audio playback should be verified in an actual Unity editor.

Unity runtime test checklist:

- NativeWebSocket package imports cleanly.
- UniVRM imports cleanly if using VRM expression support.
- The scripts compile without namespace or API errors.
- The GameObject connects to `ws://127.0.0.1:12393/renderer-ws`.
- Initial messages are logged.
- Audio payloads decode into nonzero-duration `AudioClip` objects.
- Clips play in the same order they arrive.
- The VRM expression driver resolves `UniVRM10` or `UniVRM 0.x`.
- `embodiment.affect.primary` changes trigger expression logs.
- Expression logs appear at playback start for each queued clip.
- Expression weights fade back down after the payload.
- The VRM presence driver binds to the avatar and logs motion at playback start for supported affects/gestures.
- Idle presence motion remains subtle and resets when the component is disabled.
- The VRM lip sync driver resolves the avatar expression adapter and opens/closes `aa` during speech.
- The mouth closes when playback finishes or is interrupted.
- Manual `Apply Test Expression` at weight `1` visibly changes the face when decay is disabled.
- In observer mode, `frontend-playback-complete` is not sent by Unity.
- `interrupt-signal` or `control: interrupt` stops the current clip and clears queued clips.

## Troubleshooting

### Connection Refused

Symptoms:

```text
WebSocket error
WebSocket closed
```

Checks:

- Confirm the server is running with `uv run run_server.py`.
- Confirm the backend port is `12393`.
- Confirm the URL is `ws://127.0.0.1:12393/renderer-ws`.
- If Unity is running on another machine, replace `127.0.0.1` with the backend machine's LAN IP and ensure the backend host/firewall allows access.

### Connected But No Audio Messages

The server sends initial messages immediately, but audio messages only appear during a conversation turn.

For this scaffold, Unity connects to `/renderer-ws` and receives mirrored conversation messages from the active browser frontend. Keep the browser frontend open on `/client-ws`, then drive the conversation through the browser as usual.

### Audio Does Not Play

Checks:

- Confirm an `AudioSource` exists and is not muted.
- Confirm Unity's Game view/audio output is not muted.
- Confirm logs show `Queued audio` and `Started playback`.
- Confirm the payload has `hasAudio=True`.
- If WAV decoding fails, the console should log why the payload was skipped.

Because this is an observer, the browser frontend may also play the same audio. Mute either Unity or the browser if duplicate audible playback is distracting during testing.

### Unknown Message Types

Unknown types are logged once and ignored. This is expected for backend messages the prototype does not need yet.

### JSON Parse Issues

The scripts use Unity `JsonUtility`, which is strict and only supports fields represented by serializable C# classes. The current models cover the fields needed for Phase 2B. If a future payload shape changes, add only the needed fields to `OpenLLMVtuberPayloadModels.cs`.

### NativeWebSocket Compile Errors

Confirm the NativeWebSocket package is installed through Package Manager. The main script depends on:

```csharp
using NativeWebSocket;
```

### UniVRM Expression Driver Does Nothing

Checks:

- Confirm UniVRM is installed.
- Confirm the VRM avatar is in the scene.
- Confirm the `Vrm Root` field points to the avatar root or the driver is attached to the avatar root.
- Confirm `OpenLLMVtuberWebSocketClient` has its `Vrm Expression Driver` field assigned.
- Confirm incoming payload logs include `embodiment=affect=...`.
- Disable **Enable Expression Decay** while testing.
- Run **Apply Test Expression** with `happy` and weight `1`.
- Confirm logs show `SetWeight` or `SetValue`, `setSucceeded=True`, and whether `applyInvoked` was true.
- Confirm the avatar has the expected preset expression. Expression availability varies by model and UniVRM/VRM version.
- If the adapter resolves and set calls succeed but the face does not move, the model may not contain that expression, the expression may be very subtle, or the UniVRM version may require a different update path.
- Use **Log Available Expressions** to inspect expression names discovered from the current UniVRM adapter.
- If `happy` is too subtle or neutral, set **Warm Expression** and **Amused Expression** to a more visible model-specific expression.

The model being in a T-pose is expected until a later animation phase. T-pose does not by itself prevent facial expression testing.

### VRM Presence Motion Does Nothing

Checks:

- Confirm `OpenLLMVtuberWebSocketClient` has its `Vrm Presence Driver` field assigned.
- Confirm **Vrm Root** points to the avatar scene instance or the driver is attached to the avatar root.
- Confirm logs show `VRM presence driver bound`.
- Confirm incoming audio payloads include embodiment with `curious`, `confused`, `warm`, `amused`, `surprised`, or `head_tilt_small`.
- Increase **Motion Intensity Multiplier**, **Max Head Tilt Degrees**, or **Max Nod Degrees** slightly for testing.
- Keep changes subtle once testing is complete.

### Avatar Still T-poses

Checks:

- Confirm the VRM root `Animator` has a Controller assigned.
- Confirm the Animator Controller contains an idle state.
- Confirm the idle state is the default orange state.
- Confirm the imported idle clip is set to **Humanoid** in the animation asset's **Rig** tab.
- Confirm the animation previews correctly on a humanoid model.
- Confirm the VRM root `Animator` has its **Avatar** field assigned.

### Avatar Slides Or Drifts

Checks:

- Disable **Apply Root Motion** on the VRM root `Animator`.
- Prefer in-place idle clips for this scaffold.
- If the clip itself contains forward/root translation, use a different idle clip or adjust the import settings in Unity.

### Presence Motion Feels Different After Adding Idle

The Animator now provides a moving base pose, and the presence driver layers extra motion on top. Retune `OpenLLMVtuberVrmPresenceDriver` after adding idle animation:

- lower **Idle Sway Amount** if the head feels too busy
- lower **Motion Intensity Multiplier** if speech reactions feel too strong
- raise **Motion Smooth Time** if motion feels sharp
- reduce **Max Head Tilt Degrees** or **Max Nod Degrees** if reactions over-rotate

### VRM Lip Sync Does Nothing

Checks:

- Confirm `OpenLLMVtuberWebSocketClient` has its `Vrm Lip Sync Driver` field assigned.
- Confirm **Vrm Root** points to the avatar scene instance or the driver is attached to the avatar root.
- Confirm logs show `VRM lipsync adapter resolved`.
- Confirm manual expression testing shows the mouth key, usually `aa`, visibly opens the mouth.
- Confirm Unity logs show `VRM lipsync started` when playback starts.
- Increase **Mouth Open Multiplier** if the mouth barely moves.
- Lower **Silence Threshold** if speech is being treated as silence.
- Confirm the active `AudioSource` is the same source used by `OpenLLMVtuberWebSocketClient`.

### UniVRM Compile/API Issues

The expression driver avoids compile-time UniVRM references and uses reflection against common UniVRM 1.0 and 0.x APIs. This is intentionally conservative for a scaffold, but exact API behavior still requires a Unity runtime test with the installed UniVRM package and actual VRM model.

## Next Phase

Phase 2F should add gaze/look-at mapping:

- Map `embodiment.gaze.target` to a small set of Unity scene targets.
- Keep unsupported gaze targets as no-op.
- Do not add gestures, lip sync, or Live2D behavior yet.
