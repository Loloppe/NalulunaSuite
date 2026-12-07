using System;
using System.Collections.Concurrent;
using System.Linq;
using HarmonyLib;
using NU = NalulunaUtils;
using NUC = NalulunaUtils.Compatibility;

namespace NalulunaSuite
{
    /// <summary>
    /// 1.46.0 replacements for NalulunaUtils.Compatibility wrapper members whose underlying game/SongCore API was
    /// redesigned (not just renamed). Each prefix only takes over when it recognises the 1.46.0 object shape;
    /// otherwise it falls through to the original implementation.
    /// Only touched after the NalulunaUtils assembly is loaded (types are referenced from here only).
    /// </summary>
    internal static class WrapperFixes146
    {
        public static void Apply(Harmony harmony)
        {
            var self = typeof(WrapperFixes146);
            void Prefix(Type type, string method, string prefix, Type[] args = null)
            {
                var target = args == null ? AccessTools.Method(type, method) : AccessTools.Method(type, method, args);
                if (target == null) { Plugin.Log.Warn($"[1.46 fix] {type.FullName}.{method} not found; skipped"); return; }
                harmony.Patch(target, prefix: new HarmonyMethod(self, prefix));
            }

            // EnvironmentsListModel: flat name arrays became Dictionary<EnvironmentType, string[]>.
            Prefix(typeof(NUC.EnvironmentsListModel), "get_normalEnvironmentNames", nameof(NormalEnvironmentNames));
            Prefix(typeof(NUC.EnvironmentsListModel), "get_normalEnvironmentSerializedNames", nameof(NormalEnvironmentSerializedNames));

            // BeatmapLevel.GetEnvironmentName(SO, difficulty) became GetEnvironmentName(GameplayType, BeatmapCharacteristic enum, difficulty).
            Prefix(typeof(NU.Beatmap), nameof(NU.Beatmap.GetEnvironmentName), nameof(GetEnvironmentName),
                new[] { typeof(NUC.BeatmapLevel), typeof(NUC.BeatmapCharacteristicSO), typeof(BeatmapDifficulty) });

            // SongCore removed Collections.RetrieveDifficultyData(level, key); data now comes from GetCustomLevelSongDifficultyData(key).
            Prefix(typeof(NUC.SongCoreDifficultyData), nameof(NUC.SongCoreDifficultyData.Retrieve), nameof(SongCoreRetrieve));
            Prefix(typeof(NU.Beatmap), nameof(NU.Beatmap.IsNoodleMap), nameof(IsNoodleMap));
            Prefix(typeof(NU.Beatmap), nameof(NU.Beatmap.IsChromaMap), nameof(IsChromaMap));

            Plugin.Log.Info($"[1.46 fix] wrapper fixes applied (SongCoreDifficultyData wraps {NUC.SongCoreDifficultyData.type?.FullName ?? "null"})");
        }

        // ---- Environments ----

        private static bool NormalEnvironmentNames(NUC.EnvironmentsListModel __instance, ref string[] __result)
            => NormalNames(__instance, m => m.environmentNames, ref __result);

        private static bool NormalEnvironmentSerializedNames(NUC.EnvironmentsListModel __instance, ref string[] __result)
            => NormalNames(__instance, m => m.environmentSerializedNames, ref __result);

        private static bool NormalNames(CompatibilityWrapper wrapper,
            Func<global::EnvironmentsListModel, System.Collections.Generic.Dictionary<global::EnvironmentType, string[]>> select,
            ref string[] result)
        {
            if (!(wrapper?.obj is global::EnvironmentsListModel model)) return true;
            var dict = select(model);
            result = dict != null && dict.TryGetValue(global::EnvironmentType.Normal, out var names) ? names : Array.Empty<string>();
            return false;
        }

        private static bool GetEnvironmentName(NUC.BeatmapLevel __0, NUC.BeatmapCharacteristicSO __1,
            BeatmapDifficulty __2, ref string __result)
        {
            if (!(__0?.obj is global::BeatmapLevel level) || !TryGetCharacteristic(__1, out var c)) return true;
            __result = level.GetEnvironmentName(GameplayType.BeatSaber, c, __2); // EnvironmentName -> string (implicit)
            return false;
        }

        /// <summary>NalulunaUtils' characteristic wrapper holds the 1.46.0 enum, or (for older shapes) an SO we can map by name.</summary>
        private static bool TryGetCharacteristic(NUC.BeatmapCharacteristicSO wrapper, out BeatmapCharacteristic characteristic)
        {
            switch (wrapper?.obj)
            {
                case BeatmapCharacteristic e:
                    characteristic = e;
                    return true;
                case global::BeatmapCharacteristicSO so when Enum.TryParse(so.serializedName, out BeatmapCharacteristic parsed):
                    characteristic = parsed;
                    return true;
                default:
                    characteristic = default;
                    return false;
            }
        }

        // ---- SongCore ----

        private static SongCore.Data.SongData.DifficultyData SongCoreData(NUC.BeatmapKey key)
            => key?.obj is global::BeatmapKey k ? SongCore.Collections.GetCustomLevelSongDifficultyData(k) : null;

        private static bool _reportedWrapperMismatch;

        private static bool SongCoreRetrieve(NUC.BeatmapKey __1, ref NUC.SongCoreDifficultyData __result)
        {
            if (!(__1?.obj is global::BeatmapKey)) return true;
            var data = SongCoreData(__1);
            if (data != null && NUC.SongCoreDifficultyData.type == data.GetType())
            {
                __result = CompatibilityWrapper.Create<NUC.SongCoreDifficultyData>(data);
            }
            else
            {
                // Wrapper is bound to an older SongCore layout: report "no SongCore data" (as for non-custom songs) rather than crash.
                if (data != null && !_reportedWrapperMismatch)
                {
                    _reportedWrapperMismatch = true;
                    Plugin.Log.Warn($"[1.46 fix] SongCoreDifficultyData is bound to {NUC.SongCoreDifficultyData.type?.FullName}, " +
                                    $"SongCore returns {data.GetType().FullName}; custom-song color overrides disabled.");
                }
                __result = null;
            }
            return false;
        }

        // IsNoodleMap is called per note (via IsFakeNote), so cache by level/characteristic/difficulty.
        private static readonly ConcurrentDictionary<(string, BeatmapCharacteristic, BeatmapDifficulty), (bool noodle, bool chroma)> RequirementCache =
            new ConcurrentDictionary<(string, BeatmapCharacteristic, BeatmapDifficulty), (bool, bool)>();

        private static bool TryRequirements(NUC.BeatmapKey beatmapKey, out (bool noodle, bool chroma) result)
        {
            result = default;
            if (!(beatmapKey?.obj is global::BeatmapKey k)) return false;
            result = RequirementCache.GetOrAdd((k.levelId, k.characteristic, k.difficulty), _ =>
            {
                var extra = SongCoreData(beatmapKey)?.additionalDifficultyData;
                bool Has(string[] list, string name) => list != null && list.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase));
                return (Has(extra?._requirements, "Noodle Extensions"),
                        Has(extra?._requirements, "Chroma") || Has(extra?._suggestions, "Chroma"));
            });
            return true;
        }

        private static bool IsNoodleMap(NUC.BeatmapKey __1, ref bool __result)
        {
            if (!TryRequirements(__1, out var r)) return true;
            __result = r.noodle;
            return false;
        }

        private static bool IsChromaMap(NUC.BeatmapKey __1, ref bool __result)
        {
            if (!TryRequirements(__1, out var r)) return true;
            __result = r.chroma;
            return false;
        }
    }
}
