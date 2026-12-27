using System.Collections.Generic;
using HarmonyLib;
using NuclearOption.SavedMission;

namespace GroundControlRts;

/// <summary>
/// Research and the unit bans also hold a vehicle that leaves in an aircraft's cargo bay, not only one that drives out
/// of a depot (<see cref="CommanderFactionVehiclePatches"/>): a C-75 delivered HLT Mobile Artillery to a
/// side that had not researched it. The mod's own transport runs are refused by <c>GetRunRefusal</c>.
/// </summary>
[HarmonyPatch]
internal static class CommanderResearchCargoPatches
{
    /// <summary><paramref name="loadout"/> without the vehicles that are banned or that <paramref name="hq"/> has not researched.
    /// A copy when anything is taken out: the game hands out its shared standard loadouts.</summary>
    internal static Loadout? WithoutLocked(FactionHQ? hq, Loadout? loadout)
    {
        if (loadout == null || CommanderEconomyService.FindLockedCargo(hq, loadout) == null)
        {
            return loadout;
        }

        Loadout allowed = loadout.Clone();
        foreach (Loadout.Mount mount in allowed.mounts)
        {
            mount.CargoLoad?.CarriedUnits?.RemoveAll(key => CommanderEconomyService.IsCargoLocked(hq, key));
        }

        return allowed;
    }

    /// <summary>Host: a pilot's requested cargo, each unit checked before it is charged or withdrawn.</summary>
    [HarmonyPatch(typeof(WeaponChecker), nameof(WeaponChecker.VetCargo))]
    [HarmonyPrefix]
    private static bool VetCargoPrefix(string carriedUnit, Airbase airbase, ref string? failReason, ref int failCost, ref bool __result)
    {
        if (!CommanderEconomyService.IsCargoLocked(airbase.CurrentHQ, carriedUnit))
        {
            return true;
        }

        failReason = "Cargo unit '" + carriedUnit + "' is banned or not researched";

        // What the game charges for its own everyday refusals (no stock, over budget).
        failCost = 1;
        __result = false;
        return false;
    }

    /// <summary>Host: every aircraft launch, the game's own AI deployment included.</summary>
    [HarmonyPatch(typeof(Hangar), nameof(Hangar.TrySpawnAircraft))]
    [HarmonyPrefix]
    private static void TrySpawnAircraftPrefix(Hangar __instance, ref Loadout? loadout)
    {
        loadout = WithoutLocked(__instance.attachedUnit != null ? __instance.attachedUnit.NetworkHQ : null, loadout);
    }

    /// <summary>The unit list of the game's own cargo screen.</summary>
    [HarmonyPatch(typeof(CargoManagerUI), "GetUnitsThatFit")]
    [HarmonyPostfix]
    private static void GetUnitsThatFitPostfix(Airbase airbase, List<UnitDefinition> outList)
    {
        // The editor has no airbase, and a host without the mod has no research.
        if (airbase == null || (CommanderNetwork.IsGuest && !CommanderNetwork.HostHasMod))
        {
            return;
        }

        FactionHQ hq = airbase.CurrentHQ;
        outList.RemoveAll(unit => CommanderUnitBanService.IsBanned(unit) || CommanderEconomyService.IsResearchLocked(hq, unit));
    }
}
