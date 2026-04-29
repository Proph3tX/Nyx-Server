using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace OpenLLMVtuber.UnityClient
{
    public class OpenLLMVtuberVrmBlinkDriver : MonoBehaviour
    {
        private enum BlinkPhase
        {
            Idle,
            Closing,
            Holding,
            Opening,
            Gap,
        }

        [Header("VRM Target")]
        [SerializeField]
        private GameObject vrmRoot;

        [Header("Blink Timing")]
        [SerializeField]
        private bool enableBlink = true;

        [SerializeField]
        [Range(0.5f, 20f)]
        private float minBlinkInterval = 3f;

        [SerializeField]
        [Range(0.5f, 20f)]
        private float maxBlinkInterval = 7f;

        [SerializeField]
        [Range(0.01f, 0.3f)]
        private float blinkCloseTime = 0.055f;

        [SerializeField]
        [Range(0f, 0.2f)]
        private float blinkHoldTime = 0.035f;

        [SerializeField]
        [Range(0.01f, 0.4f)]
        private float blinkOpenTime = 0.09f;

        [SerializeField]
        [Range(0f, 1f)]
        private float blinkWeight = 1f;

        [Header("Double Blink")]
        [SerializeField]
        [Range(0f, 1f)]
        private float doubleBlinkChance = 0.12f;

        [SerializeField]
        [Range(0.03f, 0.4f)]
        private float doubleBlinkGap = 0.12f;

        [Header("Diagnostics")]
        [SerializeField]
        private bool debugBlinkLogging;

        private IVrmBlinkExpressionAdapter expressionAdapter;
        private string blinkExpressionName;
        private string blinkLeftExpressionName;
        private string blinkRightExpressionName;
        private BlinkPhase phase = BlinkPhase.Idle;
        private float nextBlinkAt;
        private float phaseElapsed;
        private float currentWeight;
        private int pendingBlinks;
        private bool unavailableLogged;

        private void Awake()
        {
            ResolveAdapter();
            ScheduleNextBlink();
        }

        private void Update()
        {
            if (!enableBlink || expressionAdapter == null)
            {
                return;
            }

            switch (phase)
            {
                case BlinkPhase.Idle:
                    if (Time.time >= nextBlinkAt)
                    {
                        StartBlinkSequence();
                    }
                    break;
                case BlinkPhase.Closing:
                    AdvanceClosing();
                    break;
                case BlinkPhase.Holding:
                    AdvanceHold();
                    break;
                case BlinkPhase.Opening:
                    AdvanceOpening();
                    break;
                case BlinkPhase.Gap:
                    AdvanceGap();
                    break;
            }
        }

        public void RefreshVrmTarget()
        {
            EndBlink();
            unavailableLogged = false;
            ResolveAdapter();
            ScheduleNextBlink();
        }

        private bool ResolveAdapter()
        {
            var root = vrmRoot == null ? gameObject : vrmRoot;
            expressionAdapter = VrmBlinkExpressionAdapterFactory.Create(root);
            if (expressionAdapter == null)
            {
                LogUnavailableOnce(
                    "VRM blink adapter not found. Assign a VRM root with UniVRM10 Vrm10Instance or UniVRM 0.x BlendShapeProxy."
                );
                enabled = false;
                return false;
            }

            var expressions = expressionAdapter.GetAvailableExpressionNames();
            blinkExpressionName = FindExpression(expressions, "blink");
            blinkLeftExpressionName = FindExpression(expressions, "blinkLeft", "blink_l");
            blinkRightExpressionName = FindExpression(expressions, "blinkRight", "blink_r");

            if (string.IsNullOrEmpty(blinkExpressionName)
                && (string.IsNullOrEmpty(blinkLeftExpressionName) || string.IsNullOrEmpty(blinkRightExpressionName)))
            {
                LogUnavailableOnce(
                    "No blink expression key found. Expected blink, or both blinkLeft and blinkRight."
                );
                enabled = false;
                return false;
            }

            Debug.Log(
                "[OpenLLM-VTuber] VRM blink driver bound: "
                + $"{expressionAdapter.Name}, component={expressionAdapter.ComponentDescription}, "
                + $"blink={Describe(blinkExpressionName)}, left={Describe(blinkLeftExpressionName)}, right={Describe(blinkRightExpressionName)}"
            );
            return true;
        }

        private void StartBlinkSequence()
        {
            pendingBlinks = UnityEngine.Random.value < doubleBlinkChance ? 2 : 1;
            phase = BlinkPhase.Closing;
            phaseElapsed = 0f;
            if (debugBlinkLogging)
            {
                Debug.Log($"[OpenLLM-VTuber] VRM blink start: count={pendingBlinks}");
            }
        }

        private void AdvanceClosing()
        {
            phaseElapsed += Time.deltaTime;
            var progress = blinkCloseTime <= 0f ? 1f : Mathf.Clamp01(phaseElapsed / blinkCloseTime);
            SetBlinkWeight(Mathf.SmoothStep(0f, blinkWeight, progress), "blink-close");
            if (progress >= 1f)
            {
                phase = BlinkPhase.Holding;
                phaseElapsed = 0f;
            }
        }

        private void AdvanceHold()
        {
            phaseElapsed += Time.deltaTime;
            SetBlinkWeight(blinkWeight, "blink-hold");
            if (phaseElapsed >= blinkHoldTime)
            {
                phase = BlinkPhase.Opening;
                phaseElapsed = 0f;
            }
        }

        private void AdvanceOpening()
        {
            phaseElapsed += Time.deltaTime;
            var progress = blinkOpenTime <= 0f ? 1f : Mathf.Clamp01(phaseElapsed / blinkOpenTime);
            SetBlinkWeight(Mathf.SmoothStep(blinkWeight, 0f, progress), "blink-open");
            if (progress >= 1f)
            {
                pendingBlinks -= 1;
                if (pendingBlinks > 0)
                {
                    phase = BlinkPhase.Gap;
                    phaseElapsed = 0f;
                }
                else
                {
                    EndBlink();
                    ScheduleNextBlink();
                }
            }
        }

        private void AdvanceGap()
        {
            phaseElapsed += Time.deltaTime;
            SetBlinkWeight(0f, "blink-gap");
            if (phaseElapsed >= doubleBlinkGap)
            {
                phase = BlinkPhase.Closing;
                phaseElapsed = 0f;
            }
        }

        private void SetBlinkWeight(float weight, string reason)
        {
            if (expressionAdapter == null)
            {
                return;
            }

            currentWeight = Mathf.Clamp01(weight);
            if (!string.IsNullOrEmpty(blinkExpressionName))
            {
                expressionAdapter.SetExpression(blinkExpressionName, currentWeight, reason);
                return;
            }

            if (!string.IsNullOrEmpty(blinkLeftExpressionName))
            {
                expressionAdapter.SetExpression(blinkLeftExpressionName, currentWeight, reason);
            }

            if (!string.IsNullOrEmpty(blinkRightExpressionName))
            {
                expressionAdapter.SetExpression(blinkRightExpressionName, currentWeight, reason);
            }
        }

        private void EndBlink()
        {
            SetBlinkWeight(0f, "blink-end");
            phase = BlinkPhase.Idle;
            phaseElapsed = 0f;
        }

        private void ScheduleNextBlink()
        {
            var minInterval = Mathf.Max(0.1f, Mathf.Min(minBlinkInterval, maxBlinkInterval));
            var maxInterval = Mathf.Max(minInterval, maxBlinkInterval);
            nextBlinkAt = Time.time + UnityEngine.Random.Range(minInterval, maxInterval);
        }

        private void OnDisable()
        {
            if (expressionAdapter != null)
            {
                SetBlinkWeight(0f, "blink-disable");
            }
        }

        private void LogUnavailableOnce(string detail)
        {
            if (unavailableLogged)
            {
                return;
            }

            Debug.LogWarning($"[OpenLLM-VTuber] VRM blink disabled: {detail}");
            unavailableLogged = true;
        }

        private static string FindExpression(IReadOnlyList<string> expressions, params string[] candidates)
        {
            if (expressions == null || expressions.Count == 0)
            {
                return null;
            }

            foreach (var candidate in candidates)
            {
                for (var i = 0; i < expressions.Count; i++)
                {
                    if (string.Equals(expressions[i], candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        return expressions[i];
                    }
                }
            }

            return null;
        }

        private static string Describe(string value)
        {
            return string.IsNullOrEmpty(value) ? "none" : value;
        }

        private interface IVrmBlinkExpressionAdapter
        {
            string Name { get; }
            string ComponentDescription { get; }
            bool SetExpression(string expressionName, float weight, string reason);
            IReadOnlyList<string> GetAvailableExpressionNames();
        }

        private static class VrmBlinkExpressionAdapterFactory
        {
            public static IVrmBlinkExpressionAdapter Create(GameObject root)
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
                        var adapter = Vrm10BlinkExpressionAdapter.TryCreate(component);
                        if (adapter != null)
                        {
                            return adapter;
                        }
                    }

                    if (type.FullName == "VRM.BlendShapeProxy")
                    {
                        var adapter = Vrm0BlinkBlendShapeAdapter.TryCreate(component);
                        if (adapter != null)
                        {
                            return adapter;
                        }
                    }
                }

                return null;
            }
        }

        private class Vrm10BlinkExpressionAdapter : IVrmBlinkExpressionAdapter
        {
            private readonly object expressionController;
            private readonly MethodInfo setWeightMethod;
            private readonly MethodInfo applyMethod;
            private readonly Type expressionPresetType;
            private readonly MethodInfo createFromPresetMethod;
            private readonly MethodInfo createCustomMethod;
            private readonly string componentDescription;
            private readonly List<string> availableExpressionNames;
            private readonly Dictionary<string, object> expressionKeyCache =
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            private readonly object[] setWeightArgs = new object[2];

            private Vrm10BlinkExpressionAdapter(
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

            public static Vrm10BlinkExpressionAdapter TryCreate(Component vrm10Instance)
            {
                var runtime = vrm10Instance.GetType().GetProperty("Runtime")?.GetValue(vrm10Instance);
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

                return new Vrm10BlinkExpressionAdapter(
                    expressionController,
                    setWeightMethod,
                    FindOptionalApplyMethod(expressionController.GetType()),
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
                    return false;
                }

                try
                {
                    setWeightArgs[0] = key;
                    setWeightArgs[1] = Mathf.Clamp01(weight);
                    setWeightMethod.Invoke(expressionController, setWeightArgs);
                    applyMethod?.Invoke(expressionController, null);
                    return true;
                }
                catch (Exception exception)
                {
                    Debug.LogWarning(
                        "[OpenLLM-VTuber] UniVRM10 blink SetWeight failed: "
                        + $"expression={expressionName}, reason={reason}, error={exception.Message}"
                    );
                    return false;
                }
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

                if (expressionKeyCache.TryGetValue(expressionName, out var cachedKey))
                {
                    return cachedKey;
                }

                var directName = FindExpression(availableExpressionNames, expressionName);
                if (!string.IsNullOrEmpty(directName))
                {
                    var key = CreatePresetExpressionKey(directName)
                        ?? CreateCustomExpressionKey(directName);
                    if (key != null)
                    {
                        expressionKeyCache[expressionName] = key;
                    }
                    return key;
                }

                return null;
            }

            private object CreatePresetExpressionKey(string presetName)
            {
                if (!TryParseEnum(expressionPresetType, presetName, out var preset))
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
        }

        private class Vrm0BlinkBlendShapeAdapter : IVrmBlinkExpressionAdapter
        {
            private readonly Component blendShapeProxy;
            private readonly MethodInfo setValueMethod;
            private readonly MethodInfo applyMethod;
            private readonly Type blendShapePresetType;
            private readonly MethodInfo createFromPresetMethod;
            private readonly string componentDescription;
            private readonly List<string> availableExpressionNames;
            private readonly Dictionary<string, object> blinkKeyCache =
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            private readonly object[] setValueArgs = new object[2];

            private Vrm0BlinkBlendShapeAdapter(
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

            public static Vrm0BlinkBlendShapeAdapter TryCreate(Component blendShapeProxy)
            {
                var proxyType = blendShapeProxy.GetType();
                var setValueMethod = FindSetValueMethod(proxyType);
                var blendShapeKeyType = setValueMethod?.GetParameters()[0].ParameterType;
                var blendShapePresetType = blendShapeKeyType?.Assembly.GetType("VRM.BlendShapePreset");
                var createFromPresetMethod = blendShapeKeyType?.GetMethod(
                    "CreateFromPreset",
                    BindingFlags.Public | BindingFlags.Static
                );
                if (setValueMethod == null || blendShapePresetType == null || createFromPresetMethod == null)
                {
                    return null;
                }

                return new Vrm0BlinkBlendShapeAdapter(
                    blendShapeProxy,
                    setValueMethod,
                    proxyType.GetMethod("Apply", BindingFlags.Public | BindingFlags.Instance),
                    blendShapePresetType,
                    createFromPresetMethod,
                    DescribeComponent(blendShapeProxy),
                    EnumerateExpressionNames(blendShapeProxy, blendShapePresetType)
                );
            }

            public bool SetExpression(string expressionName, float weight, string reason)
            {
                var key = CreateBlinkKey(expressionName);
                if (key == null)
                {
                    return false;
                }

                try
                {
                    setValueArgs[0] = key;
                    setValueArgs[1] = Mathf.Clamp01(weight);
                    setValueMethod.Invoke(blendShapeProxy, setValueArgs);
                    applyMethod?.Invoke(blendShapeProxy, null);
                    return true;
                }
                catch (Exception exception)
                {
                    Debug.LogWarning(
                        "[OpenLLM-VTuber] UniVRM 0.x blink SetValue failed: "
                        + $"expression={expressionName}, reason={reason}, error={exception.Message}"
                    );
                    return false;
                }
            }

            public IReadOnlyList<string> GetAvailableExpressionNames()
            {
                return availableExpressionNames;
            }

            private object CreateBlinkKey(string expressionName)
            {
                if (string.IsNullOrWhiteSpace(expressionName))
                {
                    return null;
                }

                if (blinkKeyCache.TryGetValue(expressionName, out var cachedKey))
                {
                    return cachedKey;
                }

                var presetName = NormalizeVrm0BlinkName(expressionName);
                if (!TryParseEnum(blendShapePresetType, presetName, out var preset))
                {
                    return null;
                }

                var key = createFromPresetMethod.Invoke(null, new[] { preset });
                if (key != null)
                {
                    blinkKeyCache[expressionName] = key;
                }
                return key;
            }
        }

        private static MethodInfo FindSetWeightMethod(Type expressionType)
        {
            foreach (var method in expressionType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                var parameters = method.GetParameters();
                if (method.Name == "SetWeight" && parameters.Length == 2 && parameters[1].ParameterType == typeof(float))
                {
                    return method;
                }
            }

            return null;
        }

        private static MethodInfo FindSetValueMethod(Type proxyType)
        {
            foreach (var method in proxyType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                var parameters = method.GetParameters();
                if (method.Name == "SetValue" && parameters.Length == 2 && parameters[1].ParameterType == typeof(float))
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

        private static List<string> EnumerateExpressionNames(Component blendShapeProxy, Type blendShapePresetType)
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

        private static string NormalizeVrm0BlinkName(string expressionName)
        {
            switch ((expressionName ?? "").ToLowerInvariant())
            {
                case "blinkleft":
                case "blink_l":
                    return "Blink_L";
                case "blinkright":
                case "blink_r":
                    return "Blink_R";
                case "blink":
                default:
                    return "Blink";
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
                names.Add(enumName);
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
            if (typeof(GameObject).IsAssignableFrom(type)
                || typeof(Transform).IsAssignableFrom(type)
                || typeof(Component).IsAssignableFrom(type))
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

                var lower = property.Name.ToLowerInvariant();
                if (!lower.Contains("expression") && !lower.Contains("blendshape") && !lower.Contains("clip") && !lower.Contains("preset") && lower != "name")
                {
                    continue;
                }

                TryAddMemberValue(() => property.GetValue(source), names, depth, visited);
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

        private static void AddCandidateName(string value, HashSet<string> names)
        {
            if (!string.IsNullOrWhiteSpace(value) && value.Length <= 80)
            {
                names.Add(value);
            }
        }

        private static string DescribeComponent(Component component)
        {
            return component == null ? "null" : $"{component.GetType().FullName} on {component.gameObject.name}";
        }
    }
}
