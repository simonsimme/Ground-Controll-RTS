using System;
using System.Collections.Generic;
using NuclearOption.SavedMission;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The third delivery of a helicopter carrying soldiers: it stops in a low hover over the LZ and they
/// go down ropes. The infantry mod owns the ropes and picks them itself for a squad released in a
/// steady hover; this flies that hover and holds it until the last soldier is down.
/// </summary>
internal sealed partial class CommanderSupplyHeliService
{
    /// <summary>The plan code of a helicopter that ropes its soldiers down, sent like the others.</summary>
    private const string RopePlanCode = "rope";

    /// <summary>The mod takes 4 to 30 m from the door to the ground, and the door is not the aircraft's origin.</summary>
    private const float RopeHoverMeters = 18f;
    private const float RopeMinMeters = 9f;
    private const float RopeMaxMeters = 26f;

    /// <summary>Half the drift and tilt the mod allows (3 m/s, 6 deg), because it stops the ropes at those.</summary>
    private const float RopeMaxDrift = 1.5f;
    private const float RopeMaxTiltDegrees = 4f;
    private const float RopeArriveMeters = 8f;

    /// <summary>Within this of the point it is meant to be settling, and the clock below runs.</summary>
    private const float RopeSettleMeters = 60f;
    private const float RopeSettleSeconds = 60f;

    /// <summary>Longest wait for soldiers still on the ropes after the last squad was sent out.</summary>
    private const float RopeDescentSeconds = 120f;

    /// <summary>The tiltwing is hovered from here in; its transport state would land it.</summary>
    private const float RopeTiltwingHoverMeters = 500f;

    private bool ropeDelivery;

    /// <summary>Soldiers slide down ropes from a hover. Only with nothing but squads aboard.</summary>
    internal bool RopeDelivery
    {
        get => ropeDelivery && SelectedCargoCanRope;
        set => ropeDelivery = value;
    }

    internal bool SelectedCargoCanRope => SelectedAircraft is CargoAircraftOption aircraft
        && aircraft.Rotary
        && CommanderInfantryService.CanRopeFrom(aircraft.Definition)
        && !aircraft.CargoSlots.Exists(slot => slot.SelectedChoice != null)
        && !SelectedCarriesDrones
        && CountSelectedDrones(aircraft) > 0;

    /// <summary>How a store's soldiers can leave this airframe, for its label; empty for any other store.</summary>
    internal static string DescribeSquadExit(CargoAircraftOption aircraft, WeaponMount mount)
    {
        if (SquadOf(mount) == null)
        {
            return string.Empty;
        }

        bool canRope = aircraft.Rotary && CommanderInfantryService.CanRopeFrom(aircraft.Definition);
        return CanParachute(aircraft, mount) ? canRope ? "  [ALL]" : "  [Airdrop]"
            : canRope ? "  [ROPE]"
            : "  [LAND]";
    }

    /// <summary>Seats the picked squads take and seats there are beside the rest of the picked load.</summary>
    internal static bool TryGetSelectedSeats(CargoAircraftOption aircraft, out int taken, out int seats)
    {
        taken = 0;
        seats = 0;
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        if (hq == null)
        {
            return false;
        }

        Loadout loadout = CreateEmptyLoadout(aircraft.HardpointSets.Length);
        foreach (CargoSlotOption slot in aircraft.CargoSlots)
        {
            if (slot.SelectedChoice is CargoChoice choice)
            {
                loadout.SetCargo(slot.HardpointIndex, choice.Mount, choice.Load());
            }
        }

        foreach (CommanderAirCommandService.AirHardpointGroup group in aircraft.GetEquipment(hq))
        {
            if (group.SelectedMount != null)
            {
                foreach (int index in group.HardpointIndices)
                {
                    loadout.SetWeapon(index, group.SelectedMount);
                }
            }
        }

        return CommanderInfantryService.TryGetSeats(aircraft.Definition.unitPrefab.GetComponent<Aircraft>(), loadout, out taken, out seats);
    }

    internal bool CargoRunRopes(Unit? unit)
    {
        return unit is Aircraft aircraft
            && assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            && mission.Rope;
    }

    private static MountedUnit? SquadOf(WeaponMount? mount)
    {
        MountedUnit? cargo = mount?.prefab != null ? mount.prefab.GetComponentInChildren<MountedUnit>(true) : null;
        return cargo != null && cargo.definition is VehicleDefinition ? cargo : null;
    }

    /// <summary>
    /// The infantry mod sells most squads twice, plain and with parachutes at half the ammunition. Only
    /// the plain one stays in <paramref name="mounts"/>; the delivery picks between them at launch.
    /// </summary>
    private static void MergeParachuteVersions(List<WeaponMount> mounts, Dictionary<WeaponMount, WeaponMount> versions)
    {
        Dictionary<UnitDefinition, WeaponMount> plain = new();
        foreach (WeaponMount mount in mounts)
        {
            if (SquadOf(mount) is MountedUnit squad && !CommanderInfantryService.HasParachutes(squad))
            {
                plain[squad.definition] = mount;
            }
        }

        for (int i = mounts.Count - 1; i >= 0 && plain.Count > 0; i--)
        {
            if (SquadOf(mounts[i]) is MountedUnit squad
                && CommanderInfantryService.HasParachutes(squad)
                && plain.TryGetValue(squad.definition, out WeaponMount without))
            {
                versions[without] = mounts[i];
                mounts.RemoveAt(i);
            }
        }
    }

    /// <summary>True for a squad store that has parachutes, or gets them when the run is an airdrop.</summary>
    private static bool CanParachute(CargoAircraftOption aircraft, WeaponMount? mount)
    {
        return SquadOf(mount) is MountedUnit squad
            && (CommanderInfantryService.HasParachutes(squad) || aircraft.ParachuteVersions.ContainsKey(mount!));
    }

    /// <summary>A selected squad without parachutes cannot be dropped, whatever else is aboard.</summary>
    private static bool SelectedSquadsHaveParachutes(CargoAircraftOption aircraft)
    {
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        return hq == null || !aircraft.GetEquipment(hq).Exists(group =>
            SquadOf(group.SelectedMount) != null && !CanParachute(aircraft, group.SelectedMount));
    }

    /// <summary>True when every load still aboard passes: a squad by the test, anything else as given.</summary>
    private static bool AllAboard(Aircraft aircraft, Predicate<MountedUnit> squadTest, bool otherCargo)
    {
        foreach (WeaponStation station in aircraft.weaponStations)
        {
            if (station == null || !IsDeployStation(station))
            {
                continue;
            }

            foreach (Weapon weapon in station.Weapons)
            {
                if (weapon != null
                    && weapon.GetAmmoLoaded() > 0
                    && !(weapon is MountedUnit squad && squad.definition is VehicleDefinition ? squadTest(squad) : otherCargo))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>The next way to deliver what this helicopter has aboard: land, airdrop, rope, land.</summary>
    private static void StepRotaryDelivery(Aircraft aircraft, CargoMission mission)
    {
        bool canDrop = AllAboard(aircraft, CommanderInfantryService.HasParachutes, otherCargo: true);
        bool canRope = CommanderInfantryService.CanRopeFrom(aircraft.definition)
            && AllAboard(aircraft, static _ => true, otherCargo: false);
        bool wasLanding = !mission.Airdrop && !mission.Rope;
        bool wasDropping = mission.Airdrop;
        mission.Airdrop = wasLanding && canDrop;
        mission.Rope = !mission.Airdrop && canRope && (wasLanding || wasDropping);
    }

    /// <summary>The click, on whatever stands there: a flight's lanes carry the click's height over a slope.</summary>
    private static GlobalPosition GetRopePoint(GlobalPosition target)
    {
        Vector3 from = target.ToLocalPosition();
        from.y = Datum.LocalSeaY + 5000f;
        return Physics.Raycast(from, Vector3.down, out RaycastHit hit, 10000f, PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore)
            ? hit.point.ToGlobalPosition()
            : target;
    }

    /// <summary>
    /// One squad at a time once the hover is steady, then away when the ropes are empty. A hover that
    /// never settles, or ropes the mod keeps refusing (trees, water, a steep slope), becomes a landing.
    /// </summary>
    private void TickRope(AIHeloTransportState state, Aircraft aircraft, CargoMission mission)
    {
        float now = Time.timeSinceLevelLoad;
        if (mission.RouteTransitActive
            || IsHoldingForFlight(mission)
            || (now - mission.LastCargoReleasedAt < RopeDescentSeconds && CommanderInfantryService.IsRoping(aircraft)))
        {
            return;
        }

        if (!HasDeployableCargo(aircraft))
        {
            // The takeoff guard refuses to leave the state for 8 s after a release.
            if (now - mission.LastCargoReleasedAt > 9f
                && PilotField?.GetValue(state) is Pilot pilot
                && pilot.AIHeloTakeoffState != null)
            {
                CommanderPlugin.Log.LogInfo($"{CommanderGameAccess.GetUnitLabel(aircraft)} has its soldiers down the ropes; leaving.");
                mission.Rope = false;
                pilot.SwitchState(pilot.AIHeloTakeoffState);
            }

            return;
        }

        float distance = CommanderGameAccess.HorizontalDistance(aircraft.transform.position, mission.SetDown.ToLocalPosition());
        if (distance > RopeSettleMeters)
        {
            mission.RopeSettlingSince = -1f;
            return;
        }

        if (mission.RopeSettlingSince < 0f)
        {
            mission.RopeSettlingSince = now;
        }

        Vector3 drift = aircraft.rb.linearVelocity;
        if (distance < RopeArriveMeters
            && drift.magnitude < RopeMaxDrift
            && aircraft.radarAlt is > RopeMinMeters and < RopeMaxMeters
            && Vector3.Angle(aircraft.transform.up, Vector3.up) < RopeMaxTiltDegrees)
        {
            int released = mission.ReleasedCargoCount;
            DeployNextAssignedCargo(state);
            if (mission.ReleasedCargoCount > released)
            {
                mission.RopeSettlingSince = -1f;
                CommanderPlugin.Log.LogInfo(
                    $"{CommanderGameAccess.GetUnitLabel(aircraft)} is roping squad {mission.ReleasedCargoCount} down {distance:0} m from its LZ, from {aircraft.radarAlt:0} m.");
            }
        }
        else if (now - mission.RopeSettlingSince > RopeSettleSeconds)
        {
            GiveUpRefusedRelease(aircraft, mission);
        }
    }
}
