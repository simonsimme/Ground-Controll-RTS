using HarmonyLib;

namespace GroundControlRts;

/// <summary>
/// Host: the armour techs and doctrines cut the weapon damage a unit takes, and the damage techs
/// grow what its attacker deals, at <c>UnitPart.TakeDamage</c>, where every hit lands. Collisions
/// keep their weight.
/// </summary>
[HarmonyPatch(typeof(UnitPart), nameof(UnitPart.TakeDamage))]
internal static class CommanderArmourPatches
{
    [HarmonyPrefix]
    internal static void Prefix(UnitPart __instance, ref float pierceDamage, ref float blastDamage, ref float fireDamage, PersistentID dealerID)
    {
        Unit? dealer = dealerID.TryGetUnit(out Unit found) ? found : null;
        float factor = CommanderEconomyService.ArmourFactor(__instance.parentUnit)
            * CommanderEconomyService.DamageDealtFactor(dealer, __instance.parentUnit);
        if (factor == 1f)
        {
            return;
        }

        pierceDamage *= factor;
        blastDamage *= factor;
        fireDamage *= factor;
    }
}
