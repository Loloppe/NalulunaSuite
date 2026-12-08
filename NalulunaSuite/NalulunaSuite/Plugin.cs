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

        [Init]
        public Plugin(IPALogger logger)
        {
            Log = logger;
            var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(IsNalulunaUtils);
            if (loaded != null)
                PatchNalulunaUtils(loaded);
            else
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
        }

        private static bool IsNalulunaUtils(Assembly a) => a.GetName().Name == "NalulunaUtils";

        private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
        {
            if (!IsNalulunaUtils(args.LoadedAssembly)) return;
            AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
            PatchNalulunaUtils(args.LoadedAssembly);
        }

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
            BeatmapDataLoader146.Apply(Harmony);
            ResultsFix146.Apply(Harmony);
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
