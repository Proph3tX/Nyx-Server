using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace OpenLLMVtuber.UnityClient
{
    public class OpenLLMVtuberVrmExpressionDriver : MonoBehaviour
    {
        [Serializable]
        public class AffectExpressionMapping
        {
            public string affectName = "neutral";
            public string expressionName = "neutral";
            [Range(0f, 1f)]
            public float weightMultiplier = 1f;
        }

        [Header("VRM Target")]
        [SerializeField]
        private GameObject vrmRoot;

        [Header("Expression Mapping")]
        [SerializeField]
        private List<AffectExpressionMapping> affectMappings = new List<AffectExpressionMapping>();

        [Header("Affect Expression Overrides")]
        [SerializeField]
        private string neutralExpression = "";

        [SerializeField]
        private string curiousExpression = "surprised";

        [SerializeField]
        private string warmExpression = "happy";

        [SerializeField]
        private string amusedExpression = "happy";

        [SerializeField]
        private string surprisedExpression = "surprised";

        [SerializeField]
        private string sadExpression = "sad";

        [SerializeField]
        private string concernedExpression = "sad";

        [SerializeField]
        private string angryExpression = "angry";

        [SerializeField]
        private string confusedExpression = "surprised";

        [SerializeField]
        [Range(0f, 1f)]
        private float defaultWeight = 0.65f;

        [SerializeField]
        [Range(0f, 1f)]
        private float minimumVisibleWeight = 0.45f;

        [SerializeField]
        [Range(0f, 3f)]
        private float expressionWeightMultiplier = 1f;

        [SerializeField]
        [Range(0.1f, 10f)]
        private float fadeInSpeed = 6f;

        [SerializeField]
        [Range(0.1f, 10f)]
        private float decaySpeed = 2f;

        [SerializeField]
        private bool enableExpressionDecay = true;

        [Header("Expression Stabilizer")]
        [SerializeField]
        [Range(0f, 5f)]
        private float minimumEmotionHoldSeconds = 1.2f;

        [SerializeField]
        [Range(0f, 1f)]
        private float strongEmotionInterruptThreshold = 0.65f;

        [SerializeField]
        [Range(0f, 1f)]
        private float weakEmotionIgnoreThreshold = 0.35f;

        [SerializeField]
        private bool sameEmotionRefreshesHold = true;

        [SerializeField]
        private bool neutralAllowsDecayOnly = true;

        [SerializeField]
        private bool verboseStabilizerLogging;

        [Header("Manual Test")]
        [SerializeField]
        private string testExpressionName = "happy";

        [SerializeField]
        [Range(0f, 1f)]
        private float testExpressionWeight = 1f;

        private readonly Dictionary<string, AffectExpressionMapping> mappingLookup =
            new Dictionary<string, AffectExpressionMapping>(StringComparer.OrdinalIgnoreCase);

        private IVrmExpressionAdapter expressionAdapter;
        private string activeExpressionName;
        private float currentWeight;
        private float targetWeight;
        private float activeExpressionHoldUntil;
        private bool resolveAttempted;
        private bool unsupportedLogged;
        private bool activeExpressionClearedLogged = true;

        private void Reset()
        {
            EnsureDefaultMappings();
        }

        private void Awake()
        {
            EnsureDefaultMappings();
            RebuildMappingLookup();
            ResolveAdapter();
        }

        private void Update()
        {
            if (expressionAdapter == null)
            {
                return;
            }

            var speed = targetWeight > currentWeight ? fadeInSpeed : decaySpeed;
            currentWeight = Mathf.MoveTowards(currentWeight, targetWeight, speed * Time.deltaTime);

            if (!string.IsNullOrEmpty(activeExpressionName))
            {
                expressionAdapter.SetExpression(activeExpressionName, currentWeight, "update");
            }

            if (enableExpressionDecay && targetWeight > 0f && Time.time >= activeExpressionHoldUntil)
            {
                targetWeight = Mathf.MoveTowards(targetWeight, 0f, decaySpeed * Time.deltaTime);
            }

            if (
                enableExpressionDecay
                && !string.IsNullOrEmpty(activeExpressionName)
                && targetWeight <= 0.001f
                && currentWeight <= 0.001f
                && !activeExpressionClearedLogged
            )
            {
                expressionAdapter.SetExpression(activeExpressionName, 0f, "decay-clear");
                Debug.Log(
                    "[OpenLLM-VTuber] VRM expression decayed/cleared: "
                    + $"expression={activeExpressionName}"
                );
                activeExpressionName = null;
                activeExpressionClearedLogged = true;
            }
        }

        [ContextMenu("Apply Test Expression")]
        public void ApplyTestExpression()
        {
            if (string.IsNullOrWhiteSpace(testExpressionName))
            {
                Debug.LogWarning("[OpenLLM-VTuber] VRM test expression skipped; testExpressionName is empty.");
                return;
            }

            if (!TryEnsureAdapter())
            {
                return;
            }

            if (!string.IsNullOrEmpty(activeExpressionName))
            {
                expressionAdapter.SetExpression(activeExpressionName, 0f, "test-reset-previous");
            }

            activeExpressionName = testExpressionName;
            currentWeight = Mathf.Clamp01(testExpressionWeight);
            targetWeight = currentWeight;
            activeExpressionHoldUntil = Time.time + minimumEmotionHoldSeconds;
            activeExpressionClearedLogged = false;
            var succeeded = expressionAdapter.SetExpression(
                activeExpressionName,
                currentWeight,
                "manual-test"
            );

            Debug.Log(
                "[OpenLLM-VTuber] VRM manual test expression: "
                + $"expression={activeExpressionName}, weight={currentWeight:0.00}, "
                + $"decayEnabled={enableExpressionDecay}, succeeded={succeeded}"
            );
        }

        [ContextMenu("Log Available Expressions")]
        public void LogAvailableExpressions()
        {
            if (!TryEnsureAdapter())
            {
                return;
            }

            var expressions = expressionAdapter.GetAvailableExpressionNames();
            if (expressions == null || expressions.Count == 0)
            {
                Debug.LogWarning(
                    "[OpenLLM-VTuber] VRM expression keys could not be enumerated for "
                    + $"{expressionAdapter.Name}. Use Apply Test Expression with candidate names."
                );
                return;
            }

            Debug.Log(
                "[OpenLLM-VTuber] Available VRM expressions "
                + $"({expressionAdapter.Name}, {expressions.Count}): "
                + string.Join(", ", expressions)
            );
        }

        public void ApplyAffect(string affectPrimary, float intensity)
        {
            if (string.IsNullOrWhiteSpace(affectPrimary))
            {
                return;
            }

            if (expressionAdapter == null && !TryEnsureAdapter())
            {
                return;
            }

            RebuildMappingLookup();
            if (!mappingLookup.TryGetValue(affectPrimary, out var mapping))
            {
                Debug.Log(
                    $"[OpenLLM-VTuber] VRM expression skipped; no mapping for affect={affectPrimary}."
                );
                return;
            }

            Debug.Log(
                "[OpenLLM-VTuber] VRM affect received: "
                + $"affect={affectPrimary}, selectedExpression={DescribeExpression(mapping.expressionName)}, "
                + $"knownExpression={DescribeKnownExpression(expressionAdapter.IsKnownExpression(mapping.expressionName))}"
            );

            if (IsNeutralExpression(mapping.expressionName))
            {
                Debug.Log(
                    "[OpenLLM-VTuber] VRM expression neutral/composed received; "
                    + "leaving current expression to decay naturally."
                );
                if (!neutralAllowsDecayOnly && !string.IsNullOrEmpty(activeExpressionName))
                {
                    ClearActiveExpression("neutral-reset");
                }
                return;
            }

            var normalizedIntensity = Mathf.Clamp01(float.IsNaN(intensity) ? defaultWeight : intensity);
            if (normalizedIntensity < weakEmotionIgnoreThreshold)
            {
                Debug.Log(
                    "[OpenLLM-VTuber] VRM expression ignored because weak: "
                    + $"affect={affectPrimary}, expression={mapping.expressionName}, "
                    + $"intensity={normalizedIntensity:0.00}, threshold={weakEmotionIgnoreThreshold:0.00}"
                );
                return;
            }

            var weightedIntensity = (normalizedIntensity > 0f ? normalizedIntensity : defaultWeight)
                * mapping.weightMultiplier
                * expressionWeightMultiplier;
            var nextTargetWeight = Mathf.Clamp01(Mathf.Max(minimumVisibleWeight, weightedIntensity));

            if (string.IsNullOrEmpty(activeExpressionName))
            {
                ApplyExpression(mapping.expressionName, nextTargetWeight, affectPrimary, "applied");
                return;
            }

            if (string.Equals(activeExpressionName, mapping.expressionName, StringComparison.OrdinalIgnoreCase))
            {
                if (sameEmotionRefreshesHold)
                {
                    ApplyExpression(mapping.expressionName, nextTargetWeight, affectPrimary, "refreshed");
                }
                else
                {
                    targetWeight = Mathf.Max(targetWeight, nextTargetWeight);
                }
                return;
            }

            if (Time.time < activeExpressionHoldUntil && normalizedIntensity < strongEmotionInterruptThreshold)
            {
                if (verboseStabilizerLogging)
                {
                    Debug.Log(
                        "[OpenLLM-VTuber] VRM expression ignored because hold active: "
                        + $"current={activeExpressionName}, incoming={mapping.expressionName}, "
                        + $"intensity={normalizedIntensity:0.00}, "
                        + $"holdRemaining={activeExpressionHoldUntil - Time.time:0.00}s"
                    );
                }
                return;
            }

            ApplyExpression(mapping.expressionName, nextTargetWeight, affectPrimary, "applied");
        }

        public void RefreshVrmTarget()
        {
            resolveAttempted = false;
            unsupportedLogged = false;
            ResolveAdapter();
        }

        private bool TryEnsureAdapter()
        {
            if (expressionAdapter != null)
            {
                return true;
            }

            if (!resolveAttempted)
            {
                ResolveAdapter();
            }

            if (expressionAdapter != null)
            {
                return true;
            }

            if (!unsupportedLogged)
            {
                Debug.LogWarning(
                    "[OpenLLM-VTuber] VRM expression skipped; no supported UniVRM expression component was resolved. "
                    + "Automatic retries are disabled to avoid repeatedly initializing UniVRM runtime/look-at helpers."
                );
                unsupportedLogged = true;
            }

            return false;
        }

        private bool ResolveAdapter()
        {
            resolveAttempted = true;
            var root = vrmRoot == null ? gameObject : vrmRoot;
            expressionAdapter = VrmExpressionAdapterFactory.Create(root);
            if (expressionAdapter == null)
            {
                Debug.LogWarning(
                    "[OpenLLM-VTuber] VRM expression adapter not found. "
                    + "Assign a VRM root with UniVRM10 Vrm10Instance or UniVRM 0.x BlendShapeProxy."
                );
                return false;
            }

            Debug.Log(
                "[OpenLLM-VTuber] VRM expression adapter resolved: "
                + $"{expressionAdapter.Name}, component={expressionAdapter.ComponentDescription}"
            );
            return true;
        }

        private void EnsureDefaultMappings()
        {
            if (affectMappings.Count > 0)
            {
                return;
            }

            affectMappings.Add(new AffectExpressionMapping { affectName = "composed", expressionName = "neutral" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "neutral", expressionName = "neutral" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "curious", expressionName = "surprised" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "warm", expressionName = "happy" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "amused", expressionName = "happy" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "concerned", expressionName = "sad" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "surprised", expressionName = "surprised" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "focused", expressionName = "neutral" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "confused", expressionName = "surprised" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "sad", expressionName = "sad" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "angry", expressionName = "angry" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "attentive", expressionName = "neutral" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "thoughtful", expressionName = "neutral" });
            affectMappings.Add(new AffectExpressionMapping { affectName = "uncertain", expressionName = "sad" });
        }

        private void RebuildMappingLookup()
        {
            mappingLookup.Clear();
            foreach (var mapping in affectMappings)
            {
                if (
                    mapping == null
                    || string.IsNullOrWhiteSpace(mapping.affectName)
                    || string.IsNullOrWhiteSpace(mapping.expressionName)
                )
                {
                    continue;
                }

                mappingLookup[mapping.affectName] = mapping;
            }

            SetOverrideMapping("neutral", neutralExpression);
            SetOverrideMapping("composed", neutralExpression);
            SetOverrideMapping("focused", neutralExpression);
            SetOverrideMapping("attentive", neutralExpression);
            SetOverrideMapping("thoughtful", neutralExpression);
            SetOverrideMapping("curious", curiousExpression);
            SetOverrideMapping("warm", warmExpression);
            SetOverrideMapping("amused", amusedExpression);
            SetOverrideMapping("surprised", surprisedExpression);
            SetOverrideMapping("sad", sadExpression);
            SetOverrideMapping("concerned", concernedExpression);
            SetOverrideMapping("angry", angryExpression);
            SetOverrideMapping("confused", confusedExpression);
            SetOverrideMapping("uncertain", concernedExpression);
        }

        private void SetOverrideMapping(string affectName, string expressionName)
        {
            mappingLookup[affectName] = new AffectExpressionMapping
            {
                affectName = affectName,
                expressionName = expressionName,
                weightMultiplier = 1f,
            };
        }

        private void ApplyExpression(
            string expressionName,
            float nextTargetWeight,
            string affectPrimary,
            string action
        )
        {
            if (
                !string.IsNullOrEmpty(activeExpressionName)
                && !string.Equals(activeExpressionName, expressionName, StringComparison.OrdinalIgnoreCase)
            )
            {
                expressionAdapter.SetExpression(activeExpressionName, 0f, "reset-previous");
                currentWeight = 0f;
            }

            activeExpressionName = expressionName;
            targetWeight = nextTargetWeight;
            activeExpressionHoldUntil = Time.time + minimumEmotionHoldSeconds;
            activeExpressionClearedLogged = false;
            var setSucceeded = expressionAdapter.SetExpression(
                activeExpressionName,
                targetWeight,
                $"affect:{affectPrimary}"
            );
            var logPrefix = action == "refreshed"
                ? "[OpenLLM-VTuber] VRM expression refreshed: "
                : "[OpenLLM-VTuber] VRM expression applied: ";

            Debug.Log(
                logPrefix
                + $"affect={affectPrimary}, expression={activeExpressionName}, "
                + $"weight={targetWeight:0.00}, hold={minimumEmotionHoldSeconds:0.00}s, "
                + $"decayEnabled={enableExpressionDecay}, setSucceeded={setSucceeded}"
            );
        }

        private void ClearActiveExpression(string reason)
        {
            if (string.IsNullOrEmpty(activeExpressionName))
            {
                return;
            }

            expressionAdapter.SetExpression(activeExpressionName, 0f, reason);
            Debug.Log(
                "[OpenLLM-VTuber] VRM expression decayed/cleared: "
                + $"expression={activeExpressionName}, reason={reason}"
            );
            activeExpressionName = null;
            currentWeight = 0f;
            targetWeight = 0f;
            activeExpressionHoldUntil = 0f;
            activeExpressionClearedLogged = true;
        }

        private interface IVrmExpressionAdapter
        {
            string Name { get; }
            string ComponentDescription { get; }
            bool SetExpression(string expressionName, float weight, string reason);
            bool? IsKnownExpression(string expressionName);
            IReadOnlyList<string> GetAvailableExpressionNames();
        }

        private static class VrmExpressionAdapterFactory
        {
            public static IVrmExpressionAdapter Create(GameObject root)
            {
                if (root == null)
                {
                    return null;
                }

                var components = root.GetComponentsInChildren<Component>(true);
                foreach (var component in components)
                {
                    if (component == null)
                    {
                        continue;
                    }

                    var type = component.GetType();
                    if (type.FullName == "UniVRM10.Vrm10Instance")
                    {
                        var adapter = Vrm10ExpressionAdapter.TryCreate(component);
                        if (adapter != null)
                        {
                            return adapter;
                        }
                    }

                    if (type.FullName == "VRM.BlendShapeProxy")
                    {
                        var adapter = Vrm0BlendShapeAdapter.TryCreate(component);
                        if (adapter != null)
                        {
                            return adapter;
                        }
                    }
                }

                return null;
            }
        }

        private class Vrm10ExpressionAdapter : IVrmExpressionAdapter
        {
            private readonly object expressionController;
            private readonly MethodInfo setWeightMethod;
            private readonly MethodInfo applyMethod;
            private readonly Type expressionPresetType;
            private readonly MethodInfo createFromPresetMethod;
            private readonly MethodInfo createCustomMethod;
            private readonly string componentDescription;
            private readonly List<string> availableExpressionNames;

            private Vrm10ExpressionAdapter(
                object expressionController,
                MethodInfo setWeightMethod,
                MethodInfo applyMethod,
                Type expressionPresetType,
                MethodInfo createFromPresetMethod,
                MethodInfo createCustomMethod,
                string componentDescription,
                List<string> availableExpressionNames
            )
            {
                this.expressionController = expressionController;
                this.setWeightMethod = setWeightMethod;
                this.applyMethod = applyMethod;
                this.expressionPresetType = expressionPresetType;
                this.createFromPresetMethod = createFromPresetMethod;
                this.createCustomMethod = createCustomMethod;
                this.componentDescription = componentDescription;
                this.availableExpressionNames = availableExpressionNames;
            }

            public string Name => "UniVRM10";
            public string ComponentDescription => componentDescription;

            public static Vrm10ExpressionAdapter TryCreate(Component vrm10Instance)
            {
                var runtimeProperty = vrm10Instance.GetType().GetProperty("Runtime");
                var runtime = runtimeProperty?.GetValue(vrm10Instance);
                var expressionController = runtime?.GetType().GetProperty("Expression")?.GetValue(runtime);
                if (expressionController == null)
                {
                    return null;
                }

                var setWeightMethod = FindSetWeightMethod(expressionController.GetType());
                if (setWeightMethod == null)
                {
                    return null;
                }

                var applyMethod = FindOptionalApplyMethod(expressionController.GetType());
                var expressionKeyType = setWeightMethod.GetParameters()[0].ParameterType;
                var expressionPresetType = expressionKeyType.Assembly.GetType("UniVRM10.ExpressionPreset");
                var createFromPresetMethod = expressionKeyType.GetMethod(
                    "CreateFromPreset",
                    BindingFlags.Public | BindingFlags.Static
                );
                var createCustomMethod = FindCreateCustomMethod(expressionKeyType);

                if (expressionPresetType == null || createFromPresetMethod == null)
                {
                    return null;
                }

                return new Vrm10ExpressionAdapter(
                    expressionController,
                    setWeightMethod,
                    applyMethod,
                    expressionPresetType,
                    createFromPresetMethod,
                    createCustomMethod,
                    DescribeComponent(vrm10Instance),
                    EnumerateExpressionNames(expressionController)
                );
            }

            public bool SetExpression(string expressionName, float weight, string reason)
            {
                var key = CreateExpressionKey(expressionName);
                if (key == null)
                {
                    Debug.LogWarning(
                        $"[OpenLLM-VTuber] UniVRM10 expression not found: {expressionName}"
                    );
                    return false;
                }

                var clampedWeight = Mathf.Clamp01(weight);
                var applyInvoked = false;
                try
                {
                    setWeightMethod.Invoke(expressionController, new[] { key, clampedWeight });
                    if (applyMethod != null)
                    {
                        applyMethod.Invoke(expressionController, null);
                        applyInvoked = true;
                    }

                    Debug.Log(
                        "[OpenLLM-VTuber] UniVRM10 SetWeight: "
                        + $"expression={expressionName}, key={key}, weight={clampedWeight:0.00}, "
                        + $"reason={reason}, applyInvoked={applyInvoked}"
                    );
                }
                catch (Exception exception)
                {
                    Debug.LogWarning(
                        "[OpenLLM-VTuber] UniVRM10 SetWeight failed: "
                        + $"expression={expressionName}, weight={clampedWeight:0.00}, "
                        + $"reason={reason}, error={exception.Message}"
                    );
                    return false;
                }

                return true;
            }

            public bool? IsKnownExpression(string expressionName)
            {
                if (string.IsNullOrWhiteSpace(expressionName))
                {
                    return null;
                }

                if (availableExpressionNames == null || availableExpressionNames.Count == 0)
                {
                    return null;
                }

                return availableExpressionNames.Exists(
                    key => string.Equals(key, expressionName, StringComparison.OrdinalIgnoreCase)
                );
            }

            public IReadOnlyList<string> GetAvailableExpressionNames()
            {
                return availableExpressionNames;
            }

            private object CreateExpressionKey(string expressionName)
            {
                if (string.IsNullOrWhiteSpace(expressionName))
                {
                    return null;
                }

                var directName = FindAvailableExpressionName(expressionName);
                if (!string.IsNullOrEmpty(directName))
                {
                    var directKey = CreatePresetExpressionKey(directName)
                        ?? CreateCustomExpressionKey(directName);
                    if (directKey != null)
                    {
                        return directKey;
                    }
                }

                var presetName = NormalizeVrm10PresetName(expressionName);
                var presetKey = CreatePresetExpressionKey(presetName);
                if (presetKey != null)
                {
                    return presetKey;
                }

                return CreatePresetExpressionKey("neutral");
            }

            private object CreatePresetExpressionKey(string presetName)
            {
                if (
                    string.IsNullOrWhiteSpace(presetName)
                    || !TryParseEnum(expressionPresetType, presetName, out var preset)
                )
                {
                    return null;
                }

                return createFromPresetMethod.Invoke(null, new[] { preset });
            }

            private object CreateCustomExpressionKey(string expressionName)
            {
                if (createCustomMethod == null || string.IsNullOrWhiteSpace(expressionName))
                {
                    return null;
                }

                try
                {
                    return createCustomMethod.Invoke(null, new object[] { expressionName });
                }
                catch
                {
                    return null;
                }
            }

            private string FindAvailableExpressionName(string expressionName)
            {
                if (availableExpressionNames == null || availableExpressionNames.Count == 0)
                {
                    return null;
                }

                return availableExpressionNames.Find(
                    key => string.Equals(key, expressionName, StringComparison.OrdinalIgnoreCase)
                );
            }

            private static MethodInfo FindSetWeightMethod(Type expressionType)
            {
                foreach (var method in expressionType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (method.Name != "SetWeight")
                    {
                        continue;
                    }

                    var parameters = method.GetParameters();
                    if (parameters.Length == 2 && parameters[1].ParameterType == typeof(float))
                    {
                        return method;
                    }
                }

                return null;
            }

            private static MethodInfo FindOptionalApplyMethod(Type expressionType)
            {
                foreach (var methodName in new[] { "Apply", "Update" })
                {
                    var method = expressionType.GetMethod(
                        methodName,
                        BindingFlags.Public | BindingFlags.Instance,
                        null,
                        Type.EmptyTypes,
                        null
                    );
                    if (method != null)
                    {
                        return method;
                    }
                }

                return null;
            }

            private static MethodInfo FindCreateCustomMethod(Type expressionKeyType)
            {
                foreach (var methodName in new[] { "CreateCustom", "CreateFromCustom" })
                {
                    var method = expressionKeyType.GetMethod(
                        methodName,
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { typeof(string) },
                        null
                    );
                    if (method != null)
                    {
                        return method;
                    }
                }

                return null;
            }

            private static List<string> EnumerateExpressionNames(object expressionController)
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                AddEnumNames(expressionController.GetType().Assembly.GetType("UniVRM10.ExpressionPreset"), names);
                AddStringsFromObjectGraph(expressionController, names, 0, new HashSet<object>());
                return new List<string>(names);
            }
        }

        private class Vrm0BlendShapeAdapter : IVrmExpressionAdapter
        {
            private readonly Component blendShapeProxy;
            private readonly MethodInfo setValueMethod;
            private readonly MethodInfo applyMethod;
            private readonly Type blendShapePresetType;
            private readonly MethodInfo createFromPresetMethod;
            private readonly string componentDescription;
            private readonly List<string> availableExpressionNames;

            private Vrm0BlendShapeAdapter(
                Component blendShapeProxy,
                MethodInfo setValueMethod,
                MethodInfo applyMethod,
                Type blendShapePresetType,
                MethodInfo createFromPresetMethod,
                string componentDescription,
                List<string> availableExpressionNames
            )
            {
                this.blendShapeProxy = blendShapeProxy;
                this.setValueMethod = setValueMethod;
                this.applyMethod = applyMethod;
                this.blendShapePresetType = blendShapePresetType;
                this.createFromPresetMethod = createFromPresetMethod;
                this.componentDescription = componentDescription;
                this.availableExpressionNames = availableExpressionNames;
            }

            public string Name => "UniVRM 0.x";
            public string ComponentDescription => componentDescription;

            public static Vrm0BlendShapeAdapter TryCreate(Component blendShapeProxy)
            {
                var proxyType = blendShapeProxy.GetType();
                var setValueMethod = FindSetValueMethod(proxyType);
                var applyMethod = proxyType.GetMethod("Apply", BindingFlags.Public | BindingFlags.Instance);
                if (setValueMethod == null)
                {
                    return null;
                }

                var blendShapeKeyType = setValueMethod.GetParameters()[0].ParameterType;
                var blendShapePresetType = blendShapeKeyType.Assembly.GetType("VRM.BlendShapePreset");
                var createFromPresetMethod = blendShapeKeyType.GetMethod(
                    "CreateFromPreset",
                    BindingFlags.Public | BindingFlags.Static
                );

                if (blendShapePresetType == null || createFromPresetMethod == null)
                {
                    return null;
                }

                return new Vrm0BlendShapeAdapter(
                    blendShapeProxy,
                    setValueMethod,
                    applyMethod,
                    blendShapePresetType,
                    createFromPresetMethod,
                    DescribeComponent(blendShapeProxy),
                    EnumerateExpressionNames(blendShapeProxy, blendShapePresetType)
                );
            }

            public bool SetExpression(string expressionName, float weight, string reason)
            {
                var key = CreateBlendShapeKey(expressionName);
                if (key == null)
                {
                    Debug.LogWarning(
                        $"[OpenLLM-VTuber] UniVRM 0.x blendshape preset not found: {expressionName}"
                    );
                    return false;
                }

                var clampedWeight = Mathf.Clamp01(weight);
                var applyInvoked = false;
                try
                {
                    setValueMethod.Invoke(blendShapeProxy, new[] { key, clampedWeight });
                    if (applyMethod != null)
                    {
                        applyMethod.Invoke(blendShapeProxy, null);
                        applyInvoked = true;
                    }

                    Debug.Log(
                        "[OpenLLM-VTuber] UniVRM 0.x SetValue: "
                        + $"expression={expressionName}, key={key}, weight={clampedWeight:0.00}, "
                        + $"reason={reason}, applyInvoked={applyInvoked}"
                    );
                }
                catch (Exception exception)
                {
                    Debug.LogWarning(
                        "[OpenLLM-VTuber] UniVRM 0.x SetValue failed: "
                        + $"expression={expressionName}, weight={clampedWeight:0.00}, "
                        + $"reason={reason}, error={exception.Message}"
                    );
                    return false;
                }

                return true;
            }

            public bool? IsKnownExpression(string expressionName)
            {
                if (string.IsNullOrWhiteSpace(expressionName))
                {
                    return null;
                }

                if (availableExpressionNames == null || availableExpressionNames.Count == 0)
                {
                    return null;
                }

                return availableExpressionNames.Exists(
                    key => string.Equals(key, expressionName, StringComparison.OrdinalIgnoreCase)
                );
            }

            public IReadOnlyList<string> GetAvailableExpressionNames()
            {
                return availableExpressionNames;
            }

            private object CreateBlendShapeKey(string expressionName)
            {
                var presetName = NormalizeVrm0PresetName(expressionName);
                if (!TryParseEnum(blendShapePresetType, presetName, out var preset))
                {
                    return null;
                }

                return createFromPresetMethod.Invoke(null, new[] { preset });
            }

            private static MethodInfo FindSetValueMethod(Type proxyType)
            {
                foreach (var method in proxyType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (method.Name != "SetValue")
                    {
                        continue;
                    }

                    var parameters = method.GetParameters();
                    if (parameters.Length == 2 && parameters[1].ParameterType == typeof(float))
                    {
                        return method;
                    }
                }

                return null;
            }

            private static List<string> EnumerateExpressionNames(
                Component blendShapeProxy,
                Type blendShapePresetType
            )
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                AddEnumNames(blendShapePresetType, names);

                var avatar = blendShapeProxy.GetType()
                    .GetProperty("BlendShapeAvatar", BindingFlags.Public | BindingFlags.Instance)
                    ?.GetValue(blendShapeProxy);
                if (avatar != null)
                {
                    AddStringsFromObjectGraph(avatar, names, 0, new HashSet<object>());
                }

                return new List<string>(names);
            }
        }

        private static string NormalizeVrm10PresetName(string expressionName)
        {
            switch (expressionName.ToLowerInvariant())
            {
                case "happy":
                    return "happy";
                case "angry":
                    return "angry";
                case "sad":
                    return "sad";
                case "surprised":
                case "surprise":
                    return "surprised";
                case "relaxed":
                    return "relaxed";
                case "aa":
                case "ih":
                case "ou":
                case "ee":
                case "oh":
                    return expressionName.ToLowerInvariant();
                case "neutral":
                default:
                    return "neutral";
            }
        }

        private static bool IsNeutralExpression(string expressionName)
        {
            if (string.IsNullOrWhiteSpace(expressionName))
            {
                return true;
            }

            return string.Equals(expressionName, "neutral", StringComparison.OrdinalIgnoreCase);
        }

        private static string DescribeExpression(string expressionName)
        {
            return string.IsNullOrWhiteSpace(expressionName) ? "(none)" : expressionName;
        }

        private static string DescribeKnownExpression(bool? known)
        {
            if (!known.HasValue)
            {
                return "unknown";
            }

            return known.Value ? "true" : "false";
        }

        private static string NormalizeVrm0PresetName(string expressionName)
        {
            switch (expressionName.ToLowerInvariant())
            {
                case "happy":
                    return "Joy";
                case "angry":
                    return "Angry";
                case "sad":
                    return "Sorrow";
                case "surprised":
                case "surprise":
                    return "Fun";
                case "neutral":
                case "relaxed":
                default:
                    return "Neutral";
            }
        }

        private static bool TryParseEnum(Type enumType, string value, out object parsed)
        {
            try
            {
                parsed = Enum.Parse(enumType, value, true);
                return true;
            }
            catch
            {
                parsed = null;
                return false;
            }
        }

        private static void AddEnumNames(Type enumType, HashSet<string> names)
        {
            if (enumType == null || !enumType.IsEnum)
            {
                return;
            }

            foreach (var enumName in Enum.GetNames(enumType))
            {
                if (!string.IsNullOrWhiteSpace(enumName))
                {
                    names.Add(enumName);
                }
            }
        }

        private static void AddStringsFromObjectGraph(
            object source,
            HashSet<string> names,
            int depth,
            HashSet<object> visited
        )
        {
            if (source == null || depth > 3)
            {
                return;
            }

            var type = source.GetType();
            if (IsUnsafeForExpressionEnumeration(type))
            {
                return;
            }

            if (!type.IsValueType && !visited.Add(source))
            {
                return;
            }

            if (source is string sourceString)
            {
                AddCandidateName(sourceString, names);
                return;
            }

            if (source is System.Collections.IEnumerable enumerable && !(source is string))
            {
                foreach (var item in enumerable)
                {
                    AddStringsFromObjectGraph(item, names, depth + 1, visited);
                }

                return;
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanRead || property.GetIndexParameters().Length > 0)
                {
                    continue;
                }

                if (!LooksLikeExpressionMember(property.Name))
                {
                    continue;
                }

                TryAddMemberValue(() => property.GetValue(source), names, depth, visited);
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!LooksLikeExpressionMember(field.Name))
                {
                    continue;
                }

                TryAddMemberValue(() => field.GetValue(source), names, depth, visited);
            }
        }

        private static void TryAddMemberValue(
            Func<object> getValue,
            HashSet<string> names,
            int depth,
            HashSet<object> visited
        )
        {
            try
            {
                var value = getValue();
                if (value is string valueString)
                {
                    AddCandidateName(valueString, names);
                }
                else
                {
                    AddStringsFromObjectGraph(value, names, depth + 1, visited);
                }
            }
            catch
            {
                // Best-effort diagnostics only.
            }
        }

        private static bool LooksLikeExpressionMember(string memberName)
        {
            if (string.IsNullOrEmpty(memberName))
            {
                return false;
            }

            var lower = memberName.ToLowerInvariant();
            return lower.Contains("expression")
                || lower.Contains("blendshape")
                || lower.Contains("clip")
                || lower.Contains("preset")
                || lower == "name";
        }

        private static bool IsUnsafeForExpressionEnumeration(Type type)
        {
            if (type == null)
            {
                return true;
            }

            if (typeof(GameObject).IsAssignableFrom(type)
                || typeof(Transform).IsAssignableFrom(type)
                || typeof(Component).IsAssignableFrom(type))
            {
                return true;
            }

            var fullName = type.FullName ?? "";
            return fullName.IndexOf("LookAt", StringComparison.OrdinalIgnoreCase) >= 0
                || fullName.IndexOf("look_at", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void AddCandidateName(string value, HashSet<string> names)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (value.Length > 80)
            {
                return;
            }

            names.Add(value);
        }

        private static string DescribeComponent(Component component)
        {
            if (component == null)
            {
                return "null";
            }

            return $"{component.GetType().FullName} on {component.gameObject.name}";
        }
    }
}
