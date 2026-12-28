using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Everything about a cargo run that happens <em>after</em> it has launched: moving the landing
/// zone, switching between a touchdown and a fly-by drop, routing the aircraft via a travel point,
/// and flying the fixed-wing half of the feature, which has no <c>AIHeloTransportState</c> to hook.
/// </summary>
internal sealed partial class CommanderSupplyHeliService
{
    /// <summary>
    /// How close a fixed-wing transport has to be to the LZ before the bays open. Scaled up with
    /// airspeed, because the check runs four times a second and a fast transport crosses a fixed
    /// ring between two of them — a run that overflew its zone and did not drop is the failure this
    /// margin exists to stop.
    /// </summary>
    private const float FixedWingDropRadiusMeters = 500f;

    /// <summary>Inside this the aeroplane is over the zone and drops without waiting for the
    /// distance to start growing — a run that is already on top of the point.</summary>
    private const float FixedWingDropOverheadMeters = 120f;

    /// <summary>Opening from the zone inside this, with nothing dropped yet, is a missed pass.</summary>
    private const float FixedWingMissedPassMeters = 3000f;

    /// <summary>
    /// How far ahead of the zone, in seconds of flight, a helicopter releases its first load. The
    /// base game used four seconds (about 240 m), which let go well before the aircraft reached
    /// the click. A parachuted load still carries some way forward, so this is a lead, not zero;
    /// tune it from the "came to rest ... from its LZ" log lines.
    /// </summary>
    private const float RotaryAirdropLeadSeconds = 1.5f;

    /// <summary>Spacing between loads, so a stack does not leave the aircraft as one lump.</summary>
    private const float FixedWingDropIntervalSeconds = 1.5f;

    /// <summary>How long a freshly launched run may show empty pylons before it counts as finished.</summary>
    private const float CargoLoadGraceSeconds = 20f;

    /// <summary>The units still in a cargo bay; the public <c>GetCargoDefinitions</c> is the load as launched.</summary>
    private static readonly HarmonyLib.AccessTools.FieldRef<UnitCargo, List<CarriedUnit>?> CarriedUnitsRef =
        HarmonyLib.AccessTools.FieldRefAccess<UnitCargo, List<CarriedUnit>?>("carriedUnits");

    /// <summary>
    /// The fixed-wing delivery. There is no engine behaviour to borrow here — <c>AIHeloTransportState</c>
    /// is rotary only — so the whole run is "fly the route, and when the LZ is under you, fire the
    /// cargo stations". <c>Weapon.Fire</c> on a cargo pylon is exactly what the rotary path already
    /// uses to release a load, so the cargo, its parachute and its arrival on the ground are all the
    /// base game's.
    /// </summary>
    private readonly List<Aircraft> completedFixedWingRuns = new();

    private readonly List<Aircraft> runsGoingToReserve = new();

    private readonly Dictionary<string, int> aboardCounts = new();
    private readonly List<string> aboardOrder = new();
    private Aircraft? aboardLabelFor;
    private float nextAboardLabelAt;
    private string aboardLabel = string.Empty;

    private Aircraft? pendingLzAircraft;
    private float nextFixedWingTickAt;
    private float nextLaunchLogAt;

    /// <summary>True while the player has SET LZ armed and is about to click a new drop point.</summary>
    internal bool AwaitingLzSelection => pendingLzAircraft != null && !pendingLzAircraft.disabled;

    /// <summary>Loads aboard, for the selection bar's drop plan.</summary>
    internal static int CountCargoAboard(Unit? unit)
    {
        return unit is Aircraft aircraft ? CountDeployableCargo(aircraft) : 0;
    }

    /// <summary>
    /// True for any AI aircraft of ours with cargo aboard, on a run or not: SET LZ starts a run for
    /// one that has none, such as a transport a capture order took off its run. Not during a sling
    /// lift, which flies the helicopter itself and has its own SET LZ.
    /// </summary>
    internal static bool CanSetLz(Unit? unit)
    {
        return unit is Aircraft aircraft
            && CommanderAirCommandService.IsTaskableAircraft(aircraft)
            && HasDeployableCargo(aircraft)
            && CommanderSlingLiftService.Instance?.IsLifting(aircraft) != true;
    }

    /// <summary>False for an airframe that has no way to land at an LZ, i.e. anything not rotary.</summary>
    internal static bool CargoRunCanLand(Unit? unit)
    {
        return unit is Aircraft aircraft && CommanderAirCommandService.IsRotaryAirframe(aircraft.definition);
    }

    /// <summary>
    /// True when this unit is an aircraft on a commander cargo run that still has something to
    /// deliver. A transport that has emptied its bays is deliberately no longer one: its mission
    /// record outlives the delivery, and while it counted the aircraft could never be given an
    /// ordinary order again.
    /// </summary>
    internal bool IsCargoRunAircraft(Unit? unit)
    {
        return unit is Aircraft aircraft
            && assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            && !mission.Cancelled
            && HasDeployableCargo(aircraft);
    }

    /// <summary>An aeroplane on (or about to start) an airdrop takes the multi-point drop plan.</summary>
    internal bool UsesDropPlan(Unit? unit)
    {
        return unit is Aircraft aircraft
            && !CargoRunCanLand(aircraft)
            && (!assignedMissions.TryGetValue(aircraft, out CargoMission mission) || mission.Airdrop);
    }

    internal bool CargoRunIsAirdrop(Unit? unit)
    {
        return unit is Aircraft aircraft
            && assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            && mission.Airdrop;
    }

    /// <summary>An airdrop's drop height in flight, 0 for its cruise height; negative when it is not an airdrop.</summary>
    internal float GetCargoRunDropAltitude(Unit? unit)
    {
        return unit is Aircraft aircraft
            && assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            && mission.Airdrop
                ? mission.DropAltitudeMeters
                : -1f;
    }

    /// <summary>The selection bar's DROP ALT: the run picks it up on its next tick, mid run-in too.</summary>
    internal void SetCargoRunDropAltitude(Unit? unit, float meters)
    {
        if (unit is Aircraft aircraft && assignedMissions.TryGetValue(aircraft, out CargoMission mission))
        {
            mission.DropAltitudeMeters = Mathf.Clamp(meters, 0f, MaxTerrainClearanceMeters);
        }
    }

    /// <summary>One line for the selection bar: what is aboard and where it is going.</summary>
    internal string GetCargoRunLabel(Unit? unit)
    {
        if (unit is not Aircraft aircraft)
        {
            return string.Empty;
        }

        int loads = CountDeployableCargo(aircraft);
        if (!IsCargoRunAircraft(aircraft) || !assignedMissions.TryGetValue(aircraft, out CargoMission mission))
        {
            return $"CARGO   {loads} load(s) aboard   |   SET LZ to deliver";
        }

        string delivery = mission.Airdrop
            ? mission.FixedWing ? $"DROP {DescribePlanCode(DescribeMissionPlan(mission)).ToUpperInvariant()}" : "FLY-BY DROP"
            : mission.LandingField != null ? $"LAND AT {CommanderCaptureService.GetAirbaseLabel(mission.LandingField).ToUpperInvariant()}" : CarriesBoat(aircraft) ? "BOAT LAUNCH" : mission.Rope ? "ROPE DOWN" : "LANDING";
        float distance = CommanderGameAccess.HorizontalDistance(
            aircraft.transform.position, mission.Target.ToLocalPosition());
        return $"CARGO RUN   {loads} load(s)   |   {delivery}   |   LZ {distance / 1000f:0.0} km";
    }

    /// <summary>
    /// What is aboard right now, read off the bays rather than the launch: "2x AFV8 IFV, AeroSentry
    /// SPAAG". It counts down as loads leave and names an AIR COMMAND launch's cargo too. Rebuilt
    /// twice a second, because the selection bar asks every frame.
    /// </summary>
    internal string GetCargoAboardLabel(Unit? unit)
    {
        if (unit is not Aircraft aircraft)
        {
            return string.Empty;
        }

        if (ReferenceEquals(aboardLabelFor, aircraft) && !CommanderScheduler.IsDueRealtime(ref nextAboardLabelAt, 0.5f))
        {
            return aboardLabel;
        }

        aboardLabelFor = aircraft;
        aboardCounts.Clear();
        aboardOrder.Clear();
        for (int i = 0; i < aircraft.weaponStations.Count; i++)
        {
            WeaponStation station = aircraft.weaponStations[i];
            if (station == null || !IsDeployStation(station))
            {
                continue;
            }

            for (int w = 0; w < station.Weapons.Count; w++)
            {
                switch (station.Weapons[w])
                {
                    case UnitCargo bay when CarriedUnitsRef(bay) is List<CarriedUnit> carried:
                        for (int c = 0; c < carried.Count; c++)
                        {
                            CountAboard(carried[c] == null ? null : carried[c].GetDefinition());
                        }

                        break;
                    case MountedUnit drone when drone.GetAmmoLoaded() > 0:
                        CountAboard(drone.definition);
                        break;
                }
            }
        }

        List<string> parts = new();
        foreach (string name in aboardOrder)
        {
            int count = aboardCounts[name];
            parts.Add(count > 1 ? $"{count}x {name}" : name);
        }

        aboardLabel = parts.Count > 0 ? "ABOARD   " + string.Join(", ", parts) : "ABOARD   nothing";
        return aboardLabel;
    }

    /// <summary>
    /// Land or fly by. A helicopter can do either; a fixed-wing transport has no way to put itself
    /// down on open ground, so the toggle is refused rather than silently ignored.
    /// </summary>
    internal void ToggleCargoRunDelivery(Unit? unit)
    {
        if (unit is not Aircraft aircraft || !assignedMissions.TryGetValue(aircraft, out CargoMission mission))
        {
            return;
        }

        if (CarriesBoat(aircraft))
        {
            SetStatus($"{CommanderGameAccess.GetUnitLabel(aircraft)} carries a boat, which can only be launched on water.");
            return;
        }

        if (mission.FixedWing)
        {
            mission.Airdrop = !mission.Airdrop;
        }
        else
        {
            StepRotaryDelivery(aircraft, mission);
        }

        RestartCargoApproach(mission);
        if (mission.FixedWing)
        {
            // An aeroplane lands at a field, not at the point: back to one point either way.
            CommanderAirCommandService.Instance?.ReleaseForCargoRun(aircraft);
            ApplyDropPlan(mission, new List<GlobalPosition> { mission.Target }, string.Empty);
            SteerFixedWingToLz(aircraft, mission);
            SetStatus(mission.Airdrop
                ? $"{CommanderGameAccess.GetUnitLabel(aircraft)} will drop its load over the LZ."
                : $"{CommanderGameAccess.GetUnitLabel(aircraft)} will land at the held field nearest the LZ and unload.");
            return;
        }

        SetStatus(mission.Airdrop
            ? $"{CommanderGameAccess.GetUnitLabel(aircraft)} will drop its load over the LZ."
            : mission.Rope
            ? $"{CommanderGameAccess.GetUnitLabel(aircraft)} will hover over the LZ and rope its soldiers down."
            : $"{CommanderGameAccess.GetUnitLabel(aircraft)} will land at the LZ.");
    }

    /// <summary>Arms the next world click as this aircraft's new landing zone.</summary>
    internal void BeginLzRetarget(Unit? unit)
    {
        if (unit is not Aircraft aircraft || !CanSetLz(aircraft))
        {
            return;
        }

        CancelTargetSelection(showStatus: false);
        pendingLzAircraft = aircraft;
        planClicks.Clear();
        SetStatus(UsesDropPlan(aircraft)
            ? $"{CommanderGameAccess.GetUnitLabel(aircraft)}: {GetPlanClickPrompt()}"
            : $"Click the new landing zone for {CommanderGameAccess.GetUnitLabel(aircraft)}.");
    }

    internal void CancelLzRetarget()
    {
        if (pendingLzAircraft == null)
        {
            return;
        }

        pendingLzAircraft = null;
        planClicks.Clear();
        SetStatus("Landing zone change cancelled.");
    }

    /// <summary>
    /// A travel point given to a cargo aircraft. It becomes a leg on the way to the LZ rather than a
    /// destination of its own, so the delivery is never forgotten.
    /// </summary>
    internal bool TryAddCargoRunWaypoint(Aircraft aircraft, GlobalPosition point, bool append)
    {
        if (!IsCargoRunAircraft(aircraft) || !assignedMissions.TryGetValue(aircraft, out CargoMission mission))
        {
            return false;
        }

        // A fixed-wing run is steered by handing the route to Air Command. If Air Command will not
        // take this airframe there is nothing here that can fly it, so the order must fall through
        // to the ordinary path rather than being filed on a route nothing reads — swallowing it is
        // what made a move order on a stuck transport do nothing at all.
        if (mission.FixedWing && !CommanderAirCommandService.IsTaskableAircraft(aircraft))
        {
            return false;
        }

        // A flown-out route starts over too, or the new leg is measured from a point long behind.
        if (!append || mission.ApproachRouteIndex >= mission.ApproachRoute.Count)
        {
            mission.ApproachRoute.Clear();
            mission.ApproachRouteIndex = 0;
            mission.RouteStart = aircraft.GlobalPosition();
        }

        mission.ApproachRoute.Add(point);
        mission.RoutePlanned = true;
        mission.LastTransportOverrideFixedTime = float.NegativeInfinity;
        if (mission.FixedWing)
        {
            SteerFixedWingToLz(aircraft, mission);
        }

        SetStatus($"{CommanderGameAccess.GetUnitLabel(aircraft)} routed via a travel point on the way to its LZ.");
        return true;
    }

    /// <summary>
    /// Takes an aircraft off its cargo run, cargo still aboard, until SET LZ puts it back on, so an
    /// order that is not a leg on the way to the LZ (a capture landing) can have it. Filed as a route leg instead, the
    /// helicopter flew over the base it was sent to take and carried on to its LZ. An emptied run
    /// comes here too: it is already flying home in the landing state, which nothing else leaves.
    /// </summary>
    internal void EndCargoRun(Aircraft aircraft)
    {
        if (!assignedMissions.TryGetValue(aircraft, out CargoMission mission))
        {
            return;
        }

        // Not cancelled once empty: a load released a moment ago still has to activate, and
        // HoldDeployedCargo destroys whatever a cancelled run drops.
        if (HasDeployableCargo(aircraft))
        {
            CancelMission(aircraft, mission);
        }

        CloseCargoDoors(mission);

        // Left in AIHeloTransportState with the override off, the base game flies its own delivery
        // to whatever it can see. The combat state is the one Air Command steers a helicopter from.
        if (aircraft.pilots != null
            && aircraft.pilots.Length > 0
            && aircraft.pilots[0] != null
            && aircraft.pilots[0].currentState is AIHeloTransportState or AIHeloLandingState)
        {
            CommanderAirCommandService.ReturnToCombatState(aircraft);
        }

        CommanderPlugin.Log.LogInfo($"{CommanderGameAccess.GetUnitLabel(aircraft)} taken off its cargo run by a new order.");
    }

    /// <summary>
    /// True once a helicopter has emptied its bays and flown out of the unload. Not before: the
    /// takeoff guard refuses a state change that low, so an order given on the LZ would be lost. An
    /// aircraft the player has tasked since the drop is left to that order.
    /// </summary>
    private static bool IsRotaryRunFinished(Aircraft aircraft, CargoMission mission)
    {
        Pilot? pilot = aircraft.pilots != null && aircraft.pilots.Length > 0 ? aircraft.pilots[0] : null;
        return pilot != null
            && !mission.TargetOverrideActive
            && mission.ReleasedCargoCount > 0
            && !HasDeployableCargo(aircraft)
            && pilot.currentState is not AIHeloTransportState
            && pilot.currentState != pilot.AIHeloTakeoffState
            && CommanderAirCommandService.Instance?.IsCommandedAircraft(aircraft) == false;
    }

    private static void RestartCargoApproach(CargoMission mission)
    {
        mission.TargetOverrideActive = true;
        mission.ApproachRoute.Clear();
        mission.ApproachRouteIndex = 0;
        mission.RoutePlanned = false;
        mission.RouteTransitActive = false;
        mission.RopeSettlingSince = -1f;
        mission.FoundationLandingSearchInitialized = false;
        mission.PlatformArrivalInitialized = false;
        mission.PlatformArrivalReached = false;
        mission.PlatformApproachComplete = false;
        mission.DeliveryCompleted = false;
        mission.DropRunComplete = false;
        mission.LandingUnloadAt = 0f;
        mission.VerticalDepartureActive = false;
        mission.LastLzDistance = float.PositiveInfinity;

        // Forces the next AIHeloTransportState pass to recompute rather than reuse its 3 s cache.
        mission.LastTransportOverrideFixedTime = float.NegativeInfinity;
        mission.LastTargetPlanAt = float.NegativeInfinity;
    }

    /// <summary>
    /// Hands a fixed-wing transport to Air Command as an ordinary travel order: the approach route
    /// followed by the LZ. That gives it the same steering, yellow route line and map pin every
    /// other commanded aeroplane has, and none of it needs a rotary flight state.
    /// </summary>
    private static void SteerFixedWingToLz(Aircraft aircraft, CargoMission mission)
    {
        // A guest's transport is only taskable while the guest's faction is the one acting.
        if (!ReferenceEquals(mission.Hq, CommanderGameAccess.GetLocalHq()))
        {
            CommanderNetwork.RunAs(mission.Hq, () => SteerFixedWingToLz(aircraft, mission));
            return;
        }

        CommanderAirCommandService? airCommand = CommanderAirCommandService.Instance;
        if (airCommand == null || !CommanderAirCommandService.IsTaskableAircraft(aircraft))
        {
            CommanderPlugin.Log.LogWarning(
                $"Air Command will not take {CommanderGameAccess.GetUnitLabel(aircraft)} for its cargo run, "
                    + "so nothing is steering it. The launch watchdog will lift it clear; it will still "
                    + "drop on the zone if it gets there.");
            return;
        }

        // Not an airdrop: land on the held field nearest the point and unload down the ramp.
        if (!mission.Airdrop)
        {
            mission.LandingField ??= FindLandingField(aircraft, mission.Hq, mission.Target);
            if (mission.LandingField == null
                || !airCommand.SetAircraftLandingOrder(aircraft, mission.LandingField, CommanderAirCommandService.LandingIntent.Hold, append: false, announce: false))
            {
                CommanderNotice.Fail($"{CommanderGameAccess.GetUnitLabel(aircraft)} has no held field near that point it can land on. Use SET LZ.");
            }

            return;
        }

        // Travel points only before the first drop: after it the transport goes point to point. A
        // flight member goes straight to its rally behind the field and flies them from there.
        bool append = false;
        if (mission.ReleasedCargoCount == 0 && !IsHoldingForFlight(mission))
        {
            for (int i = mission.ApproachRouteIndex; i < mission.ApproachRoute.Count; i++)
            {
                airCommand.SetAircraftOrder(aircraft, mission.ApproachRoute[i], null, append);
                append = true;
            }
        }

        // A flight member waits at its rally point (Air Command holds it on the last travel point)
        // until TickFlightHold lets it go.
        if (IsHoldingForFlight(mission))
        {
            airCommand.SetAircraftOrder(aircraft, mission.RallyPoint, null, append);
            return;
        }

        GlobalPosition from = append && mission.ApproachRoute.Count > 0
            ? mission.ApproachRoute[mission.ApproachRoute.Count - 1]
            : aircraft.GlobalPosition();
        GlobalPosition goal = GetFixedWingGoal(mission, from, RunInPoints);
        for (int i = 0; i < RunInPoints.Count; i++)
        {
            airCommand.SetAircraftOrder(aircraft, RunInPoints[i], null, append);
            append = true;
        }

        airCommand.SetAircraftOrder(aircraft, goal, null, append);
    }

    /// <summary>
    /// Where an airdrop leaves its cruise height for its drop height: 40 s of flight out, never under
    /// 2.5 km, so a big change in height is flown before the zone and not over it.
    /// </summary>
    private static bool IsInDropRunIn(Aircraft aircraft, CargoMission mission, float distance)
    {
        return mission.Airdrop
            && mission.DropAltitudeMeters > 0f
            && distance < Mathf.Max(2500f, aircraft.speed * 40f);
    }

    /// <summary>
    /// A fixed-wing run's height is its Air Command target altitude (0 is the game's own). Only a
    /// change is sent, so a height the player sets on it in AIR MISSIONS holds until the next one.
    /// </summary>
    private static void HoldFixedWingHeight(Aircraft aircraft, CargoMission mission, float meters)
    {
        if (meters == mission.AppliedAltitude || CommanderAirCommandService.Instance == null)
        {
            return;
        }

        mission.AppliedAltitude = meters;
        CommanderAirCommandService.Instance.SetMissionAltitude(aircraft, meters);
    }

    /// <summary>
    /// A fixed-wing airdrop's drop height. The run-in is entered once and held until the point is
    /// done: it used to be re-decided every tick on a distance that scales with airspeed, so a
    /// transport that slowed in the climb fell back out of it, sped up in the descent and fell back
    /// in, porpoising all the way to the zone and writing over the height the player had set. The
    /// height it leaves the run-in at is the one it was flying when it entered, the player's own
    /// ALTITUDE included. Only a change is sent, so ALTITUDE can still be dragged in the run-in.
    /// </summary>
    private static void HoldFixedWingDropHeight(Aircraft aircraft, CargoMission mission, float distance)
    {
        CommanderAirCommandService? air = CommanderAirCommandService.Instance;
        if (air == null)
        {
            return;
        }

        if (!mission.DropRunActive && !IsInDropRunIn(aircraft, mission, distance))
        {
            return;
        }

        if (!mission.Airdrop || mission.DropAltitudeMeters <= 0f)
        {
            EndFixedWingRunIn(aircraft, mission);
            return;
        }

        if (!mission.DropRunActive)
        {
            mission.DropRunActive = true;
            mission.CruiseAltitudeMeters = air.GetMissionAltitude(aircraft);
        }

        if (mission.DropAltitudeMeters != mission.AppliedAltitude)
        {
            mission.AppliedAltitude = mission.DropAltitudeMeters;
            air.SetMissionAltitude(aircraft, mission.DropAltitudeMeters);
        }
    }

    /// <summary>Back to the height it was cruising at before the run-in, once the point is done or moved.</summary>
    private static void EndFixedWingRunIn(Aircraft aircraft, CargoMission mission)
    {
        if (!mission.FixedWing || !mission.DropRunActive)
        {
            return;
        }

        mission.DropRunActive = false;
        mission.AppliedAltitude = mission.TerrainClearanceMeters;
        CommanderAirCommandService.Instance?.SetMissionAltitude(aircraft, mission.CruiseAltitudeMeters);
    }

    /// <summary>
    /// Replaces the delivery point and throws away everything the old one had worked out — the
    /// approach route, the touchdown search, the platform arrival — so the next override pass plans
    /// the new leg from scratch instead of finishing the old approach at a new coordinate.
    /// </summary>
    private static void SetCargoRunTarget(Aircraft aircraft, CargoMission mission, IReadOnlyList<GlobalPosition> points, string planCode)
    {
        ApplyDropPlan(mission, points, planCode);
        RestartCargoApproach(mission);
        if (mission.FixedWing)
        {
            EndFixedWingRunIn(aircraft, mission);
            SteerFixedWingToLz(aircraft, mission);
        }
    }

    private void CountAboard(UnitDefinition? definition)
    {
        if (definition == null)
        {
            return;
        }

        string name = GetUnitName(definition);
        if (aboardCounts.TryGetValue(name, out int count))
        {
            aboardCounts[name] = count + 1;
            return;
        }

        aboardCounts[name] = 1;
        aboardOrder.Add(name);
    }

    /// <summary>Completes an armed SET LZ. Returns false when nothing was armed.</summary>
    private bool TryCompleteLzRetarget(Vector2 screenPosition)
    {
        Aircraft? aircraft = pendingLzAircraft;
        if (aircraft == null)
        {
            // Unity-null once the airframe is destroyed, so the stale reference is dropped here.
            pendingLzAircraft = null;
            return false;
        }

        if (!CanSetLz(aircraft))
        {
            pendingLzAircraft = null;
            SetStatus("That aircraft has nothing left to deliver.");
            return true;
        }

        // A helicopter lands on one point; an aeroplane takes the whole drop plan, a click per point.
        bool plan = UsesDropPlan(aircraft);
        bool boat = CarriesBoat(aircraft);
        if (!(plan || boat || CargoRunIsAirdrop(aircraft)
                ? CommanderGameAccess.TryRaycastWorldOrSea(screenPosition, out GlobalPosition target)
                : CommanderGameAccess.TryRaycastWorldPosition(screenPosition, out target)))
        {
            SetStatus("No valid terrain point was found. Click visible terrain or a surface.");
            return true;
        }

        if (boat && !TryFindBoatWater(target, null, out target))
        {
            SetStatus(NoBoatWaterStatus);
            return true;
        }

        List<GlobalPosition> points = new();
        if (!TryCollectPlanClick(target, plan ? PlanClicksNeeded : 1, points))
        {
            return true;
        }

        pendingLzAircraft = null;
        ApplyLz(aircraft, points, plan ? PlanCode : string.Empty);
        return true;
    }

    /// <summary>
    /// The LZ for an aircraft with cargo aboard, whatever it was doing. A run cancelled by a capture
    /// order resumes, and an aircraft that never had a run (launched from AIR COMMAND) gets one.
    /// Cancelled is cleared first: <c>ShouldRefuseTransportState</c> reads it the moment the Air
    /// Command order is dropped and the pilot goes back to the combat state.
    /// </summary>
    private void ApplyLz(Aircraft aircraft, IReadOnlyList<GlobalPosition> points, string planCode)
    {
        List<string> args = new() { CommanderNetwork.Id(aircraft), planCode };
        for (int i = 0; i < points.Count; i++)
        {
            args.Add(CommanderNetwork.Position(points[i]));
        }

        if (CommanderNetwork.Forward("cargo.lz", args.ToArray()))
        {
            return;
        }

        if (!assignedMissions.TryGetValue(aircraft, out CargoMission mission))
        {
            Airbase? home = CommanderAirCommandService.FindNearestOwnedAirbase(aircraft);
            if (home == null)
            {
                CommanderNotice.Fail($"{CommanderGameAccess.GetUnitLabel(aircraft)} has no friendly field to fly a cargo run from.");
                return;
            }

            bool fixedWing = !CommanderAirCommandService.IsRotaryAirframe(aircraft.definition);
            mission = new CargoMission(
                aircraft.NetworkHQ,
                "Cargo",
                highTerrainClearance: false,
                terrainClearanceMeters: 0f,
                airdrop: fixedWing,
                purchasedWithFunds: false,
                purchaseCost: 0f,
                CountDeployableCargo(aircraft),
                points,
                depositAtSamCore: false,
                depositSiteId: -1,
                foundationSiteId: -1,
                jacknifeSiteId: -1,
                home)
            {
                AssignedAt = Time.timeSinceLevelLoad,
                FixedWing = fixedWing,
            };
            assignedMissions[aircraft] = mission;
        }
        else if (mission.Cancelled)
        {
            mission.Cancelled = false;
            if (mission.HighTerrainClearance && !TryBindTerrainAutopilot(aircraft, mission))
            {
                pendingTerrainAutopilotBindings.Add(aircraft);
            }
        }

        // A new LZ is this aircraft's own: it leaves its flight and goes now.
        mission.Flight = null;
        CommanderAirCommandService.Instance?.ReleaseForCargoRun(aircraft);
        SetCargoRunTarget(aircraft, mission, points, planCode);
        CommanderSelectionService.PinMissionUnit(
            aircraft, "SUPPLY", mission.Airdrop ? $"Airdrop: {mission.CargoLabel}" : $"Cargo Delivery: {mission.CargoLabel}");
        if (!CommanderNetwork.IsHandlingGuest)
        {
            SetStatus($"{CommanderGameAccess.GetUnitLabel(aircraft)} landing zone set.");
        }
    }

    private void HostSetLz(FactionHQ hq, string[] args)
    {
        if (CommanderNetwork.TryUnit(args, 1, out Unit unit)
            && unit is Aircraft aircraft
            && ReferenceEquals(aircraft.NetworkHQ, hq)
            && CanSetLz(aircraft))
        {
            List<GlobalPosition> points = new();
            for (int i = 3; i < args.Length && points.Count <= MaxSplitDrops; i++)
            {
                if (CommanderNetwork.TryPosition(args, i, out GlobalPosition point))
                {
                    points.Add(point);
                }
            }

            if (points.Count > 0)
            {
                ApplyLz(aircraft, points, CommanderNetwork.Arg(args, 2));
            }
        }
    }

    private void TickFixedWingDrops()
    {
        if (assignedMissions.Count == 0
            || !CommanderScheduler.IsDue(ref nextFixedWingTickAt, 0.25f))
        {
            return;
        }

        foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
        {
            Aircraft aircraft = entry.Key;
            CargoMission mission = entry.Value;
            if (aircraft == null
                || aircraft.disabled
                || mission.Cancelled
                || mission.DropRunComplete)
            {
                continue;
            }

            if (!mission.FixedWing)
            {
                if (IsRotaryRunFinished(aircraft, mission))
                {
                    mission.DropRunComplete = true;
                    runsGoingToReserve.Add(aircraft);
                }

                continue;
            }

            if (!TrySelectNextCargoWeapon(aircraft, out WeaponStation station, out Weapon cargoWeapon))
            {
                // An empty rack this early is the loadout still being built, not a finished run:
                // WeaponManager spawns the stores asynchronously, so for the first seconds after a
                // launch every cargo pylon reads empty. Concluding "delivered" here would delete the
                // mission before the aeroplane had ever carried anything.
                if (mission.ReleasedCargoCount == 0
                    && Time.timeSinceLevelLoad - mission.AssignedAt < CargoLoadGraceSeconds)
                {
                    continue;
                }

                // Landed: the last load is still rolling down the ramp, and sending the airframe to
                // reserve now would take the carrier out from under it.
                if (!mission.Airdrop && Time.timeSinceLevelLoad - mission.LastCargoReleasedAt < LandUnloadClearSeconds)
                {
                    continue;
                }

                // The run is over, so the record goes with it: an aeroplane still listed here is one
                // whose move orders this service keeps stealing.
                mission.DropRunComplete = true;
                mission.DeliveryCompleted = true;
                EndFixedWingRunIn(aircraft, mission);
                CloseCargoDoors(mission);
                CommanderSelectionService.PinMissionUnit(aircraft, "SUPPLY", "Cargo delivered");
                completedFixedWingRuns.Add(aircraft);
                runsGoingToReserve.Add(aircraft);
                CommanderPlugin.Log.LogInfo(
                    $"{CommanderGameAccess.GetUnitLabel(aircraft)} finished its cargo run with "
                        + $"{mission.ReleasedCargoCount} load(s) dropped; it is an ordinary aircraft again.");
                continue;
            }

            if (mission.ExpectedCargoLoads == 0)
            {
                mission.ExpectedCargoLoads = CountDeployableCargo(aircraft);
            }

            if (IsHoldingForFlight(mission) && TickFlightHold(aircraft, mission))
            {
                continue;
            }

            float now = Time.timeSinceLevelLoad;
            if (now < mission.NextDropAt)
            {
                continue;
            }

            // A split plan's point is done once its count has left the bay; the next point is flown
            // to from here. The last point is "the rest", so it never ends early.
            int aboard = CountDeployableCargo(aircraft);
            if (mission.DropLegStartLoads >= 0
                && !mission.DropLine
                && mission.DropLegIndex + 1 < GetDropLegCount(mission)
                && mission.DropCounts[mission.DropLegIndex] > 0
                && mission.DropLegStartLoads - aboard >= mission.DropCounts[mission.DropLegIndex])
            {
                mission.DropLegIndex++;
                mission.DropLegStartLoads = -1;
                mission.LastLzDistance = float.PositiveInfinity;
                EndFixedWingRunIn(aircraft, mission);
                CloseCargoDoors(mission);
                SteerFixedWingToLz(aircraft, mission);
                CommanderPlugin.Log.LogInfo(
                    $"{CommanderGameAccess.GetUnitLabel(aircraft)} heads for drop point {mission.DropLegIndex + 1} "
                        + $"of {GetDropLegCount(mission)} with {aboard} load(s) aboard.");
                continue;
            }

            float dropRadius = Mathf.Max(FixedWingDropRadiusMeters, aircraft.speed * 3f);
            float distance = CommanderGameAccess.HorizontalDistance(
                aircraft.transform.position, mission.Target.ToLocalPosition());
            if (!mission.DropRunActive)
            {
                // The launch's cruise height, sent once; after that ALTITUDE is the player's.
                HoldFixedWingHeight(aircraft, mission, mission.TerrainClearanceMeters);
            }

            HoldFixedWingDropHeight(aircraft, mission, distance);
            float previousDistance = mission.LastLzDistance;
            mission.LastLzDistance = distance;
            if (!mission.Airdrop)
            {
                // Down and parked on its field: unload down the ramp. The bay paces the loads itself.
                if (CommanderAirCommandService.Instance?.TryGetParkedField(aircraft, out _) != true)
                {
                    continue;
                }
            }
            else if (mission.DropLegStartLoads < 0)
            {
                if (distance > dropRadius)
                {
                    // Went past outside the ring (a wide turn, a crosswind): come round for another
                    // pass rather than loiter beside the zone with the load still aboard.
                    if (distance > previousDistance
                        && distance < FixedWingMissedPassMeters
                        && now >= mission.NextPassAt)
                    {
                        mission.NextPassAt = now + 20f;
                        SteerFixedWingToLz(aircraft, mission);
                        CommanderPlugin.Log.LogInfo(
                            $"{CommanderGameAccess.GetUnitLabel(aircraft)} passed drop point {mission.DropLegIndex + 1} "
                                + $"{distance:0} m off at {aircraft.radarAlt:0} m; coming round again.");
                    }

                    continue;
                }

                // Release over the zone, not on the way to it. The rule used to be "the moment the
                // ring is crossed", and that ring is half a kilometre wide on a fast transport, so the
                // first load left 500 m short of the point the player clicked. Closest approach is
                // the tick where the distance stops falling; the small ring is the backstop for a run
                // already on top of the point. A stick already begun keeps dropping on its interval.
                if (distance > FixedWingDropOverheadMeters && distance < previousDistance)
                {
                    continue;
                }

                // A line starts on its first point flying towards its last, never crossing it the
                // other way: that dropped the line backwards and turned round inside the zone.
                if (mission.DropLine && !IsFlyingAlongLine(aircraft, mission))
                {
                    continue;
                }

                mission.DropLegStartLoads = aboard;
                if (mission.DropLine)
                {
                    // On the line now: steer past its far end so it flies the whole of it.
                    SteerFixedWingToLz(aircraft, mission);
                }
            }

            OpenCargoDoors(aircraft, mission);
            aircraft.weaponManager.currentWeaponStation = station;
            int loadsBefore = cargoWeapon.GetAmmoLoaded();
            cargoWeapon.Fire(aircraft, null!, aircraft.rb.linearVelocity, station, default);
            if (cargoWeapon is MountedUnit && cargoWeapon.GetAmmoLoaded() >= loadsBefore)
            {
                mission.NextDropAt = now + 0.5f;
                continue;
            }

            station.UpdateLastFired(1);
            mission.ReleasedCargoCount++;
            mission.LastCargoReleasedAt = now;
            mission.NextDropAt = now + GetDropInterval(aircraft, mission);
            CommanderPlugin.Log.LogInfo(
                $"{CommanderGameAccess.GetUnitLabel(aircraft)} dropped load {mission.ReleasedCargoCount} "
                    + $"of {mission.ExpectedCargoLoads} on drop point {mission.DropLegIndex + 1} from {aircraft.radarAlt:0} m "
                    + $"at {aircraft.speed:0} m/s, {distance:0} m from it.");
        }

        for (int i = 0; i < completedFixedWingRuns.Count; i++)
        {
            assignedMissions.Remove(completedFixedWingRuns[i]);
        }

        completedFixedWingRuns.Clear();

        // Outside the loop: the order goes through EndCargoRun, which reads this same dictionary.
        for (int i = 0; i < runsGoingToReserve.Count; i++)
        {
            // An AI faction's builder run keeps the base game's trip home, which stocks the airframe.
            Aircraft aircraft = runsGoingToReserve[i];
            if (CommanderAirCommandService.IsHumanLed(aircraft.NetworkHQ, CommanderGameAccess.GetLocalHq()))
            {
                CommanderNetwork.RunAs(
                    aircraft.NetworkHQ, () => CommanderAirCommandService.Instance?.ReserveAircraft(aircraft, announce: false));
            }
        }

        runsGoingToReserve.Clear();
    }

    /// <summary>
    /// A rotary run that never leaves its pad logs nothing after "Cargo run assigned", so an
    /// airdrop that sat on a helipad for two minutes left no trace at all. The first minute of
    /// every rotary run is written once a second until it is 60 m up.
    /// </summary>
    private void LogRotaryLaunches()
    {
        if (assignedMissions.Count == 0 || !CommanderScheduler.IsDue(ref nextLaunchLogAt, 1f))
        {
            return;
        }

        foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
        {
            Aircraft aircraft = entry.Key;
            CargoMission mission = entry.Value;
            if (aircraft == null || aircraft.disabled || mission.FixedWing || mission.LaunchLogDone)
            {
                continue;
            }

            float age = Time.timeSinceLevelLoad - mission.AssignedAt;
            if (aircraft.radarAlt > 60f || age > 60f)
            {
                mission.LaunchLogDone = true;
            }

            Pilot? pilot = aircraft.pilots != null && aircraft.pilots.Length > 0 ? aircraft.pilots[0] : null;
            ControlInputs inputs = aircraft.GetInputs();
            CommanderPlugin.Log.LogInfo(
                $"Cargo launch: {CommanderGameAccess.GetUnitLabel(aircraft)} #{aircraft.persistentID.Id} +{age:0} s, "
                    + $"{(mission.Airdrop ? "airdrop" : "landing")}, state {pilot?.currentState?.GetType().Name ?? "none"}, "
                    + $"height {aircraft.radarAlt:0.0} m, speed {aircraft.speed:0.0} m/s, climb {aircraft.rb.linearVelocity.y:0.0} m/s, "
                    + $"throttle {inputs.throttle:0.00}, brake {inputs.brake:0.00}, gear {(aircraft.gearDeployed ? "down" : "up")}, "
                    + $"override {(mission.TargetOverrideActive ? "on" : "off")}, cargo {CountDeployableCargo(aircraft)}.");
        }
    }

    private void CancelMission(Aircraft? aircraft, CargoMission mission)
    {
        mission.TargetOverrideActive = false;
        mission.Cancelled = true;
        mission.CargoClearancePending = false;
        if (aircraft == null)
        {
            return;
        }

        if (aircraft.autopilot != null)
        {
            terrainClearanceAutopilots.Remove(aircraft.autopilot);
            assignedAutopilotAircraft.Remove(aircraft.autopilot);
        }

        pendingTerrainAutopilotBindings.Remove(aircraft);
    }
}
