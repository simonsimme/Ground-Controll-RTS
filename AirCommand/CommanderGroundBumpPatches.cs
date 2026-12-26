using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace GroundControlRts;

/// <summary>
/// A light knock on the ground does not make an AI pilot eject. The taxi and both takeoff states
/// abandon the aircraft on any damage to the fuselage, however small, so a vehicle crossing the
/// taxiway cost the whole aircraft (four in one five minute match). Skipping the handler leaves it
/// subscribed, so a later, heavier hit is still judged; one that can no longer move is still
/// given up on by the states' own stuck timers.
/// </summary>
[HarmonyPatch]
internal static class CommanderGroundBumpPatches
{
    internal static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(AIPilotTaxiState), "Taxi_OnTakeDamage");
        yield return AccessTools.Method(typeof(AIPilotTakeoffState), "Takeoff_OnTakeDamage");
        yield return AccessTools.Method(typeof(AIHeloTakeoffState), "Takeoff_OnTakeDamage");
    }

    [HarmonyPrefix]
    internal static bool Prefix(PilotBaseState __instance, UnitPart.OnApplyDamage __0)
    {
        Aircraft? aircraft = CommanderAirCommandPatches.GetStateAircraft(__instance);
        if (!CommanderAirCommandService.IsGroundBump(aircraft, __0.hitPoints))
        {
            return true;
        }

        CommanderPlugin.Log.LogInfo(
            $"{CommanderGameAccess.GetUnitLabel(aircraft!)} #{aircraft!.persistentID.Id} was hit on the ground and carries on: "
                + $"fuselage {__0.hitPoints:0} %, impact {__0.impactDamage:0.0}, blast {__0.blastDamage:0.0}, "
                + $"pierce {__0.pierceDamage:0.0}, fire {__0.fireDamage:0.0}.");
        return false;
    }
}
