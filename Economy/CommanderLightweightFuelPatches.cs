using HarmonyLib;

namespace GroundControlRts;

/// <summary>
/// Lightweight Fuel. A <c>FuelTank</c>'s kilograms reach the airframe only as <c>UnitPart.ModifyMass</c>
/// deltas, in <c>Refuel</c> (every peer), <c>UseFuel</c> and <c>LeakFuel</c> (the simulating peer). Each
/// postfix takes the tech's share back off the delta the original just applied, so the tank's fuel
/// count, range and fuel gauge are unchanged and only the weight is lighter. <c>ModifyMass</c> itself is
/// not patched: it is a two-line method the JIT may inline into these callers.
/// </summary>
/// <remarks>A level gained mid-flight leaves the fuel already aboard at the old weight until the next
/// refuel; the drift is always toward heavier, never below the empty airframe.</remarks>
[HarmonyPatch]
internal static class CommanderLightweightFuelPatches
{
    private static readonly AccessTools.FieldRef<FuelTank, UnitPart> PartRef = AccessTools.FieldRefAccess<FuelTank, UnitPart>("part");
    private static readonly AccessTools.FieldRef<FuelTank, Aircraft> AircraftRef = AccessTools.FieldRefAccess<FuelTank, Aircraft>("aircraft");

    [HarmonyPatch(typeof(FuelTank), nameof(FuelTank.Refuel))]
    [HarmonyPrefix]
    private static void RefuelPrefix(FuelTank __instance, out float __state)
    {
        __state = __instance.fuelMass;
    }

    [HarmonyPatch(typeof(FuelTank), nameof(FuelTank.Refuel))]
    [HarmonyPostfix]
    private static void RefuelPostfix(FuelTank __instance, float __state, bool __result)
    {
        if (__result)
        {
            Lighten(__instance, __state, simulatingOnly: false);
        }
    }

    [HarmonyPatch(typeof(FuelTank), nameof(FuelTank.UseFuel))]
    [HarmonyPrefix]
    private static void UseFuelPrefix(FuelTank __instance, out float __state)
    {
        __state = __instance.fuelMass;
    }

    [HarmonyPatch(typeof(FuelTank), nameof(FuelTank.UseFuel))]
    [HarmonyPostfix]
    private static void UseFuelPostfix(FuelTank __instance, float __state)
    {
        Lighten(__instance, __state, simulatingOnly: true);
    }

    [HarmonyPatch(typeof(FuelTank), "LeakFuel")]
    [HarmonyPrefix]
    private static void LeakFuelPrefix(FuelTank __instance, out float __state)
    {
        __state = __instance.fuelMass;
    }

    [HarmonyPatch(typeof(FuelTank), "LeakFuel")]
    [HarmonyPostfix]
    private static void LeakFuelPostfix(FuelTank __instance, float __state)
    {
        Lighten(__instance, __state, simulatingOnly: true);
    }

    /// <summary>The original applied <c>fuelMass - before</c> in full; this removes the tech's cut of it.</summary>
    private static void Lighten(FuelTank tank, float before, bool simulatingOnly)
    {
        float delta = tank.fuelMass - before;
        if (delta == 0f)
        {
            return;
        }

        Aircraft aircraft = AircraftRef(tank);
        if (aircraft == null || (simulatingOnly && !aircraft.LocalSim))
        {
            return;
        }

        float factor = CommanderEconomyService.FuelMassFactor(aircraft.NetworkHQ);
        UnitPart part = PartRef(tank);
        if (factor < 1f && part != null)
        {
            part.ModifyMass(delta * (factor - 1f));
        }
    }
}
