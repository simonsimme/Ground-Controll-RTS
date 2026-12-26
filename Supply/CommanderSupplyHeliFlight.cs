using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// A flight of fixed-wing transports flying one drop plan together: each aircraft gets its own lane,
/// offset sideways from the plan, they gather at a rally point behind the field the first of them
/// launched from, and each is let go from there at the moment that brings the whole flight over the
/// zone at the same time. A drop zone is a hot zone: nothing waits or turns there.
/// </summary>
/// <remarks>
/// The members launch one after another (a hangar stays shut until its last aircraft has moved
/// off), so they are never airborne together; the rally is what puts them back in step. There is no
/// speed order to give an aeroplane, so the sync is done by holding the nearer ones at the rally
/// until their time to target matches the farthest one's.
/// </remarks>
internal sealed partial class CommanderSupplyHeliService
{
    internal const int MaxFlightSize = 4;

    /// <summary>Lane spacing: close enough to land in one zone, apart enough not to touch.</summary>
    private const float SwarmSpacingMeters = 250f;

    /// <summary>How far behind its field, on the side away from the drop, a flight forms up.</summary>
    private const float RallyBehindFieldMeters = 5000f;

    /// <summary>Each member holds this much higher than the one before it while it waits at the rally,
    /// so their holding turns cannot meet.</summary>
    private const float RallyHeightStepMeters = 150f;

    /// <summary>Gap between helicopters hovering side by side at the rally.</summary>
    private const float RotarySlotSpacingMeters = 150f;

    /// <summary>Height step between hovering members, so their paths in cannot meet.</summary>
    private const float RotaryRallyHeightStepMeters = 30f;

    /// <summary>Inside this a helicopter stops flying to its spot and hovers onto it.</summary>
    private const float RotaryHoverInMeters = 600f;

    /// <summary>A helicopter this close to its spot, and this slow, is formed up.</summary>
    private const float RotarySlotArrivedMeters = 150f;

    private const float RotarySlotArrivedSpeed = 20f;

    /// <summary>A member this close to its rally point has arrived.</summary>
    private const float RallyArrivedMeters = 3000f;

    /// <summary>After the first member arrives, the flight waits this long for the rest, then goes
    /// with whoever is there: a member shot down or never launched must not hold the others for good.
    /// Long enough for the hangars to launch the rest: the rally is minutes from the first field now.</summary>
    private const float RallyTimeoutSeconds = 300f;

    private const string GroupTokenPrefix = "flight:";

    private readonly Dictionary<string, TransportFlight> flights = new();

    /// <summary>Transports in the next launch, 1 for a single run.</summary>
    internal int FlightSize { get; set; } = 1;

    /// <summary>The way the flight flies in: along a LINE, else from the field to the first point.</summary>
    private static Vector3 GetFlightAxis(IReadOnlyList<GlobalPosition> targets, string planCode, Airbase? origin)
    {
        Vector3 along = planCode == LinePlanCode && targets.Count >= 2
            ? targets[1] - targets[0]
            : origin != null
                ? targets[0].ToLocalPosition() - (origin.center != null ? origin.center : origin.transform).position
                : Vector3.forward;
        along.y = 0f;
        return along.sqrMagnitude > 1f ? along.normalized : Vector3.forward;
    }

    /// <summary>A member still waiting at, or flying to, its rally point.</summary>
    private static bool IsHoldingForFlight(CargoMission mission)
    {
        return mission.Flight != null && !mission.FlightReleased;
    }

    /// <summary>Flying time to the first drop, by the player's travel points and a LINE's run-in, at
    /// the speed it holds now. The same path <see cref="SteerFixedWingToLz"/> sends it on.</summary>
    private static float GetSecondsToDrop(Aircraft aircraft, CargoMission mission)
    {
        GlobalPosition at = aircraft.GlobalPosition();
        float meters = 0f;
        for (int i = mission.ApproachRouteIndex; i < mission.ApproachRoute.Count; i++)
        {
            meters += CommanderGameAccess.HorizontalDistance(at.ToLocalPosition(), mission.ApproachRoute[i].ToLocalPosition());
            at = mission.ApproachRoute[i];
        }

        GetFixedWingGoal(mission, at, RunInPoints);
        for (int i = 0; i < RunInPoints.Count; i++)
        {
            meters += CommanderGameAccess.HorizontalDistance(at.ToLocalPosition(), RunInPoints[i].ToLocalPosition());
            at = RunInPoints[i];
        }

        meters += CommanderGameAccess.HorizontalDistance(at.ToLocalPosition(), mission.Target.ToLocalPosition());
        return meters / Mathf.Max(aircraft.speed, mission.FixedWing ? 60f : 30f);
    }

    /// <summary>
    /// A helicopter waiting for its flight flies to its own spot beside the rally and hovers there,
    /// nose to the zone, at its own height above the ground. It is flown here rather than by the
    /// state: the state hovers only at <c>altitudeHold</c> -100, which is a landing. Circling on the
    /// state's drop run (the first try) spread a pair of Tarantulas a couple of kilometres apart.
    /// </summary>
    private static void FlyRotaryRallyHold(AIHeloTransportState state, Aircraft aircraft, CargoMission mission)
    {
        if (aircraft.autopilot == null)
        {
            return;
        }

        GlobalPosition at = aircraft.GlobalPosition();
        Vector3 toSpot = mission.RallyPoint - at;
        toSpot.y = 0f;
        Vector3 nose = mission.DeliveryTargets[0] - mission.RallyPoint;
        nose.y = 0f;
        float height = RotaryAirdropHeightMeters + (mission.FlightSlot * RotaryRallyHeightStepMeters);
        ControlsFilter controls = aircraft.GetControlsFilter();
        mission.DropRunActive = false;
        mission.RouteTransitActive = false;
        if (toSpot.magnitude > RotaryHoverInMeters)
        {
            if (aircraft.IsAutoHoverEnabled())
            {
                controls.SetAutoHover(false);
            }

            aircraft.autopilot.AutoAim(mission.RallyPoint, height, Vector3.zero, Vector3.zero, true);
        }
        else
        {
            HoverOver(state, aircraft, mission.RallyPoint, nose, height);
        }

        ownHoldState = state;
    }

    /// <summary>Holds a height above the ground over a spot, in place of the state's own flying this tick.</summary>
    private static void HoverOver(AIHeloTransportState state, Aircraft aircraft, GlobalPosition spot, Vector3 nose, float height)
    {
        if (!aircraft.IsAutoHoverEnabled())
        {
            aircraft.GetControlsFilter().SetAutoHover(true);
        }

        // Hover reads the height against the point's own y, floored at the ground: a point on the
        // ground under the spot makes altitudeHold a height above the ground.
        GlobalPosition ground = new(spot.x, aircraft.GlobalPosition().y - aircraft.radarAlt, spot.z);
        aircraft.autopilot.Hover(ground, height, nose.sqrMagnitude > 1f ? nose : aircraft.transform.forward);
        ownHoldState = state;
    }

    /// <summary>
    /// Launches one run per member, each on the plan's points moved sideways onto its own lane. The
    /// lanes are square to the line for a LINE plan, otherwise square to the way in from the field.
    /// </summary>
    private void LaunchFlight(PendingTargetSelection selection)
    {
        Vector3 along = GetFlightAxis(selection.Targets, selection.DropPlan, selection.Airbase);
        Vector3 side = Vector3.Cross(Vector3.up, along).normalized;
        string key = Random.Range(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
        List<GlobalPosition> lane = new();
        for (int slot = 0; slot < selection.FlightSize; slot++)
        {
            float offset = (slot - ((selection.FlightSize - 1) * 0.5f)) * SwarmSpacingMeters;
            lane.Clear();
            for (int i = 0; i < selection.Targets.Count; i++)
            {
                lane.Add(selection.Targets[i] + (side * offset));
            }

            SpawnCargoRun(
                selection.Aircraft,
                selection.Loadout,
                selection.CargoLabel,
                selection.Airbase,
                selection.HighTerrainClearance,
                selection.TerrainClearanceMeters,
                selection.Airdrop,
                selection.SupportSummary,
                useOtherAirfields: true,
                lane,
                selection.FollowRoads,
                selection.DropPlan,
                selection.DropAltitudeMeters,
                $"{GroupTokenPrefix}{key}:{selection.FlightSize}:{slot}");
        }

        SetStatus($"Flight of {selection.FlightSize} launching. They form up behind the field, then fly in and drop together.");
    }

    /// <summary>
    /// Puts a newly assigned run into its flight and gives it the flight's rally point: behind the
    /// field the first member launched from, on the side away from the drop. It used to be on each
    /// member's own lane short of the zone, so members from different fields met only over it and
    /// a LINE flight circled in the hot zone waiting for each other.
    /// The rally is worked out here, not sent, so a guest's launch needs only the short token.
    /// </summary>
    private void JoinFlight(CargoMission mission, string token)
    {
        // An aeroplane flies in a flight only to airdrop; a helicopter lands or drops.
        if ((mission.FixedWing && !mission.Airdrop) || !token.StartsWith(GroupTokenPrefix, System.StringComparison.Ordinal))
        {
            return;
        }

        if (!TryGetFlight(mission.Hq, token, out TransportFlight flight, out int slot))
        {
            return;
        }

        if (!flight.RallyPoint.HasValue)
        {
            Transform field = mission.OriginAirbase.center != null ? mission.OriginAirbase.center : mission.OriginAirbase.transform;
            Vector3 away = field.position - mission.DeliveryTargets[0].ToLocalPosition();
            away.y = 0f;
            away = away.sqrMagnitude > 1f ? away.normalized : Vector3.back;
            flight.RallyPoint = (field.position + (away * RallyBehindFieldMeters)).ToGlobalPosition();
        }

        flight.LastJoinedAt = Time.timeSinceLevelLoad;
        flight.Joined++;
        mission.Flight = flight;
        mission.FlightSlot = slot;
        mission.RallyPoint = flight.RallyPoint.Value;
        if (!mission.FixedWing)
        {
            // A helicopter hovers on its own spot of a line square to the way in, so the flight
            // waits side by side and leaves on parallel lanes.
            Vector3 toZone = mission.DeliveryTargets[0] - flight.RallyPoint.Value;
            toZone.y = 0f;
            Vector3 side = Vector3.Cross(Vector3.up, toZone.sqrMagnitude > 1f ? toZone.normalized : Vector3.forward);
            mission.RallyPoint = flight.RallyPoint.Value + (side * ((slot - ((flight.Size - 1) * 0.5f)) * RotarySlotSpacingMeters));
        }
    }

    /// <summary>The flight a <c>flight:key:size:slot</c> token names, made on first sight.</summary>
    private bool TryGetFlight(FactionHQ hq, string token, out TransportFlight flight, out int slot)
    {
        flight = null!;
        slot = 0;
        if (!token.StartsWith(GroupTokenPrefix, System.StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = token.Substring(GroupTokenPrefix.Length).Split(':');
        if (parts.Length != 3
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int size)
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out slot))
        {
            return false;
        }

        string key = $"{hq.GetInstanceID()}/{parts[0]}";
        if (!flights.TryGetValue(key, out flight))
        {
            flight = new TransportFlight(Mathf.Clamp(size, 1, MaxFlightSize));
            flights[key] = flight;
        }

        return true;
    }

    /// <summary>
    /// A member that will never fly (refused for money, rejected by the field, timed out) leaves the
    /// flight, so the rest do not wait at the rally for it: two of a match's four Tarantulas were
    /// refused and the other two circled the whole wait for them.
    /// </summary>
    private void DropFlightMember(FactionHQ hq, string token)
    {
        if (TryGetFlight(hq, token, out TransportFlight flight, out _) && flight.Size > 1)
        {
            flight.Size--;
            CommanderPlugin.Log.LogInfo($"A transport flight lost a member before launch; it is a flight of {flight.Size} now.");
        }
    }

    /// <summary>True when one member is all that is left: the rest were refused, shot down or sent
    /// elsewhere, and none is still waiting to launch.</summary>
    private bool IsAloneInFlight(TransportFlight flight)
    {
        int members = Mathf.Max(0, flight.Size - flight.Joined);
        foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
        {
            if (ReferenceEquals(entry.Value.Flight, flight) && entry.Key != null && !entry.Key.disabled && !entry.Value.Cancelled)
            {
                members++;
            }
        }

        return members <= 1;
    }

    /// <summary>
    /// One tick of a member that has not been let go. True while it is still held, so the drop logic
    /// leaves it alone. Once every member is at its rally (or the wait has run out) the flight gets a
    /// time over target, the farthest member's arrival; each member goes when its own flying time
    /// reaches that, so the nearer ones keep circling a little longer. Helicopters go together.
    /// </summary>
    private bool TickFlightHold(Aircraft aircraft, CargoMission mission)
    {
        TransportFlight flight = mission.Flight!;
        float now = Time.timeSinceLevelLoad;
        if (IsAloneInFlight(flight))
        {
            // Nobody to wait for: straight to the zone from wherever it is, no rally.
            flight.TimeOverTarget = now;
        }

        if (mission.FixedWing)
        {
            HoldFixedWingHeight(
                aircraft, mission, Mathf.Max(mission.TerrainClearanceMeters, 800f) + (mission.FlightSlot * RallyHeightStepMeters));
        }

        float toRally = CommanderGameAccess.HorizontalDistance(aircraft.transform.position, mission.RallyPoint.ToLocalPosition());
        bool arrived = mission.FixedWing
            ? toRally < RallyArrivedMeters
            : toRally < RotarySlotArrivedMeters && aircraft.speed < RotarySlotArrivedSpeed;
        if (!mission.AtRally && arrived)
        {
            mission.AtRally = true;
            flight.FirstArrivalAt ??= now;
            CommanderPlugin.Log.LogInfo(
                $"{CommanderGameAccess.GetUnitLabel(aircraft)} is at its rally point, flight member {mission.FlightSlot + 1} of {flight.Size}.");
        }

        if (!flight.TimeOverTarget.HasValue)
        {
            if (!mission.AtRally)
            {
                return true;
            }

            int atRally = 0;
            float slowest = 0f;
            foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
            {
                CargoMission other = entry.Value;
                if (ReferenceEquals(other.Flight, flight) && entry.Key != null && !entry.Key.disabled && !other.Cancelled && other.AtRally)
                {
                    atRally++;
                    slowest = Mathf.Max(slowest, GetSecondsToDrop(entry.Key, other));
                }
            }

            // The wait restarts when a member launches: members from one field now go one at a time.
            if (atRally < flight.Size && now - Mathf.Max(flight.FirstArrivalAt!.Value, flight.LastJoinedAt) < RallyTimeoutSeconds)
            {
                return true;
            }

            // Helicopters wait side by side on their spots, the same way from the zone, so they all go
            // at once. The arrival estimate is for aeroplanes circling at speed: from a hover it read
            // the hold speed and kept one Tarantula waiting 380 s for a 60 s flight.
            flight.TimeOverTarget = mission.FixedWing ? now + slowest : now;
            CommanderPlugin.Log.LogInfo(
                $"Transport flight of {flight.Size} goes with {atRally} at the rally, over the zone in {slowest:0} s.");
        }

        // A member that is late (launched after the flight went) is past the time already and goes now.
        if (now + GetSecondsToDrop(aircraft, mission) < flight.TimeOverTarget.Value)
        {
            return true;
        }

        mission.FlightReleased = true;
        if (mission.FixedWing)
        {
            HoldFixedWingHeight(aircraft, mission, mission.TerrainClearanceMeters);
            SteerFixedWingToLz(aircraft, mission);
        }

        return false;
    }

    /// <summary>Several runs launched as one: what they share is when to go.</summary>
    private sealed class TransportFlight
    {
        internal TransportFlight(int size)
        {
            Size = size;
        }

        internal int Size { get; set; }

        /// <summary>Members that have launched; the rest of <see cref="Size"/> are still to come.</summary>
        internal int Joined { get; set; }

        /// <summary>When the latest member launched.</summary>
        internal float LastJoinedAt { get; set; }

        /// <summary>Where every member forms up, set by the first to join.</summary>
        internal GlobalPosition? RallyPoint { get; set; }

        internal float? FirstArrivalAt { get; set; }

        /// <summary>When the flight is due over the zone, set once it leaves the rally.</summary>
        internal float? TimeOverTarget { get; set; }
    }
}
