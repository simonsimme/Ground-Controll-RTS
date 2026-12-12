using System;
using System.Reflection;
using HarmonyLib;

namespace GroundControlRts;

/// <summary>
/// The missile techs on a missile, where it is simulated (the host), before its first motor
/// lights: Long-Burn Motors and Agile Seekers on an aircraft's, the doctrines' on a ground
/// launcher's, a SAM site's and a ship's. Each motor burns longer on the same fuel, and its turn
/// and G limits go up.
/// </summary>
[HarmonyPatch(typeof(Missile), "StartMissile")]
internal static class CommanderMissileResearchPatches
{
    private static readonly AccessTools.FieldRef<Missile, float> GLimitRef = AccessTools.FieldRefAccess<Missile, float>("gLimit");
    private static readonly AccessTools.FieldRef<Missile, float> MaxTurnRateRef = AccessTools.FieldRefAccess<Missile, float>("maxTurnRate");
    private static readonly FieldInfo MotorsField = AccessTools.Field(typeof(Missile), "motors");
    private static readonly Type MotorType = AccessTools.Inner(typeof(Missile), "Motor");
    private static readonly FieldInfo BurnTimeField = AccessTools.Field(MotorType, "burnTime");
    private static readonly FieldInfo BurnRateField = AccessTools.Field(MotorType, "burnRate");

    [HarmonyPostfix]
    internal static void Postfix(Missile __instance)
    {
        if (!__instance.LocalSim || __instance.owner is not Unit owner || owner == null)
        {
            return;
        }

        float burn = CommanderEconomyService.MissileBurnFactor(owner);
        if (burn != 1f && MotorsField.GetValue(__instance) is Array motors)
        {
            foreach (object? motor in motors)
            {
                if (motor == null)
                {
                    continue;
                }

                BurnTimeField.SetValue(motor, (float)BurnTimeField.GetValue(motor) * burn);

                // Set already only if something asked the motor for its burn early; it lights on the same fuel either way.
                BurnRateField.SetValue(motor, (float)BurnRateField.GetValue(motor) / burn);
            }
        }

        float agility = CommanderEconomyService.MissileAgilityFactor(owner);
        GLimitRef(__instance) *= agility;
        MaxTurnRateRef(__instance) *= agility;
    }
}
