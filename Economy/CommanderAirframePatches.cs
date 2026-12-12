using HarmonyLib;

namespace GroundControlRts;

/// <summary>Simple physics weighs the aircraft by its definition again: Composite Airframes' cut goes back on.</summary>
[HarmonyPatch(typeof(Aircraft), nameof(Aircraft.SetSimplePhysics))]
internal static class CommanderAirframePatches
{
    [HarmonyPostfix]
    internal static void Postfix(Aircraft __instance)
    {
        if (__instance.rb != null)
        {
            __instance.rb.mass *= CommanderEconomyService.AirframeFactor(__instance);
        }
    }
}
