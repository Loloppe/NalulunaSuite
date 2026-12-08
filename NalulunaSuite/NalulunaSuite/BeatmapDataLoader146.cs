using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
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
    ///
    /// Several Naluluna mods request the same difficulty at the same time, often while SongCore is loading it too.
    /// SongCore forbids loading beatmap data in the game scene, so requests are shared, results are cached, and in-game
    /// requests are served from the cache or from the data the game itself loaded for the current level.
    /// The game's own BeatmapLevelsModel dedupes and caches OST asset bundle loads, so OST data must always be loaded
    /// through the *live* model: a second model instance (e.g. a stale one from before a soft restart) would open the
    /// same asset bundle again, which Unity refuses.
    /// </summary>
    internal static class BeatmapDataLoader146
    {
        private const int MaxCachedDifficulties = 16;
        private const string GameCoreSceneName = "GameCore";

        private static readonly AccessTools.FieldRef<StandardLevelDetailView, BeatmapLevelsModel> LevelsModelRef =
            AccessTools.FieldRefAccess<StandardLevelDetailView, BeatmapLevelsModel>("_beatmapLevelsModel");
        private static readonly AccessTools.FieldRef<StandardLevelDetailView, BeatmapDataLoader> DataLoaderRef =
            AccessTools.FieldRefAccess<StandardLevelDetailView, BeatmapDataLoader>("_beatmapDataLoader");
        private static readonly AccessTools.FieldRef<CustomLevelLoader, EnvironmentsListModel> EnvironmentsRef =
            AccessTools.FieldRefAccess<CustomLevelLoader, EnvironmentsListModel>("_environmentsListModel");
        private static readonly AccessTools.FieldRef<BeatmapDataLoader, BeatmapDataCache> LastUsedCacheRef =
            AccessTools.FieldRefAccess<BeatmapDataLoader, BeatmapDataCache>("_lastUsedBeatmapDataCache");
        private static readonly AccessTools.FieldRef<BeatmapDataCache, BeatmapDataCache.CacheKey> CacheKeyRef =
            AccessTools.FieldRefAccess<BeatmapDataCache, BeatmapDataCache.CacheKey>("_key");
        private static readonly AccessTools.StructFieldRef<BeatmapDataCache.CacheKey, BeatmapKey> CacheKeyBeatmapKeyRef =
            AccessTools.StructFieldRefAccess<BeatmapDataCache.CacheKey, BeatmapKey>("_beatmapKey");

        private static BeatmapLevelsModel _levelsModel;
        private static BeatmapDataLoader _dataLoader;
        private static EnvironmentsListModel _environments;

        // The objects the services were taken from. The services belong to the app container, which the game rebuilds on
        // a soft restart (settings applied, etc.): the old BeatmapLevelsModel is disposed and a new one created. When the
        // source object has been destroyed, the cached services are stale and must be resolved again. Loading an OST
        // level through the stale BeatmapLevelsModel opens its asset bundle a second time next to the one the live model
        // already loaded ("another AssetBundle with the same files is already loaded"), so the load fails.
        private static StandardLevelDetailView _servicesSource;
        private static CustomLevelLoader _environmentsSource;

        // Main-thread only (Harmony prefix and Unity-context continuations).
        private static readonly Dictionary<string, Task<LoadBeatmapLevelDataResult>> LevelDataRequests = new Dictionary<string, Task<LoadBeatmapLevelDataResult>>();
        private static readonly Dictionary<BeatmapKey, Task<NUC.IReadonlyBeatmapData>> DataCache = new Dictionary<BeatmapKey, Task<NUC.IReadonlyBeatmapData>>();
        private static readonly Queue<BeatmapKey> DataCacheOrder = new Queue<BeatmapKey>();

        public static void Apply(Harmony harmony)
        {
            var target = AccessTools.Method(typeof(NU.Beatmap), nameof(NU.Beatmap.GetBeatmapDataAsync),
                new[] { typeof(NUC.BeatmapLevel), typeof(NUC.BeatmapKey), typeof(GameplayModifiers), typeof(NUC.PlayerSpecificSettings) });
            if (target == null) { Plugin.Log.Warn("[1.46 fix] Beatmap.GetBeatmapDataAsync not found; skipped"); return; }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(BeatmapDataLoader146), nameof(Prefix)));
        }

        private static bool TryResolveServices()
        {
            // Unity's == null is also true for destroyed objects, i.e. after the scene holding the source was unloaded.
            if (_servicesSource == null)
            {
                var view = Resources.FindObjectsOfTypeAll<StandardLevelDetailView>()
                    .FirstOrDefault(v => v.gameObject.scene.IsValid() && LevelsModelRef(v) != null && DataLoaderRef(v) != null);
                var levelsModel = view != null ? LevelsModelRef(view) : null;
                var dataLoader = view != null ? DataLoaderRef(view) : null;
                if (levelsModel != _levelsModel || dataLoader != _dataLoader)
                {
                    if (_levelsModel != null)
                        Plugin.Log.Info("[1.46 fix] beatmap loading services were recreated by the game; dropping cached beatmap data");
                    ClearCaches();
                }
                _servicesSource = view;
                _levelsModel = levelsModel;
                _dataLoader = dataLoader;
            }
            TryResolveEnvironments();
            return _levelsModel != null && _dataLoader != null && _environments != null;
        }

        private static bool TryResolveEnvironments()
        {
            if (_environmentsSource == null)
            {
                var loader = Resources.FindObjectsOfTypeAll<CustomLevelLoader>()
                    .FirstOrDefault(l => l.gameObject.scene.IsValid() && EnvironmentsRef(l) != null);
                _environmentsSource = loader;
                _environments = loader != null ? EnvironmentsRef(loader) : null;
            }
            return _environments != null;
        }

        private static void ClearCaches()
        {
            LevelDataRequests.Clear();
            DataCache.Clear();
            DataCacheOrder.Clear();
        }

        /// <summary>
        /// The game's EnvironmentInfoSO for a serialized environment name, falling back to the first normal environment.
        /// Null only when the EnvironmentsListModel is not available.
        /// </summary>
        internal static EnvironmentInfoSO FindEnvironment(string serializedName)
            => TryResolveEnvironments() ? GetEnvironment(serializedName) : null;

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

            if (DataCache.TryGetValue(key, out var cached) && !(cached.IsCompleted && cached.Result == null))
            {
                __result = cached;
                return false;
            }

            if (SceneManager.GetActiveScene().name == GameCoreSceneName)
            {
                // Loading is not allowed here; the game has already loaded the level being played.
                __result = Task.FromResult(GetCurrentGameBeatmapData(key));
                return false;
            }

            var playerSettings = __3?.obj as PlayerSpecificSettings ?? new PlayerSpecificSettings();
            var task = LoadAsync(level, key, __2 ?? new GameplayModifiers(), playerSettings);
            AddToCache(key, task);
            __result = task;
            return false;
        }

        private static void AddToCache(BeatmapKey key, Task<NUC.IReadonlyBeatmapData> task)
        {
            if (!DataCache.ContainsKey(key)) DataCacheOrder.Enqueue(key);
            DataCache[key] = task;
            while (DataCacheOrder.Count > MaxCachedDifficulties)
                DataCache.Remove(DataCacheOrder.Dequeue());
        }

        private static NUC.IReadonlyBeatmapData GetCurrentGameBeatmapData(BeatmapKey key)
        {
            var cache = LastUsedCacheRef(_dataLoader);
            if (cache == null) return null;
            var cacheKey = CacheKeyRef(cache);
            var task = cache.transformedBeatmapDataTask;
            if (CacheKeyBeatmapKeyRef(ref cacheKey) != key || task == null || task.Status != TaskStatus.RanToCompletion || task.Result == null)
                return null;
            return CompatibilityWrapper.Create<NUC.IReadonlyBeatmapData>(task.Result);
        }

        private static async Task<NUC.IReadonlyBeatmapData> LoadAsync(BeatmapLevel level, BeatmapKey key, GameplayModifiers modifiers, PlayerSpecificSettings playerSettings)
        {
            try
            {
                const BeatmapLevelDataVersion version = BeatmapLevelDataVersion.Original;
                var result = await LoadLevelDataAsync(level.levelID, version);
                if (result.isError || result.beatmapLevelData == null)
                {
                    // Usually another load of the same level (e.g. SongCore's) was in flight; once it finishes,
                    // the game's level data cache serves the request.
                    await Task.Delay(500);
                    result = await LoadLevelDataAsync(level.levelID, version);
                }
                if (result.isError || result.beatmapLevelData == null)
                {
                    Plugin.Log.Warn($"[1.46 fix] LoadBeatmapLevelDataAsync failed for {level.levelID}: {result.errorMessage}");
                    return null;
                }

                var environment = GetEnvironment(level.GetEnvironmentName(in key));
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

        private static Task<LoadBeatmapLevelDataResult> LoadLevelDataAsync(string levelId, BeatmapLevelDataVersion version)
        {
            if (LevelDataRequests.TryGetValue(levelId, out var pending)) return pending;
            var task = LoadLevelDataCoreAsync(levelId, version);
            if (!task.IsCompleted) LevelDataRequests[levelId] = task;
            return task;
        }

        private static async Task<LoadBeatmapLevelDataResult> LoadLevelDataCoreAsync(string levelId, BeatmapLevelDataVersion version)
        {
            try
            {
                return await _levelsModel.LoadBeatmapLevelDataAsync(levelId, version, CancellationToken.None);
            }
            finally
            {
                LevelDataRequests.Remove(levelId);
            }
        }

        // Custom levels can name environments that no longer exist (e.g. "DefaultEnvironment"); the game's *Safe
        // lookup logs a warning for each one, so fall back quietly. Only lighting is affected, not the notes analysed.
        private static EnvironmentInfoSO GetEnvironment(string serializedName)
        {
            return _environments.GetEnvironmentInfoBySerializedName(serializedName)
                   ?? _environments.GetFirstEnvironmentInfoWithType(EnvironmentType.Normal);
        }
    }
}
