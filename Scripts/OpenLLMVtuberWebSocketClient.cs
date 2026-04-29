using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using NativeWebSocket;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace OpenLLMVtuber.UnityClient
{
    public class OpenLLMVtuberWebSocketClient : MonoBehaviour
    {
        [Header("Connection")]
        [SerializeField]
        private string websocketUrl = "ws://127.0.0.1:12393/renderer-ws";

        [SerializeField]
        private bool connectOnStart = true;

        [Header("Heartbeat")]
        [SerializeField]
        private bool sendHeartbeat = true;

        [SerializeField]
        private float heartbeatIntervalSeconds = 10f;

        [Header("Audio Playback")]
        [SerializeField]
        private AudioSource audioSource;

        [SerializeField]
        private bool playAudioPayloads = true;

        [SerializeField]
        private bool sendPlaybackComplete = false;

        [Header("Optional VRM")]
        [SerializeField]
        private OpenLLMVtuberVrmExpressionDriver vrmExpressionDriver;

        [SerializeField]
        private OpenLLMVtuberVrmPresenceDriver vrmPresenceDriver;

        [SerializeField]
        private OpenLLMVtuberVrmLipSyncDriver vrmLipSyncDriver;

        [Header("Text Input")]
        [SerializeField]
        private TMP_InputField inputField;

        [SerializeField]
        private Button sendButton;

        private readonly HashSet<string> unknownTypesLogged = new HashSet<string>();
        private readonly Queue<QueuedAudioPayload> audioQueue = new Queue<QueuedAudioPayload>();
        private WebSocket websocket;
        private float heartbeatTimer;
        private Coroutine playbackCoroutine;
        private bool backendSynthComplete;
        private bool playbackCompleteSentForTurn;
        private bool isQuitting;

        private async void Start()
        {
            EnsureAudioSource();

            if (sendButton != null)
            {
                sendButton.onClick.AddListener(TrySendTextInput);
            }

            if (inputField != null)
            {
                // onSubmit fires when the user presses Enter while the field is focused.
                inputField.onSubmit.AddListener(OnInputFieldSubmit);
            }

            if (connectOnStart)
            {
                await Connect();
            }
        }

        private void Update()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            websocket?.DispatchMessageQueue();
#endif
            TickHeartbeat();
        }

        public async System.Threading.Tasks.Task Connect()
        {
            if (websocket != null && websocket.State == WebSocketState.Open)
            {
                Debug.Log("[OpenLLM-VTuber] WebSocket already connected.");
                return;
            }

            websocket = new WebSocket(websocketUrl);
            websocket.OnOpen += HandleOpen;
            websocket.OnError += HandleError;
            websocket.OnClose += HandleClose;
            websocket.OnMessage += HandleMessage;

            Debug.Log($"[OpenLLM-VTuber] Connecting to {websocketUrl}");
            await websocket.Connect();
        }

        private void HandleOpen()
        {
            Debug.Log("[OpenLLM-VTuber] WebSocket connected.");
            heartbeatTimer = 0f;
        }

        private void HandleError(string error)
        {
            Debug.LogError($"[OpenLLM-VTuber] WebSocket error: {error}");
        }

        private void HandleClose(WebSocketCloseCode closeCode)
        {
            Debug.Log($"[OpenLLM-VTuber] WebSocket closed: {closeCode}");
        }

        private void HandleMessage(byte[] bytes)
        {
            var message = Encoding.UTF8.GetString(bytes);
            if (!OpenLLMVtuberJson.TryParse(message, out MessageEnvelope envelope))
            {
                Debug.LogWarning("[OpenLLM-VTuber] Ignoring message with invalid JSON envelope.");
                return;
            }

            if (string.IsNullOrEmpty(envelope.type))
            {
                Debug.LogWarning("[OpenLLM-VTuber] Ignoring message without a type field.");
                return;
            }

            Debug.Log($"[OpenLLM-VTuber] Message type: {envelope.type}");
            HandleTypedMessage(envelope.type, message);
        }

        private void HandleTypedMessage(string type, string json)
        {
            switch (type)
            {
                case "config-files":
                    HandleConfigFiles(json);
                    break;
                case "audio":
                    HandleAudio(json);
                    break;
                case "full-text":
                    HandleFullText(json);
                    break;
                case "control":
                    HandleControl(json);
                    break;
                case "interrupt-signal":
                    HandleInterruptSignal(json);
                    break;
                case "backend-synth-complete":
                    HandleBackendSynthComplete();
                    break;
                case "force-new-message":
                    Debug.Log("[OpenLLM-VTuber] Force new message.");
                    break;
                case "set-model-and-conf":
                    HandleSetModelAndConfig(json);
                    break;
                case "group-update":
                    HandleGroupUpdate(json);
                    break;
                case "heartbeat-ack":
                    Debug.Log("[OpenLLM-VTuber] Heartbeat acknowledged.");
                    break;
                case "renderer-ready":
                    Debug.Log("[OpenLLM-VTuber] Renderer observer ready.");
                    break;
                case "error":
                    HandleErrorPayload(json);
                    break;
                default:
                    LogUnknownTypeOnce(type);
                    break;
            }
        }

        private void HandleConfigFiles(string json)
        {
            if (OpenLLMVtuberJson.TryParse(json, out ConfigFilesPayload payload))
            {
                var count = payload.configs == null ? 0 : payload.configs.Length;
                Debug.Log($"[OpenLLM-VTuber] Config files received: {count}");
            }
        }

        private void HandleAudio(string json)
        {
            if (!OpenLLMVtuberJson.TryParse(json, out AudioPayload payload))
            {
                return;
            }

            var text = payload.display_text == null ? "" : payload.display_text.text;
            var actionSummary = payload.actions == null ? "none" : payload.actions.ToSummary();
            var embodimentSummary = payload.embodiment == null
                ? "none"
                : payload.embodiment.ToSummary();

            Debug.Log(
                "[OpenLLM-VTuber] Audio payload: "
                + $"hasAudio={payload.HasAudio()}, "
                + $"displayText=\"{SafeForLog(text)}\", "
                + $"actions={actionSummary}, "
                + $"embodiment={embodimentSummary}"
            );

            if (!playAudioPayloads)
            {
                Debug.Log("[OpenLLM-VTuber] Audio playback disabled; payload not queued.");
                return;
            }

            if (!payload.HasAudio())
            {
                Debug.Log("[OpenLLM-VTuber] Skipped audio payload with no audio data.");
                MaybeSendPlaybackComplete();
                return;
            }

            QueueAudioPayload(payload, text, payload.embodiment);
        }

        private void NotifyVrmExpressionDriver(EmbodimentPayload embodiment)
        {
            if (vrmExpressionDriver == null || embodiment?.affect == null)
            {
                return;
            }

            vrmExpressionDriver.ApplyAffect(
                embodiment.affect.primary,
                embodiment.affect.intensity
            );
        }

        private void NotifyVrmPresenceDriver(EmbodimentPayload embodiment)
        {
            if (vrmPresenceDriver == null || embodiment == null)
            {
                return;
            }

            vrmPresenceDriver.ApplyEmbodiment(embodiment);
        }

        private void HandleFullText(string json)
        {
            if (OpenLLMVtuberJson.TryParse(json, out FullTextPayload payload))
            {
                Debug.Log($"[OpenLLM-VTuber] Full text: {SafeForLog(payload.text)}");
            }
        }

        private void HandleControl(string json)
        {
            if (OpenLLMVtuberJson.TryParse(json, out ControlPayload payload))
            {
                Debug.Log($"[OpenLLM-VTuber] Control: {payload.text}");

                if (payload.text == "conversation-chain-start")
                {
                    backendSynthComplete = false;
                    playbackCompleteSentForTurn = false;
                }
                else if (payload.text == "interrupt" || payload.text == "conversation-interrupted")
                {
                    StopAndClearPlayback("control:" + payload.text);
                }
            }
        }

        private void HandleInterruptSignal(string json)
        {
            if (OpenLLMVtuberJson.TryParse(json, out ControlPayload payload))
            {
                Debug.Log($"[OpenLLM-VTuber] Interrupt signal: {payload.text}");
                StopAndClearPlayback("interrupt-signal:" + payload.text);
            }
        }

        private void HandleBackendSynthComplete()
        {
            Debug.Log("[OpenLLM-VTuber] Backend synthesis complete.");
            backendSynthComplete = true;
            MaybeSendPlaybackComplete();
        }

        private void HandleSetModelAndConfig(string json)
        {
            if (OpenLLMVtuberJson.TryParse(json, out SetModelAndConfigPayload payload))
            {
                Debug.Log(
                    "[OpenLLM-VTuber] Model/config initialized: "
                    + $"conf={payload.conf_name}, client_uid={payload.client_uid}"
                );
            }
        }

        private void HandleGroupUpdate(string json)
        {
            if (OpenLLMVtuberJson.TryParse(json, out GroupUpdatePayload payload))
            {
                var count = payload.members == null ? 0 : payload.members.Length;
                Debug.Log($"[OpenLLM-VTuber] Group update: members={count}, isOwner={payload.is_owner}");
            }
        }

        private void HandleErrorPayload(string json)
        {
            if (OpenLLMVtuberJson.TryParse(json, out ErrorPayload payload))
            {
                Debug.LogError($"[OpenLLM-VTuber] Server error: {payload.message}");
            }
        }

        // -------------------------------------------------------------------------
        // Outbound: text input and interrupt
        // -------------------------------------------------------------------------

        /// <summary>
        /// Send user text to Nyx-Server as a text-input message.
        /// Safe to call from UI buttons, other scripts, or editor tooling.
        /// Blank or whitespace strings are silently ignored.
        /// </summary>
        public async void SendTextInput(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (websocket == null || websocket.State != WebSocketState.Open)
            {
                Debug.LogWarning("[OpenLLM-VTuber] Cannot send text input; websocket is not open.");
                return;
            }

            // JsonUtility handles all JSON escaping (quotes, backslashes, control chars).
            var message = new TextInputMessage { type = "text-input", text = text };
            var json = JsonUtility.ToJson(message);

            try
            {
                await websocket.SendText(json);
                if (inputField != null)
                {
                    inputField.SetTextWithoutNotify(string.Empty);
                    inputField.ActivateInputField();
                }
                Debug.Log($"[OpenLLM-VTuber] Text input sent: \"{SafeForLog(text)}\"");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[OpenLLM-VTuber] Failed to send text input: {exception.Message}");
            }
        }

        /// <summary>
        /// Send an interrupt to Nyx-Server, stopping the current generation turn.
        /// Also triggered automatically by the Escape key.
        /// </summary>
        public async void SendInterrupt()
        {
            if (websocket == null || websocket.State != WebSocketState.Open)
            {
                Debug.LogWarning("[OpenLLM-VTuber] Cannot send interrupt; websocket is not open.");
                return;
            }

            try
            {
                await websocket.SendText("{\"type\":\"interrupt\"}");
                Debug.Log("[OpenLLM-VTuber] Interrupt sent.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[OpenLLM-VTuber] Failed to send interrupt: {exception.Message}");
            }
        }

        // Reads the current inputField text and delegates to SendTextInput.
        private void TrySendTextInput()
        {
            if (inputField == null)
            {
                return;
            }

            SendTextInput(inputField.text);
        }

        // TMP_InputField.onSubmit passes the submitted text as a string argument.
        private void OnInputFieldSubmit(string submittedText)
        {
            SendTextInput(submittedText);
        }

        private void QueueAudioPayload(
            AudioPayload payload,
            string displayText,
            EmbodimentPayload embodiment
        )
        {
            try
            {
                var audioBytes = Convert.FromBase64String(payload.audio);
                var clip = WavAudioClip.CreateFromWavBytes(audioBytes, "OpenLLM-VTuber Audio");
                if (clip == null)
                {
                    Debug.LogWarning("[OpenLLM-VTuber] Skipped audio payload because WAV decoding returned no clip.");
                    MaybeSendPlaybackComplete();
                    return;
                }

                var affect = GetAffectPrimary(embodiment);
                audioQueue.Enqueue(new QueuedAudioPayload(clip, displayText, embodiment));
                Debug.Log(
                    "[OpenLLM-VTuber] Queued audio: "
                    + $"queue={audioQueue.Count}, "
                    + $"duration={clip.length:0.000}s, "
                    + $"affect={affect}, "
                    + $"displayText=\"{SafeForLog(displayText)}\""
                );

                if (playbackCoroutine == null)
                {
                    playbackCoroutine = StartCoroutine(ProcessAudioQueue());
                }
            }
            catch (FormatException exception)
            {
                Debug.LogWarning($"[OpenLLM-VTuber] Skipped audio payload with invalid base64: {exception.Message}");
                MaybeSendPlaybackComplete();
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[OpenLLM-VTuber] Skipped audio payload after decode error: {exception.Message}");
                MaybeSendPlaybackComplete();
            }
        }

        private IEnumerator ProcessAudioQueue()
        {
            EnsureAudioSource();

            while (audioQueue.Count > 0)
            {
                var item = audioQueue.Dequeue();
                if (item.Clip == null)
                {
                    Debug.LogWarning("[OpenLLM-VTuber] Skipped queued item with no AudioClip.");
                    continue;
                }

                var affect = GetAffectPrimary(item.Embodiment);
                NotifyVrmExpressionDriver(item.Embodiment);
                NotifyVrmPresenceDriver(item.Embodiment);
                audioSource.clip = item.Clip;
                audioSource.Play();
                NotifyLipSyncStart();
                Debug.Log(
                    "[OpenLLM-VTuber] Started playback: "
                    + $"duration={item.Clip.length:0.000}s, "
                    + $"remainingQueue={audioQueue.Count}, "
                    + $"affect={affect}, "
                    + $"displayText=\"{SafeForLog(item.DisplayText)}\""
                );

                while (audioSource != null && audioSource.isPlaying)
                {
                    yield return null;
                }

                Debug.Log("[OpenLLM-VTuber] Finished playback.");
                NotifyLipSyncEnd();
            }

            playbackCoroutine = null;
            MaybeSendPlaybackComplete();
        }

        private void StopAndClearPlayback(string reason)
        {
            audioQueue.Clear();

            if (playbackCoroutine != null)
            {
                StopCoroutine(playbackCoroutine);
                playbackCoroutine = null;
            }

            if (audioSource != null)
            {
                audioSource.Stop();
                audioSource.clip = null;
            }

            NotifyLipSyncEnd();
            Debug.Log($"[OpenLLM-VTuber] Cleared audio playback queue: {reason}");
            MaybeSendPlaybackComplete();
        }

        private void NotifyLipSyncStart()
        {
            if (vrmLipSyncDriver == null)
            {
                return;
            }

            vrmLipSyncDriver.BeginLipSync(audioSource);
        }

        private void NotifyLipSyncEnd()
        {
            if (vrmLipSyncDriver == null)
            {
                return;
            }

            vrmLipSyncDriver.EndLipSync();
        }

        private async void MaybeSendPlaybackComplete()
        {
            if (!sendPlaybackComplete || playbackCompleteSentForTurn || !backendSynthComplete)
            {
                return;
            }

            if (playbackCoroutine != null || audioQueue.Count > 0 || (audioSource != null && audioSource.isPlaying))
            {
                return;
            }

            if (websocket == null || websocket.State != WebSocketState.Open)
            {
                Debug.LogWarning("[OpenLLM-VTuber] Cannot send frontend-playback-complete; websocket is not open.");
                return;
            }

            try
            {
                await websocket.SendText("{\"type\":\"frontend-playback-complete\"}");
                playbackCompleteSentForTurn = true;
                Debug.Log("[OpenLLM-VTuber] Sent frontend-playback-complete.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[OpenLLM-VTuber] Failed to send frontend-playback-complete: {exception.Message}");
            }
        }

        private void LogUnknownTypeOnce(string type)
        {
            if (unknownTypesLogged.Add(type))
            {
                Debug.LogWarning($"[OpenLLM-VTuber] Unknown message type: {type}");
            }
        }

        private async void TickHeartbeat()
        {
            if (!sendHeartbeat || websocket == null || websocket.State != WebSocketState.Open)
            {
                return;
            }

            heartbeatTimer += Time.deltaTime;
            if (heartbeatTimer < heartbeatIntervalSeconds)
            {
                return;
            }

            heartbeatTimer = 0f;
            try
            {
                await websocket.SendText("{\"type\":\"heartbeat\"}");
                Debug.Log("[OpenLLM-VTuber] Heartbeat sent.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[OpenLLM-VTuber] Failed to send heartbeat: {exception.Message}");
            }
        }

        private void EnsureAudioSource()
        {
            if (audioSource != null)
            {
                return;
            }

            audioSource = GetComponent<AudioSource>();
            if (audioSource == null)
            {
                audioSource = gameObject.AddComponent<AudioSource>();
            }
        }

        private static string SafeForLog(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }

            const int maxLength = 120;
            var singleLine = value.Replace("\r", " ").Replace("\n", " ");
            return singleLine.Length <= maxLength
                ? singleLine
                : singleLine.Substring(0, maxLength) + "...";
        }

        private static string GetAffectPrimary(EmbodimentPayload embodiment)
        {
            if (embodiment == null || embodiment.affect == null)
            {
                return "none";
            }

            return string.IsNullOrEmpty(embodiment.affect.primary)
                ? "unknown"
                : embodiment.affect.primary;
        }

        private async void OnApplicationQuit()
        {
            isQuitting = true;
            await CloseWebSocket();
        }

        private async void OnDestroy()
        {
            if (!isQuitting)
            {
                await CloseWebSocket();
            }
        }

        private async System.Threading.Tasks.Task CloseWebSocket()
        {
            if (websocket == null)
            {
                return;
            }

            try
            {
                websocket.OnOpen -= HandleOpen;
                websocket.OnError -= HandleError;
                websocket.OnClose -= HandleClose;
                websocket.OnMessage -= HandleMessage;
                await websocket.Close();
                Debug.Log("[OpenLLM-VTuber] WebSocket close requested.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[OpenLLM-VTuber] WebSocket close failed: {exception.Message}");
            }
            finally
            {
                websocket = null;
            }
        }

        private readonly struct QueuedAudioPayload
        {
            public QueuedAudioPayload(
                AudioClip clip,
                string displayText,
                EmbodimentPayload embodiment
            )
            {
                Clip = clip;
                DisplayText = displayText;
                Embodiment = embodiment;
            }

            public AudioClip Clip { get; }
            public string DisplayText { get; }
            public EmbodimentPayload Embodiment { get; }
        }

        // Used exclusively with JsonUtility.ToJson so escaping is handled correctly.
        [Serializable]
        private struct TextInputMessage
        {
            public string type;
            public string text;
        }
    }

    internal static class WavAudioClip
    {
        public static AudioClip CreateFromWavBytes(byte[] wavBytes, string clipName)
        {
            if (wavBytes == null || wavBytes.Length < 44)
            {
                throw new ArgumentException("WAV data is missing or too short.");
            }

            if (ReadAscii(wavBytes, 0, 4) != "RIFF" || ReadAscii(wavBytes, 8, 4) != "WAVE")
            {
                throw new ArgumentException("Audio payload is not a RIFF/WAVE file.");
            }

            var offset = 12;
            var channels = 0;
            var sampleRate = 0;
            var bitsPerSample = 0;
            var audioFormat = 0;
            var dataOffset = -1;
            var dataSize = 0;

            while (offset + 8 <= wavBytes.Length)
            {
                var chunkId = ReadAscii(wavBytes, offset, 4);
                var chunkSize = ReadInt32LittleEndian(wavBytes, offset + 4);
                var chunkDataOffset = offset + 8;

                if (chunkDataOffset + chunkSize > wavBytes.Length)
                {
                    throw new ArgumentException($"WAV chunk {chunkId} exceeds payload length.");
                }

                if (chunkId == "fmt ")
                {
                    audioFormat = ReadInt16LittleEndian(wavBytes, chunkDataOffset);
                    channels = ReadInt16LittleEndian(wavBytes, chunkDataOffset + 2);
                    sampleRate = ReadInt32LittleEndian(wavBytes, chunkDataOffset + 4);
                    bitsPerSample = ReadInt16LittleEndian(wavBytes, chunkDataOffset + 14);
                }
                else if (chunkId == "data")
                {
                    dataOffset = chunkDataOffset;
                    dataSize = chunkSize;
                }

                offset = chunkDataOffset + chunkSize + (chunkSize % 2);
            }

            if (channels <= 0 || sampleRate <= 0 || bitsPerSample <= 0 || dataOffset < 0 || dataSize <= 0)
            {
                throw new ArgumentException("WAV payload is missing fmt or data chunks.");
            }

            var samples = DecodeSamples(wavBytes, dataOffset, dataSize, audioFormat, bitsPerSample);
            var frameCount = samples.Length / channels;
            var clip = AudioClip.Create(clipName, frameCount, channels, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static float[] DecodeSamples(byte[] bytes, int offset, int dataSize, int audioFormat, int bitsPerSample)
        {
            if (audioFormat == 3 && bitsPerSample == 32)
            {
                var sampleCount = dataSize / 4;
                var samples = new float[sampleCount];
                for (var i = 0; i < sampleCount; i++)
                {
                    samples[i] = BitConverter.ToSingle(bytes, offset + i * 4);
                }
                return samples;
            }

            if (audioFormat != 1)
            {
                throw new ArgumentException($"Unsupported WAV format code {audioFormat}; expected PCM or IEEE float.");
            }

            switch (bitsPerSample)
            {
                case 8:
                    return DecodeUnsigned8(bytes, offset, dataSize);
                case 16:
                    return DecodeSigned16(bytes, offset, dataSize);
                case 24:
                    return DecodeSigned24(bytes, offset, dataSize);
                case 32:
                    return DecodeSigned32(bytes, offset, dataSize);
                default:
                    throw new ArgumentException($"Unsupported PCM bit depth {bitsPerSample}.");
            }
        }

        private static float[] DecodeUnsigned8(byte[] bytes, int offset, int dataSize)
        {
            var samples = new float[dataSize];
            for (var i = 0; i < dataSize; i++)
            {
                samples[i] = (bytes[offset + i] - 128) / 128f;
            }
            return samples;
        }

        private static float[] DecodeSigned16(byte[] bytes, int offset, int dataSize)
        {
            var sampleCount = dataSize / 2;
            var samples = new float[sampleCount];
            for (var i = 0; i < sampleCount; i++)
            {
                samples[i] = ReadInt16LittleEndian(bytes, offset + i * 2) / 32768f;
            }
            return samples;
        }

        private static float[] DecodeSigned24(byte[] bytes, int offset, int dataSize)
        {
            var sampleCount = dataSize / 3;
            var samples = new float[sampleCount];
            for (var i = 0; i < sampleCount; i++)
            {
                var sampleOffset = offset + i * 3;
                var value = bytes[sampleOffset] | (bytes[sampleOffset + 1] << 8) | (bytes[sampleOffset + 2] << 16);
                if ((value & 0x800000) != 0)
                {
                    value |= unchecked((int)0xFF000000);
                }
                samples[i] = value / 8388608f;
            }
            return samples;
        }

        private static float[] DecodeSigned32(byte[] bytes, int offset, int dataSize)
        {
            var sampleCount = dataSize / 4;
            var samples = new float[sampleCount];
            for (var i = 0; i < sampleCount; i++)
            {
                samples[i] = ReadInt32LittleEndian(bytes, offset + i * 4) / 2147483648f;
            }
            return samples;
        }

        private static string ReadAscii(byte[] bytes, int offset, int length)
        {
            return Encoding.ASCII.GetString(bytes, offset, length);
        }

        private static short ReadInt16LittleEndian(byte[] bytes, int offset)
        {
            return BitConverter.ToInt16(bytes, offset);
        }

        private static int ReadInt32LittleEndian(byte[] bytes, int offset)
        {
            return BitConverter.ToInt32(bytes, offset);
        }
    }
}