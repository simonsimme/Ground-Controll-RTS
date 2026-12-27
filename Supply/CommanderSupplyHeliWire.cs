using System;
using System.Collections.Generic;

namespace GroundControlRts;

/// <summary>What a guest's transport carries, on the wire: one <c>load:pylon:key,key</c> token per
/// cargo bay at the end of the <c>cargo</c> verb, because a bay's mount key says nothing about its load.</summary>
internal sealed partial class CommanderSupplyHeliService
{
    private const string LoadTokenPrefix = "load:";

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
}
