using System;
using System.Collections.Generic;
using NuclearOption.SavedMission;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The enemy commander's C-75 Mercator: the loadouts its jobs fly with (radar watch, air defence
/// line, convoy drop, Q-4D drop) and the airdrop run that delivers them, the same run the TRANSPORT
/// window sends.
/// </summary>
internal sealed partial class CommanderSupplyHeliService
{
    internal const string MercatorName = "C-75 Mercator";

    /// <summary>The drop bay Q-4D Hammerheads, one mount per weapon fit (asset keys).</summary>
    internal const string HammerheadAirToAir = "A2A";
    internal const string HammerheadAirToGround = "A2G";

    /// <summary>The GX-5 Power Module, the C-75's generator. Asset data: nothing in its
    /// <c>WeaponInfo</c> says "generator".</summary>
    private const string MercatorGeneratorKey = "Capacitor_20MJ_CJ1";

    /// <summary>The support summary an AI commander's drop run carries; the spawn reads it for the fuel cap.</summary>
    private const string AiMercatorSummary = "AI C-75";

    /// <summary>
    /// Cargo runs the spawn path has put in the air. The AI's launch test counted pending spawns,
    /// but a spawn the field allows at once is assigned (and leaves that list) inside the same
    /// call, so every successful drop read as refused: in a Champions match the AA LINE
    /// was bought three reviews running, 500 each, with no cooldown and no drop recorded.
    /// </summary>
    private int cargoRunsSpawned;

    internal static bool IsMercator(UnitDefinition? definition)
    {
        return definition != null && definition.unitName == MercatorName;
    }

    /// <summary>
    /// A C-75 fit for an AI job, built on an empty loadout so nothing rides along by chance: the
    /// bay or the drop bays first (they rule other pylons out), then the generators, the radar, the
    /// nose laser only with a generator aboard (it draws more than the built-in supply gives), and
    /// the takeoff boosters always. A drop bay is forward unless its set is named rear or aft.
    /// <paramref name="loads"/> is how many units it will drop.
    /// </summary>
    internal static Loadout? BuildMercatorLoadout(
        AircraftDefinition definition,
        Airbase airbase,
        FactionHQ hq,
        IReadOnlyList<UnitDefinition>? vehicles,
        string? forwardDrone,
        string? rearDrone,
        int generators,
        bool generatorsFirst,
        out int loads,
        out string summary)
    {
        loads = 0;
        summary = string.Empty;
        HardpointSet[]? sets = definition.unitPrefab != null
            ? definition.unitPrefab.GetComponent<Aircraft>()?.weaponManager?.hardpointSets
            : null;
        if (sets == null)
        {
            return null;
        }

        Loadout loadout = CreateEmptyLoadout(sets.Length);
        List<string> fitted = new();
        if (vehicles != null && vehicles.Count > 0 && CreateAircraftOption(definition) is CargoAircraftOption option)
        {
            foreach (CargoSlotOption slot in option.CargoSlots)
            {
                if (slot.Choices.Count == 0 || SlotBlocked(loadout, sets, slot.HardpointIndex))
                {
                    continue;
                }

                // In the order asked, so the preset's first vehicles are the ones that always fit.
                slot.Clear();
                foreach (UnitDefinition vehicle in vehicles)
                {
                    if (!IsCargoHeld(hq, vehicle, out _, out _))
                    {
                        slot.TryAdd(vehicle);
                    }
                }

                if (slot.SelectedChoice is CargoChoice choice)
                {
                    PlaceCargoAndClearNonCargo(loadout, sets, slot.HardpointIndex, choice);
                    loads += Mathf.Max(sets[slot.HardpointIndex].hardpoints?.Count ?? 0, 1) * choice.Count;
                    fitted.Add(GetCargoLabel(choice));
                    break;
                }
            }
        }

        List<WeaponMount> available = new();

        // The DEEP fit: its generator takes a drop bay's place, so it goes on before the Hammerheads.
        int generatorsFitted = generatorsFirst ? FitGenerators(loadout, sets, airbase, hq, available, generators) : 0;
        bool forwardDone = false;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < sets.Length; i++)
            {
                string name = sets[i].name ?? string.Empty;
                bool rear = name.IndexOf("rear", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("aft", StringComparison.OrdinalIgnoreCase) >= 0;

                // Named bays first, then an unnamed second bay counts as the rear one.
                if (pass == 0 ? rear : !rear || loadout.WeaponAt(i) != null)
                {
                    continue;
                }

                bool forward = !rear && !forwardDone;
                string? wanted = forward ? forwardDrone : rearDrone;
                if (wanted != null
                    && TryFit(loadout, sets, i, airbase, hq, available, mount => IsHammerhead(mount, wanted)))
                {
                    loads += Mathf.Max(sets[i].hardpoints?.Count ?? 0, 1);
                    fitted.Add($"Q-4D {wanted} ({(forward ? "forward" : "rear")})");
                }

                forwardDone |= forward && OffersDrones(sets[i]);
            }
        }

        if (!generatorsFirst)
        {
            generatorsFitted = FitGenerators(loadout, sets, airbase, hq, available, generators);
        }

        bool radar = false;
        bool laser = false;
        int boosters = 0;
        for (int i = 0; i < sets.Length; i++)
        {
            if (!radar && TryFit(loadout, sets, i, airbase, hq, available, static mount => mount.radar))
            {
                radar = true;
            }
            else if (generatorsFitted > 0 && !laser
                && TryFit(loadout, sets, i, airbase, hq, available, static mount => mount.info?.energy == true))
            {
                laser = true;
            }
            else if (TryFit(loadout, sets, i, airbase, hq, available, static mount => mount.info?.jato == true))
            {
                boosters++;
            }
        }

        fitted.Add(radar ? "radar" : "NO RADAR");
        fitted.Add($"{generatorsFitted} generator(s)");
        if (laser)
        {
            fitted.Add("laser");
        }

        fitted.Add($"{boosters} booster pylon(s)");
        summary = string.Join(", ", fitted);
        return loadout;
    }

    /// <summary>The C-75's set names and options, once a mission, so a match log shows its layout.</summary>
    internal static string DescribeMercatorSets(AircraftDefinition definition)
    {
        HardpointSet[]? sets = definition.unitPrefab != null
            ? definition.unitPrefab.GetComponent<Aircraft>()?.weaponManager?.hardpointSets
            : null;
        if (sets == null)
        {
            return "no hardpoints";
        }

        List<string> lines = new();
        for (int i = 0; i < sets.Length; i++)
        {
            List<string> keys = new();
            foreach (WeaponMount mount in sets[i].weaponOptions ?? new List<WeaponMount>())
            {
                if (mount != null)
                {
                    keys.Add(mount.jsonKey);
                }
            }

            lines.Add($"[{i}] {sets[i].name}: {string.Join("/", keys)}");
        }

        return string.Join("; ", lines);
    }

    /// <summary>What <see cref="LaunchAiMercatorDrop"/>'s run will charge: the bay's load, and the
    /// airframe unless one is in stock.</summary>
    internal static float GetAiRunCost(FactionHQ hq, AircraftDefinition definition, Loadout loadout)
    {
        return (GetCargoCost(definition, loadout)
            + (hq.GetUnitSupply(definition) > 0 ? 0f : CommanderEconomyService.PriceOf(definition)))
            * CommanderEconomyService.TransportCostFactor(hq);
    }

    /// <summary>
    /// Flies <paramref name="loadout"/> off <paramref name="airbase"/> as an AI faction's airdrop
    /// onto <paramref name="points"/> (two points and <paramref name="line"/>: spread between them),
    /// then home. Null when the field cannot launch now; a queued run would tell the player.
    /// </summary>
    internal string? LaunchAiMercatorDrop(
        FactionHQ hq,
        AircraftDefinition definition,
        Airbase airbase,
        Loadout loadout,
        string label,
        IReadOnlyList<GlobalPosition> points,
        bool line)
    {
        if (CreateAircraftOption(definition) is not CargoAircraftOption option || !IsFreeAirbase(airbase, hq, definition))
        {
            return null;
        }

        string keptStatus = statusText;
        int spawned = cargoRunsSpawned;
        CommanderNetwork.RunAs(hq, () => SpawnCargoRun(
            option,
            loadout,
            label,
            airbase,
            useHighTerrainClearance: false,
            terrainClearanceMeters: 0f,
            useAirdrop: true,
            supportSummary: AiMercatorSummary,
            useOtherAirfields: false,
            points,
            followRoads: false,
            dropPlan: line ? LinePlanCode : string.Empty));
        string said = statusText;
        statusText = keptStatus;
        return cargoRunsSpawned > spawned ? "launched" : said;
    }

    private static int FitGenerators(Loadout loadout, HardpointSet[] sets, Airbase airbase, FactionHQ hq, List<WeaponMount> available, int wanted)
    {
        int fitted = 0;
        for (int i = 0; i < sets.Length && fitted < wanted; i++)
        {
            if (TryFit(loadout, sets, i, airbase, hq, available, static mount => mount.jsonKey == MercatorGeneratorKey))
            {
                fitted++;
            }
        }

        return fitted;
    }

    private static bool IsHammerhead(WeaponMount mount, string fit)
    {
        return mount.info?.mountedUnit == true
            && (mount.jsonKey ?? string.Empty).IndexOf(fit, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool OffersDrones(HardpointSet set)
    {
        return set.weaponOptions != null && set.weaponOptions.Exists(static mount => mount?.info?.mountedUnit == true);
    }

    /// <summary>Puts the first store on pylon <paramref name="index"/> that matches, if the pylon is free,
    /// not ruled out by a loaded one, and the faction and field offer that store.</summary>
    private static bool TryFit(
        Loadout loadout,
        HardpointSet[] sets,
        int index,
        Airbase airbase,
        FactionHQ hq,
        List<WeaponMount> available,
        Predicate<WeaponMount> match)
    {
        if (loadout.WeaponAt(index) != null || SlotBlocked(loadout, sets, index))
        {
            return false;
        }

        WeaponChecker.GetAvailableWeaponsNonAlloc(null, sets[index], airbase, hq, allowEmpty: false, available);
        WeaponMount? mount = available.Find(candidate => candidate != null && match(candidate));
        if (mount == null)
        {
            return false;
        }

        loadout.SetWeapon(index, mount);
        return true;
    }
}
