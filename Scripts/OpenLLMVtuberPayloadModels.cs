using System;
using UnityEngine;

namespace OpenLLMVtuber.UnityClient
{
    [Serializable]
    public class MessageEnvelope
    {
        public string type;
    }

    [Serializable]
    public class AudioPayload
    {
        public string type;
        public string audio;
        public float[] volumes;
        public int slice_length;
        public DisplayTextPayload display_text;
        public ActionsPayload actions;
        public EmbodimentPayload embodiment;
        public bool forwarded;

        public bool HasAudio()
        {
            return !string.IsNullOrEmpty(audio);
        }
    }

    [Serializable]
    public class DisplayTextPayload
    {
        public string text;
        public string name;
        public string avatar;
    }

    [Serializable]
    public class ActionsPayload
    {
        public int[] expressions;
        public string[] pictures;
        public string[] sounds;

        public string ToSummary()
        {
            var expressionCount = expressions == null ? 0 : expressions.Length;
            var pictureCount = pictures == null ? 0 : pictures.Length;
            var soundCount = sounds == null ? 0 : sounds.Length;
            return $"expressions={expressionCount}, pictures={pictureCount}, sounds={soundCount}";
        }
    }

    [Serializable]
    public class EmbodimentPayload
    {
        public string schema_version;
        public string source;
        public string character_id;
        public string sequence_hint;
        public EmbodimentAffect affect;
        public EmbodimentStance stance;
        public EmbodimentGesture gesture;
        public EmbodimentGaze gaze;
        public EmbodimentTiming timing;
        public EmbodimentPolicy policy;

        public string ToSummary()
        {
            var primary = affect == null || string.IsNullOrEmpty(affect.primary)
                ? "unknown"
                : affect.primary;
            var gestureName = gesture == null || string.IsNullOrEmpty(gesture.name)
                ? "unknown"
                : gesture.name;
            var gazeTarget = gaze == null || string.IsNullOrEmpty(gaze.target)
                ? "unknown"
                : gaze.target;
            return $"affect={primary}, gesture={gestureName}, gaze={gazeTarget}";
        }
    }

    [Serializable]
    public class EmbodimentAffect
    {
        public string primary;
        public string secondary;
        public float intensity;
    }

    [Serializable]
    public class EmbodimentStance
    {
        public string mode;
        public string posture_bias;
        public float composure;
    }

    [Serializable]
    public class EmbodimentGesture
    {
        public string name;
        public float intensity;
        public float speed;
        public int duration_ms;
        public bool interruptible;
    }

    [Serializable]
    public class EmbodimentGaze
    {
        public string target;
        public float engagement;
        public float offset_x;
        public float offset_y;
        public float wander;
    }

    [Serializable]
    public class EmbodimentTiming
    {
        public string start_anchor;
        public int attack_ms;
        public int release_ms;
    }

    [Serializable]
    public class EmbodimentPolicy
    {
        public int priority;
        public bool return_to_baseline;
        public bool allow_fallback;
    }

    [Serializable]
    public class ConfigFilesPayload
    {
        public string type;
        public string[] configs;
    }

    [Serializable]
    public class FullTextPayload
    {
        public string type;
        public string text;
    }

    [Serializable]
    public class ControlPayload
    {
        public string type;
        public string text;
    }

    [Serializable]
    public class SetModelAndConfigPayload
    {
        public string type;
        public string conf_name;
        public string conf_uid;
        public string client_uid;
    }

    [Serializable]
    public class GroupUpdatePayload
    {
        public string type;
        public string[] members;
        public bool is_owner;
    }

    [Serializable]
    public class ErrorPayload
    {
        public string type;
        public string message;
    }

    public static class OpenLLMVtuberJson
    {
        public static bool TryParse<T>(string json, out T payload)
        {
            payload = default;
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            try
            {
                payload = JsonUtility.FromJson<T>(json);
                return payload != null;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[OpenLLM-VTuber] JSON parse failed for {typeof(T).Name}: {exception.Message}");
                return false;
            }
        }
    }
}
