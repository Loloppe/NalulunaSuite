using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using NU = NalulunaUtils;

namespace NalulunaSuite
{
    /// <summary>
    /// Fixes for two NalulunaUtils scene initialization errors. The affected methods are obfuscated (and its object
    /// lookup cannot be patched by Harmony), so both hook NalulunaUtils' own log calls.
    ///
    /// "OnMenuSceneActive: Failed: didFinishEvent subscription": the beatmap editor transition data type is looked up by a name
    /// that no longer exists in 1.46, leaving that EventWrapper null.
    ///
    /// "OnGameSceneActive: Failed: Gameplay Component": in multiplayer the local SaberManager is still inactive when
    /// NalulunaUtils looks it up, so BeatSaber.saberManager stays null.
    /// </summary>
    internal static class SceneInitFix146
    {
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        public static void Apply(Harmony harmony)
        {
            var logger = typeof(NU.BeatSaber).Assembly.GetType("NalulunaUtils.Logger", true);
            harmony.Patch(AccessTools.Method(logger, "Debug", new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(SceneInitFix146), nameof(DebugPrefix)));
            harmony.Patch(AccessTools.Method(logger, "Error", new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(SceneInitFix146), nameof(ErrorPrefix)));
        }

        // Logged after BeatSaber's static constructor and before the subscription.
        private static void DebugPrefix(string __0)
        {
            if (__0 != "OnMenuSceneActive: Initialization") return;
            try
            {
                // the only single-argument event wrapper on BeatSaber that is not for SongCore is the beatmap editor one
                var type = typeof(NU.BeatSaber).GetFields(Statics)
                    .Where(f => f.FieldType.Name == "EventWrapper`1" && f.GetValue(null) == null)
                    .ToArray();
                if (type.Length != 1) return;
                var tryCreate = type[0].FieldType.GetMethod("TryCreate", Statics, null, new[] { typeof(Type), typeof(string), typeof(int) }, null);
                var wrapper = tryCreate?.Invoke(null, new object[] { typeof(BeatmapEditorScenesTransitionSetupData), "didFinishEvent", 1 });
                type[0].SetValue(null, wrapper);
                Plugin.Log.Info($"[1.46 fix] beatmap editor event wrapper {(wrapper != null ? "restored" : "could not be created")}");
            }
            catch (Exception e)
            {
                Plugin.Log.Error($"[1.46 fix] beatmap editor event fix failed: {e}");
            }
        }

        private static void ErrorPrefix(string __0)
        {
            if (__0 != "OnGameSceneActive: Failed: Gameplay Component") return;
            try
            {
                // the failure also skips the assignments that follow it, so fill every empty reference that exists in the scene
                var filled = new System.Collections.Generic.List<string>();
                var missing = new System.Collections.Generic.List<string>();
                foreach (var field in typeof(NU.BeatSaber).GetFields(Statics))
                {
                    if (!typeof(Component).IsAssignableFrom(field.FieldType) || field.GetValue(null) as Component != null) continue;
                    var found = Resources.FindObjectsOfTypeAll(field.FieldType).OfType<Component>()
                        .FirstOrDefault(c => c.gameObject.scene.IsValid());
                    if (found != null) field.SetValue(null, found);
                    (found != null ? filled : missing).Add(field.FieldType.Name);
                }
                Plugin.Log.Info($"[1.46 fix] Gameplay Component error handled; set: {string.Join(", ", filled)}; not in scene: {string.Join(", ", missing)}");
            }
            catch (Exception e)
            {
                Plugin.Log.Error($"[1.46 fix] saber manager fix failed: {e}");
            }
        }
    }
}
