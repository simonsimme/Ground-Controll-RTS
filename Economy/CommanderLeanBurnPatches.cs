using HarmonyLib;

namespace GroundControlRts;

/// <summary>Lean-Burn Engines: <c>Aircraft.UseFuel</c>, where every engine and afterburner draws its fuel.</summary>
[HarmonyPatch(typeof(Aircraft), nameof(Aircraft.UseFuel))]
internal static class CommanderLeanBurnPatches
{
    [HarmonyPrefix]
    internal static void Prefix(Aircraft __instance, ref float fuelDrawn)
    {
        fuelDrawn *= CommanderEconomyService.GetResearchFactor(__instance.NetworkHQ, CommanderTech.LeanBurnEngines);
    }
}
