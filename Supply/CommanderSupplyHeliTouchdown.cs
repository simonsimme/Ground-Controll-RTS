using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// A cargo run's own plan for <c>AIHeloTransportState</c>: where it is headed, where it sets down,
/// and when the state's own logic stands aside. The game's state keeps its touchdown search in a
/// private struct, so the search lives here, on the run.
/// </summary>
internal sealed partial class CommanderSupplyHeliService
{
    /// <summary>
    /// True while this run decides where the helicopter goes and when it unloads. It stays true
    /// until the last load has rolled clear, so the state's own "bay empty, take off" check cannot
    /// lift off with a vehicle still on the ramp.
    /// </summary>
    internal static bool IsSteeringTransport(AIHeloTransportState state)
    {
        if (Instance == null
            || Instance.assignedMissions.Count == 0
            || AircraftField?.GetValue(state) is not Aircraft aircraft
            || !Instance.assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            || !mission.TargetOverrideActive
            || mission.Cancelled)
        {
            return false;
        }

        return HasDeployableCargo(aircraft)
            || mission.ReleasedCargoCount > mission.ActivatedCargoCount
            || mission.CargoClearancePending
            || mission.HoverUnload
            || mission.Rope
            || mission.Boat
            || Time.timeSinceLevelLoad < mission.HoldOnGroundUntil;
    }

    /// <summary>True for an aircraft on a cargo run or an Air Command order: nobody else picks its pilot state.</summary>
    internal static bool IsUnderOrders(Aircraft? aircraft)
    {
        return aircraft is not null
            && ((Instance != null
                    && Instance.assignedMissions.TryGetValue(aircraft, out CargoMission mission)
                    && !mission.Cancelled)
                || CommanderAirCommandService.Instance?.IsCommandedAircraft(aircraft) == true);
    }

    /// <summary>Puts a loaded helicopter on a run into the transport state, whatever its load hangs on.</summary>
    internal static bool TryStartAssignedDelivery(AIHeloCombatState state)
    {
        if (Instance == null
            || Instance.assignedMissions.Count == 0
            || AircraftField?.GetValue(state) is not Aircraft aircraft
            || !Instance.assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            || mission.Cancelled
            || mission.FixedWing
            || !mission.TargetOverrideActive
            || !HasDeployableCargo(aircraft)
            || PilotField?.GetValue(state) is not Pilot pilot)
        {
            return false;
        }

        pilot.AIHeloTransportState ??= new AIHeloTransportState(aircraft);
        pilot.SwitchState(pilot.AIHeloTransportState);
        return true;
    }

    /// <summary>
    /// <c>ChooseMission</c> sends any load it cannot name (a container with no shelf) straight to
    /// the landing state. A run names its own: it only needs the cargo station the state's other
    /// checks read.
    /// </summary>
    internal static bool TryChooseAssignedMission(AIHeloTransportState state)
    {
        if (Instance == null
            || AircraftField?.GetValue(state) is not Aircraft aircraft
            || !Instance.assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            || !mission.TargetOverrideActive
            || mission.Cancelled
            || !TrySelectCargoStation(aircraft))
        {
            return false;
        }

        CargoWeaponStationField?.SetValue(state, aircraft.weaponManager.currentWeaponStation);
        return true;
    }

    /// <summary>
    /// Where the run is headed this second: the next route leg, a platform's arrival points, or the
    /// touchdown, whose search is the mod's own now (the state's is a private struct), see
    /// <see cref="PlanTouchdown"/>.
    /// </summary>
    private static GlobalPosition PlanAssignedTarget(Aircraft aircraft, CargoMission mission)
    {
        bool intermediateRouteTarget = TryGetApproachRouteTarget(aircraft, mission, out GlobalPosition assignedTarget);
        mission.RouteTransitActive = intermediateRouteTarget;
        if (intermediateRouteTarget)
        {
            if (aircraft.autopilot is not AutopilotTiltwing)
            {
                assignedTarget = GetTurnAnticipationTarget(aircraft, mission, assignedTarget);
                GlobalPosition aircraftPosition = aircraft.GlobalPosition();
                Vector3 routeDirection = assignedTarget - aircraftPosition;
                routeDirection.y = 0f;
                if (routeDirection.sqrMagnitude > 1f)
                {
                    routeDirection.Normalize();
                    assignedTarget = new GlobalPosition(
                        aircraftPosition.x + (routeDirection.x * 10000f),
                        assignedTarget.y,
                        aircraftPosition.z + (routeDirection.z * 10000f));
                }
            }

            return assignedTarget;
        }

        assignedTarget = mission.Target;
        if (mission.FoundationSiteId >= 0)
        {
            if (!mission.FoundationLandingSearchInitialized)
            {
                Vector3 approach = aircraft.GlobalPosition() - mission.Target;
                approach.y = 0f;
                if (approach.sqrMagnitude < 1f)
                {
                    approach = -aircraft.transform.forward;
                    approach.y = 0f;
                }

                approach.Normalize();
                ResetTouchdown(aircraft, mission, mission.Target + (approach * 120f));
                mission.FoundationLandingSearchInitialized = true;
            }

            PlanTouchdown(aircraft, mission, 300f);
            return mission.Touchdown ?? mission.TouchdownCenter;
        }

        bool elevatedPlatformApproach = mission.DepositSiteId >= 0 || mission.JacknifeSiteId >= 0;
        if (elevatedPlatformApproach && !mission.PlatformArrivalInitialized)
        {
            Vector3 awayFromPlatform = aircraft.GlobalPosition() - mission.Target;
            awayFromPlatform.y = 0f;
            if (awayFromPlatform.sqrMagnitude < 1f)
            {
                awayFromPlatform = -aircraft.transform.forward;
                awayFromPlatform.y = 0f;
            }

            awayFromPlatform.Normalize();
            float arrivalDistance = Mathf.Max(150f, aircraft.maxRadius * 5f);
            const float arrivalClearance = 20f;
            mission.PlatformArrivalPoint = new GlobalPosition(
                mission.Target.x + (awayFromPlatform.x * arrivalDistance),
                mission.Target.y + arrivalClearance,
                mission.Target.z + (awayFromPlatform.z * arrivalDistance));
            mission.PlatformArrivalInitialized = true;
        }

        if (elevatedPlatformApproach && !mission.PlatformArrivalReached)
        {
            float arrivalDistance = CommanderGameAccess.HorizontalDistance(
                aircraft.transform.position,
                mission.PlatformArrivalPoint.ToLocalPosition());
            float heightAboveDeck = aircraft.GlobalPosition().y - mission.Target.y;
            if (arrivalDistance <= 50f && heightAboveDeck >= 10f && aircraft.speed <= 25f)
            {
                mission.PlatformArrivalReached = true;
            }
            else
            {
                return mission.PlatformArrivalPoint;
            }
        }

        if (elevatedPlatformApproach && !mission.PlatformApproachComplete)
        {
            const float deckClearance = 20f;
            float horizontalDistance = CommanderGameAccess.HorizontalDistance(
                aircraft.transform.position,
                mission.Target.ToLocalPosition());
            float heightAboveDeck = aircraft.GlobalPosition().y - mission.Target.y;
            if (horizontalDistance <= 30f
                && heightAboveDeck >= deckClearance * 0.6f
                && aircraft.speed <= 20f)
            {
                mission.PlatformApproachComplete = true;
            }
            else
            {
                return new GlobalPosition(mission.Target.x, mission.Target.y + deckClearance, mission.Target.z);
            }
        }

        if (mission.Boat)
        {
            return PlanBoatLaunch(aircraft, mission);
        }

        if (mission.Rope)
        {
            return GetRopePoint(assignedTarget);
        }

        // An airdrop or a deck aims at the exact click: the touchdown search wanders off looking
        // for flat, clear ground, which a drop that never lands has no use for.
        if (elevatedPlatformApproach || mission.Airdrop)
        {
            return assignedTarget;
        }

        if (!mission.Initialized
            || !CommanderGameAccess.ApproximatelyEqual(mission.TouchdownCenter, assignedTarget, 1f))
        {
            ResetTouchdown(aircraft, mission, assignedTarget);
            mission.Initialized = true;
        }

        FindLevelTouchdown(aircraft, mission);
        return mission.Touchdown ?? assignedTarget;
    }

    private static void ResetTouchdown(Aircraft aircraft, CargoMission mission, GlobalPosition center)
    {
        ReleaseTouchdown(aircraft, mission);
        mission.TouchdownCenter = center;
        mission.Touchdown = center;
        mission.TouchdownSlope = 90f;
        mission.TouchdownAttempts = 0;
        mission.CheckedTouchdownLevel = false;
        mission.RejectedTouchdowns = 0;
    }

    /// <summary>Frees the drop zone the touchdown search booked with the faction.</summary>
    private static void ReleaseTouchdown(Aircraft aircraft, CargoMission mission)
    {
        if (mission.TouchdownBooked && mission.Touchdown.HasValue && aircraft.NetworkHQ != null)
        {
            aircraft.NetworkHQ.DeregisterDropZone(mission.Touchdown.Value);
        }

        mission.TouchdownBooked = false;
    }

    /// <summary>
    /// One probe of the base game's touchdown search (<c>TouchdownPlan.PlanTouchdown</c>): a ray down
    /// at a random point around the centre, widening 50 m an attempt, kept when it is flatter than
    /// the best so far, dry, and not another transport's booked drop zone.
    /// </summary>
    private static void PlanTouchdown(Aircraft aircraft, CargoMission mission, float maxRadius)
    {
        if (mission.TouchdownSlope < 3f
            || (mission.TouchdownSlope < 10f
                && mission.Touchdown.HasValue
                && FastMath.InRange(aircraft.GlobalPosition(), mission.Touchdown.Value, 1000f)))
        {
            return;
        }

        mission.TouchdownAttempts++;
        Vector3 offset = UnityEngine.Random.insideUnitSphere * Mathf.Min(50f * mission.TouchdownAttempts, maxRadius);
        offset.y = 0f;
        Vector3 query = (mission.TouchdownCenter + offset).ToLocalPosition() + (Vector3.up * 4000f);
        if (!Physics.Raycast(query, Vector3.down, out RaycastHit hit, 8000f, PhysicsLayers.StaticsMask))
        {
            return;
        }

        float slope = Vector3.Angle(hit.normal, Vector3.up);
        GlobalPosition point = hit.point.ToGlobalPosition();
        FactionHQ? hq = aircraft.NetworkHQ;
        if (slope >= mission.TouchdownSlope
            || WaterManager.IsUnderWater(hit.point)
            || hq == null
            || !hq.IsDropZoneClear(point))
        {
            return;
        }

        ReleaseTouchdown(aircraft, mission);
        mission.Touchdown = point;
        mission.TouchdownSlope = slope;
        hq.RegisterDropZone(point);
        mission.TouchdownBooked = true;
    }
}
