using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Palletised Munitions on every peer: a supply transport's ammunition shelf is the private
/// <c>Rearmer.maxCapacity</c>, which each peer keeps for itself, so each one grows it. Fuel Bladders
/// needs no pass: the fuel shelf is the mod's own, read through <see cref="TransportFuelFactor"/>.
/// </summary>
internal sealed partial class CommanderEconomyService
{
    private static readonly AccessTools.FieldRef<Rearmer, float> RearmerMaxRef = AccessTools.FieldRefAccess<Rearmer, float>("maxCapacity");

    /// <summary>Each transport rearmer Palletised Munitions touched, and its own shelf.</summary>
    private readonly Dictionary<Rearmer, float> grownRearmers = new();
    private readonly List<Rearmer> rearmerScratch = new();

    /// <summary>A supply store that moves: a truck, a ship, an airdropped container. Bunkers and dumps keep their size.</summary>
    internal static bool IsSupplyTransport(Unit? unit)
    {
        return unit != null && unit is not Building;
    }

    /// <summary>How much more ammunition <paramref name="hq"/>'s transports carry.</summary>
    internal static float TransportAmmoFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.PalletisedMunitions);
    }

    /// <summary>How much more fuel <paramref name="hq"/>'s transports carry.</summary>
    internal static float TransportFuelFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.FuelBladders);
    }

    /// <summary>Bulk Freight Contracts: what <paramref name="hq"/> pays for a transport run, airframe and cargo, against the list price.</summary>
    internal static float TransportCostFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.BulkFreightContracts);
    }

    /// <summary>Insurance Policy: the share of a lost transport's value paid back, 0 without the tech.</summary>
    internal static float InsuranceShare(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.InsurancePolicy) - 1f;
    }

    /// <summary>Lighter Cargo: what a load in a bay or on a hook weighs against its own mass.</summary>
    internal static float CargoMassFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.LighterCargo);
    }

    /// <summary>Lightweight Fuel: what a kilogram of aircraft fuel weighs.</summary>
    internal static float FuelMassFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.LightweightFuel);
    }

    /// <summary>
    /// Grows each transport's ammunition shelf to its own size times the tech. A transport first seen
    /// full is a new one, whose spawn paid for the bigger load, so the host fills the new room too; one
    /// that grows later gets the room empty, to be filled at a bunker.
    /// </summary>
    private void PruneTransportLoads()
    {
        rearmerScratch.Clear();
        rearmerScratch.AddRange(grownRearmers.Keys);
        foreach (Rearmer gone in rearmerScratch)
        {
            if (gone == null)
            {
                grownRearmers.Remove(gone!);
            }
        }
    }

    private void ApplyTransportLoads(Unit owner)
    {
        if (!IsSupplyTransport(owner))
        {
            return;
        }

        owner.GetComponentsInChildren(true, rearmerParts);
        foreach (Rearmer rearmer in rearmerParts)
        {
            Unit unit = rearmer.attachedUnit;
            if (!IsSupplyTransport(unit) || unit.disabled)
            {
                continue;
            }

            float factor = TransportAmmoFactor(unit.NetworkHQ);
            bool seen = grownRearmers.TryGetValue(rearmer, out float own);
            if (!seen)
            {
                if (factor == 1f)
                {
                    continue;
                }

                own = RearmerMaxRef(rearmer);
                grownRearmers[rearmer] = own;
            }

            float max = own * factor;
            if (Mathf.Approximately(max, RearmerMaxRef(rearmer)))
            {
                continue;
            }

            bool full = rearmer.Capacity >= RearmerMaxRef(rearmer) - 0.5f;
            RearmerMaxRef(rearmer) = max;
            if (!seen && full && !CommanderNetwork.IsGuest)
            {
                CommanderSupplyStoreService.SetAmmoKg(unit, rearmer, max);
            }
        }
    }
}
