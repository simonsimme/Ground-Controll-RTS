using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Keeps a cargo helicopter off the ground on its way in. The base game's transport state flies a
/// landing profile meant for flat ground, see the two hooks below.
/// </summary>
internal sealed partial class CommanderSupplyHeliService
{
    /// <summary>
    /// Where <c>AIHeloTakeoffState</c> hands over to combat (radar altitude over 20 m). A refused
    /// handover returns before the state's <c>Hover</c> call, so holding past this leaves nothing
    /// flying the aircraft.
    /// </summary>
    private const float TakeoffStateExitMeters = 20f;

    private const float HoverObstacleClearanceMeters = 20f;
    private const float ClearanceFinalMeters = 40f;
    private const float ClearanceStepMeters = 20f;
    private const float CruiseLookAheadSeconds = 10f;

    /// <summary>About 6 deg across the airframe: at 12 deg a Tarantula unloaded, slid and rolled over.</summary>
    private const float LevelTolerancePerMeter = 0.1f;

    /// <summary>
    /// Extra height over anything static that is not terrain, e.g. wind turbine blades that probes
    /// can miss.
    /// </summary>
    private const float StructureMarginMeters = 30f;
    private const float ScanRadiusMeters = 10f;
    private const float HomeClearanceMeters = 45f;

    /// <summary>The touchdown spiral: 190 spots 11 m apart reach 150 m out.</summary>
    private const int TouchdownSpots = 190;
    private const int TouchdownSpotsPerPass = 32;
    private const float TouchdownSpotSpacingMeters = 11f;
    private const int MaxRejectedTouchdowns = 3;

    /// <summary>A landed run unloads only this close to its touchdown: an Ibis that bumped the ground on
    /// its way out put its cargo down 5.8 km from the LZ.</summary>
    private const float UnloadRadiusMeters = 60f;

    /// <summary>
    /// Flies a cargo run's helicopter in place of <c>AutopilotHelo.AutoAim</c>, out to the LZ down to the
    /// touchdown and home again (<see cref="CommanderHeloFlight"/>). False leaves it to the game.
    /// </summary>
    /// <param name="autopilot">The autopilot asked to fly.</param>
    /// <param name="steer">Where to head now: the next road point, or the goal.</param>
    /// <param name="goal">Where the state is going in the end.</param>
    /// <param name="altitudeHold">The height the state asked for.</param>
    internal static bool TryFlyRun(AutopilotHelo autopilot, GlobalPosition steer, GlobalPosition goal, float altitudeHold)
    {
        Aircraft? aircraft = autopilot.aircraft;
        if (Instance == null
            || Instance.assignedMissions.Count == 0
            || aircraft == null
            || aircraft.Player != null
            || aircraft.rb == null
            || aircraft.pilots == null
            || aircraft.pilots.Length == 0
            || !Instance.assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            || mission.FixedWing)
        {
            return false;
        }

        float cruise = Mathf.Max(
            aircraft.GetAircraftParameters().minimumRadarAlt,
            Mathf.Min(mission.TerrainClearanceMeters, CommanderAirCommandService.MaxHeloAltitudeMeters));
        bool direct = (steer - goal).sqrMagnitude < 1f;
        PilotBaseState state = aircraft.pilots[0].currentState;
        if (state is AIHeloLandingState)
        {
            // The state takes over from 200 m short of the pad.
            CommanderHeloFlight.Fly(autopilot, steer, CommanderHeloFlight.Leg.Transit(aircraft, Mathf.Max(altitudeHold, HomeClearanceMeters), steer.y, land: false, arriveMeters: direct ? 100f : 0f));
            return true;
        }

        // An ended run, until its landing approach starts 9 km out. Left to AutoAim, an Ibis taken over
        // at 61 m/s and 200 m after its last airdrop was in the ground 3 s later.
        if (state is AIHeloCombatState combat)
        {
            if (!CommanderAirCommandService.IsHeloInTransit(combat)
                || !(mission.Cancelled || (mission.ReleasedCargoCount > 0 && !HasDeployableCargo(aircraft))))
            {
                return false;
            }

            CommanderAirCommandService.HoldHeloAltitude(autopilot, ref altitudeHold);
            CommanderHeloFlight.Fly(autopilot, steer, CommanderHeloFlight.Leg.Transit(aircraft, Mathf.Max(altitudeHold, HomeClearanceMeters), steer.y, land: false));
            return true;
        }

        if (state is not AIHeloTransportState || !mission.TargetOverrideActive || mission.Cancelled)
        {
            return false;
        }

        if (IsHoldingForFlight(mission) || mission.Airdrop)
        {
            float height = mission.DropRunActive ? altitudeHold : Mathf.Max(altitudeHold, cruise);
            CommanderHeloFlight.Fly(autopilot, steer, CommanderHeloFlight.Leg.Transit(aircraft, height, steer.y, land: false));
            return true;
        }

        if (mission.FoundationSiteId >= 0)
        {
            cruise = Mathf.Max(cruise, mission.SteepLanding ? 100f : 60f);
        }

        // A raised deck is first reached and crossed above it; only then is it a place to land.
        bool overDeck = (mission.DepositSiteId >= 0 || mission.JacknifeSiteId >= 0) && !mission.PlatformApproachComplete;
        bool land = direct && !mission.RouteTransitActive && !overDeck;
        CommanderHeloFlight.Fly(autopilot, steer, CommanderHeloFlight.Leg.Transit(aircraft, overDeck && direct ? 20f : cruise, steer.y, land, hoverMeters: mission.Rope ? RopeHoverMeters : 0f));
        return true;
    }

    /// <summary>
    /// <c>AIHeloTransportState</c> cuts its terrain-following height to 30 % inside 1500 m of the
    /// touchdown and to nothing inside 200 m, a profile for flat ground. A cargo run keeps the full
    /// cruise clearance and holds it over the highest ground in the next 10 s of its track, since
    /// radar altitude alone reacts too late on steep slopes.
    /// </summary>
    internal static void HoldCargoRunCruiseClearance(Autopilot autopilot, GlobalPosition destination, ref float altitudeHold, bool followTerrain)
    {
        if (!followTerrain || autopilot is AutopilotHelo || !TryGetTransportRun(autopilot, out Aircraft? aircraft, out CargoMission? mission))
        {
            return;
        }

        altitudeHold = Mathf.Max(altitudeHold, aircraft!.definition.aircraftParameters.minimumRadarAlt);
        float lookAhead = Mathf.Max(aircraft.speed * CruiseLookAheadSeconds, 300f);
        float clearTop = GetClearTopY(aircraft, mission!, destination, lookAhead);
        if (clearTop > float.NegativeInfinity)
        {
            float groundBelow = aircraft.GlobalPosition().y - aircraft.radarAlt;
            altitudeHold = Mathf.Max(altitudeHold, clearTop - groundBelow + altitudeHold);
        }
    }

    /// <summary>
    /// Inside 300 m the transport state hovers at the touchdown's own height plus 20 m, straight
    /// through whatever stands between: a ridge, a treeline, a roof. The hover height is raised over
    /// the highest of those, so it still descends normally once the way to the point is clear.
    /// </summary>
    internal static void HoldCargoRunHoverClearance(Autopilot autopilot, GlobalPosition destination, ref float altitudeHold)
    {
        if (CommanderHeloFlight.Steering || !TryGetTransportRun(autopilot, out Aircraft? aircraft, out CargoMission? mission))
        {
            return;
        }

        float clearTop = GetClearTopY(aircraft!, mission!, destination, float.MaxValue);
        if (clearTop > float.NegativeInfinity)
        {
            altitudeHold = Mathf.Max(altitudeHold, clearTop + HoverObstacleClearanceMeters - destination.y);
        }
    }

    /// <summary>
    /// The transport state only unloads, and only counts down to its takeoff, below 2 m of radar
    /// altitude, so a helicopter set on unloading from the hover is run here: one load per
    /// <c>DeployNextAssignedCargo</c> call, as on the ground, then the base game's own takeoff once
    /// the last has cleared (the takeoff guard holds it in the state for 8 s after a release).
    /// </summary>
    internal static void TickHoverUnload(AIHeloTransportState state)
    {
        if (Instance == null
            || Instance.assignedMissions.Count == 0
            || AircraftField?.GetValue(state) is not Aircraft aircraft
            || !Instance.assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            || !(mission.HoverUnload || mission.Rope)
            || !mission.TargetOverrideActive
            || mission.Cancelled)
        {
            return;
        }

        if (mission.Rope)
        {
            Instance.TickRope(state, aircraft, mission);
            return;
        }

        if (HasDeployableCargo(aircraft) || mission.ReleasedCargoCount > mission.ActivatedCargoCount)
        {
            Instance.DeployNextAssignedCargo(state);
            return;
        }

        if (Time.timeSinceLevelLoad - mission.LastCargoReleasedAt > 9f
            && PilotField?.GetValue(state) is Pilot pilot
            && pilot.AIHeloTakeoffState != null)
        {
            mission.HoverUnload = false;
            pilot.SwitchState(pilot.AIHeloTakeoffState);
        }
    }

    internal static bool IsFootprintLevel(GlobalPosition center, float radius)
    {
        return IsLevelSpread(GetFootprintSpread(center, radius), radius);
    }

    private static bool IsLevelSpread(float spread, float radius)
    {
        return spread <= Mathf.Max(radius * LevelTolerancePerMeter, 0.75f);
    }

    /// <summary>Height difference between nine probes over the whole airframe; MaxValue off the map.</summary>
    private static float GetFootprintSpread(GlobalPosition center, float radius)
    {
        float low = float.MaxValue;
        float high = float.MinValue;
        Vector3 local = center.ToLocalPosition();
        for (int i = 0; i <= 8; i++)
        {
            Vector3 offset = i == 0 ? Vector3.zero : Quaternion.Euler(0f, i * 45f, 0f) * (Vector3.forward * radius);
            Vector3 sample = local + offset;
            sample.y = Datum.LocalSeaY + 5000f;
            if (!Physics.Raycast(sample, Vector3.down, out RaycastHit hit, 10000f, PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore))
            {
                return float.MaxValue;
            }

            low = Mathf.Min(low, hit.point.y);
            high = Mathf.Max(high, hit.point.y);
        }

        return high - low;
    }

    /// <summary>
    /// Finds the level spot nearest the LZ, walking a spiral outward from it <see cref="TouchdownSpotsPerPass"/>
    /// spots a pass. The game's own search takes random points and keeps whichever single probe reads
    /// flattest: it set Ibises down 60-140 m from the click, a wingtip on the slope, or on a hillside
    /// with level ground beside it. With nothing level in reach the flattest spot seen is used. A
    /// helicopter that comes to rest above its spot, which the probes can miss under trees or rocks, is
    /// sent on to the next one, and unloads from the hover after <see cref="MaxRejectedTouchdowns"/>.
    /// </summary>
    private static void FindLevelTouchdown(Aircraft aircraft, CargoMission mission)
    {
        if (mission.Touchdown is GlobalPosition current && IsRestingAbove(aircraft, mission, current) && !mission.HoverUnload)
        {
            mission.RejectedTouchdowns++;
            if (mission.RejectedTouchdowns > MaxRejectedTouchdowns || mission.TouchdownAttempts >= TouchdownSpots)
            {
                mission.HoverUnload = true;
                CommanderPlugin.Log.LogInfo(
                    $"{CommanderGameAccess.GetUnitLabel(aircraft)} found no level ground near its LZ; unloading from {aircraft.radarAlt:0} m up.");
                return;
            }

            CommanderPlugin.Log.LogInfo(
                $"{CommanderGameAccess.GetUnitLabel(aircraft)} is resting {aircraft.radarAlt:0} m up on its touchdown spot; looking for another.");
            mission.CheckedTouchdownLevel = false;
            mission.TouchdownSlope = float.MaxValue;
            mission.RestingPasses = 0;
        }

        FactionHQ? hq = aircraft.NetworkHQ;
        if (mission.CheckedTouchdownLevel || hq == null)
        {
            return;
        }

        float radius = Mathf.Max(aircraft.maxRadius, 4f);
        for (int i = 0; i < TouchdownSpotsPerPass && mission.TouchdownAttempts < TouchdownSpots; i++)
        {
            int index = mission.TouchdownAttempts++;
            Vector3 offset = Quaternion.Euler(0f, index * 137.5f, 0f) * (Vector3.forward * (TouchdownSpotSpacingMeters * Mathf.Sqrt(index)));
            Vector3 query = (mission.TouchdownCenter + offset).ToLocalPosition();
            query.y = Datum.LocalSeaY + 5000f;
            if (!Physics.Raycast(query, Vector3.down, out RaycastHit hit, 10000f, PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore)
                || WaterManager.IsUnderWater(hit.point))
            {
                continue;
            }

            GlobalPosition spot = hit.point.ToGlobalPosition();
            float spread = GetFootprintSpread(spot, radius);
            if (spread >= mission.TouchdownSlope || !hq.IsDropZoneClear(spot))
            {
                continue;
            }

            ReleaseTouchdown(aircraft, mission);
            mission.Touchdown = spot;
            mission.TouchdownSlope = spread;
            mission.CheckedTouchdown = spot;
            mission.CheckedTouchdownLevel = IsLevelSpread(spread, radius);
            hq.RegisterDropZone(spot);
            mission.TouchdownBooked = true;
            if (mission.CheckedTouchdownLevel)
            {
                return;
            }
        }
    }

    /// <summary>Two override passes (about 3 s) stopped right over the spot, unable to get lower.</summary>
    private static bool IsRestingAbove(Aircraft aircraft, CargoMission mission, GlobalPosition touchdown)
    {
        bool resting = aircraft.radarAlt > 2f
            && aircraft.radarAlt < 10f
            && aircraft.speed < 1.5f
            && CommanderGameAccess.HorizontalDistance(aircraft.transform.position, touchdown.ToLocalPosition()) < 30f;
        mission.RestingPasses = resting ? mission.RestingPasses + 1 : 0;
        return mission.RestingPasses >= 2;
    }

    private static bool TryGetTransportRun(Autopilot autopilot, out Aircraft? aircraft, out CargoMission? mission)
    {
        aircraft = autopilot.aircraft;
        mission = null;
        return Instance != null
            && Instance.assignedMissions.Count > 0
            && aircraft != null
            && Instance.assignedMissions.TryGetValue(aircraft, out mission)
            && mission.TargetOverrideActive
            && !mission.FixedWing
            && aircraft.pilots != null
            && aircraft.pilots.Length > 0
            && aircraft.pilots[0].currentState is AIHeloTransportState;
    }

    /// <summary>
    /// The highest static hit (terrain, buildings) every 20 m along the line toward the
    /// destination, up to <paramref name="maxDistance"/> and short of its last 40 m, refreshed five
    /// times a second. NegativeInfinity once only the final 40 m is left, so the descent onto the
    /// point is the base game's own. Cruise and hover never run in the same tick, so one cache serves both.
    /// </summary>
    private static float GetClearTopY(Aircraft aircraft, CargoMission mission, GlobalPosition destination, float maxDistance)
    {
        if (Time.time < mission.NextHoverClearanceAt)
        {
            return mission.HoverClearTopY;
        }

        mission.NextHoverClearanceAt = Time.time + 0.2f;
        Vector3 from = aircraft.transform.position;
        Vector3 flat = destination.ToLocalPosition() - from;
        flat.y = 0f;
        float length = Mathf.Min(flat.magnitude - ClearanceFinalMeters, maxDistance);
        float top = float.NegativeInfinity;
        if (length > 0f)
        {
            Vector3 step = flat.normalized;
            for (float d = 0f; d <= length; d += ClearanceStepMeters)
            {
                Vector3 sample = from + (step * d);
                sample.y = Datum.LocalSeaY + 5000f;

                // Ships too: off a carrier the cruise hold is radar altitude over the deck, under the
                // island, and Ibises flew into their own carrier (Leviathan, 2026-11-06).
                if (Physics.SphereCast(sample, ScanRadiusMeters, Vector3.down, out RaycastHit hit, 10000f, PhysicsLayers.StaticsMask | PhysicsLayers.ShipsMask, QueryTriggerInteraction.Ignore))
                {
                    bool terrain = GameAssets.i != null && hit.collider.sharedMaterial == GameAssets.i.terrainMaterial;
                    top = Mathf.Max(top, hit.point.ToGlobalPosition().y + (terrain ? 0f : StructureMarginMeters));
                }
            }
        }

        mission.HoverClearTopY = top;
        return top;
    }
}
