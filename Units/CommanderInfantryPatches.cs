using System.Collections.Generic;
using HarmonyLib;

namespace GroundControlRts;

/// <summary>The base-game half of <see cref="CommanderInfantryService"/>; the infantry mod's own
/// methods are hooked by its <c>Install</c>, because they may not be there.</summary>
[HarmonyPatch]
internal static class CommanderInfantryPatches
{
    /// <summary>ROADS OFF, or on the way out of a depot: with no road route the squad walks straight at the point.</summary>
    internal static bool OffRoadPrefix(object __0, ref object? __result)
    {
        GroundVehicle? vehicle = CommanderInfantryService.VehicleOf(__0);
        if (vehicle == null || (!CommanderDirectPathService.IsOffRoad(vehicle) && !CommanderInfantryService.IsLeavingDepot(vehicle)))
        {
            return true;
        }

        __result = null;
        return false;
    }

    /// <summary>
    /// A squad is wider than a depot door, so soldiers spawned against its walls and the mod found
    /// them no way out. On the way out nothing blocks them; the ground under them still counts.
    /// </summary>
    internal static bool WallPrefix(Unit owner, ref bool __result)
    {
        if (!CommanderInfantryService.WalksThroughWalls(owner))
        {
            return true;
        }

        __result = true;
        return false;
    }

    internal static void RebuildPostfix(object __instance)
    {
        CommanderInfantryService.SkipWalkOntoRoad(__instance);
    }

    /// <summary>The mod keeps a squad within a few metres of the centre line, which is what we are leaving.</summary>
    internal static bool CorridorPrefix(ref bool __result)
    {
        __result = true;
        return false;
    }

    /// <summary>
    /// A squad with an enemy in sight stops for up to 18 s of cover on a march, again and again. On an
    /// attack order that is sensible; on a plain move the player is getting it out of there.
    /// </summary>
    internal static bool CoverPausePrefix(object __0)
    {
        return CommanderMoveService.HasAttackOrder(CommanderInfantryService.VehicleOf(__0));
    }

    /// <summary>A boat on a cargo run waits as long as the run does; <paramref name="__state"/> is how far out it has slid.</summary>
    internal static void BoatWaitPrefix(MountedUnit __instance, ref float ___deadline, float ___travel, out float __state)
    {
        __state = ___travel;
        CommanderSupplyHeliService.KeepBoatWaiting(__instance, ref ___deadline);
    }

    internal static void BoatGapPrefix(ref float rampGap)
    {
        CommanderSupplyHeliService.AllowBoatRampGap(ref rampGap);
    }

    internal static void BoatSlidePostfix(MountedUnit __instance, ref float ___travel, float __state)
    {
        CommanderSupplyHeliService.SlowBoatSlide(__instance, __state, ref ___travel);
    }

    /// <summary>A player's order onto a road ends beside it. Ahead of the infantry mod's own prefix, which takes the order.</summary>
    [HarmonyPatch(typeof(GroundVehicle), "UnitCommand_ProcessSetDestination")]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    private static void DestinationPrefix(GroundVehicle __instance, ref UnitCommand.Command command)
    {
        if (command.FromPlayer && CommanderInfantryService.IsOnFoot(__instance))
        {
            command.position = CommanderInfantryService.StepOffRoad(command.position, __instance.GlobalPosition());
            CommanderInfantryService.HoldOrderInLane(__instance, ref command);
        }
    }

    [HarmonyPatch(typeof(PathfindingAgent), nameof(PathfindingAgent.Pathfind))]
    [HarmonyPostfix]
    private static void PathfindPostfix(PathfindingAgent __instance)
    {
        CommanderInfantryService.ShiftNewPath(__instance);
    }

    [HarmonyPatch(typeof(PathfindingAgent), "GetNextWaypoints")]
    [HarmonyPostfix]
    private static void NextWaypointsPostfix(PathfindingAgent __instance, List<GlobalPosition> __result)
    {
        CommanderInfantryService.ShiftNextPoints(__instance, __result);
    }
}
