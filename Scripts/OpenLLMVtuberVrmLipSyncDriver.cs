using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace OpenLLMVtuber.UnityClient
{
    public class OpenLLMVtuberVrmLipSyncDriver : MonoBehaviour
    {
        [Header("VRM Target")]
        [SerializeField]
        private GameObject vrmRoot;

        [Header("Mouth Expression")]
        [SerializeField]
        private string primaryMouthExpression = "aa";

        [SerializeField]
        private string secondaryMouthExpression = "";

        [Header("Amplitude Mapping")]
        [SerializeField]
        [Range(0f, 30f)]
        private float mouthOpenMultiplier = 8f;

        [SerializeField]
        [Range(0f, 1f)]
        private float mouthOpenMax = 0.75f;

        [SerializeField]
        [Range(0f, 1f)]
        private float mouthOpenMin = 0f;

        [SerializeField]
        [Range(0f, 0.2f)]
        private float silenceThreshold = 0.01f;

        [SerializeField]
        [Range(0.1f, 40f)]
        private float attackSpeed = 18f;

        [SerializeField]
        [Range(0.1f, 40f)]
        private float releaseSpeed = 10f;

        [SerializeField]
        private bool verboseLipSyncLogging;

        private readonly float[] sampleBuffer = new float[256];
        private IVrmMouthExpressionAdapter expressionAdapter;
        private AudioSource activeAudioSource;
        private float currentWeight;
        private bool lipSyncActive;
        private bool resolveAttempted;
        private bool unsupportedLogged;

        private void Awake()
        {
            ResolveAdapter();
        }

        private void Update()
        {
            if (!lipSyncActive || activeAudioSource == null || expressionAdapter == null)
            {
                return;
            }

            var targetWeight = CalculateTargetWeight(activeAudioSource);
            var speed = targetWeight > currentWeight ? attackSpeed : releaseSpeed;
            currentWeight = Mathf.MoveTowards(currentWeight, targetWeight, speed * Time.deltaTime);
            expressionAdapter.SetExpression(primaryMouthExpression, currentWeight, "lipsync-update");

            if (verboseLipSyncLogging)
            {
                Debug.Log(
                    "[OpenLLM-VTuber] VRM lipsync update: "
                    + $"expression={primaryMouthExpression}, weight={currentWeight:0.00}, target={targetWeight:0.00}"
                );
            }
        }

        public void BeginLipSync(AudioSource source)
        {
            if (source == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(primaryMouthExpression))
            {
                Debug.LogWarning("[OpenLLM-VTuber] VRM lipsync skipped; primary mouth expression is empty.");
                return;
            }

            if (expressionAdapter == null && !TryEnsureAdapter())
            {
                return;
            }

            activeAudioSource = source;
            lipSyncActive = true;
            currentWeight = 0f;
            expressionAdapter.SetExpression(primaryMouthExpression, 0f, "lipsync-start");
            Debug.Log(
                "[OpenLLM-VTuber] VRM lipsync started: "
                + $"expression={primaryMouthExpression}, secondary={Describe(secondaryMouthExpression)}"
            );
        }

        public void EndLipSync()
        {
            if (expressionAdapter != null && !string.IsNullOrWhiteSpace(primaryMouthExpression))
            {
                expressionAdapter.SetExpression(primaryMouthExpression, 0f, "lipsync-end");
            }

            if (lipSyncActive)
            {
                Debug.Log("[OpenLLM-VTuber] VRM lipsync ended; mouth closed.");
            }

            lipSyncActive = false;
            activeAudioSource = null;
            currentWeight = 0f;
        }

        public void RefreshVrmTarget()
        {
            resolveAttempted = false;
            unsupportedLogged = false;
            ResolveAdapter();
        }

        private float CalculateTargetWeight(AudioSource source)
        {
            source.GetOutputData(sampleBuffer, 0);

            var sumSquares = 0f;
            for (var i = 0; i < sampleBuffer.Length; i++)
            {
                sumSquares += sampleBuffer[i] * sampleBuffer[i];
            }

            var rms = Mathf.Sqrt(sumSquares / sampleBuffer.Length);
            if (rms < silenceThreshold)
            {
                return 0f;
            }

            return Mathf.Clamp(rms * mouthOpenMultiplier, mouthOpenMin, mouthOpenMax);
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
                    "[OpenLLM-VTuber] VRM lipsync skipped; no supported UniVRM expression component was resolved."
                );
                unsupportedLogged = true;
            }

            return false;
        }

        private bool ResolveAdapter()
        {
            resolveAttempted = true;
            var root = vrmRoot == null ? gameObject : vrmRoot;
            expressionAdapter = VrmMouthExpressionAdapterFactory.Create(root);
            if (expressionAdapter == null)
            {
                Debug.LogWarning(
                    "[OpenLLM-VTuber] VRM lipsync adapter not found. "
                    + "Assign a VRM root with UniVRM10 Vrm10Instance or UniVRM 0.x BlendShapeProxy."
                );
                return false;
            }

            Debug.Log(
                "[OpenLLM-VTuber] VRM lipsync adapter resolved: "
                + $"{expressionAdapter.Name}, component={expressionAdapter.ComponentDescription}"
            );
            return true;
        }

        private static string Describe(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "none" : value;
        }

        private interface IVrmMouthExpressionAdapter
        {
            string Name { get; }
            string ComponentDescription { get; }
            bool SetExpression(string expressionName, float weight, string reason);
        }

        private static class VrmMouthExpressionAdapterFactory
        {
            public static IVrmMouthExpressionAdapter Create(GameObject root)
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
                        var adapter = Vrm10MouthExpressionAdapter.TryCreate(component);
                        if (adapter != null)
                        {
                            return adapter;
                        }
                    }

                    if (type.FullName == "VRM.BlendShapeProxy")
                    {
                        var adapter = Vrm0MouthBlendShapeAdapter.TryCreate(component);
                        if (adapter != null)
                        {
                            return adapter;
                        }
                    }
                }

                return null;
            }
        }

        private class Vrm10MouthExpressionAdapter : IVrmMouthExpressionAdapter
        {
            private readonly object expressionController;
            private readonly MethodInfo setWeightMethod;
            private readonly MethodInfo applyMethod;
            private readonly Type expressionPresetType;
            private readonly MethodInfo createFromPresetMethod;
            private readonly MethodInfo createCustomMethod;
            private readonly string componentDescription;
            private readonly List<string> availableExpressionNames;

            private Vrm10MouthExpressionAdapter(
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

            public static Vrm10MouthExpressionAdapter TryCreate(Component vrm10Instance)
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

                return new Vrm10MouthExpressionAdapter(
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
                    Debug.LogWarning($"[OpenLLM-VTuber] UniVRM10 mouth expression not found: {expressionName}");
                    return false;
                }

                var clampedWeight = Mathf.Clamp01(weight);
                try
                {
                    setWeightMethod.Invoke(expressionController, new[] { key, clampedWeight });
                    applyMethod?.Invoke(expressionController, null);
                    return true;
                }
                catch (Exception exception)
                {
                    Debug.LogWarning(
                        "[OpenLLM-VTuber] UniVRM10 mouth SetWeight failed: "
                        + $"expression={expressionName}, weight={clampedWeight:0.00}, "
                        + $"reason={reason}, error={exception.Message}"
                    );
                    return false;
                }
            }

            private object CreateExpressionKey(string expressionName)
            {
                if (string.IsNullOrWhiteSpace(expressionName))
                {
                    return null;
                }

                var directName = availableExpressionNames.Find(
                    key => string.Equals(key, expressionName, StringComparison.OrdinalIgnoreCase)
                );
                if (!string.IsNullOrEmpty(directName))
                {
                    return CreatePresetExpressionKey(directName) ?? CreateCustomExpressionKey(directName);
                }

                return CreatePresetExpressionKey(NormalizeVrm10MouthName(expressionName))
                    ?? CreatePresetExpressionKey("aa");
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
        }

        private class Vrm0MouthBlendShapeAdapter : IVrmMouthExpressionAdapter
        {
            private readonly Component blendShapeProxy;
            private readonly MethodInfo setValueMethod;
            private readonly MethodInfo applyMethod;
            private readonly Type blendShapePresetType;
            private readonly MethodInfo createFromPresetMethod;
            private readonly string componentDescription;

            private Vrm0MouthBlendShapeAdapter(
                Component blendShapeProxy,
                MethodInfo setValueMethod,
                MethodInfo applyMethod,
                Type blendShapePresetType,
                MethodInfo createFromPresetMethod,
                string componentDescription
            )
            {
                this.blendShapeProxy = blendShapeProxy;
                this.setValueMethod = setValueMethod;
                this.applyMethod = applyMethod;
                this.blendShapePresetType = blendShapePresetType;
                this.createFromPresetMethod = createFromPresetMethod;
                this.componentDescription = componentDescription;
            }

            public string Name => "UniVRM 0.x";
            public string ComponentDescription => componentDescription;

            public static Vrm0MouthBlendShapeAdapter TryCreate(Component blendShapeProxy)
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

                return new Vrm0MouthBlendShapeAdapter(
                    blendShapeProxy,
                    setValueMethod,
                    proxyType.GetMethod("Apply", BindingFlags.Public | BindingFlags.Instance),
                    blendShapePresetType,
                    createFromPresetMethod,
                    DescribeComponent(blendShapeProxy)
                );
            }

            public bool SetExpression(string expressionName, float weight, string reason)
            {
                var key = CreateBlendShapeKey(expressionName);
                if (key == null)
                {
                    Debug.LogWarning($"[OpenLLM-VTuber] UniVRM 0.x mouth blendshape not found: {expressionName}");
                    return false;
                }

                var clampedWeight = Mathf.Clamp01(weight);
                try
                {
                    setValueMethod.Invoke(blendShapeProxy, new[] { key, clampedWeight });
                    applyMethod?.Invoke(blendShapeProxy, null);
                    return true;
                }
                catch (Exception exception)
                {
                    Debug.LogWarning(
                        "[OpenLLM-VTuber] UniVRM 0.x mouth SetValue failed: "
                        + $"expression={expressionName}, weight={clampedWeight:0.00}, "
                        + $"reason={reason}, error={exception.Message}"
                    );
                    return false;
                }
            }

            private object CreateBlendShapeKey(string expressionName)
            {
                if (!TryParseEnum(blendShapePresetType, NormalizeVrm0MouthName(expressionName), out var preset))
                {
                    return null;
                }

                return createFromPresetMethod.Invoke(null, new[] { preset });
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

        private static string NormalizeVrm10MouthName(string expressionName)
        {
            switch ((expressionName ?? "").ToLowerInvariant())
            {
                case "ih":
                case "ou":
                case "ee":
                case "oh":
                    return expressionName.ToLowerInvariant();
                case "aa":
                default:
                    return "aa";
            }
        }

        private static string NormalizeVrm0MouthName(string expressionName)
        {
            switch ((expressionName ?? "").ToLowerInvariant())
            {
                case "ih":
                    return "I";
                case "ou":
                    return "U";
                case "ee":
                    return "E";
                case "oh":
                    return "O";
                case "aa":
                default:
                    return "A";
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
                if (!lower.Contains("expression") && !lower.Contains("clip") && !lower.Contains("preset") && lower != "name")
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
