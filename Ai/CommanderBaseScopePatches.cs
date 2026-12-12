using System.Collections.Generic;
using HarmonyLib;

namespace GroundControlRts;

/// <summary>
/// The faction reads <see cref="CommanderBaseScope"/> fences that the AI makes through the game's
/// own <c>FactionHQ</c> methods: during a hired turn its airbases are the one base, and its reserve
/// is the hired commander's own.
/// </summary>
[HarmonyPatch]
internal static class CommanderBaseScopePatches
{
    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.GetAirbases))]
    [HarmonyPrefix]
    private static bool GetAirbasesPrefix(FactionHQ __instance, ref IEnumerable<Airbase> __result)
    {
        if (!CommanderBaseScope.Covers(__instance))
        {
            return true;
        }

        __result = CommanderBaseScope.HiredBases;
        return false;
    }

    /// <summary>The hired reserve: what it bought and has not rolled out, never the player's stock.</summary>
    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.GetUnitSupply))]
    [HarmonyPrefix]
    private static bool GetUnitSupplyPrefix(FactionHQ __instance, UnitDefinition unitDefinition, ref int __result)
    {
        if (!CommanderBaseScope.Covers(__instance))
        {
            return true;
        }

        __result = CommanderBaseScope.Hired!.Reserve.TryGetValue(unitDefinition, out int count) ? System.Math.Max(0, count) : 0;
        return false;
    }

    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.ModifyUnitSupply))]
    [HarmonyPrefix]
    private static bool ModifyUnitSupplyPrefix(FactionHQ __instance, UnitDefinition unitDefinition, int count)
    {
        return !CommanderBaseScope.Covers(__instance) || Shift(unitDefinition, count);
    }

    /// <summary>
    /// The hangar takes a launched airframe out of stock here, and the AI's launch puts it back
    /// through <c>ModifyUnitSupply</c>: both have to land in the same reserve, or every hired launch
    /// took one of the player's airframes and left the hired commander a free one.
    /// </summary>
    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.AddSupplyUnit))]
    [HarmonyPrefix]
    private static bool AddSupplyUnitPrefix(FactionHQ __instance, UnitDefinition unitDefinition, int amount)
    {
        return !CommanderBaseScope.Covers(__instance) || Shift(unitDefinition, amount);
    }

    /// <summary>Below zero is kept, so a take and its give-back in either order come out even.</summary>
    private static bool Shift(UnitDefinition definition, int count)
    {
        Dictionary<UnitDefinition, int> reserve = CommanderBaseScope.Hired!.Reserve;
        int now = (reserve.TryGetValue(definition, out int held) ? held : 0) + count;
        if (now != 0)
        {
            reserve[definition] = now;
        }
        else
        {
            reserve.Remove(definition);
        }

        return false;
    }
}
