using System.Collections.Generic;
using System.Reflection;
using NuclearOption.Networking;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Walks a new squad straight out of its depot. The depot's push does nothing to a squad (its body
/// is kinematic) and the infantry mod refuses the exit order, which no player gave, so squads stood
/// where they spawned and the rally or AUTO ATTACK order, given once a unit is out, never came.
/// </summary>
internal sealed partial class CommanderInfantryService
{
    private const float ExitTickSeconds = 0.5f;

    /// <summary>Past the end of the lane, so the squad is still walking when it counts as out.</summary>
    private const float ExitOvershootMeters = 8f;

    /// <summary>A 45 m lane takes about 15 s at the mod's own pace. A squad later than this takes its orders where it is.</summary>
    private const float ExitTimeoutSeconds = 60f;

    /// <summary>The last soldiers are still between the walls when the middle of the squad is out.</summary>
    private const float StragglerSeconds = 10f;

    private static readonly Dictionary<Unit, DepotExit> Exits = new();
    private static readonly List<Unit> FinishedExits = new();

    private static FieldInfo? squadInitialized;
    private static MethodInfo? captureGround;
    private static MethodInfo? snapToGround;
    private static MethodInfo? resetMembers;

    private float nextExitTickAt;

    /// <summary>Host, at spawn. False for anything that does not walk.</summary>
    internal static bool TryWalkOutOfDepot(GroundVehicle vehicle, Transform door, float laneMeters)
    {
        if (walkTo == null || !IsOnFoot(vehicle))
        {
            return false;
        }

        Vector3 rail = Flat(door.forward).normalized;
        GlobalPosition from = door.GlobalPosition();
        Exits[vehicle] = new DepotExit(from, rail, laneMeters, from + (rail * (laneMeters + ExitOvershootMeters)), Time.time);
        return true;
    }

    internal static bool IsLeavingDepot(Unit unit)
    {
        return Exits.Count > 0 && Exits.TryGetValue(unit, out DepotExit exit) && !exit.Out;
    }

    /// <summary>True while walls do not stop this unit, the last soldiers of a squad that is already out included.</summary>
    internal static bool WalksThroughWalls(Unit? owner)
    {
        return Exits.Count > 0 && owner is not null && Exits.ContainsKey(owner);
    }

    /// <summary>
    /// An order to a squad still in the lane is kept until it is out, and the squad goes on down the
    /// lane meanwhile: turned round between the walls it had no way to walk.
    /// </summary>
    internal static void HoldOrderInLane(Unit unit, ref UnitCommand.Command command)
    {
        if (IsLeavingDepot(unit))
        {
            DepotExit exit = Exits[unit];
            exit.Order = command.position;
            exit.OrderedBy = command.player;
            command.position = exit.End;
        }
    }

    /// <summary>
    /// After a teleport. The infantry mod keeps its own copy of where the squad and each soldier
    /// stand and puts them back there on the next physics step, unless it is told.
    /// </summary>
    internal static void SettleAfterTeleport(GroundVehicle vehicle)
    {
        if (!IsOnFoot(vehicle))
        {
            return;
        }

        object[] squad = { vehicle.GetComponent(squadType!) };
        captureGround?.Invoke(null, squad);
        snapToGround?.Invoke(null, squad);
        resetMembers?.Invoke(null, squad);
    }

    private static void InstallDepotExit(Assembly mod)
    {
        squadInitialized = Field(squadType!, "Initialized");
        captureGround = SquadMethod(mod, "GroundPose", "Capture");
        snapToGround = SquadMethod(mod, "GroundMovement", "Snap");
        resetMembers = SquadMethod(mod, "MemberNavigation", "Reset");
        if (captureGround == null || snapToGround == null || resetMembers == null)
        {
            CommanderPlugin.Log.LogWarning("Infantry mod changed how it keeps a squad's place; a squad stuck in a depot may not be moved out.");
        }
    }

    private static MethodInfo? SquadMethod(Assembly mod, string type, string name)
    {
        return mod.GetType("NOInfantry.Squads." + type)?.GetMethod(
            name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { squadType! }, null);
    }

    private void TickDepotExits()
    {
        if (Exits.Count == 0 || !CommanderScheduler.IsDue(ref nextExitTickAt, ExitTickSeconds))
        {
            return;
        }

        FinishedExits.Clear();
        foreach (KeyValuePair<Unit, DepotExit> entry in Exits)
        {
            Unit unit = entry.Key;
            DepotExit exit = entry.Value;
            if (unit == null || unit.disabled || (exit.Out && Time.time > exit.OutAt + StragglerSeconds))
            {
                FinishedExits.Add(unit!);
                continue;
            }

            Component squad = unit.GetComponent(squadType!);
            if (exit.Out || squadInitialized?.GetValue(squad) is false)
            {
                continue;
            }

            bool late = Time.time > exit.StartedAt + ExitTimeoutSeconds;
            if (late || Vector3.Dot(Flat(unit.GlobalPosition() - exit.Door), exit.Rail) > exit.LaneMeters)
            {
                exit.OutAt = Time.time;
                exit.Out = true;
                CommanderPlugin.Log.LogInfo(late
                    ? $"{unit.definition.unitName} did not get down its depot's exit lane in {ExitTimeoutSeconds:F0} s."
                    : $"{unit.definition.unitName} walked out of its depot in {Time.time - exit.StartedAt:F0} s.");
                if (exit.Order is GlobalPosition order)
                {
                    CommanderGameAccess.SetDestinationOnServer(unit, order, exit.OrderedBy);
                }
            }
            else if (squadHasDestination?.GetValue(squad) is false)
            {
                // "coverApproach" again: a plain straight walk, neither a player order nor a road route.
                walkTo!.Invoke(null, new object[] { squad, exit.End, false, false, false, true });
            }
        }

        for (int i = 0; i < FinishedExits.Count; i++)
        {
            Exits.Remove(FinishedExits[i]);
        }
    }

    private sealed class DepotExit
    {
        internal DepotExit(GlobalPosition door, Vector3 rail, float laneMeters, GlobalPosition end, float startedAt)
        {
            Door = door;
            Rail = rail;
            LaneMeters = laneMeters;
            End = end;
            StartedAt = startedAt;
        }

        internal GlobalPosition Door { get; }

        internal Vector3 Rail { get; }

        internal float LaneMeters { get; }

        internal GlobalPosition End { get; }

        internal float StartedAt { get; }

        internal bool Out { get; set; }

        internal float OutAt { get; set; }

        /// <summary>The last player order given on the way out.</summary>
        internal GlobalPosition? Order { get; set; }

        internal Player? OrderedBy { get; set; }
    }
}
