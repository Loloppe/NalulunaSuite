using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using Zenject;
using NU = NalulunaUtils;

namespace NalulunaSuite
{
    /// <summary>
    /// NalulunaUtils.GameObjects keeps a registry Type -> (scene handle -> DiContainer), filled by a postfix on
    /// Zenject's ProviderBindingFinalizer.FinalizeBinding. The scene handle it records is the *active* scene at binding
    /// time, and a sceneUnloaded handler drops every entry recorded under the unloaded scene's handle.
    ///
    /// 1.46.0 installs contexts while a short-lived scene is active: the app context (GameInit's AppCoreSceneContext,
    /// which binds MenuTransitionsHelper, EnvironmentsListModel, ...) is installed while the "GameLoader" boot scene is
    /// active, and the menu context while "EmptyTransition" is active. Both scenes are unloaded right after, which wipes
    /// those registrations: GameObjects.FindContainer/FindResolve then report "MenuTransitionsHelper not found" /
    /// "EnvironmentsListModel not found" for the rest of the session (OnMenuSceneActive fails, Beatmap.GetEnvironmentInfo
    /// returns null and NalulunaLevelDetail throws on every difficulty change).
    ///
    /// Fix: before NalulunaUtils' sceneUnloaded handler drops the entries of a scene, move entries whose container
    /// belongs to a context that is still alive (in another loaded scene) to that context's scene handle. Containers of
    /// the unloaded scene itself are still dropped, exactly as before.
    /// </summary>
    internal static class ContainerRegistryFix146
    {
        private static FieldInfo _registryField;

        public static void Apply(Harmony harmony)
        {
            var gameObjects = typeof(NU.GameObjects);
            const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            var registryFields = gameObjects.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(f => f.FieldType == typeof(Dictionary<Type, Dictionary<int, DiContainer>>)).ToArray();
            // The sceneUnloaded lambda: the only void (Scene) method among GameObjects' compiler-generated nested types.
            var unloadHandlers = gameObjects.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                .SelectMany(t => t.GetMethods(all))
                .Where(m => m.ReturnType == typeof(void)
                            && m.GetParameters().Length == 1
                            && m.GetParameters()[0].ParameterType == typeof(Scene))
                .ToArray();

            if (registryFields.Length != 1 || unloadHandlers.Length != 1)
            {
                Plugin.Log.Warn($"[1.46 fix] GameObjects container registry not recognised (fields={registryFields.Length}, " +
                                $"unload handlers={unloadHandlers.Length}); container registry fix skipped");
                return;
            }

            _registryField = registryFields[0];
            harmony.Patch(unloadHandlers[0], prefix: new HarmonyMethod(typeof(ContainerRegistryFix146), nameof(SceneUnloadedPrefix)));
        }

        // __0 = the unloaded scene. Runs right before NalulunaUtils removes the entries recorded under its handle.
        private static void SceneUnloadedPrefix(Scene __0)
        {
            try
            {
                if (!(_registryField.GetValue(null) is Dictionary<Type, Dictionary<int, DiContainer>> registry)) return;
                int unloaded = __0.handle;
                Dictionary<DiContainer, int> owners = null;
                var moved = 0;

                foreach (var perScene in registry.Values)
                {
                    if (!perScene.TryGetValue(unloaded, out var container) || container == null) continue;
                    owners ??= LiveContainerScenes();
                    if (owners.TryGetValue(container, out var owner) && owner != unloaded && !perScene.ContainsKey(owner))
                    {
                        perScene[owner] = container;
                        moved++;
                    }
                }

                if (moved > 0)
                    Plugin.Log.Debug($"[1.46 fix] kept {moved} container registrations made while '{__0.name}' was active");
            }
            catch (Exception e)
            {
                Plugin.Log.Error($"[1.46 fix] container registry fix failed: {e}");
            }
        }

        /// <summary>Containers of the Zenject contexts that are still alive, mapped to the handle of their (loaded) scene.</summary>
        private static Dictionary<DiContainer, int> LiveContainerScenes()
        {
            var result = new Dictionary<DiContainer, int>();
            foreach (var context in Resources.FindObjectsOfTypeAll<Context>())
            {
                if (context == null) continue;
                var scene = context.gameObject.scene;
                if (!scene.IsValid() || !scene.isLoaded) continue; // prefabs/assets, or already-unloaded scenes
                DiContainer container;
                try { container = context.Container; }
                catch { continue; }
                if (container != null && !result.ContainsKey(container))
                    result[container] = scene.handle;
            }
            return result;
        }
    }
}
