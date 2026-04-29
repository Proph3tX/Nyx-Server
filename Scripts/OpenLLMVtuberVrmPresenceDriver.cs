using UnityEngine;

namespace OpenLLMVtuber.UnityClient
{
    public class OpenLLMVtuberVrmPresenceDriver : MonoBehaviour
    {
        [Header("VRM Target")]
        [SerializeField]
        private GameObject vrmRoot;

        [SerializeField]
        private Animator humanoidAnimator;

        [Header("Idle Motion")]
        [SerializeField]
        private bool enableIdleMotion = true;

        [SerializeField]
        [Range(0f, 3f)]
        private float idleSwayAmount = 1.8f;

        [SerializeField]
        [Range(0f, 0.05f)]
        private float idleBreathAmount = 0.0038f;

        [SerializeField]
        [Range(0.1f, 3f)]
        private float idleSpeed = 0.75f;

        [Header("Presence Motion")]
        [SerializeField]
        [Range(0f, 5f)]
        private float motionIntensityMultiplier = 3f;

        [SerializeField]
        [Range(0f, 20f)]
        private float maxHeadTiltDegrees = 12f;

        [SerializeField]
        [Range(0f, 10f)]
        private float maxNodDegrees = 7f;

        [SerializeField]
        [Range(0f, 0.08f)]
        private float maxRecoilDistance = 0.02f;

        [SerializeField]
        [Range(0.02f, 1f)]
        private float motionSmoothTime = 0.25f;

        private Transform rootTransform;
        private Transform chestTransform;
        private Transform headTransform;
        private PoseState rootPose;
        private PoseState chestPose;
        private PoseState headPose;
        private Vector3 targetRootOffset;
        private Vector3 targetChestEuler;
        private Vector3 targetHeadEuler;
        private Vector3 currentRootOffset;
        private Vector3 currentChestEuler;
        private Vector3 currentHeadEuler;
        private Vector3 rootOffsetVelocity;
        private Vector3 chestEulerVelocity;
        private Vector3 headEulerVelocity;
        private bool bound;

        private void Awake()
        {
            BindAvatar();
        }

        private void LateUpdate()
        {
            if (!bound)
            {
                return;
            }

            var idlePhase = Time.time * idleSpeed;
            var idleHeadEuler = Vector3.zero;
            var idleChestEuler = Vector3.zero;
            var idleRootOffset = Vector3.zero;

            if (enableIdleMotion)
            {
                idleHeadEuler.z = Mathf.Sin(idlePhase * 1.23f) * idleSwayAmount;
                idleChestEuler.x = Mathf.Sin(idlePhase) * idleSwayAmount * 0.35f;
                idleRootOffset.y = Mathf.Sin(idlePhase * 1.7f) * idleBreathAmount;
            }

            currentRootOffset = SmoothVector(
                currentRootOffset,
                targetRootOffset + idleRootOffset,
                ref rootOffsetVelocity
            );
            currentChestEuler = SmoothVector(
                currentChestEuler,
                targetChestEuler + idleChestEuler,
                ref chestEulerVelocity
            );
            currentHeadEuler = SmoothVector(
                currentHeadEuler,
                targetHeadEuler + idleHeadEuler,
                ref headEulerVelocity
            );

            ApplyLocalPosition(rootTransform, rootPose, currentRootOffset);
            ApplyLocalRotation(chestTransform, chestPose, currentChestEuler);
            ApplyLocalRotation(headTransform, headPose, currentHeadEuler);

            targetRootOffset = Vector3.Lerp(targetRootOffset, Vector3.zero, Time.deltaTime * 2.8f);
            targetChestEuler = Vector3.Lerp(targetChestEuler, Vector3.zero, Time.deltaTime * 2.4f);
            targetHeadEuler = Vector3.Lerp(targetHeadEuler, Vector3.zero, Time.deltaTime * 2.6f);
        }

        public void ApplyEmbodiment(EmbodimentPayload embodiment)
        {
            if (embodiment == null)
            {
                return;
            }

            if (!bound && !BindAvatar())
            {
                return;
            }

            var affect = SafeLower(embodiment.affect?.primary);
            var gesture = SafeLower(embodiment.gesture?.name);
            var affectIntensity = Clamp01OrDefault(embodiment.affect?.intensity, 0.35f);
            var gestureIntensity = Clamp01OrDefault(embodiment.gesture?.intensity, affectIntensity);
            var intensity = Mathf.Clamp01(
                Mathf.Max(affectIntensity, gestureIntensity) * motionIntensityMultiplier
            );

            if (ShouldTiltHead(affect, gesture))
            {
                targetHeadEuler = new Vector3(0f, 0f, maxHeadTiltDegrees * intensity);
                targetChestEuler = new Vector3(
                    maxNodDegrees * 0.25f * intensity,
                    0f,
                    maxHeadTiltDegrees * 0.18f * intensity
                );
            }
            else if (affect == "warm" || affect == "amused")
            {
                targetHeadEuler = new Vector3(maxNodDegrees * intensity, 0f, 0f);
                targetChestEuler = new Vector3(maxNodDegrees * 0.5f * intensity, 0f, 0f);
            }
            else if (affect == "surprised")
            {
                targetRootOffset = new Vector3(0f, 0f, -maxRecoilDistance * intensity);
                targetHeadEuler = new Vector3(-maxNodDegrees * intensity, 0f, 0f);
                targetChestEuler = new Vector3(-maxNodDegrees * 0.6f * intensity, 0f, 0f);
            }
            else
            {
                return;
            }

            Debug.Log(
                "[OpenLLM-VTuber] VRM presence motion applied: "
                + $"affect={Describe(affect)}, gesture={Describe(gesture)}, intensity={intensity:0.00}"
            );
        }

        public bool BindAvatar()
        {
            var root = vrmRoot == null ? gameObject : vrmRoot;
            if (root == null)
            {
                return false;
            }

            rootTransform = root.transform;
            humanoidAnimator = humanoidAnimator == null
                ? root.GetComponentInChildren<Animator>(true)
                : humanoidAnimator;

            if (humanoidAnimator != null && humanoidAnimator.isHuman)
            {
                headTransform = humanoidAnimator.GetBoneTransform(HumanBodyBones.Head);
                chestTransform = humanoidAnimator.GetBoneTransform(HumanBodyBones.UpperChest)
                    ?? humanoidAnimator.GetBoneTransform(HumanBodyBones.Chest)
                    ?? humanoidAnimator.GetBoneTransform(HumanBodyBones.Neck);
            }

            headTransform = headTransform == null ? FindByName(root.transform, "head") : headTransform;
            chestTransform = chestTransform == null ? FindByName(root.transform, "chest") : chestTransform;

            rootPose = PoseState.Capture(rootTransform);
            chestPose = PoseState.Capture(chestTransform);
            headPose = PoseState.Capture(headTransform);
            bound = rootTransform != null;

            if (bound)
            {
                Debug.Log(
                    "[OpenLLM-VTuber] VRM presence driver bound: "
                    + $"root={NameOf(rootTransform)}, chest={NameOf(chestTransform)}, head={NameOf(headTransform)}"
                );
            }

            return bound;
        }

        private void OnDisable()
        {
            RestorePose();
        }

        private void OnDestroy()
        {
            RestorePose();
        }

        private void RestorePose()
        {
            rootPose.Restore(rootTransform);
            chestPose.Restore(chestTransform);
            headPose.Restore(headTransform);
            currentRootOffset = Vector3.zero;
            currentChestEuler = Vector3.zero;
            currentHeadEuler = Vector3.zero;
            targetRootOffset = Vector3.zero;
            targetChestEuler = Vector3.zero;
            targetHeadEuler = Vector3.zero;
        }

        private Vector3 SmoothVector(Vector3 current, Vector3 target, ref Vector3 velocity)
        {
            return Vector3.SmoothDamp(
                current,
                target,
                ref velocity,
                motionSmoothTime
            );
        }

        private void ApplyLocalPosition(Transform transform, PoseState pose, Vector3 offset)
        {
            if (transform == null || !pose.IsValid)
            {
                return;
            }

            transform.localPosition = pose.LocalPosition + offset;
        }

        private void ApplyLocalRotation(Transform transform, PoseState pose, Vector3 eulerOffset)
        {
            if (transform == null || !pose.IsValid)
            {
                return;
            }

            transform.localRotation = pose.LocalRotation * Quaternion.Euler(eulerOffset);
        }

        private static bool ShouldTiltHead(string affect, string gesture)
        {
            return gesture == "head_tilt_small" || affect == "curious" || affect == "confused";
        }

        private static float Clamp01OrDefault(float? value, float fallback)
        {
            if (!value.HasValue || float.IsNaN(value.Value))
            {
                return fallback;
            }

            return Mathf.Clamp01(value.Value);
        }

        private static string SafeLower(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "" : value.ToLowerInvariant();
        }

        private static string Describe(string value)
        {
            return string.IsNullOrEmpty(value) ? "none" : value;
        }

        private static string NameOf(Transform transform)
        {
            return transform == null ? "none" : transform.name;
        }

        private static Transform FindByName(Transform root, string contains)
        {
            if (root == null || string.IsNullOrEmpty(contains))
            {
                return null;
            }

            var lower = contains.ToLowerInvariant();
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (transform.name.ToLowerInvariant().Contains(lower))
                {
                    return transform;
                }
            }

            return null;
        }

        private readonly struct PoseState
        {
            public readonly bool IsValid;
            public readonly Vector3 LocalPosition;
            public readonly Quaternion LocalRotation;

            private PoseState(Vector3 localPosition, Quaternion localRotation)
            {
                IsValid = true;
                LocalPosition = localPosition;
                LocalRotation = localRotation;
            }

            public static PoseState Capture(Transform transform)
            {
                return transform == null
                    ? default
                    : new PoseState(transform.localPosition, transform.localRotation);
            }

            public void Restore(Transform transform)
            {
                if (transform == null || !IsValid)
                {
                    return;
                }

                transform.localPosition = LocalPosition;
                transform.localRotation = LocalRotation;
            }
        }
    }
}
