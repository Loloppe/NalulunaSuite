using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using IPA;
using IPALogger = IPA.Logging.Logger;

namespace NalulunaSuite
{
    /// <summary>
    /// Compatibility shim for running the Naluluna mods on Beat Saber 1.46.0.
    /// Static references that changed in 1.46.0 are retargeted offline (see Tools/Retarget).
    /// This plugin handles what NalulunaUtils looks up by *name* at runtime through its Reflection helpers.
    /// It loads before NalulunaUtils and patches as soon as that assembly is loaded, because NalulunaUtils
    /// builds most of its field accessors in static constructors during its own startup.
    /// </summary>
    [Plugin(RuntimeOptions.SingleStartInit)]
    public class Plugin
    {
        internal static IPALogger Log { get; private set; }
        internal static readonly Harmony Harmony = new Harmony("NalulunaSuite.Compat");
        private static bool _patched;
        private static bool _levelDetailPatched;

        [Init]
        public Plugin(IPALogger logger)
        {
            Log = logger;
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => IsNamed(a, "NalulunaUtils")))
                OnAssemblyLoaded(assembly);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => IsNamed(a, "NalulunaLevelDetail")))
                OnAssemblyLoaded(assembly);
        }

        private static bool IsNamed(Assembly a, string name) => a.GetName().Name == name;

        private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args) => OnAssemblyLoaded(args.LoadedAssembly);

        private static void OnAssemblyLoaded(Assembly assembly)
        {
            if (IsNamed(assembly, "NalulunaUtils"))
                PatchNalulunaUtils(assembly);
            else if (IsNamed(assembly, "NalulunaLevelDetail"))
                PatchNalulunaLevelDetail(assembly);
            if (_patched && _levelDetailPatched)
                AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
        }

        private static void PatchNalulunaLevelDetail(Assembly levelDetail)
        {
            if (_levelDetailPatched) return;
            _levelDetailPatched = true;
            try
            {
                ApplyLevelDetailFixes(levelDetail);
            }
            catch (Exception e)
            {
                Log.Critical($"Failed to apply 1.46 NalulunaLevelDetail fixes: {e}");
            }
        }

        // Separate method so the JIT only resolves NalulunaUtils types once that assembly is loaded
        // (NalulunaLevelDetail depends on it, so it is loaded first).
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ApplyLevelDetailFixes(Assembly levelDetail) => LevelDetailFix146.ApplyLevelDetail(Harmony, levelDetail);

        private static void PatchNalulunaUtils(Assembly nalulunaUtils)
        {
            if (_patched) return;
            _patched = true;
            try
            {
                NalulunaReflectionPatches.Apply(Harmony, nalulunaUtils);
            }
            catch (Exception e)
            {
                Log.Critical($"Failed to patch NalulunaUtils reflection helpers: {e}");
            }
            try
            {
                ApplyWrapperFixes();
            }
            catch (Exception e)
            {
                Log.Critical($"Failed to apply 1.46 wrapper fixes: {e}");
            }
        }

        // Separate method so the JIT only resolves NalulunaUtils types once that assembly is loaded.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ApplyWrapperFixes()
        {
            WrapperFixes146.Apply(Harmony);
            TryApply("container registry", () => ContainerRegistryFix146.Apply(Harmony));
            BeatmapDataLoader146.Apply(Harmony);
            TryApply("environment lookup", () => LevelDetailFix146.ApplyUtils(Harmony));
            ResultsFix146.Apply(Harmony);
            TryApply("scene init", () => SceneInitFix146.Apply(Harmony));
        }

        private static void TryApply(string name, Action apply)
        {
            try { apply(); }
            catch (Exception e) { Log.Error($"[1.46 fix] {name} fix failed to apply: {e}"); }
        }

        [OnStart]
        public void OnApplicationStart()
        {
            if (!_patched) Log.Warn("NalulunaUtils was never loaded; nothing patched.");
        }

        [OnExit]
        public void OnApplicationQuit()
        {
            Harmony.UnpatchSelf();
        }
    }
}
