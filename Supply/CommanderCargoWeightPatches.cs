using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Lighter Cargo. A vehicle in a bay weighs on its aircraft through <c>CarriedUnit</c>, which adds
/// the definition's mass to its part on <c>Initialize</c> and takes it off again on <c>OnDisable</c>; a
/// slung load weighs on the helicopter through the rope joint, i.e. through its own rigidbody. Only
/// the physics changes: <c>UnitCargo.currentMass</c>, the bay's mass limit and the HUD keep the full
/// figure, so the tech makes a loaded transport fly lighter, not carry more.
/// </summary>
[HarmonyPatch]
internal static class CommanderCargoWeightPatches
{
    private static readonly AccessTools.FieldRef<CarriedUnit, UnitDefinition> DefinitionRef = AccessTools.FieldRefAccess<CarriedUnit, UnitDefinition>("definition");
    private static readonly AccessTools.FieldRef<CarriedUnit, UnitPart> PartRef = AccessTools.FieldRefAccess<CarriedUnit, UnitPart>("part");

    /// <summary>The share of its mass each carried unit took off its part, so it puts back exactly that
    /// even if the tech levelled up in flight.</summary>
    private static readonly Dictionary<CarriedUnit, float> CarriedCuts = new();

    /// <summary>Each slung load the tech lightened, and its own mass.</summary>
    private static readonly Dictionary<Unit, float> SlungMasses = new();
    private static readonly List<Unit> SlungScratch = new();

    [HarmonyPatch(typeof(CarriedUnit), nameof(CarriedUnit.Initialize))]
    [HarmonyPostfix]
    private static void InitializePostfix(CarriedUnit __instance, UnitDefinition definition, UnitPart part)
    {
        if (definition == null || part == null || part.parentUnit == null)
        {
            return;
        }

        float cut = 1f - CommanderEconomyService.CargoMassFactor(part.parentUnit.NetworkHQ);
        if (cut <= 0f)
        {
            return;
        }

        part.ModifyMass(-definition.mass * cut);
        CarriedCuts[__instance] = cut;
    }

    [HarmonyPatch(typeof(CarriedUnit), "OnDisable")]
    [HarmonyPrefix]
    private static void OnDisablePrefix(CarriedUnit __instance)
    {
        if (!CarriedCuts.TryGetValue(__instance, out float cut))
        {
            return;
        }

        CarriedCuts.Remove(__instance);
        UnitPart part = PartRef(__instance);
        UnitDefinition definition = DefinitionRef(__instance);
        if (part != null && definition != null)
        {
            part.ModifyMass(definition.mass * cut);
        }
    }

    [HarmonyPatch(typeof(GroundVehicle), nameof(GroundVehicle.AttachOrDetachSlingHook))]
    [HarmonyPostfix]
    private static void SlingPostfix(GroundVehicle __instance, Aircraft aircraft, bool attached)
    {
        Rigidbody rb = __instance.rb;
        if (rb == null)
        {
            return;
        }

        if (!attached)
        {
            if (SlungMasses.TryGetValue(__instance, out float own))
            {
                rb.mass = own;
                SlungMasses.Remove(__instance);
            }

            return;
        }

        if (SlungMasses.ContainsKey(__instance) || aircraft == null)
        {
            return;
        }

        float factor = CommanderEconomyService.CargoMassFactor(aircraft.NetworkHQ);
        if (factor >= 1f)
        {
            return;
        }

        PruneSlung();
        SlungMasses[__instance] = rb.mass;
        rb.mass *= factor;
    }

    private static void PruneSlung()
    {
        SlungScratch.Clear();
        foreach (Unit unit in SlungMasses.Keys)
        {
            if (unit == null)
            {
                SlungScratch.Add(unit!);
            }
        }

        for (int i = 0; i < SlungScratch.Count; i++)
        {
            SlungMasses.Remove(SlungScratch[i]);
        }
    }
}
