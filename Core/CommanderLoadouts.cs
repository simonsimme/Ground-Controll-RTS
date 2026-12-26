using System.Collections.Generic;
using NuclearOption.SavedMission;

namespace GroundControlRts;

/// <summary>
/// Pylon access on a <see cref="Loadout"/>. The game keeps a list of <see cref="Loadout.Mount"/>
/// now: the store on each pylon plus, on a cargo pylon, the units loaded into it. Most of the mod
/// only cares which store sits on a pylon, so these read and write that and leave a cargo pylon's
/// load alone when its store does not change.
/// </summary>
internal static class CommanderLoadouts
{
    /// <summary>The store on pylon <paramref name="index"/>, or null when it is empty.</summary>
    internal static WeaponMount? WeaponAt(this Loadout loadout, int index)
    {
        return loadout.mounts[index].WeaponMount;
    }

    /// <summary>
    /// Puts <paramref name="mount"/> on pylon <paramref name="index"/>. A cargo store keeps the load
    /// already on that pylon when it is the same store, and starts empty otherwise.
    /// </summary>
    internal static void SetWeapon(this Loadout loadout, int index, WeaponMount? mount)
    {
        Loadout.Mount current = loadout.mounts[index];
        if (mount != null && mount.Cargo && ReferenceEquals(current.WeaponMount, mount) && current.CargoLoad != null)
        {
            return;
        }

        loadout.mounts[index] = Loadout.Mount.FromWeaponMountSafe(mount);
    }

    /// <summary>Adds a pylon carrying <paramref name="mount"/> (null for an empty one).</summary>
    internal static void AddWeapon(this Loadout loadout, WeaponMount? mount)
    {
        loadout.mounts.Add(Loadout.Mount.FromWeaponMountSafe(mount));
    }

    /// <summary>The store on every pylon, in pylon order (null for an empty one). A new list.</summary>
    internal static List<WeaponMount> ToWeaponMounts(this Loadout loadout)
    {
        List<WeaponMount> stores = new(loadout.mounts.Count);
        foreach (Loadout.Mount mount in loadout.mounts)
        {
            stores.Add(mount.WeaponMount);
        }

        return stores;
    }

    /// <summary>Puts a cargo store on pylon <paramref name="index"/> with these units aboard.</summary>
    internal static void SetCargo(this Loadout loadout, int index, WeaponMount mount, List<UnitDefinition> units)
    {
        loadout.mounts[index] = new Loadout.Mount(mount, new CargoLoad(units));
    }

    /// <summary>
    /// Every unit loaded on the loadout's cargo pylons, in load order. The game deploys the rearmost
    /// first, which is the last one loaded.
    /// </summary>
    internal static void GetCargoUnits(this Loadout loadout, List<UnitDefinition> into)
    {
        into.Clear();
        foreach (Loadout.Mount mount in loadout.mounts)
        {
            if (mount.MountType != MountType.Cargo || mount.CargoLoad?.CarriedUnits == null)
            {
                continue;
            }

            foreach (string key in mount.CargoLoad.CarriedUnits)
            {
                if (key != null && Encyclopedia.Lookup.TryGetValue(key, out UnitDefinition? definition) && definition != null)
                {
                    into.Add(definition);
                }
            }
        }
    }
}
