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

    /// <summary>
    /// Grows each transport's ammunition shelf to its own size times the tech. A transport first seen
    /// full is a new one, whose spawn paid for the bigger load, so the host fills the new room too; one
    /// that grows later gets the room empty, to be filled at a bunker.
    /// </summary>
    private void RefreshTransportLoads()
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

        foreach (Rearmer rearmer in Object.FindObjectsOfType<Rearmer>())
        {
            Unit unit = rearmer.Unit;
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
