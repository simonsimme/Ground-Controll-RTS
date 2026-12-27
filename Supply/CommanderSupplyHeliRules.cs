using System.Collections.Generic;
using NuclearOption.SavedMission;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The depot's rules, asked of a transport run. A cargo bay is a second door onto the field, and only
/// the depot's own door (<see cref="CommanderFactionVehiclePatches"/>) knew about bans, research, depot
/// level, the caps and uranium.
/// </summary>
internal sealed partial class CommanderSupplyHeliService
{
    /// <summary>
    /// True when <paramref name="hq"/> may not put <paramref name="unit"/> in a bay at all: banned, not
    /// researched, or above the side's best depot. <paramref name="label"/> is the short form for a button.
    /// </summary>
    internal static bool IsCargoHeld(FactionHQ? hq, UnitDefinition unit, out string label, out string reason)
    {
        label = string.Empty;
        reason = string.Empty;
        if (CommanderUnitBanService.IsBanned(unit))
        {
            label = "BANNED";
            reason = $"The {GetUnitName(unit)} is banned in this match.";
        }
        else if (CommanderEconomyService.IsResearchLocked(hq, unit)
            && CommanderEconomyService.GetRequiredTech(unit) is CommanderTech tech)
        {
            label = "RESEARCH";
            reason = $"Research {CommanderEconomyService.GetTechName(tech)} to transport the {GetUnitName(unit)}.";
        }
        else if (unit is VehicleDefinition vehicle
            && CommanderEconomyService.Instance != null
            && !CommanderDraftService.IsDraftMission
            && CommanderEconomyService.GetRequiredDepotLevel(vehicle) is int level
            && level > CommanderEconomyService.GetBestDepotLevel(hq))
        {
            label = $"DEPOT {level}";
            reason = $"A level {level} vehicle depot is needed to transport the {GetUnitName(unit)}.";
        }

        return reason.Length > 0;
    }

    /// <summary>
    /// The vehicles in an aircraft's bays, which are no units of their own until they roll out, so the
    /// unit cap would miss them. The stores of a new airframe spawn a moment after it does; until then
    /// the load is read from its loadout.
    /// </summary>
    internal static void CountVehiclesAboard(Aircraft aircraft, ref int vehicles, ref int artillery)
    {
        bool bayFound = false;
        for (int i = 0; i < aircraft.weaponStations.Count; i++)
        {
            List<Weapon>? weapons = aircraft.weaponStations[i]?.Weapons;
            for (int w = 0; weapons != null && w < weapons.Count; w++)
            {
                if (weapons[w] is not UnitCargo bay || CarriedUnitsRef(bay) is not List<CarriedUnit> carried)
                {
                    continue;
                }

                bayFound = true;
                for (int c = 0; c < carried.Count; c++)
                {
                    CountVehicle(carried[c] == null ? null : carried[c].GetDefinition(), 1, ref vehicles, ref artillery);
                }
            }
        }

        if (!bayFound && aircraft.weaponManager != null)
        {
            CountVehiclesIn(aircraft.weaponManager.hardpointSets, aircraft.loadout, ref vehicles, ref artillery, out _);
        }
    }

    /// <summary>Counts a load's vehicles and the enriched warheads a depot would charge for them. Every
    /// hardpoint of a cargo set spawns its own bay holding the set's whole load.</summary>
    private static void CountVehiclesIn(HardpointSet[]? sets, Loadout? loadout, ref int vehicles, ref int artillery, out int warheads)
    {
        warheads = 0;
        for (int i = 0; loadout != null && sets != null && i < loadout.mounts.Count && i < sets.Length; i++)
        {
            if (loadout.mounts[i].CargoLoad?.CarriedUnits is not List<string> keys)
            {
                continue;
            }

            int bays = Mathf.Max(sets[i].hardpoints.Count, 1);
            foreach (string key in keys)
            {
                if (key != null && Encyclopedia.Lookup.TryGetValue(key, out UnitDefinition? unit) && unit != null)
                {
                    CountVehicle(unit, bays, ref vehicles, ref artillery);
                    warheads += bays * CommanderFactionVehicleService.GetWarheadCost(unit);
                }
            }
        }
    }

    private static void CountVehicle(UnitDefinition? unit, int count, ref int vehicles, ref int artillery)
    {
        if (unit is VehicleDefinition vehicle)
        {
            vehicles += count;
            artillery += vehicle.vehicleType == VehicleType.ART ? count : 0;
        }
    }

    /// <summary>
    /// Host: why a depot or hangar would refuse this run, or null. Asked when the run is ordered and
    /// again when a queued one launches. A SAM site's own runs are exempt from the caps, the depot level
    /// and uranium: the player never picked that load, and a site's emplacements are not capped either.
    /// </summary>
    private string? GetRunRefusal(FactionHQ hq, QueuedCargoSpawn request, out int vehicles, out int artillery, out int warheads)
    {
        vehicles = 0;
        artillery = 0;
        AircraftDefinition airframe = request.Aircraft.Definition;
        CountVehiclesIn(request.Aircraft.HardpointSets, request.Loadout, ref vehicles, ref artillery, out warheads);
        bool siteRun = IsSamSiteRun(request.SupportSummary);
        foreach (Loadout.Mount mount in request.Loadout.mounts)
        {
            if (mount.CargoLoad?.CarriedUnits is not List<string> keys)
            {
                continue;
            }

            foreach (string key in keys)
            {
                if (key != null
                    && Encyclopedia.Lookup.TryGetValue(key, out UnitDefinition? unit)
                    && unit != null
                    && (!siteRun || CommanderEconomyService.IsCargoLocked(hq, key))
                    && IsCargoHeld(hq, unit, out _, out string held))
                {
                    return held;
                }
            }
        }

        if (siteRun || CommanderEnemyCommanderService.IsNuclearArmed(hq))
        {
            warheads = 0;
        }

        if (siteRun)
        {
            return null;
        }

        // Runs still in the hangar are no units yet: the rest of a flight launches in the same frame.
        int launching = 0;
        int launchingVehicles = 0;
        int launchingArtillery = 0;
        for (int i = 0; i < pendingAircraftSpawns.Count; i++)
        {
            if (ReferenceEquals(pendingAircraftSpawns[i].Hq, hq))
            {
                launching++;
                launchingVehicles += pendingAircraftSpawns[i].Vehicles;
                launchingArtillery += pendingAircraftSpawns[i].Artillery;
            }
        }

        if (CommanderUnitCap.GetRefusal(hq, airframe, launching + launchingVehicles + vehicles, launching, launchingArtillery, artillery) is string full)
        {
            return full;
        }

        int stock = warheads > 0 ? hq.GetWarheadStockpile() : 0;
        return stock >= warheads
            ? null
            : $"This load needs {warheads} enriched warhead{(warheads == 1 ? string.Empty : "s")} and the bunkers hold {stock}.";
    }
}
