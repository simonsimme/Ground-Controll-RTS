using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Uprated Turbines on a jet: every nozzle, afterburner included, pushes the extra on top of the
/// force the game just put on the part. Only where the aircraft is simulated.
/// </summary>
[HarmonyPatch(typeof(JetNozzle), nameof(JetNozzle.Thrust))]
internal static class CommanderJetThrustPatches
{
    [HarmonyPostfix]
    internal static void Postfix(Aircraft ___aircraft, UnitPart ___part, Transform ___thrustTransform, float ___thrustProportion, float ___totalThrust)
    {
        if (___aircraft == null || !___aircraft.LocalSim || ___thrustProportion <= 0f || ___part == null || ___part.rb == null)
        {
            return;
        }

        float extra = CommanderEconomyService.ThrustFactor(___aircraft.NetworkHQ) - 1f;
        if (extra > 0f)
        {
            ___part.rb.AddForceAtPosition(___thrustTransform.forward * (___totalThrust * extra), ___thrustTransform.position);
        }
    }
}
