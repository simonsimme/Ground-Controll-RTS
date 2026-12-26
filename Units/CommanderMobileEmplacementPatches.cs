using HarmonyLib;

namespace GroundControlRts;

internal static class CommanderMobileEmplacementPatches
{
    [HarmonyPatch(typeof(UnitCommand), nameof(UnitCommand.SetDestination))]
    internal static class CommanderMobileEmplacementDestinationPatch
    {
        private static bool Prefix(UnitCommand __instance)
        {
            // RearmVehicleAI.LeaveDepot fires from an async delay, after the truck can already be
            // destroyed: nothing is left to block, so the base game's own call is left to run.
            return __instance == null
                || (!CommanderMobileEmplacementService.ShouldBlockDestination(__instance)
                    && !CommanderSamSiteService.ShouldBlockConstructionDestination(__instance));
        }
    }
}
