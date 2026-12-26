using HarmonyLib;

namespace GroundControlRts;

/// <summary>
/// The moments a unit's research effects can change on their own: it spawns (<c>InitializeUnit</c>,
/// every peer, after its parts and side are set), it changes hands (the <c>HQ</c> SyncVar hook, every
/// peer), or an aircraft takes a new loadout and gets new weapons (<c>SpawnWeapons</c>). Each one
/// only queues the unit; <see cref="CommanderEconomyService.QueueTechEffects"/> does the work later
/// under a frame budget.
/// </summary>
internal static class CommanderResearchEffectsPatches
{
    [HarmonyPatch(typeof(Unit), nameof(Unit.InitializeUnit))]
    internal static class Spawned
    {
        [HarmonyPostfix]
        internal static void Postfix(Unit __instance)
        {
            CommanderEconomyService.QueueTechEffects(__instance);
        }
    }

    [HarmonyPatch(typeof(Unit), nameof(Unit.HQChanged))]
    internal static class ChangedHands
    {
        [HarmonyPostfix]
        internal static void Postfix(Unit __instance)
        {
            CommanderEconomyService.QueueTechEffects(__instance);
        }
    }

    [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.SpawnWeapons))]
    internal static class NewLoadout
    {
        private static readonly AccessTools.FieldRef<WeaponManager, Aircraft> AircraftRef = AccessTools.FieldRefAccess<WeaponManager, Aircraft>("aircraft");

        [HarmonyPostfix]
        internal static void Postfix(WeaponManager __instance)
        {
            CommanderEconomyService.QueueTechEffects(AircraftRef(__instance));
        }
    }
}
