using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using NU = NalulunaUtils;
using NUC = NalulunaUtils.Compatibility;

namespace NalulunaSuite
{
    /// <summary>
    /// Guards for NalulunaLevelDetail's difficulty-analysis refresh: an <c>async void</c> method
    /// (BeatmapLevel, BeatmapKey) that awaits Beatmap.GetBeatmapDataAsync, passes the result straight to
    /// BeatmapAnalysis.Analysis (whose constructor throws on null data), then colours the UI from
    /// Beatmap.GetEnvironmentInfo(...).colorScheme (throws on a null environment).
    /// </summary>
    internal static class LevelDetailFix146
    {
        // ---- NalulunaUtils: Beatmap.GetEnvironmentInfo(string) ----

        public static void ApplyUtils(Harmony harmony)
        {
            var target = AccessTools.Method(typeof(NU.Beatmap), nameof(NU.Beatmap.GetEnvironmentInfo), new[] { typeof(string) });
            if (target == null) { Plugin.Log.Warn("[1.46 fix] Beatmap.GetEnvironmentInfo(string) not found; skipped"); return; }
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(LevelDetailFix146), nameof(GetEnvironmentInfoPostfix)));
        }

        /// <summary>
        /// NalulunaUtils resolves EnvironmentsListModel through its Zenject container registry (see ContainerRegistryFix146).
        /// If that still fails, use the model the shim resolves itself instead of returning null.
        /// </summary>
        private static void GetEnvironmentInfoPostfix(string __0, ref NUC.EnvironmentInfoSO __result)
        {
            if (__result?.obj != null) return;
            try
            {
                var environment = BeatmapDataLoader146.FindEnvironment(__0);
                if (environment != null) __result = CompatibilityWrapper.Create<NUC.EnvironmentInfoSO>(environment);
            }
            catch (Exception e)
            {
                Plugin.Log.Error($"[1.46 fix] environment fallback for '{__0}' failed: {e}");
            }
        }

        // ---- NalulunaLevelDetail: difficulty analysis refresh ----

        private static MethodInfo _refresh;
        [ThreadStatic] private static bool _runOriginal;

        public static void ApplyLevelDetail(Harmony harmony, Assembly levelDetail)
        {
            var candidates = SafeGetTypes(levelDetail)
                .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                .Where(IsRefreshMethod)
                .ToArray();
            if (candidates.Length != 1)
            {
                Plugin.Log.Warn($"[1.46 fix] NalulunaLevelDetail analysis refresh not recognised ({candidates.Length} candidates); null-data guard skipped");
                return;
            }
            _refresh = candidates[0];
            harmony.Patch(_refresh, prefix: new HarmonyMethod(typeof(LevelDetailFix146), nameof(RefreshPrefix)));
            Plugin.Log.Info("[1.46 fix] NalulunaLevelDetail analysis guard applied");
        }

        /// <summary>void M(BeatmapLevel, BeatmapKey), async, whose state machine awaits Task&lt;IReadonlyBeatmapData&gt;.</summary>
        private static bool IsRefreshMethod(MethodInfo m)
        {
            try
            {
                var ps = m.GetParameters();
                if (m.ReturnType != typeof(void) || ps.Length != 2
                    || ps[0].ParameterType != typeof(NUC.BeatmapLevel) || ps[1].ParameterType != typeof(NUC.BeatmapKey))
                    return false;
                var stateMachine = m.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
                return stateMachine != null && stateMachine
                    .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Any(f => f.FieldType == typeof(TaskAwaiter<NUC.IReadonlyBeatmapData>));
            }
            catch
            {
                return false;
            }
        }

        private static Type[] SafeGetTypes(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null).ToArray(); }
        }

        /// <summary>
        /// Starts (or joins) the beatmap data load first and only lets the original refresh run once data is available,
        /// so a failed load never reaches BeatmapAnalysis. The original then gets the already-completed (cached) task.
        /// A refresh whose difficulty is no longer selected when the data arrives is dropped.
        /// </summary>
        private static bool RefreshPrefix(object __instance, NUC.BeatmapLevel __0, NUC.BeatmapKey __1)
        {
            if (_runOriginal) return true;

            Task<NUC.IReadonlyBeatmapData> task;
            try
            {
                task = NU.Beatmap.GetBeatmapDataAsync(__0, __1, NU.BeatSaber.gameplayModifiers,
                    NU.BeatSaber.playerDataModel.playerData.playerSpecificSettings);
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"[1.46 fix] LevelDetail: could not start beatmap data load ({e.Message}); analysis skipped");
                return false;
            }
            if (task == null) return false;

            if (task.IsCompleted)
            {
                if (HasData(task, __1)) return true;
                return false;
            }

            task.ContinueWith(t =>
            {
                if (!HasData(t, __1)) return;
                if (__instance is UnityEngine.Object unityObject && unityObject == null) return; // controller destroyed
                if (!Equals(NU.BeatSaber.beatmapKey?.obj, __1?.obj)) return;                     // selection moved on
                RunOriginal(__instance, __0, __1);
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return false;
        }

        private static bool HasData(Task<NUC.IReadonlyBeatmapData> task, NUC.BeatmapKey key)
        {
            if (task.Status == TaskStatus.RanToCompletion && task.Result != null) return true;
            var reason = task.IsFaulted ? task.Exception?.GetBaseException().Message : "no beatmap data";
            Plugin.Log.Warn($"[1.46 fix] LevelDetail: analysis skipped for {DescribeKey(key)}: {reason}");
            return false;
        }

        private static void RunOriginal(object instance, NUC.BeatmapLevel level, NUC.BeatmapKey key)
        {
            _runOriginal = true;
            try
            {
                _refresh.Invoke(instance, new object[] { level, key });
            }
            catch (Exception e)
            {
                Plugin.Log.Error($"[1.46 fix] LevelDetail refresh failed: {e.GetBaseException()}");
            }
            finally
            {
                _runOriginal = false;
            }
        }

        private static string DescribeKey(NUC.BeatmapKey key)
            => key?.obj is global::BeatmapKey k ? $"{k.levelId} {k.characteristic} {k.difficulty}" : "unknown beatmap";
    }
}
