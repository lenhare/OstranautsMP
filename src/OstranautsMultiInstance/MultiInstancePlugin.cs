using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace OstranautsMultiInstance
{
    /// <summary>
    /// Loaded directly by BepInEx Chainloader (before MainMenu) so multiple local instances can always launch.
    /// </summary>
    [BepInPlugin("com.ostranauts.multiinstance", "Ostranauts Multi-Instance", "1.0.0")]
    public class MultiInstancePlugin : BaseUnityPlugin
    {
        private void Awake()
        {
            Application.runInBackground = true;
            var harmony = new Harmony("com.ostranauts.multiinstance");
            harmony.PatchAll();
            Logger.LogInfo("Ostranauts Multi-Instance patch applied before MainMenu.");
        }
    }

    [HarmonyPatch(typeof(MainMenu), "EnsureSingleInstance")]
    public static class EnsureSingleInstancePatch
    {
        private static bool Prefix(ref bool __result)
        {
            __result = true;
            return false;
        }
    }
}
