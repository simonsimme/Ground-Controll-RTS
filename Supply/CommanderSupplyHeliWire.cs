using System;
using System.Collections.Generic;

namespace GroundControlRts;

/// <summary>What a guest's transport carries, on the wire: one <c>load:pylon:key,key</c> token per
/// cargo bay at the end of the <c>cargo</c> verb, because a bay's mount key says nothing about its load.</summary>
internal sealed partial class CommanderSupplyHeliService
{
    private const string LoadTokenPrefix = "load:";

    /// <summary>Guest: the host's helicopter cargo runs, for the travel lines.</summary>
    private readonly Dictionary<Aircraft, List<GlobalPosition>> guestRoutes = new();
    private readonly List<GlobalPosition> drawnRoute = new();

    /// <summary>A guest's view of its side's runs, which are flown on the host. Empty on the host.</summary>
    private readonly Dictionary<Aircraft, RemoteRun> remoteRuns = new();
    private readonly List<GlobalPosition> lzScratch = new();

    internal static void SelfCheck()
    {
        // The escaping matters: a key with two spaces in it would read as a drop point.
        List<string> units = new() { "Truck1", "a b c", "x,y:z", "Truck1" };
        string[] args = { "cargo", "1 2 3", CargoLoadToken(12, units), "flight:1:2:0" };
        List<string> read = ReadCargoLoad(args, 12);
        if (CommanderNetwork.TryPosition(args, 2, out _)
            || string.Join("|", read) != string.Join("|", units)
            || ReadCargoLoad(args, 1).Count != 0)
        {
            CommanderPlugin.Log.LogError("Cargo wire self-check FAILED: a guest's cargo load does not survive the trip to the host.");
        }
    }

    /// <summary>
    /// The travel points a helicopter's cargo run has left, ending at its LZ. Air Command has no
    /// route for one, so without this its travel line was never drawn. The list is reused by the next call.
    /// </summary>
    internal bool TryGetCargoRoute(Aircraft aircraft, out IReadOnlyList<GlobalPosition> route)
    {
        if (guestRoutes.TryGetValue(aircraft, out List<GlobalPosition> remote))
        {
            route = remote;
            return true;
        }

        drawnRoute.Clear();
        route = drawnRoute;
        if (!IsCargoRunAircraft(aircraft)
            || !assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            || mission.FixedWing
            || !mission.TargetOverrideActive)
        {
            return false;
        }

        for (int i = mission.ApproachRouteIndex; i < mission.ApproachRoute.Count; i++)
        {
            drawnRoute.Add(mission.ApproachRoute[i]);
        }

        drawnRoute.Add(mission.Target);
        return true;
    }

    private static string CargoLoadToken(int pylon, List<string> units)
    {
        return $"{LoadTokenPrefix}{pylon}:{string.Join(",", units.ConvertAll(Uri.EscapeDataString))}";
    }

    /// <summary>The unit keys a guest put in the bay on <paramref name="pylon"/>, in load order; empty when none came.</summary>
    private static List<string> ReadCargoLoad(string[] args, int pylon)
    {
        string prefix = $"{LoadTokenPrefix}{pylon}:";
        string? token = Array.Find(args, arg => arg.StartsWith(prefix, StringComparison.Ordinal));
        return token == null || token.Length == prefix.Length
            ? new List<string>()
            : new List<string>(Array.ConvertAll(token.Substring(prefix.Length).Split(','), Uri.UnescapeDataString));
    }

    /// <summary>
    /// Host: packs a guest's load into a bay with the TRANSPORT window's own rules. A load that does
    /// not go in whole is refused rather than trimmed, so nobody pays for a run they did not pick.
    /// </summary>
    private static bool TryRebuildCargo(CargoAircraftOption aircraft, int pylon, List<string> keys, out CargoChoice? load, out string error)
    {
        load = null;
        error = "The cargo load did not reach the host. Install the same build as the host.";
        CargoSlotOption? offered = aircraft.CargoSlots.Find(slot => slot.HardpointIndex == pylon);
        if (offered == null || keys.Count == 0)
        {
            return false;
        }

        // A bay of its own: the listed one is what the host picked in their own window.
        CargoSlotOption bay = new(pylon, offered.Label, offered.Choices, offered.IsCombinedBay, offered.Limits);
        foreach (string key in keys)
        {
            // The catalogue holds only what may ride in this bay, but can be older than the ban vote.
            UnitDefinition? unit = offered.Choices.Find(choice => choice.Unit.jsonKey == key)?.Unit;
            if (unit == null || CommanderUnitBanService.IsBanned(unit))
            {
                error = $"The host does not allow {(unit != null ? GetUnitName(unit) : key)} in the {aircraft.Label}.";
                return false;
            }

            if (!bay.TryAdd(unit))
            {
                error = $"That load does not fit in the {aircraft.Label}.";
                return false;
            }
        }

        load = bay.SelectedChoice;
        return load != null;
    }

    /// <summary>Host: every helicopter cargo run of this guest's faction, as id and points.</summary>
    private void SyncCargoRoutes(FactionHQ hq, List<string[]> messages)
    {
        List<string> args = new() { "cargo.routes" };
        foreach (Aircraft aircraft in assignedMissions.Keys)
        {
            if (aircraft != null
                && !aircraft.disabled
                && ReferenceEquals(aircraft.NetworkHQ, hq)
                && TryGetCargoRoute(aircraft, out _))
            {
                args.Add(CommanderNetwork.Id(aircraft));
                args.Add(string.Join(";", drawnRoute.ConvertAll(CommanderNetwork.Position)));
            }
        }

        messages.Add(args.ToArray());
    }

    private void ApplyCargoRoutes(string[] args)
    {
        guestRoutes.Clear();
        for (int i = 1; i + 1 < args.Length; i += 2)
        {
            if (!CommanderNetwork.TryUnit(args, i, out Unit unit) || unit is not Aircraft aircraft)
            {
                continue;
            }

            List<GlobalPosition> route = new();
            foreach (string point in args[i + 1].Split(';'))
            {
                if (CommanderNetwork.TryPosition(point, out GlobalPosition position))
                {
                    route.Add(position);
                }
            }

            guestRoutes[aircraft] = route;
        }
    }

    /// <summary>The LZs of this side's runs: aircraft, LINE drop, how many points, the points. Sent when
    /// there are none too, which is what clears a guest's last marker.</summary>
    private void SyncLzs(FactionHQ hq, List<string[]> messages)
    {
        List<string> args = new() { "cargo.lzs" };
        foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
        {
            if (entry.Key == null || entry.Key.disabled || entry.Value.Cancelled || !ReferenceEquals(entry.Key.NetworkHQ, hq))
            {
                continue;
            }

            lzScratch.Clear();
            AddRemainingTargets(entry.Value, lzScratch);
            if (lzScratch.Count == 0)
            {
                continue;
            }

            args.Add(CommanderNetwork.Id(entry.Key));
            args.Add(CommanderNetwork.Flag(entry.Value.FixedWing && entry.Value.DropLine));
            args.Add(CommanderNetwork.Num(lzScratch.Count));
            for (int i = 0; i < lzScratch.Count; i++)
            {
                args.Add(CommanderNetwork.Position(lzScratch[i]));
            }
        }

        messages.Add(args.ToArray());
    }

    private void ApplyLzs(string[] args)
    {
        remoteRuns.Clear();
        int next = 1;
        while (next + 3 < args.Length)
        {
            int first = next + 3;
            int end = Math.Min(args.Length, first + Math.Max(0, CommanderNetwork.Int(args, next + 2)));

            // An aircraft this guest has not been sent yet is skipped, points and all.
            if (CommanderNetwork.TryUnit(args, next, out Unit unit) && unit is Aircraft aircraft)
            {
                RemoteRun run = new(CommanderNetwork.Bool(args, next + 1));
                for (int i = first; i < end; i++)
                {
                    if (CommanderNetwork.TryPosition(args, i, out GlobalPosition point))
                    {
                        run.Points.Add(point);
                    }
                }

                remoteRuns[aircraft] = run;
            }

            next = end;
        }
    }

    private sealed class RemoteRun
    {
        internal RemoteRun(bool line)
        {
            Line = line;
        }

        internal bool Line { get; }

        internal List<GlobalPosition> Points { get; } = new();
    }
}
