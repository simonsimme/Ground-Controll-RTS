using HarmonyLib;

namespace GroundControlRts;

/// <summary>Host: hardened artillery munitions shrug off part of a laser's burn, and of any hit while Fire Mission runs, at <c>Missile.TakeDamage</c>.</summary>
[HarmonyPatch(typeof(Missile), nameof(Missile.TakeDamage))]
internal static class CommanderHardenedMunitionPatches
{
    [HarmonyPrefix]
    internal static void Prefix(Missile __instance, ref float pierceDamage, ref float blastDamage, ref float fireDamage, PersistentID dealerID)
    {
        float factor = CommanderEconomyService.HardenedMunitionFactor(__instance, dealerID.TryGetUnit(out Unit found) ? found : null);
        pierceDamage *= factor;
        blastDamage *= factor;
        fireDamage *= factor;
    }
}
