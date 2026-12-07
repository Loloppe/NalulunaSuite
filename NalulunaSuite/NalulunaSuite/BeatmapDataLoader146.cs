using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;
using NU = NalulunaUtils;
using NUC = NalulunaUtils.Compatibility;

namespace NalulunaSuite
{
    /// <summary>
    /// Replacement for NalulunaUtils.Beatmap.GetBeatmapDataAsync on 1.46.0, where loading a difficulty's beatmap data is:
    ///   BeatmapLevelsModel.LoadBeatmapLevelDataAsync(levelId, version, token) -> IBeatmapLevelData
    ///   BeatmapDataLoader.LoadBeatmapDataAsync(levelData, key, bpm, ..., environment, ..., modifiers, playerSettings)
    /// Used by NalulunaLevelDetail (difficulty analysis) and NalulunaSongPreview.
    /// The services are Zenject-injected, so they are taken from the menu objects that hold them.
    /// </summary>
    internal static class BeatmapDataLoader146
    {
        private static readonly AccessTools.FieldRef<StandardLevelDetailView, BeatmapLevelsModel> LevelsModelRef =
            AccessTools.FieldRefAccess<StandardLevelDetailView, BeatmapLevelsModel>("_beatmapLevelsModel");
        private static readonly AccessTools.FieldRef<StandardLevelDetailView, BeatmapDataLoader> DataLoaderRef =
            AccessTools.FieldRefAccess<StandardLevelDetailView, BeatmapDataLoader>("_beatmapDataLoader");
        private static readonly AccessTools.FieldRef<CustomLevelLoader, EnvironmentsListModel> EnvironmentsRef =
            AccessTools.FieldRefAccess<CustomLevelLoader, EnvironmentsListModel>("_environmentsListModel");

        private static BeatmapLevelsModel _levelsModel;
        private static BeatmapDataLoader _dataLoader;
        private static EnvironmentsListModel _environments;

        public static void Apply(Harmony harmony)
        {
            var target = AccessTools.Method(typeof(NU.Beatmap), nameof(NU.Beatmap.GetBeatmapDataAsync),
                new[] { typeof(NUC.BeatmapLevel), typeof(NUC.BeatmapKey), typeof(GameplayModifiers), typeof(NUC.PlayerSpecificSettings) });
            if (target == null) { Plugin.Log.Warn("[1.46 fix] Beatmap.GetBeatmapDataAsync not found; skipped"); return; }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(BeatmapDataLoader146), nameof(Prefix)));
        }

        private static bool TryResolveServices()
        {
            if (_levelsModel == null || _dataLoader == null)
            {
                var view = Resources.FindObjectsOfTypeAll<StandardLevelDetailView>().FirstOrDefault(v => LevelsModelRef(v) != null && DataLoaderRef(v) != null);
                if (view != null)
                {
                    _levelsModel = LevelsModelRef(view);
                    _dataLoader = DataLoaderRef(view);
                }
            }
            if (_environments == null)
            {
                var loader = Resources.FindObjectsOfTypeAll<CustomLevelLoader>().FirstOrDefault(l => EnvironmentsRef(l) != null);
                if (loader != null) _environments = EnvironmentsRef(loader);
            }
            return _levelsModel != null && _dataLoader != null && _environments != null;
        }

        // __0 beatmapLevel, __1 beatmapKey, __2 gameplayModifiers, __3 playerSpecificSettings
        private static bool Prefix(NUC.BeatmapLevel __0, NUC.BeatmapKey __1, GameplayModifiers __2, NUC.PlayerSpecificSettings __3,
            ref Task<NUC.IReadonlyBeatmapData> __result)
        {
            if (!(__0?.obj is BeatmapLevel level) || !(__1?.obj is BeatmapKey key)) return true;
            if (!TryResolveServices())
            {
                Plugin.Log.Warn("[1.46 fix] beatmap loading services not found yet; using original GetBeatmapDataAsync");
                return true;
            }
            var playerSettings = __3?.obj as PlayerSpecificSettings ?? new PlayerSpecificSettings();
            __result = LoadAsync(level, key, __2 ?? new GameplayModifiers(), playerSettings);
            return false;
        }

        private static async Task<NUC.IReadonlyBeatmapData> LoadAsync(BeatmapLevel level, BeatmapKey key, GameplayModifiers modifiers, PlayerSpecificSettings playerSettings)
        {
            try
            {
                const BeatmapLevelDataVersion version = BeatmapLevelDataVersion.Original;
                var result = await _levelsModel.LoadBeatmapLevelDataAsync(level.levelID, version, CancellationToken.None);
                if (result.isError || result.beatmapLevelData == null)
                {
                    Plugin.Log.Warn($"[1.46 fix] LoadBeatmapLevelDataAsync failed for {level.levelID}: {result.errorMessage}");
                    return null;
                }

                string environmentName = level.GetEnvironmentName(in key);
                var environment = _environments.GetEnvironmentInfoBySerializedNameSafe(environmentName);

                var data = await _dataLoader.LoadBeatmapDataAsync(result.beatmapLevelData, key, level.beatsPerMinute,
                    false, environment, environment, version, modifiers, playerSettings);
                return data == null ? null : CompatibilityWrapper.Create<NUC.IReadonlyBeatmapData>(data);
            }
            catch (Exception e)
            {
                Plugin.Log.Error($"[1.46 fix] loading beatmap data for {level.levelID} failed: {e}");
                return null;
            }
        }
    }
}
