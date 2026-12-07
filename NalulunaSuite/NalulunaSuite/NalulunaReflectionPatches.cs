using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace NalulunaSuite
{
    /// <summary>
    /// Fields that NalulunaUtils looks up by name which were removed in 1.46.0.
    /// Lookups are redirected to these static stand-ins; NalulunaUtils' FieldAccessor emits ldsflda for
    /// static fields, so reads/writes land here harmlessly instead of throwing MissingFieldException.
    /// </summary>
    public static class RemovedFieldStubs
    {
        // MirrorRendererGraphicsSettingsPresets.Preset.enableBloomPrePassFog: removed with the URP mirror rewrite.
        public static bool enableBloomPrePassFog;
    }

    internal static class NalulunaReflectionPatches
    {
        /// <summary>(declaring type full name, old field name) -> replacement field.</summary>
        private static readonly Dictionary<(string type, string name), FieldInfo> FieldRedirects = new Dictionary<(string, string), FieldInfo>
        {
            [("LevelCompletionResults", "missedCount")] =
                typeof(LevelCompletionResultsBase).GetField(nameof(LevelCompletionResultsBase.missedCutsCount)),
            [("MirrorRendererGraphicsSettingsPresets+Preset", "enableBloomPrePassFog")] =
                typeof(RemovedFieldStubs).GetField(nameof(RemovedFieldStubs.enableBloomPrePassFog)),
        };

        /// <summary>(declaring type full name, old method name) -> replacement method.</summary>
        private static readonly Dictionary<(string type, string name), MethodInfo> MethodRedirects = new Dictionary<(string, string), MethodInfo>
        {
            // 1.46.0 wires PauseMenuManager.didPressContinueButtonEvent straight to Resume(); same behaviour as the old handler.
            [("PauseController", "HandlePauseMenuManagerDidPressContinueButton")] =
                typeof(PauseController).GetMethod(nameof(PauseController.Resume), BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null),
        };

        private static readonly ConcurrentDictionary<string, byte> Reported = new ConcurrentDictionary<string, byte>();

        public static void Apply(Harmony harmony, Assembly nalulunaUtils)
        {
            var reflection = nalulunaUtils.GetType("NalulunaUtils.Reflection", throwOnError: true);
            var self = typeof(NalulunaReflectionPatches);

            // Diagnostics: Debug builds log every by-name lookup that returns null (most are harmless version probes).
            // Release builds don't install the reporter at all.
#if DEBUG
            var reportMissing = new HarmonyMethod(self, nameof(ReportMissingPostfix));
#else
            HarmonyMethod reportMissing = null;
#endif

            // Field lookups: redirect renamed/removed fields.
            var getField = reflection.GetMethod("GetFieldIncludingBaseTypes", new[] { typeof(Type), typeof(string) });
            harmony.Patch(getField, prefix: new HarmonyMethod(self, nameof(GetFieldPrefix)), postfix: reportMissing);

            // Method lookups: redirect renamed methods. Other by-name lookups: diagnostics only.
            foreach (var name in new[] { "GetMemberIncludingBaseTypes", "GetPropertyIncludingBaseTypes", "GetEventIncludingBaseTypes",
                                         "GetMethodIncludingBaseTypes", "GetFirstMethodIncludingBaseTypes" })
            {
                var m = reflection.GetMethod(name, new[] { typeof(Type), typeof(string) });
                if (m == null) { Plugin.Log.Warn($"NalulunaUtils.Reflection.{name} not found"); continue; }
                var isMethodLookup = name is "GetMethodIncludingBaseTypes" or "GetFirstMethodIncludingBaseTypes";
                if (!isMethodLookup && reportMissing == null) continue;
                harmony.Patch(m,
                    prefix: isMethodLookup ? new HarmonyMethod(self, nameof(GetMethodPrefix)) : null,
                    postfix: reportMissing);
            }

            // Writes of LevelCompletionResults score fields that now live inside the readonly struct `score`.
            var setField = reflection.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "SetField"
                                     && m.IsGenericMethodDefinition
                                     && m.GetGenericArguments().Length == 2
                                     && m.GetParameters().Length == 3
                                     && !m.GetParameters()[0].ParameterType.IsByRef);
            if (setField != null)
                harmony.Patch(setField.MakeGenericMethod(typeof(LevelCompletionResults), typeof(int)),
                    prefix: new HarmonyMethod(self, nameof(SetIntPrefix)));
            else
                Plugin.Log.Warn("NalulunaUtils.Reflection.SetField<T,U> not found; score write redirect not applied.");

            Plugin.Log.Info("Patched NalulunaUtils reflection helpers.");
        }

        // __0 = type, __1 = name (positional, since parameter names may be obfuscated)
        private static bool GetFieldPrefix(Type __0, string __1, ref FieldInfo __result)
        {
            for (var t = __0; t != null; t = t.BaseType)
            {
                if (FieldRedirects.TryGetValue((t.FullName, __1), out var replacement))
                {
                    __result = replacement;
                    return false;
                }
            }
            return true;
        }

        private static bool GetMethodPrefix(Type __0, string __1, ref MethodInfo __result)
        {
            for (var t = __0; t != null; t = t.BaseType)
            {
                if (MethodRedirects.TryGetValue((t.FullName, __1), out var replacement))
                {
                    __result = replacement;
                    return false;
                }
            }
            return true;
        }

        private static void ReportMissingPostfix(Type __0, string __1, object __result, MethodBase __originalMethod)
        {
            if (__result != null || __0 == null) return;
            var key = $"{__originalMethod.Name}:{__0.FullName}.{__1}";
            if (Reported.TryAdd(key, 0))
                Plugin.Log.Info($"[missing] {__originalMethod.Name}({__0.FullName}, \"{__1}\") returned null");
        }

        private static readonly FieldInfo ScoreField = typeof(LevelCompletionResultsBase).GetField(nameof(LevelCompletionResultsBase.score));
        private static readonly FieldInfo MissedCutsField = typeof(LevelCompletionResultsBase).GetField(nameof(LevelCompletionResultsBase.missedCutsCount));

        // __0 = obj, __1 = fieldName, __2 = value
        private static bool SetIntPrefix(LevelCompletionResults __0, string __1, int __2)
        {
            if (__0 == null) return true;
            switch (__1)
            {
                case "multipliedScore":
                case "modifiedScore":
                {
                    var s = __0.score;
                    var updated = __1 == "multipliedScore"
                        ? new LevelScore(__2, s.modified, s.maxMultiplied, s.maxModified)
                        : new LevelScore(s.multiplied, __2, s.maxMultiplied, s.maxModified);
                    ScoreField.SetValue(__0, updated);
                    return false;
                }
                case "missedCount":
                    MissedCutsField.SetValue(__0, __2);
                    return false;
                default:
                    return true;
            }
        }
    }
}
