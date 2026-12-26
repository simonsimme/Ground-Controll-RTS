using System.Collections.Generic;
using NuclearOption.SavedMission;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The C-75 Mercator's jobs for the enemy commander. Every C-75 has its
/// takeoff boosters and a radar; the nose laser only goes on with a generator aboard.
/// <list type="bullet">
/// <item>RADAR: two generators and the radar, on a RADAR mission over the back line. One wanted, two at most.</item>
/// <item>AA LINE: 4 AFV6 AA and 2 LCV25 AA dropped along a line across the back line, held there.</item>
/// <item>CONVOY: one of three vehicle mixes dropped by a road as far toward the front as is safe, then sent on.</item>
/// <item>Q-4D: Hammerheads dropped over the back line, all air-to-air, all air-to-ground, or forward bay
/// air-to-air and rear air-to-ground. DEEP: one generator and Hammerheads in the rest, dropped
/// toward the front, air-to-air or air-to-ground.</item>
/// </list>
/// A C-75 is slow and has nothing to fight with, so every drop point is kept clear of the player's
/// known threats, and only the deep run goes past its own front base.
/// </summary>
internal sealed partial class CommanderEnemyCommanderService
{
    /// <summary>Cruise heights for the commander's C-75s.</summary>
    private const float MercatorRadarCruiseMeters = 7000f;
    private const float MercatorDropMinMeters = 3000f;
    private const float MercatorDropMaxMeters = 6000f;

    private const int MercatorRadarWanted = 1;
    private const int MercatorRadarMax = 2;

    /// <summary>A radar C-75 is only replaced this long after the last one went up: one was shot
    /// down three minutes after takeoff in the first Champions match, and it costs 500.</summary>
    private const float RadarRelaunchSeconds = 300f;

    /// <summary>The player needs this many aircraft up before a second radar C-75 is worth it.</summary>
    private const int SecondRadarPlayerAircraft = 6;

    private const float LineCooldownSeconds = 360f;
    private const float ConvoyDropCooldownSeconds = 300f;
    private const float DroneDropCooldownSeconds = 240f;
    private const int MaxAaLines = 2;
    private const float LineHalfLengthMeters = 1500f;

    /// <summary>How far behind its front base a commander with one base draws its back line.</summary>
    private const float SingleBaseBackLineMeters = 10000f;

    /// <summary>A convoy drop stops at the first road point this close to a known player threat.</summary>
    private const float ConvoyThreatMeters = 8000f;

    /// <summary>And never past this share of the road from its front base to the player's.</summary>
    private const float ConvoyMaxRoadShare = 0.6f;

    private const float DeepPushMeters = 8000f;
    private const float DeepThreatMeters = 12000f;
    private const float DropBackLineThreatMeters = 10000f;
    private const int MaxLiveHammerheads = 8;

    /// <summary>How long after a drop its landed units are looked for.</summary>
    private const float DropClaimSeconds = 600f;
    private const float DropClaimMeters = 2500f;

    /// <summary>A capture drop's loads come to rest 1.3-4 km from the point they were aimed at (the AA
    /// LINE match), and nothing else of the commander's stands at a neutral base to be claimed by mistake.</summary>
    private const float CaptureClaimMeters = 4500f;

    /// <summary>A capture drop flies up to 150 km out first: at a C-75's cruise that is past the
    /// ordinary claim window before anything has landed.</summary>
    private const float CaptureClaimSeconds = 1500f;

    /// <summary>Capture drops: one at a time per base, this far apart, loads per drop, and how clear of
    /// known threats the base must be.</summary>
    private const float CaptureDropCooldownSeconds = 120f;
    private const int CaptureDropLoads = 5;
    private const float CaptureThreatMeters = 6000f;

    private const string HammerheadName = "Q-4D Hammerhead";

    private static readonly string[] AaLineLoad = { "AFV6 AA", "AFV6 AA", "AFV6 AA", "AFV6 AA", "LCV25 AA", "LCV25 AA" };

    private static readonly (string Name, string[] Load)[] ConvoyPresets =
    {
        ("armoured spearhead", new[] { "Type-12 MBT", "Type-12 MBT", "AFV6 IFV", "AFV6 IFV", "AFV6 AA" }),
        ("anti-tank screen", new[] { "AFV6 AT", "AFV6 AT", "AFV6 AT", "AFV6 IFV", "LCV25 AA" }),
        ("mechanised infantry", new[] { "AFV6 APC", "AFV6 APC", "AFV6 IFV", "AFV6 IFV", "LCV25 AA" }),
    };

    /// <summary>Air defence a C-75 dropped in a line: kept on its spot, out of every ring and push.</summary>
    private static readonly HashSet<Unit> LineGuards = new();

    private static readonly List<RoadPathfinding.Node> ConvoyRoad = new();

    private readonly Dictionary<FactionHQ, MercatorState> mercatorStates = new();

    private enum DropKind
    {
        Line,
        Convoy,
        Drones,
        Capture,
    }

    private enum DroneFit
    {
        AirToAir,
        AirToGround,
        Mixed,
    }

    /// <summary>
    /// A drop's landed vehicles sit on hold where they came down. An AA line's stay so and are kept
    /// out of every ring and push; a convoy's are released and sent at the player's nearest base.
    /// </summary>
    private static void ClaimDroppedUnits(FactionHQ hq, FactionHQ localHq, MercatorState state)
    {
        LineGuards.RemoveWhere(static unit => unit == null || unit.disabled);
        state.Drops.RemoveAll(drop => Time.time > drop.Until);
        if (state.Drops.Count == 0 || CommanderBaseScope.UnitsOf(hq) == null)
        {
            return;
        }

        foreach (PersistentID id in CommanderBaseScope.UnitsOf(hq))
        {
            if (!id.TryGetUnit(out Unit unit) || unit is not GroundVehicle vehicle || vehicle.disabled
                || !vehicle.GetHoldPosition() || LineGuards.Contains(vehicle))
            {
                continue;
            }

            GlobalPosition at = vehicle.GlobalPosition();
            foreach (Drop drop in state.Drops)
            {
                if (DistanceToSegment(at, drop.From, drop.To) > (drop.Kind == DropKind.Capture ? CaptureClaimMeters : DropClaimMeters))
                {
                    continue;
                }

                if (drop.Kind == DropKind.Line)
                {
                    LineGuards.Add(vehicle);
                }
                else if (drop.Kind == DropKind.Capture && drop.Target != null)
                {
                    // Pinned like a capture squad: with playerCommand false CheckObstacles steers it at
                    // the nearest thing it sees and it leaves the ring it was dropped beside.
                    vehicle.SetHoldPosition(false);
                    vehicle.UnitCommand?.SetDestination(CommanderCaptureService.GetHoldPoint(drop.Target), playerCommand: true);
                    CommanderRepairService.KeepAtCommandedDestination(vehicle);
                    CommanderPlugin.Log.LogInfo(
                        $"Enemy commander ({hq.faction.name}) sends its airdropped {vehicle.definition.unitName} into "
                            + $"{CommanderCaptureService.GetAirbaseLabel(drop.Target)} to take it.");
                }
                else
                {
                    vehicle.SetHoldPosition(false);
                    GlobalPosition target = GetNearestBase(localHq, at) ?? at;
                    vehicle.UnitCommand?.SetDestination(target, playerCommand: false);
                    CommanderPlugin.Log.LogInfo(
                        $"Enemy commander ({hq.faction.name}) sends its airdropped {vehicle.definition.unitName} on toward the front.");
                }

                break;
            }
        }
    }

    /// <summary>The C-75 on radar watch circles the back line; a drop run is the cargo run's to fly.</summary>
    private static void TaskMercator(CommanderAirCommandService airCommand, FactionHQ hq, Aircraft aircraft, GlobalPosition playerBase)
    {
        if (!IsMercatorRadar(aircraft))
        {
            return;
        }

        GlobalPosition station = GetMercatorRadarStation(hq, playerBase);
        const CommanderAirCommandService.AirCommandMode mode = CommanderAirCommandService.AirCommandMode.AwacsJammer;
        if (airCommand.TryTaskAiAircraft(aircraft, mode, station, PicketStationRadiusMeters))
        {
            CommanderPlugin.Log.LogInfo(
                $"Enemy commander ({hq.faction.name}) put {CommanderGameAccess.GetUnitLabel(aircraft)} on radar watch over its back line. "
                    + $"Carrying: {DescribeStores(aircraft)}.");
        }
        else if (!airCommand.TryRelaunchIdleAiAircraft(aircraft, mode, station, PicketStationRadiusMeters))
        {
            airCommand.RetargetAiMission(aircraft, mode, station, PicketStationRadiusMeters);
        }
    }

    /// <summary>The back line, pushed out to <see cref="PicketSafeMeters"/> from the nearest known
    /// player threat, as the radar picket's station is.</summary>
    private static GlobalPosition GetMercatorRadarStation(FactionHQ hq, GlobalPosition playerBase)
    {
        GlobalPosition station = GetBackLine(hq, playerBase, out Vector3 towardFront);
        if (TryGetNearestThreat(hq, station, PicketSafeMeters, out GlobalPosition threat))
        {
            Vector3 push = station - threat;
            push.y = 0f;
            station = threat + ((push.sqrMagnitude < 1f ? -towardFront : push.normalized) * PicketSafeMeters);
        }

        return station;
    }

    /// <summary>Re-points every radar C-75 on the ten-second defence clock, beside the pickets.</summary>
    private static void SteerMercatorRadars(CommanderAirCommandService airCommand, FactionHQ hq, GlobalPosition playerBase)
    {
        foreach (Aircraft aircraft in EnumerateAircraft(hq))
        {
            if (CommanderSupplyHeliService.IsMercator(aircraft.definition) && IsMercatorRadar(aircraft))
            {
                airCommand.RetargetAiMission(
                    aircraft,
                    CommanderAirCommandService.AirCommandMode.AwacsJammer,
                    GetMercatorRadarStation(hq, playerBase),
                    PicketStationRadiusMeters);
            }
        }
    }

    /// <summary>The radar fit: nothing to drop aboard (no bay, no drop bay).</summary>
    private static bool IsMercatorRadar(Aircraft aircraft)
    {
        List<WeaponStation>? stations = aircraft.weaponStations;
        for (int i = 0; stations != null && i < stations.Count; i++)
        {
            if (stations[i] != null && (stations[i].Cargo || stations[i].WeaponInfo?.mountedUnit == true))
            {
                return false;
            }
        }

        return true;
    }

    private static int CountMercatorRadars(FactionHQ hq)
    {
        int count = 0;
        foreach (Aircraft aircraft in EnumerateAircraft(hq))
        {
            count += CommanderSupplyHeliService.IsMercator(aircraft.definition) && IsMercatorRadar(aircraft) ? 1 : 0;
        }

        return count;
    }

    private static int CountHammerheads(FactionHQ hq)
    {
        int count = 0;
        foreach (Aircraft aircraft in EnumerateAircraft(hq))
        {
            count += aircraft.definition.unitName == HammerheadName ? 1 : 0;
        }

        return count;
    }

    private static int CountLineGuards(FactionHQ hq)
    {
        int count = 0;
        foreach (Unit unit in LineGuards)
        {
            count += ReferenceEquals(unit.NetworkHQ, hq) ? 1 : 0;
        }

        return count;
    }

    /// <summary>
    /// Halfway between the base this commander holds nearest the player and the one furthest from
    /// them; with one base, <see cref="SingleBaseBackLineMeters"/> behind it.
    /// <paramref name="towardFront"/> is the level direction to the player's base.
    /// </summary>
    private static GlobalPosition GetBackLine(FactionHQ hq, GlobalPosition playerBase, out Vector3 towardFront)
    {
        GlobalPosition front = GetStagingBase(hq, playerBase) ?? CommanderCaptureService.GetTerritoryCenter(hq);
        GlobalPosition rear = front;
        float furthest = -1f;
        foreach (Airbase airbase in hq.GetAirbases())
        {
            if (airbase != null && !airbase.disabled && airbase.center != null
                && FastMath.Distance(airbase.center.GlobalPosition(), playerBase) is float distance && distance > furthest)
            {
                furthest = distance;
                rear = airbase.center.GlobalPosition();
            }
        }

        towardFront = playerBase - front;
        towardFront.y = 0f;
        towardFront = towardFront.sqrMagnitude < 1f ? Vector3.forward : towardFront.normalized;
        GlobalPosition point = FastMath.Distance(front, rear) < SingleBaseBackLineMeters
            ? front - (towardFront * SingleBaseBackLineMeters)
            : front + ((rear - front) * 0.5f);
        point = CommanderGameAccess.SnapToTerrain(point);
        return CommanderGameAccess.IsBelowSeaLevel(point) ? front : point;
    }

    /// <summary>
    /// Along the road from <paramref name="front"/> toward the player's base, the furthest point
    /// short of <see cref="ConvoyMaxRoadShare"/> of the way and before the first one near a known
    /// threat. One road search (~40 ms) per convoy drop, minutes apart. Straight line with no road.
    /// </summary>
    private static GlobalPosition GetConvoyDrop(FactionHQ hq, GlobalPosition front, GlobalPosition playerBase)
    {
        ConvoyRoad.Clear();
        RoadPathfinding.RoadNetwork? network = NetworkSceneSingleton<LevelInfo>.i?.roadNetwork;
        RoadPathfinder.PathfindResult result = RoadPathfinder.PathfindResult.NoNetwork;
        if (network != null)
        {
            RoadPathfinder.TryPathfind(network, front, playerBase, ConvoyRoad, out result);
        }

        float reach = FastMath.Distance(front, playerBase) * ConvoyMaxRoadShare;
        GlobalPosition best = front;
        int steps = result == RoadPathfinder.PathfindResult.Success ? ConvoyRoad.Count : 20;
        for (int i = 0; i < steps; i++)
        {
            GlobalPosition point = result == RoadPathfinder.PathfindResult.Success
                ? ConvoyRoad[i].position
                : CommanderGameAccess.SnapToTerrain(front + ((playerBase - front) * (i / 20f)));
            if (FastMath.Distance(front, point) > reach || TryGetNearestThreat(hq, point, ConvoyThreatMeters, out _))
            {
                break;
            }

            if (!CommanderGameAccess.IsBelowSeaLevel(point))
            {
                best = point;
            }
        }

        return best;
    }

    /// <summary>Armour on the player's side calls for the anti-tank screen, aircraft for the mix
    /// with an AFV6 AA, otherwise the three take turns.</summary>
    private static (string Name, string[] Load) PickConvoyPreset(MercatorState state, in ForceRead playerForce)
    {
        if (playerForce.Armour * 2 > playerForce.Ground && playerForce.Armour > 0)
        {
            return ConvoyPresets[1];
        }

        if (playerForce.Aircraft > 3)
        {
            return ConvoyPresets[0];
        }

        return ConvoyPresets[state.NextPreset++ % ConvoyPresets.Length];
    }

    private static List<UnitDefinition> Vehicles(string[] names)
    {
        List<UnitDefinition> list = new();
        foreach (string name in names)
        {
            VehicleDefinition? vehicle = Encyclopedia.i.vehicles.Find(d => d != null && d.unitPrefab != null && d.unitName == name);
            if (vehicle != null)
            {
                list.Add(vehicle);
            }
        }

        return list;
    }

    private static GlobalPosition? GetNearestBase(FactionHQ hq, GlobalPosition from)
    {
        GlobalPosition? best = null;
        float nearest = float.MaxValue;
        foreach (Airbase airbase in hq.GetAirbases())
        {
            if (airbase != null && !airbase.disabled && airbase.center != null
                && FastMath.Distance(airbase.center.GlobalPosition(), from) is float distance && distance < nearest)
            {
                nearest = distance;
                best = airbase.center.GlobalPosition();
            }
        }

        return best;
    }

    /// <summary>
    /// The neutral base nearest any base this commander holds that no capture drop of its own is
    /// already on and that has no known threat within <see cref="CaptureThreatMeters"/>.
    /// </summary>
    private static Airbase? PickAirliftTarget(FactionHQ hq, MercatorState state)
    {
        Airbase? best = null;
        float nearest = float.MaxValue;
        foreach (KeyValuePair<string, Airbase> entry in FactionRegistry.airbaseLookup)
        {
            Airbase airbase = entry.Value;
            if (!CommanderCaptureService.IsTakeable(airbase, hq) || airbase.CurrentHQ != null || HasCaptureDrop(state, airbase))
            {
                continue;
            }

            GlobalPosition at = airbase.center.GlobalPosition();
            float distance = GetNearestBase(hq, at) is GlobalPosition own ? FastMath.Distance(own, at) : float.MaxValue;
            if (distance >= nearest || TryGetNearestThreat(hq, at, CaptureThreatMeters, out _))
            {
                continue;
            }

            nearest = distance;
            best = airbase;
        }

        return best;
    }

    private static bool HasCaptureDrop(MercatorState state, Airbase airbase)
    {
        foreach (Drop drop in state.Drops)
        {
            if (drop.Kind == DropKind.Capture && ReferenceEquals(drop.Target, airbase))
            {
                return true;
            }
        }

        return false;
    }

    private static float DistanceToSegment(GlobalPosition point, GlobalPosition a, GlobalPosition b)
    {
        Vector3 ab = b - a;
        Vector3 ap = point - a;
        ab.y = 0f;
        ap.y = 0f;
        float t = ab.sqrMagnitude < 1f ? 0f : Mathf.Clamp01(Vector3.Dot(ap, ab) / ab.sqrMagnitude);
        Vector3 off = ap - (ab * t);
        return off.magnitude;
    }

    /// <summary>The roster's strongest capturer (an APC) in every load but one, which is the cheapest
    /// air defence on the roster, so the squad has something against the first helicopter.</summary>
    private List<UnitDefinition> BuildCaptureLoad()
    {
        VehicleDefinition? capturer = null;
        VehicleDefinition? cover = null;
        for (int i = 0; i < catalog.Count; i++)
        {
            VehicleDefinition definition = catalog[i];
            if (IsAirDefence(definition))
            {
                cover = cover == null || definition.value < cover.value ? definition : cover;
            }
            else if (definition.captureStrength > 0f && IsCombatVehicle(definition)
                && (capturer == null || definition.captureStrength > capturer.captureStrength))
            {
                capturer = definition;
            }
        }

        List<UnitDefinition> load = new();
        for (int i = 0; capturer != null && i < CaptureDropLoads; i++)
        {
            load.Add(i == CaptureDropLoads - 1 && cover != null ? cover : capturer);
        }

        return load;
    }

    /// <summary>
    /// One C-75 job a review at most, in order: radar watch, an AA line while the player flies,
    /// Q-4Ds while there is something for them, a convoy while the army may push. Returns what it spent.
    /// </summary>
    private float ReviewMercators(FactionHQ hq, FactionHQ localHq, float spendable, in ForceRead playerForce, bool armyHeld)
    {
        if (!mercatorStates.TryGetValue(hq, out MercatorState? state))
        {
            state = new MercatorState();
            mercatorStates[hq] = state;
        }

        ClaimDroppedUnits(hq, localHq, state);

        // From the game's list, as the TRANSPORT window finds it: no mission's supplies name the C-75,
        // so the air roster never holds it. A field that can launch it is still required below.
        AircraftDefinition? definition = Encyclopedia.i.aircraft.Find(static d => CommanderSupplyHeliService.IsMercator(d));
        if (definition == null || CountAirborne(hq) >= GetAirborneLimit())
        {
            return 0f;
        }

        if (!state.LoggedLayout)
        {
            state.LoggedLayout = true;
            CommanderPlugin.Log.LogInfo($"C-75 layout ({hq.faction.name}): {CommanderSupplyHeliService.DescribeMercatorSets(definition)}");
        }

        Airbase? airbase = PickLaunchField(hq, definition);
        if (airbase == null)
        {
            if (!state.LoggedNoField)
            {
                state.LoggedNoField = true;
                CommanderPlugin.Log.LogInfo($"Enemy commander ({hq.faction.name}) has no field that can launch a C-75 yet.");
            }

            return 0f;
        }

        GlobalPosition playerBase = GetStrikeTarget(localHq, hq);
        GlobalPosition backLine = GetBackLine(hq, playerBase, out Vector3 towardFront);
        int radars = CountMercatorRadars(hq);
        float now = Time.time;
        if ((radars < MercatorRadarWanted
            || (radars < MercatorRadarMax && playerForce.Aircraft >= SecondRadarPlayerAircraft))
            && now >= state.NextRadarAt)
        {
            Loadout? radarFit = CommanderSupplyHeliService.BuildMercatorLoadout(
                definition, airbase, hq, null, null, null, 2, false, out _, out string summary);
            if (radarFit != null
                && GetLaunchPrice(hq, definition) <= spendable
                && TryLaunchAirframe(hq, states[hq], airbase, definition, radarFit, $"C-75 RADAR, {summary}", out float cost))
            {
                state.NextRadarAt = now + RadarRelaunchSeconds;
                return cost;
            }

            // The radar comes first; the other jobs wait while it is saved for.
            return 0f;
        }

        // A neutral base far out is the C-75's to take: a convoy drives 80-260 km by road between
        // Team Duel Inverno's bases. Ahead of the line and the drones.
        if (now >= state.NextCaptureAt && !CommanderSettings.DisableCapture
            && PickAirliftTarget(hq, state) is Airbase captureTarget
            && BuildCaptureLoad() is { Count: > 0 } captureLoad)
        {
            GlobalPosition hold = CommanderCaptureService.GetHoldPoint(captureTarget);
            float spent = LaunchDrop(
                hq,
                state,
                definition,
                airbase,
                spendable,
                $"CAPTURE ({CommanderCaptureService.GetAirbaseLabel(captureTarget)})",
                captureLoad,
                null,
                null,
                0,
                false,
                new[] { hold },
                false,
                DropKind.Capture,
                captureTarget);
            if (spent > 0f)
            {
                state.NextCaptureAt = now + CaptureDropCooldownSeconds;
                return spent;
            }
        }

        if (playerForce.Aircraft > 0 && now >= state.NextLineAt && CountLineGuards(hq) < MaxAaLines * AaLineLoad.Length)
        {
            Vector3 across = Vector3.Cross(Vector3.up, towardFront).normalized * LineHalfLengthMeters;
            GlobalPosition a = CommanderGameAccess.SnapToTerrain(backLine - across);
            GlobalPosition b = CommanderGameAccess.SnapToTerrain(backLine + across);
            if (!CommanderGameAccess.IsBelowSeaLevel(a) && !CommanderGameAccess.IsBelowSeaLevel(b))
            {
                float spent = LaunchDrop(hq, state, definition, airbase, spendable, "AA LINE", Vehicles(AaLineLoad), null, null, 0, false, new[] { a, b }, true, DropKind.Line);
                if (spent > 0f)
                {
                    state.NextLineAt = now + LineCooldownSeconds;
                    return spent;
                }
            }
        }

        if (now >= state.NextDronesAt && CountHammerheads(hq) < MaxLiveHammerheads
            && (playerForce.Aircraft > 0 || playerForce.Ground > 0))
        {
            float spent = TryDropHammerheads(hq, state, definition, airbase, spendable, playerForce, playerBase, backLine);
            if (spent > 0f)
            {
                state.NextDronesAt = now + DroneDropCooldownSeconds;
                return spent;
            }
        }

        if (!armyHeld && now >= state.NextConvoyAt && spendable >= CommanderEconomyService.PriceOf(definition) && CommanderCaptureService.HasForwardBase(hq))
        {
            (string name, string[] load) = PickConvoyPreset(state, playerForce);
            GlobalPosition front = GetStagingBase(hq, playerBase) ?? backLine;
            GlobalPosition drop = GetConvoyDrop(hq, front, GetNearestBase(localHq, front) ?? playerBase);
            if (!CommanderGameAccess.IsBelowSeaLevel(drop))
            {
                float spent = LaunchDrop(hq, state, definition, airbase, spendable, $"CONVOY ({name})", Vehicles(load), null, null, 0, false, new[] { drop }, false, DropKind.Convoy);
                state.NextConvoyAt = spent > 0f ? now + ConvoyDropCooldownSeconds : state.NextConvoyAt;
                return spent;
            }
        }

        return 0f;
    }

    /// <summary>
    /// What the Q-4Ds are for decides the fit: air-to-air while the player has more aircraft up than
    /// this commander has fighters, air-to-ground while the player flies little or nothing, the mix
    /// in between. The deep run (air-to-air or air-to-ground only) goes when the ground past its
    /// front base is clear of known threats; otherwise they drop over the back line, the air-to-air
    /// ones toward the nearest known player threat and the air-to-ground ones toward the front.
    /// </summary>
    private float TryDropHammerheads(
        FactionHQ hq,
        MercatorState state,
        AircraftDefinition definition,
        Airbase airbase,
        float spendable,
        in ForceRead playerForce,
        GlobalPosition playerBase,
        GlobalPosition backLine)
    {
        int fighters = CountRole(hq, AirRole.Fighter);
        DroneFit fit = playerForce.Aircraft > fighters + 2 ? DroneFit.AirToAir
            : playerForce.Aircraft == 0 || fighters >= playerForce.Aircraft * 2 ? DroneFit.AirToGround
            : DroneFit.Mixed;
        if ((fit == DroneFit.AirToGround && playerForce.Ground == 0) || (fit == DroneFit.AirToAir && playerForce.Aircraft == 0))
        {
            return 0f;
        }

        GlobalPosition front = GetStagingBase(hq, playerBase) ?? backLine;
        Vector3 push = playerBase - front;
        push.y = 0f;
        GlobalPosition deep = CommanderGameAccess.SnapToTerrain(front + (push.normalized * Mathf.Min(DeepPushMeters, push.magnitude * 0.5f)));
        bool goDeep = fit != DroneFit.Mixed && !TryGetNearestThreat(hq, deep, DeepThreatMeters, out _);

        string key = fit == DroneFit.AirToGround ? CommanderSupplyHeliService.HammerheadAirToGround : CommanderSupplyHeliService.HammerheadAirToAir;
        string? forward = fit == DroneFit.Mixed ? CommanderSupplyHeliService.HammerheadAirToAir : key;
        string? rear = fit == DroneFit.Mixed ? CommanderSupplyHeliService.HammerheadAirToGround : key;
        GlobalPosition drop = goDeep ? deep : backLine;
        if (!goDeep && fit == DroneFit.AirToGround)
        {
            drop = CommanderGameAccess.SnapToTerrain(backLine + ((front - backLine) * 0.5f));
        }
        else if (!goDeep && fit == DroneFit.AirToAir && TryGetNearestThreat(hq, backLine, 60000f, out GlobalPosition air))
        {
            Vector3 toward = air - backLine;
            toward.y = 0f;
            drop = CommanderGameAccess.SnapToTerrain(backLine + (toward * 0.3f));
        }

        if (!goDeep && TryGetNearestThreat(hq, drop, DropBackLineThreatMeters, out _))
        {
            drop = backLine;
        }

        string job = $"{(goDeep ? "DEEP " : string.Empty)}Q-4D {fit}";
        return LaunchDrop(hq, state, definition, airbase, spendable, job, null, forward, rear, goDeep ? 1 : 0, goDeep, new[] { drop }, false, DropKind.Drones);
    }

    private float LaunchDrop(
        FactionHQ hq,
        MercatorState state,
        AircraftDefinition definition,
        Airbase airbase,
        float spendable,
        string job,
        List<UnitDefinition>? vehicles,
        string? forward,
        string? rear,
        int generators,
        bool generatorsFirst,
        GlobalPosition[] points,
        bool line,
        DropKind kind,
        Airbase? target = null)
    {
        CommanderSupplyHeliService? supply = CommanderSupplyHeliService.Instance;
        Loadout? loadout = CommanderSupplyHeliService.BuildMercatorLoadout(
            definition, airbase, hq, vehicles, forward, rear, generators, generatorsFirst, out int loads, out string summary);
        if (supply == null || loadout == null)
        {
            return 0f;
        }

        if (loads == 0)
        {
            CommanderPlugin.Log.LogInfo($"Enemy commander ({hq.faction.name}) could not fit a C-75 for {job}: {summary}.");
            return 0f;
        }

        // The run pays for the airframe and the bay; the stores (the Q-4Ds among them) are paid here.
        float munitions = CommanderAirCommandService.GetMunitionsCost(definition, loadout, hq);
        float total = munitions + CommanderSupplyHeliService.GetAiRunCost(hq, definition, loadout);
        if (total > spendable || total > hq.factionFunds)
        {
            if (state.LastDenial != job)
            {
                state.LastDenial = job;
                CommanderPlugin.Log.LogInfo($"Enemy commander ({hq.faction.name}) cannot afford a C-75 for {job} yet: {total:0} against {spendable:0}.");
            }

            return 0f;
        }

        string? result = supply.LaunchAiMercatorDrop(hq, definition, airbase, loadout, $"C-75 {job}", points, line);
        if (result != "launched")
        {
            CommanderPlugin.Log.LogInfo($"Enemy commander ({hq.faction.name}) could not launch a C-75 for {job}: {result ?? "field busy"}.");
            return 0f;
        }

        CommanderGameAccess.TrySpend(hq, munitions);
        lastLaunchTimes[airbase] = Time.timeSinceLevelLoad;
        if (kind != DropKind.Drones)
        {
            state.Drops.Add(new Drop(kind, points[0], points[points.Length - 1], Time.time + (kind == DropKind.Capture ? CaptureClaimSeconds : DropClaimSeconds), target));
        }

        TotalPurchases++;
        CommanderPlugin.Log.LogInfo(
            $"Enemy commander ({hq.faction.name}) launched a C-75 from {airbase.name} for {job}: {summary}, "
                + $"{loads} load(s) to drop {(line ? "along a line" : "at one point")} "
                + $"{FastMath.Distance(airbase.center.GlobalPosition(), points[0]) / 1000f:0} km out, cost {total:0}.");
        return total;
    }

    private readonly struct Drop
    {
        internal Drop(DropKind kind, GlobalPosition from, GlobalPosition to, float until, Airbase? target)
        {
            Kind = kind;
            From = from;
            To = to;
            Until = until;
            Target = target;
        }

        /// <summary>The base a capture drop is for.</summary>
        internal Airbase? Target { get; }

        internal DropKind Kind { get; }

        internal GlobalPosition From { get; }

        internal GlobalPosition To { get; }

        internal float Until { get; }
    }

    private sealed class MercatorState
    {
        internal float NextRadarAt { get; set; }

        internal float NextLineAt { get; set; }

        internal float NextConvoyAt { get; set; }

        internal float NextDronesAt { get; set; }

        internal float NextCaptureAt { get; set; }

        internal int NextPreset { get; set; }

        internal bool LoggedLayout { get; set; }

        internal bool LoggedNoField { get; set; }

        internal string LastDenial { get; set; } = string.Empty;

        internal List<Drop> Drops { get; } = new();
    }
}
