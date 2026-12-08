using System.Linq;
using System.Reflection;
using HarmonyLib;
using NU = NalulunaUtils;

namespace NalulunaSuite
{
    /// <summary>
    /// On 1.46.0, NalulunaUtils' BeatSaber.levelCompletionResults is null by the time the results screen is shown,
    /// which makes the ResultsViewController.SetDataToUI postfixes of NalulunaUtils and NalulunaRewinder throw.
    /// Fill it from the results screen's own data before those postfixes run.
    /// </summary>
    internal static class ResultsFix146
    {
        private static readonly AccessTools.FieldRef<ResultsViewController, LevelCompletionResults> ResultsRef =
            AccessTools.FieldRefAccess<ResultsViewController, LevelCompletionResults>("_levelCompletionResults");

        private static MethodInfo _setter;
        private static FieldInfo _backingField;

        public static void Apply(Harmony harmony)
        {
            var property = typeof(NU.BeatSaber).GetProperty(nameof(NU.BeatSaber.levelCompletionResults), BindingFlags.Public | BindingFlags.Static);
            _setter = property?.GetSetMethod(true);
            if (_setter == null)
            {
                var fields = typeof(NU.BeatSaber).GetFields(BindingFlags.NonPublic | BindingFlags.Static)
                    .Where(f => f.FieldType == typeof(LevelCompletionResults)).ToArray();
                if (fields.Length == 1) _backingField = fields[0];
            }
            if (_setter == null && _backingField == null)
            {
                Plugin.Log.Warn("[1.46 fix] BeatSaber.levelCompletionResults is not writable; results fix skipped");
                return;
            }

            var target = AccessTools.Method(typeof(ResultsViewController), "SetDataToUI");
            if (target == null) { Plugin.Log.Warn("[1.46 fix] ResultsViewController.SetDataToUI not found; skipped"); return; }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(ResultsFix146), nameof(Prefix)));
        }

        private static void Prefix(ResultsViewController __instance)
        {
            if (NU.BeatSaber.levelCompletionResults != null) return;
            var results = ResultsRef(__instance);
            if (results == null) return;

            if (_setter != null) _setter.Invoke(null, new object[] { results });
            else _backingField.SetValue(null, results);
        }
    }
}
