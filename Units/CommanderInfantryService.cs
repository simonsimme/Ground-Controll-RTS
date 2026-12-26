using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NuclearOption.SavedMission;
using RoadPathfinding;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Units that walk. The base game has none, so they come from another mod as a
/// <c>GroundVehicle</c> with its own feet, and everything here keeps them out of a convoy's way:
/// routes run beside the road, nobody stops on one, and ROADS OFF and a move order mean what they
/// mean for a vehicle. What the other mod is called is known here and nowhere else.
/// </summary>
internal sealed partial class CommanderInfantryService : ICommanderTickPersistent, ICommanderResetSession
{
    internal const string InfantryPluginId = "leo.no.infantry";

    /// <summary>From the road's centre line to the middle of a squad: half a road plus half a squad's
    /// width. The road data has no width, so tune this by eye if soldiers still walk on the edge.</summary>
    internal const float BesideRoadMeters = 13f;

    /// <summary>A squad standing nearer the centre line than this is in the way.</summary>
    private const float OnRoadMeters = 9f;

    /// <summary>More than this up or down beside the road is a bridge, a cutting or a roof.</summary>
    private const float MaxVergeStepMeters = 4f;

    private const float SweepSeconds = 4f;
    private const float RetryMeters = 5f;

    private static readonly Dictionary<UnitDefinition, bool> OnFoot = new();

    /// <summary>By store, the prefab or the one aboard: the TRANSPORT window asks for every seat on every draw.</summary>
    private static readonly Dictionary<MountedUnit, bool> Parachutes = new();

    /// <summary>Seats one squad takes, by its vehicle definition; 0 for anything that is not a squad.</summary>
    private static readonly Dictionary<UnitDefinition, int> SquadSeats = new();
    private static readonly ConditionalWeakTable<PathfindingAgent, VergeRoute> Routes = new();

    private static readonly AccessTools.FieldRef<PathfindingAgent, Unit> AgentUnit =
        AccessTools.FieldRefAccess<PathfindingAgent, Unit>("unit");

    private static readonly AccessTools.FieldRef<PathfindingAgent, List<GlobalPosition>> AgentWaypoints =
        AccessTools.FieldRefAccess<PathfindingAgent, List<GlobalPosition>>("waypoints");

    private static Type? squadType;
    private static FieldInfo? squadMode;
    private static FieldInfo? squadVehicle;
    private static FieldInfo? routeConnecting;
    private static FieldInfo[] busyFields = Array.Empty<FieldInfo>();
    private static FieldInfo? squadHasDestination;
    private static FieldInfo? squadBlockedRetryAt;
    private static FieldInfo? squadEditorHold;
    private static MethodInfo? walkTo;
    private static MethodInfo? parachutesAvailable;
    private static MethodInfo? ropesOccupied;
    private static MethodInfo? squadSpec;
    private static MethodInfo? squadSpaces;
    private static MethodInfo? loadoutBays;
    private static MethodInfo? maxInfantry;
    private static Type? droneRackType;
    private static MethodInfo? launchDrone;

    /// <summary>Where a squad stood when it was last told to step aside, so one that cannot is not asked for ever.</summary>
    private readonly Dictionary<Unit, GlobalPosition> steppedAside = new();
    private float nextSweepAt;

    public void ResetSession()
    {
        steppedAside.Clear();
        Exits.Clear();
        Parachutes.Clear();
    }

    /// <summary>
    /// Squads end up standing on roads without any order of ours: off an aircraft or a truck, under a
    /// parachute, or at the end of an order the infantry mod gave itself. Each is sent to the verge.
    /// </summary>
    public void TickPersistent()
    {
        if (walkTo == null || CommanderNetwork.IsGuest)
        {
            return;
        }

        TickDepotExits();
        if (!CommanderScheduler.IsDue(ref nextSweepAt, SweepSeconds))
        {
            return;
        }

        for (int i = 0; i < UnitRegistry.allUnits.Count; i++)
        {
            Unit unit = UnitRegistry.allUnits[i];
            if (!IsOnFoot(unit) || unit.disabled || !unit.IsServer)
            {
                continue;
            }

            GlobalPosition here = unit.GlobalPosition();
            if (!CommanderBuildPreview.IsOnLevelRoad(here, OnRoadMeters)
                || (steppedAside.TryGetValue(unit, out GlobalPosition last)
                    && CommanderGameAccess.ApproximatelyEqual(last, here, RetryMeters))
                || !IsStandingIdle(unit))
            {
                continue;
            }

            steppedAside[unit] = here;
            GlobalPosition verge = StepOffRoad(here, here);
            if (!CommanderGameAccess.ApproximatelyEqual(verge, here, 1f))
            {
                // Not a player order and not a road route: "coverApproach" is the mod's plain short walk.
                walkTo.Invoke(null, new object[] { unit.GetComponent(squadType!), verge, false, false, false, true });
            }
        }
    }

    /// <summary>Hooks the infantry mod if it is installed. Every piece is optional: a renamed method costs that one behaviour.</summary>
    internal static void Install(Harmony harmony)
    {
        if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(InfantryPluginId, out BepInEx.PluginInfo info) || info.Instance == null)
        {
            return;
        }

        Assembly mod = info.Instance.GetType().Assembly;
        squadType = mod.GetType("NOInfantry.Squads.Squad");
        if (squadType == null)
        {
            CommanderPlugin.Log.LogWarning("Infantry mod found, but not its squads; infantry gets ordinary vehicle orders.");
            return;
        }

        squadMode = Field(squadType, "Mode");
        squadVehicle = Field(squadType, "Vehicle");
        squadHasDestination = Field(squadType, "HasDestination");
        squadBlockedRetryAt = Field(squadType, "BlockedRetryAt");
        squadEditorHold = Field(squadType, "EditorHold");
        List<FieldInfo> busy = new();
        foreach (string name in new[] { "ShelterSlots", "GroundPickupCarrier", "ChargeOrder", "Engagement" })
        {
            if (Field(squadType, name) is FieldInfo field)
            {
                busy.Add(field);
            }
        }

        busyFields = busy.ToArray();
        Type? movement = mod.GetType("NOInfantry.Squads.GroundMovement");
        walkTo = movement == null ? null : AccessTools.Method(movement, "SetDestination");
        if (walkTo?.GetParameters().Length != 6)
        {
            walkTo = null;
        }

        InstallDepotExit(mod);
        Type? surface = mod.GetType("NOInfantry.Squads.WalkSurface");
        foreach (string name in new[] { "Free", "StepClear", "Segment" })
        {
            Hook(harmony, surface, name, nameof(CommanderInfantryPatches.WallPrefix), prefix: true, argument: "owner");
        }

        Type? route = mod.GetType("NOInfantry.Squads.RoadRoute");
        routeConnecting = route == null ? null : Field(route, "connecting");
        Hook(harmony, route, "Create", nameof(CommanderInfantryPatches.OffRoadPrefix), prefix: true);
        Hook(harmony, route, "ProbeReachable", nameof(CommanderInfantryPatches.OffRoadPrefix), prefix: true);
        Hook(harmony, route, "Rebuild", nameof(CommanderInfantryPatches.RebuildPostfix), prefix: false, parameters: 3);
        Hook(harmony, route, "InsideCorridor", nameof(CommanderInfantryPatches.CorridorPrefix), prefix: true);
        Hook(harmony, mod.GetType("NOInfantry.Squads.InfantryCombat"), "ReactAlongManualRoute", nameof(CommanderInfantryPatches.CoverPausePrefix), prefix: true);
        Type? boat = mod.GetType("NOInfantry.Squads.RhibCargo");
        Hook(harmony, boat, "Update", nameof(CommanderInfantryPatches.BoatWaitPrefix), prefix: true);
        Hook(harmony, boat, "Update", nameof(CommanderInfantryPatches.BoatSlidePostfix), prefix: false);
        Hook(harmony, mod.GetType("NOInfantry.Squads.RhibPolicy"), "Release", nameof(CommanderInfantryPatches.BoatGapPrefix), prefix: true, argument: "rampGap");
        parachutesAvailable = mod.GetType("NOInfantry.Squads.ParachuteKit")?.GetMethod(
            "Available", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(MountedUnit) }, null);
        ropesOccupied = mod.GetType("NOInfantry.Squads.PhysicalRopes")?.GetMethod(
            "Occupied", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(Aircraft) }, null);
        InstallSeats(mod);
        droneRackType = mod.GetType("NOInfantry.Squads.ReconDroneRack");
        launchDrone = droneRackType == null ? null : AccessTools.Method(droneRackType, "Launch");
        if (launchDrone?.GetParameters().Length != 3)
        {
            launchDrone = null;
            CommanderPlugin.Log.LogWarning("Infantry mod has no recon drone launch this mod knows; FIRE cannot launch its drones.");
        }

        CommanderPlugin.Log.LogInfo($"Infantry mod {info.Metadata.Version} found: squads walk beside roads and take ROADS and move orders.");
    }

    internal static GroundVehicle? VehicleOf(object squad)
    {
        return squadVehicle?.GetValue(squad) as GroundVehicle;
    }

    /// <summary>A route starts with a walk to the middle of the road; the first point beside it will do.</summary>
    internal static void SkipWalkOntoRoad(object route)
    {
        routeConnecting?.SetValue(route, false);
    }

    internal static bool IsOnFoot(Unit? unit)
    {
        if (squadType == null || unit is not GroundVehicle || unit.definition == null)
        {
            return false;
        }

        if (!OnFoot.TryGetValue(unit.definition, out bool onFoot))
        {
            onFoot = unit.GetComponent(squadType) != null;
            OnFoot[unit.definition] = onFoot;
        }

        return onFoot;
    }

    /// <summary>True while soldiers are still walking down the ramp, or on a rope or parachute: the aircraft must not lift off.</summary>
    internal static bool IsLeavingAircraft(Unit unit)
    {
        return IsOnFoot(unit)
            && !unit.disabled
            && squadMode?.GetValue(unit.GetComponent(squadType!))?.ToString() is "Deploying" or "Paradropping";
    }

    /// <summary>Paratroopers always, any other squad only in its seat option with chutes. True when the mod cannot be asked.</summary>
    internal static bool HasParachutes(MountedUnit squad)
    {
        if (!Parachutes.TryGetValue(squad, out bool available))
        {
            available = parachutesAvailable?.Invoke(null, new object[] { squad }) is not false;
            Parachutes[squad] = available;
        }

        return available;
    }

    /// <summary>How many of the aircraft's seats one squad takes (a motorbike takes several); 0 for any other load.</summary>
    internal static int GetSquadSeats(WeaponMount? mount)
    {
        MountedUnit? cargo = mount?.prefab != null ? mount.prefab.GetComponentInChildren<MountedUnit>(true) : null;
        if (squadSpaces == null || cargo == null || cargo.definition == null)
        {
            return 0;
        }

        if (!SquadSeats.TryGetValue(cargo.definition, out int seats))
        {
            Component? squad = cargo.definition.unitPrefab != null ? cargo.definition.unitPrefab.GetComponent(squadType!) : null;
            seats = squad != null ? (int)squadSpaces.Invoke(null, new[] { squadSpec!.Invoke(squad, null) }) : 0;
            SquadSeats[cargo.definition] = seats;
        }

        return seats;
    }

    /// <summary>
    /// Seats the squads in a loadout take and seats the aircraft has beside its other cargo. The mod
    /// adds far more squad slots than seats and empties every slot past the limit when the aircraft
    /// spawns, with a log line and nothing on screen. False when the mod cannot be asked.
    /// </summary>
    internal static bool TryGetSeats(Aircraft? aircraft, Loadout loadout, out int taken, out int seats)
    {
        taken = 0;
        seats = 0;
        if (maxInfantry == null || aircraft == null)
        {
            return false;
        }

        for (int i = 0; i < loadout.mounts.Count; i++)
        {
            taken += GetSquadSeats(loadout.WeaponAt(i));
        }

        try
        {
            seats = (int)maxInfantry.Invoke(null, new[] { aircraft, loadoutBays!.Invoke(null, new object[] { aircraft, loadout }) });
            return true;
        }
        catch (TargetInvocationException)
        {
            // The mod throws for a cabin it cannot measure; its own check at spawn still applies.
            return false;
        }
    }

    /// <summary>The mod's own rule: side doors with rope mounts, which only these two airframes have.</summary>
    internal static bool CanRopeFrom(AircraftDefinition definition)
    {
        string name = definition.unitName ?? string.Empty;
        return ropesOccupied != null
            && (name.IndexOf("Ibis", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Tarantula", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    /// <summary>True while soldiers wait for, or are on, this aircraft's ropes: it must hold its hover.</summary>
    internal static bool IsRoping(Aircraft aircraft)
    {
        return ropesOccupied?.Invoke(null, new object[] { aircraft }) is true;
    }

    /// <summary>The mod's recon drone pod, bay or pallet: launched to look, so it never needs a target.</summary>
    internal static bool IsDroneRack(WeaponStation station)
    {
        return launchDrone != null
            && station.Weapons.Count > 0
            && station.Weapons[0] != null
            && droneRackType!.IsInstanceOfType(station.Weapons[0]);
    }

    /// <summary>
    /// Launches a recon drone through the mod's own call. <c>WeaponManager.Fire</c> will not do: the
    /// mod blocks it for these racks on every aircraft but the one the local player is flying.
    /// </summary>
    internal static bool TryLaunchDrone(Aircraft aircraft, WeaponStation station, out string failure)
    {
        int before = station.Ammo;
        string answer = launchDrone!.Invoke(null, new object?[] { aircraft, aircraft.weaponStations.IndexOf(station), null }) as string ?? string.Empty;

        // The answer is a sentence for the pilot either way. A pod spends its round at once; a bay or
        // pallet only starts opening its doors, and says so.
        bool launched = station.Ammo < before || answer.StartsWith("Opening the", StringComparison.Ordinal);
        failure = launched ? string.Empty : "CANNOT FIRE: " + answer.TrimEnd('.').ToUpperInvariant();
        return launched;
    }

    /// <summary>A point on a road, moved to the side of it the unit is on. Anything else comes back as it was.</summary>
    internal static GlobalPosition StepOffRoad(GlobalPosition point, GlobalPosition from)
    {
        if (!CommanderBuildPreview.IsOnLevelRoad(point, OnRoadMeters)
            || !TryGetNearestRoad(point, out GlobalPosition onRoad, out Vector3 along))
        {
            return point;
        }

        float side = SideOf(from, onRoad, along);
        Vector3 right = Right(along);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            // Near side, far side, then both again further out, which clears a junction.
            float meters = (attempt < 2 ? BesideRoadMeters : BesideRoadMeters * 1.7f) * (attempt % 2 == 0 ? side : -side);
            if (TryGetVerge(onRoad, right * meters, out GlobalPosition verge)
                && !CommanderBuildPreview.IsOnLevelRoad(verge, OnRoadMeters))
            {
                return verge;
            }
        }

        return point;
    }

    /// <summary>Moves a new road path of a walking unit off to the side it is standing on.</summary>
    internal static void ShiftNewPath(PathfindingAgent agent)
    {
        if (squadType == null || !IsOnFoot(AgentUnit(agent)))
        {
            return;
        }

        Routes.Remove(agent);
        List<GlobalPosition> waypoints = AgentWaypoints(agent);
        if (waypoints.Count == 0)
        {
            return;
        }

        GlobalPosition here = AgentUnit(agent).GlobalPosition();
        Vector3 along = waypoints.Count > 1 ? Flat(waypoints[1] - waypoints[0]) : Flat(waypoints[0] - here);
        VergeRoute route = new() { Side = SideOf(here, waypoints[0], along), Last = here };
        Routes.Add(agent, route);
        Shift(waypoints, route);
    }

    /// <summary>The same for the points the game adds as the unit gets further along a long path.</summary>
    internal static void ShiftNextPoints(PathfindingAgent agent, List<GlobalPosition> points)
    {
        if (squadType != null && Routes.TryGetValue(agent, out VergeRoute route))
        {
            Shift(points, route);
        }
    }

    /// <summary>
    /// How far to step from a road point so the line stays <paramref name="meters"/> to the
    /// right (left when negative) of a road that bends there.
    /// </summary>
    internal static Vector3 BendOffset(Vector3 arriving, Vector3 leaving, float meters)
    {
        Vector3 before = Flat(arriving).normalized;
        Vector3 after = Flat(leaving).normalized;
        if (before == Vector3.zero)
        {
            before = after;
        }

        if (after == Vector3.zero)
        {
            after = before;
        }

        Vector3 middle = (Right(before) + Right(after)).normalized;
        if (middle == Vector3.zero)
        {
            middle = Right(before);
        }

        // The corner of the offset line is further out than its sides; capped on a hairpin.
        return middle * (meters / Mathf.Max(Vector3.Dot(middle, Right(before)), 0.6f));
    }

    internal static void SelfCheck()
    {
        Vector3 straight = BendOffset(Vector3.forward * 30f, Vector3.forward * 5f, 10f);
        Vector3 corner = BendOffset(Vector3.forward * 30f, Vector3.right * 30f, 10f);
        Vector3 end = BendOffset(Vector3.forward * 30f, Vector3.zero, -10f);
        if ((straight - (Vector3.right * 10f)).magnitude > 0.01f
            || (corner - new Vector3(10f, 0f, -10f)).magnitude > 0.01f
            || (end - (Vector3.left * 10f)).magnitude > 0.01f)
        {
            CommanderPlugin.Log.LogError($"Infantry road offset self-check failed: {straight}, {corner}, {end}.");
        }
    }

    private static void InstallSeats(Assembly mod)
    {
        const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        squadSpec = AccessTools.PropertyGetter(squadType, "Spec");
        squadSpaces = squadSpec == null ? null : mod.GetType("NOInfantry.Squads.Motorbikes")?.GetMethod("Spaces", AnyStatic, null, new[] { squadSpec.ReturnType }, null);
        Type? occupancy = mod.GetType("NOInfantry.Squads.CargoBayOccupancy");
        loadoutBays = occupancy?.GetMethod("ForLoadout", AnyStatic, null, new[] { typeof(Aircraft), typeof(Loadout) }, null);
        maxInfantry = loadoutBays == null || squadSpaces == null
            ? null
            : occupancy!.GetMethod("MaxInfantry", AnyStatic, null, new[] { typeof(Aircraft), loadoutBays.ReturnType }, null);
        if (maxInfantry == null)
        {
            CommanderPlugin.Log.LogWarning("Infantry mod has no seat count this mod knows; the TRANSPORT window cannot show how many squads fit.");
        }
    }

    private static FieldInfo? Field(Type type, string name)
    {
        return AccessTools.DeclaredField(type, name);
    }

    private static void Hook(Harmony harmony, Type? type, string name, string patch, bool prefix, int parameters = -1, string? argument = null)
    {
        MethodInfo? target = type == null
            ? null
            : AccessTools.GetDeclaredMethods(type).Find(method => method.Name == name
                && (parameters < 0 || method.GetParameters().Length == parameters)
                && (argument == null || Array.Exists(method.GetParameters(), parameter => parameter.Name == argument)));
        if (target == null)
        {
            CommanderPlugin.Log.LogWarning($"Infantry mod has no {type?.Name ?? "type for"} {name}; that behaviour stays its own.");
            return;
        }

        HarmonyMethod ours = new(typeof(CommanderInfantryPatches), patch);
        harmony.Patch(target, prefix ? ours : null, prefix ? null : ours);
    }

    private static bool IsStandingIdle(Unit unit)
    {
        Component squad = unit.GetComponent(squadType!);
        if (squadMode?.GetValue(squad)?.ToString() != "Ground"
            || squadHasDestination?.GetValue(squad) is not false
            || squadBlockedRetryAt?.GetValue(squad) is > 0f
            || squadEditorHold?.GetValue(squad) is true)
        {
            return false;
        }

        for (int i = 0; i < busyFields.Length; i++)
        {
            object? value = busyFields[i].GetValue(squad);
            if (value is UnityEngine.Object alive ? alive != null : value != null)
            {
                return false;
            }
        }

        return true;
    }

    private static void Shift(List<GlobalPosition> points, VergeRoute route)
    {
        for (int i = 0; i < points.Count; i++)
        {
            GlobalPosition at = points[i];

            // The path's first leg is the walk up to the road, which says nothing about the road.
            Vector3 arriving = route.OnRoad ? at - route.Last : Vector3.zero;
            Vector3 leaving = i + 1 < points.Count ? points[i + 1] - at : Vector3.zero;
            if (Flat(arriving).sqrMagnitude < 0.25f && Flat(leaving).sqrMagnitude < 0.25f)
            {
                arriving = route.Along;
            }

            route.Last = at;
            route.OnRoad = true;
            route.Along = Flat(leaving).sqrMagnitude >= 0.25f ? leaving : arriving;
            if (TryGetVerge(at, BendOffset(arriving, leaving, BesideRoadMeters * route.Side), out GlobalPosition verge))
            {
                points[i] = verge;
            }
        }
    }

    /// <summary>False where there is no verge to walk on: a bridge, water, a cutting, a house. The road it is, there.</summary>
    private static bool TryGetVerge(GlobalPosition road, Vector3 offset, out GlobalPosition verge)
    {
        verge = road + offset;
        if (!PathfindingAgent.RaycastTerrain(road, out RaycastHit roadHit)
            || !PathfindingAgent.RaycastTerrain(verge, out RaycastHit hit)
            || Mathf.Abs(hit.point.y - roadHit.point.y) > MaxVergeStepMeters
            || hit.point.y < Datum.LocalSeaY)
        {
            return false;
        }

        verge = hit.point.ToGlobalPosition();
        return true;
    }

    private static bool TryGetNearestRoad(GlobalPosition point, out GlobalPosition nearest, out Vector3 along)
    {
        nearest = default;
        along = default;
        RoadNetwork? network = NetworkSceneSingleton<LevelInfo>.i?.roadNetwork;
        float best = float.MaxValue;
        for (int r = 0; network != null && r < network.roads.Count; r++)
        {
            List<GlobalPosition> points = network.roads[r].points;
            for (int i = 1; i < points.Count; i++)
            {
                float distance = CommanderBuildPreview.SegmentDistanceSquared(point, points[i - 1], points[i]);
                if (distance < best)
                {
                    best = distance;
                    along = Flat(points[i] - points[i - 1]);
                    float length = Mathf.Max(along.sqrMagnitude, 0.0001f);
                    nearest = points[i - 1]
                        + ((points[i] - points[i - 1]) * Mathf.Clamp01(Vector3.Dot(Flat(point - points[i - 1]), along) / length));
                }
            }
        }

        return best < float.MaxValue;
    }

    /// <summary>1 when the unit is on the right of the road or dead on it, -1 on the left.</summary>
    private static float SideOf(GlobalPosition unit, GlobalPosition onRoad, Vector3 along)
    {
        return Vector3.Dot(Flat(unit - onRoad), Right(along)) < -0.5f ? -1f : 1f;
    }

    private static Vector3 Right(Vector3 along)
    {
        return new Vector3(along.z, 0f, -along.x).normalized;
    }

    private static Vector3 Flat(Vector3 vector)
    {
        vector.y = 0f;
        return vector;
    }

    private sealed class VergeRoute
    {
        internal float Side { get; set; }

        /// <summary>The last point of the road itself, before it was moved.</summary>
        internal GlobalPosition Last { get; set; }

        internal Vector3 Along { get; set; }

        internal bool OnRoad { get; set; }
    }
}
