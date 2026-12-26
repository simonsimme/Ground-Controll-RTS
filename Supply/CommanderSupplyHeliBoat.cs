using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// A boat carried in a cargo bay (the infantry mod's SF-08 RHIB, Tarantula only). The boat launches
/// itself from an open ramp near water at least 1.5 m deep, slow and level for a few seconds; this finds
/// that water, flies the hover and leaves when the boat is out.
/// </summary>
internal sealed partial class CommanderSupplyHeliService
{
    /// <summary>Double the depth the boat asks for, because the probes are metres apart.</summary>
    private const float BoatWaterDepthMeters = 3f;

    /// <summary>The boat slides out behind the tail, whichever way the nose points: all of this must be water.</summary>
    private const float BoatClearRadiusMeters = 28f;
    private const float BoatSearchSpacingMeters = 25f;

    /// <summary>A spiral of 400 spots 25 m apart reaches 500 m out.</summary>
    private const int BoatSearchSpots = 400;
    private const float BoatApproachMeters = 15f;
    private const float BoatRampOpeningMeters = 5f;

    /// <summary>
    /// The aircraft itself never goes below this, whatever the ramp reads. Under 1 m the game switches the
    /// auto hover and its stabilising off, and a Tarantula sank there with its boat.
    /// </summary>
    private const float BoatFloorMeters = 2f;

    /// <summary>It waits at this height until it has stopped: braking tilts it, and the tail swings down.</summary>
    private const float BoatBrakingMeters = 8f;
    private const float BoatStoppedSpeed = 3f;
    private const float BoatLeaveMeters = 20f;

    /// <summary>The ramp starts down this far out, so it is open by the time the tip reaches the water.</summary>
    private const float BoatRampOutMeters = 200f;

    /// <summary>Close enough to go down: every spot this near has deep water under it.</summary>
    private const float BoatArriveMeters = 25f;

    /// <summary>The height error asked of the hover on the way down, which is about 2 m/s.</summary>
    private const float BoatDescentError = 3f;

    /// <summary>Of the infantry mod's 2.5 s slide from the bay to the water: 7 s, so it is seen to slide.</summary>
    private const float BoatSlideRate = 2.5f / 7f;

    /// <summary>Height of the ramp's tip over the sea to hold, and the most the boat may slide off from.
    /// The infantry mod's own 0.5 m is for a player's hands: it needs the hull at the surface.</summary>
    private const float BoatRampTipMeters = 1.5f;
    private const float BoatMaxRampGapMeters = 3.5f;

    /// <summary>Longest wait near the spot. The boat's own 20 s limit is held off, see <see cref="KeepBoatWaiting"/>.</summary>
    private const float BoatSettleSeconds = 90f;

    private const string NoBoatWaterStatus = "No water deep enough for a boat within 500 m of that point. Click the sea.";

    private static readonly FieldInfo? RampStateField = AccessTools.Field(typeof(CargoRamp), "rampState");
    private static readonly FieldInfo? RampLatchField = AccessTools.Field(typeof(CargoRamp), "rampLatch");

    /// <summary>The boat whose <c>Update</c> is running belongs to a run of ours.</summary>
    private static bool updatingOwnBoat;

    /// <summary>The window's cargo is a boat: it can only be launched onto water.</summary>
    internal bool SelectedCarriesBoat => SelectedAircraft is CargoAircraftOption aircraft
        && CommanderGameAccess.GetLocalHq() is FactionHQ hq
        && aircraft.GetEquipment(hq).Exists(group => IsBoatMount(group.SelectedMount));

    /// <summary>The bay's boat option, null for a bay that takes none.</summary>
    internal static CommanderAirCommandService.AirHardpointGroup? FindBoatOption(CargoAircraftOption aircraft, CargoSlotOption slot)
    {
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        return hq == null
            ? null
            : aircraft.GetEquipment(hq).Find(group => IsBoatOption(group) && group.HardpointIndices.Contains(slot.HardpointIndex));
    }

    /// <summary>True for the row that is drawn inside its cargo bay's own list.</summary>
    internal static bool IsBoatOption(CommanderAirCommandService.AirHardpointGroup group)
    {
        return group.Mounts.Exists(IsBoatMount);
    }

    /// <summary>
    /// The boat gives up 20 s after it is armed and starts all over, which is what a helicopter still on its
    /// way down ran into. On a run of ours <see cref="BoatSettleSeconds"/> is the limit instead.
    /// </summary>
    internal static void KeepBoatWaiting(MountedUnit boat, ref float deadline)
    {
        updatingOwnBoat = IsLaunchingBoat(boat);
        if (updatingOwnBoat)
        {
            deadline = Time.time + 20f;
        }
    }

    /// <summary>Lets a boat on a run of ours go from the height this hover can hold safely.</summary>
    internal static void AllowBoatRampGap(ref float rampGap)
    {
        if (updatingOwnBoat && rampGap <= BoatMaxRampGapMeters)
        {
            rampGap = 0f;
        }
    }

    /// <summary>Slows the slide down the ramp: at the mod's own pace the boat seemed to jump into the water.</summary>
    internal static void SlowBoatSlide(MountedUnit boat, float before, ref float travel)
    {
        updatingOwnBoat = false;
        if (travel > before && IsLaunchingBoat(boat))
        {
            travel = before + ((travel - before) * BoatSlideRate);
        }
    }

    internal static bool CarriesBoat(Unit? unit)
    {
        return unit is Aircraft aircraft && FindBoat(aircraft, out _) != null;
    }

    private static bool IsLaunchingBoat(MountedUnit boat)
    {
        return Instance != null
            && boat.GetUnit() is Aircraft aircraft
            && Instance.assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            && mission.Boat
            && !mission.Cancelled;
    }

    private static bool IsBoatMount(WeaponMount? mount)
    {
        return mount?.prefab != null && mount.prefab.GetComponentInChildren<MountedUnit>(true)?.definition is ShipDefinition;
    }

    private static MountedUnit? FindBoat(Aircraft aircraft, out WeaponStation? station)
    {
        for (int i = 0; i < aircraft.weaponStations.Count; i++)
        {
            station = aircraft.weaponStations[i];
            for (int w = 0; station != null && w < station.Weapons.Count; w++)
            {
                if (station.Weapons[w] is MountedUnit mounted && mounted.definition is ShipDefinition && mounted.GetAmmoLoaded() > 0)
                {
                    return mounted;
                }
            }
        }

        station = null;
        return null;
    }

    /// <summary>The spot nearest the point with deep water all round it, on the surface.</summary>
    private static bool TryFindBoatWater(GlobalPosition near, FactionHQ? hq, out GlobalPosition spot)
    {
        for (int i = 0; i < BoatSearchSpots; i++)
        {
            Vector3 offset = Quaternion.Euler(0f, i * 137.5f, 0f) * (Vector3.forward * (BoatSearchSpacingMeters * Mathf.Sqrt(i)));
            spot = new GlobalPosition(near.x + offset.x, 0f, near.z + offset.z);
            if (IsDeepWater(spot) && (hq == null || hq.IsDropZoneClear(spot)))
            {
                return true;
            }
        }

        spot = near;
        return false;
    }

    private static bool IsDeepWater(GlobalPosition center)
    {
        Vector3 local = center.ToLocalPosition();
        for (int i = 0; i <= 8; i++)
        {
            Vector3 sample = local + (i == 0 ? Vector3.zero : Quaternion.Euler(0f, i * 45f, 0f) * (Vector3.forward * BoatClearRadiusMeters));
            sample.y = Datum.LocalSeaY + 5000f;
            if (Physics.Raycast(sample, Vector3.down, 5000f + BoatWaterDepthMeters, PhysicsLayers.StaticsMask | PhysicsLayers.ShipsMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The water nearest the click, found once per LZ and booked so a flight's boats do not share it.</summary>
    private static GlobalPosition PlanBoatLaunch(Aircraft aircraft, CargoMission mission)
    {
        if (!mission.Initialized
            || !CommanderGameAccess.ApproximatelyEqual(mission.TouchdownCenter, mission.Target, 1f))
        {
            ResetTouchdown(aircraft, mission, mission.Target);
            mission.Initialized = true;
            FactionHQ? hq = aircraft.NetworkHQ;
            if (hq != null && TryFindBoatWater(mission.Target, hq, out GlobalPosition spot))
            {
                mission.Touchdown = spot;
                hq.RegisterDropZone(spot);
                mission.TouchdownBooked = true;
            }
        }

        return mission.Touchdown ?? mission.Target;
    }

    /// <summary>
    /// The tip of the fully open ramp over the sea with the aircraft level; false while it is shut or still
    /// swinging down. Level, because a dipped nose lifts the tail: read as it is, that asks for a descent.
    /// </summary>
    private static bool TryGetRampTip(Aircraft aircraft, MountedUnit boat, out float height)
    {
        height = 0f;
        if (WeaponHardpointField?.GetValue(boat) is not Hardpoint hardpoint
            || hardpoint.GetCargoDoor() is not CargoRamp ramp
            || ramp == null
            || !ramp.IsOpen()
            || RampLatchField?.GetValue(ramp) is not Transform latch
            || !string.Equals(RampStateField?.GetValue(ramp)?.ToString(), "open", StringComparison.Ordinal))
        {
            return false;
        }

        // It would shut again on its own timer, which only the arming sets.
        BayDoorOpenTimerField?.SetValue(ramp, 20f);
        Transform airframe = aircraft.transform;
        height = airframe.position.y + airframe.InverseTransformPoint(latch.position).y - Datum.LocalSeaY;
        return true;
    }

    /// <summary>Straight up off the boat, then the game's own takeoff home. Nothing reports the launch but the empty bay.</summary>
    private static void LeaveBoat(AIHeloTransportState state, Aircraft aircraft, CargoMission mission, float now)
    {
        Pilot? pilot = PilotField?.GetValue(state) as Pilot;
        if (mission.ReleasedCargoCount == 0)
        {
            mission.ReleasedCargoCount = 1;
            mission.ActivatedCargoCount = 1;
            mission.LastCargoReleasedAt = now;
            if (pilot != null)
            {
                pilot.flightInfo.LastCargoDelivery = now;
            }

            UpdateDeliveryCompleted(aircraft, mission);
            CommanderPlugin.Log.LogInfo($"{CommanderGameAccess.GetUnitLabel(aircraft)} has its boat in the water; leaving.");
        }

        HoverOver(state, aircraft, mission.SetDown, Vector3.zero, BoatLeaveMeters);

        // The takeoff guard refuses to leave the state for 8 s after a release.
        if (now - mission.LastCargoReleasedAt > 9f && pilot != null && pilot.AIHeloTakeoffState != null)
        {
            mission.Boat = false;
            ReleaseTouchdown(aircraft, mission);
            if (HasDeployableCargo(aircraft))
            {
                // Squads the player added in the game's own loadout screen: this run's LZ is water.
                mission.TargetOverrideActive = false;
            }

            pilot.SwitchState(pilot.AIHeloTakeoffState);
        }
    }

    /// <summary>In over the spot, ramp down, tip to the water, wait for the boat to go, then up and away.</summary>
    private void FlyBoatLaunch(AIHeloTransportState state, Aircraft aircraft, CargoMission mission, float distance)
    {
        float now = Time.timeSinceLevelLoad;
        MountedUnit? boat = FindBoat(aircraft, out WeaponStation? station);
        if (boat == null)
        {
            LeaveBoat(state, aircraft, mission, now);
            return;
        }

        if (aircraft.gearDeployed)
        {
            aircraft.SetGear(false);
        }

        // The boat opens the ramp itself and ignores this while it is already waiting to go.
        if (distance < BoatRampOutMeters && now >= mission.NextCargoReleaseAt)
        {
            mission.NextCargoReleaseAt = now + 1f;
            aircraft.weaponManager.currentWeaponStation = station;
            boat.Fire(aircraft, null!, aircraft.rb.linearVelocity, station!, default);
        }

        bool rampOpen = TryGetRampTip(aircraft, boat, out float tip);
        if (distance > RopeSettleMeters)
        {
            mission.RopeSettlingSince = -1f;
            mission.BoatDescending = false;
            HoverOver(state, aircraft, mission.SetDown, Vector3.zero, BoatApproachMeters);
            return;
        }

        if (mission.RopeSettlingSince < 0f)
        {
            mission.RopeSettlingSince = now;
            CommanderPlugin.Log.LogInfo(
                $"{CommanderGameAccess.GetUnitLabel(aircraft)} is {distance:0} m from its boat launch at {aircraft.speed:0} m/s, {aircraft.radarAlt:0} m up, ramp {(rampOpen ? "open" : "not open yet")}.");
        }
        else if (now - mission.RopeSettlingSince > BoatSettleSeconds)
        {
            string label = CommanderGameAccess.GetUnitLabel(aircraft);
            CommanderPlugin.Log.LogWarning($"{label} could not launch its boat, {distance:0} m from its spot and {aircraft.radarAlt:0.0} m up; going home.");
            SetStatus($"{label} could not launch its boat there and is going home.");
            CancelMission(aircraft, mission);
            IssueSupplyReturnToBase(aircraft, mission);
            return;
        }

        // Not down until it is over the spot: the shore can be close.
        if (!mission.BoatDescending)
        {
            if (distance > BoatArriveMeters)
            {
                HoverOver(state, aircraft, mission.SetDown, Vector3.zero, BoatApproachMeters);
                return;
            }

            mission.BoatDescending = true;
            mission.BoatHoverTrim = 0f;
            CommanderPlugin.Log.LogInfo(
                $"{CommanderGameAccess.GetUnitLabel(aircraft)} is going down to the water after {now - mission.RopeSettlingSince:0} s, {distance:0} m from its spot, {aircraft.radarAlt:0} m up.");
        }

        Vector3 drift = aircraft.rb.linearVelocity;
        drift.y = 0f;
        float height = aircraft.radarAlt;
        float error = drift.magnitude > BoatStoppedSpeed ? BoatBrakingMeters - height
            : rampOpen ? Mathf.Max(BoatRampTipMeters - tip, BoatFloorMeters - height)
            : BoatRampOpeningMeters - height;
        if (now >= mission.NextBoatLogAt)
        {
            mission.NextBoatLogAt = now + 2f;
            CommanderPlugin.Log.LogInfo(
                $"{CommanderGameAccess.GetUnitLabel(aircraft)} boat hover: {height:0.0} m up, ramp tip {(rampOpen ? $"{tip:0.0} m" : "not open")}, climb {aircraft.rb.linearVelocity.y:0.0} m/s, drift {drift.magnitude:0.0} m/s, {distance:0} m from its spot.");
        }

        // The hover treats a height error as a climb rate and has a dead band of about 0.4 m, so the
        // descent slows by itself, and the trim works off what the dead band leaves standing.
        if (Mathf.Abs(error) < 1f)
        {
            mission.BoatHoverTrim = Mathf.Clamp(mission.BoatHoverTrim + (error * 0.5f * Time.fixedDeltaTime), -1f, 1f);
        }

        HoverOver(
            state, aircraft, mission.SetDown, Vector3.zero, height + Mathf.Clamp(error < 0f ? error * 0.6f : error * 2f, -BoatDescentError, 4f) + mission.BoatHoverTrim);
    }
}
