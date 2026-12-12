using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The magazine techs (the ARMY lines', Aircraft and Air Defence Magazines) and Composite Airframes, on
/// every peer: each one runs its own units' weapons and flies its own aircraft. Each weapon's and
/// aircraft's own figures are kept, so a level up adds only the difference.
/// </summary>
internal sealed partial class CommanderEconomyService
{
    private static readonly AccessTools.FieldRef<MissileLauncher, int> LauncherMaxAmmoRef = AccessTools.FieldRefAccess<MissileLauncher, int>("maxAmmo");
    private static readonly AccessTools.FieldRef<Gun, int> GunCapacityRef = AccessTools.FieldRefAccess<Gun, int>("magazineCapacity");
    private static readonly AccessTools.FieldRef<Gun, int> GunMagazinesRef = AccessTools.FieldRefAccess<Gun, int>("magazines");
    private static readonly AccessTools.FieldRef<Gun, int> GunMaxMagazinesRef = AccessTools.FieldRefAccess<Gun, int>("maxMagazines");
    private static readonly AccessTools.FieldRef<Gun, int> GunLoadedRef = AccessTools.FieldRefAccess<Gun, int>("bulletsLoaded");
    private static readonly AccessTools.FieldRef<Weapon, WeaponStation> WeaponStationRef = AccessTools.FieldRefAccess<Weapon, WeaponStation>("weaponStation");
    private static readonly AccessTools.FieldRef<UnitPart, float> BaseMassRef = AccessTools.FieldRefAccess<UnitPart, float>("baseMass");

    /// <summary>Each weapon a magazine tech touched: its own full load and the rounds added to it.</summary>
    private readonly Dictionary<Weapon, (int Full, int Extra)> deepWeapons = new();

    /// <summary>Each aircraft Composite Airframes touched, and the factor its airframe weighs now.</summary>
    private readonly Dictionary<Aircraft, float> lightAircraft = new();

    private readonly List<Weapon> weaponScratch = new();
    private readonly List<Aircraft> aircraftScratch = new();

    /// <summary>The factor <paramref name="aircraft"/>'s airframe weighs, for the simple-physics postfix.</summary>
    internal static float AirframeFactor(Aircraft aircraft)
    {
        return Instance != null && Instance.lightAircraft.TryGetValue(aircraft, out float factor) ? factor : 1f;
    }

    /// <summary>The magazine tech for <paramref name="unit"/>'s weapons, or null.</summary>
    private static CommanderTech? MagazineTech(Unit? unit)
    {
        return unit switch
        {
            Aircraft => CommanderTech.AircraftMagazines,
            { definition: VehicleDefinition { vehicleType: VehicleType.R_SAM } } or Building => CommanderTech.AirDefenceMagazines,
            _ => ArmyTechs(unit).Magazine,
        };
    }

    /// <summary>Adds <paramref name="rounds"/> (fewer can be taken) to the weapon's full load and what it holds; the rounds added.</summary>
    private static int GrowMagazine(Weapon weapon, int rounds)
    {
        if (weapon is MissileLauncher launcher)
        {
            LauncherMaxAmmoRef(launcher) += rounds;
            weapon.ammo = Mathf.Max(0, weapon.ammo + rounds);
            return rounds;
        }

        Gun gun = (Gun)weapon;
        int capacity = GunCapacityRef(gun);
        if (GunMaxMagazinesRef(gun) > 0 && capacity > 0)
        {
            // Whole magazines only: the gun reloads a magazine at a time.
            int magazines = rounds / capacity;
            GunMaxMagazinesRef(gun) += magazines;
            GunMagazinesRef(gun) = Mathf.Max(0, GunMagazinesRef(gun) + magazines);
            weapon.ammo = Mathf.Max(0, weapon.ammo + (magazines * capacity));
            return magazines * capacity;
        }

        GunCapacityRef(gun) += rounds;
        GunLoadedRef(gun) = Mathf.Max(0, GunLoadedRef(gun) + rounds);
        weapon.ammo = Mathf.Max(0, weapon.ammo + rounds);
        return rounds;
    }

    private void RefreshMagazines()
    {
        weaponScratch.Clear();
        weaponScratch.AddRange(deepWeapons.Keys);
        foreach (Weapon gone in weaponScratch)
        {
            if (gone == null)
            {
                deepWeapons.Remove(gone!);
            }
        }

        PruneArmyWeapons();
        PruneCooledGuns();
        foreach (Weapon weapon in Object.FindObjectsOfType<Weapon>())
        {
            Unit unit = weapon.attachedUnit;
            if (weapon is Laser laser && unit != null)
            {
                RefreshLaser(laser, unit);
                continue;
            }

            // Mounted missiles are one model each; a nuclear magazine stays as the game made it.
            if (weapon is not (Gun or MissileLauncher) || weapon.info == null || weapon.info.nuclear)
            {
                continue;
            }

            if (unit != null)
            {
                RefreshRate(weapon, unit);
                if (weapon is Gun gun)
                {
                    RefreshGunHeat(gun, unit);
                }
            }

            float factor = unit != null ? MagazineFactor(unit) : 1f;
            if (!deepWeapons.TryGetValue(weapon, out (int Full, int Extra) own))
            {
                if (factor == 1f)
                {
                    continue;
                }

                own = (weapon.GetFullAmmo(), 0);
            }

            int extra = Mathf.RoundToInt(own.Full * (factor - 1f));
            if (extra == own.Extra)
            {
                continue;
            }

            deepWeapons[weapon] = (own.Full, own.Extra + GrowMagazine(weapon, extra - own.Extra));
            WeaponStationRef(weapon)?.AccountAmmo();
        }
    }

    /// <summary>Composite Airframes: each part's own structural mass, less the tech's cut. Fuel and stores keep their weight.</summary>
    private void RefreshAirframes()
    {
        aircraftScratch.Clear();
        aircraftScratch.AddRange(lightAircraft.Keys);
        foreach (Aircraft gone in aircraftScratch)
        {
            if (gone == null)
            {
                lightAircraft.Remove(gone!);
            }
        }

        foreach (Aircraft aircraft in UnitRegistry.allAircraft)
        {
            if (aircraft == null || aircraft.partLookup == null)
            {
                continue;
            }

            float factor = GetResearchFactor(aircraft.NetworkHQ, CommanderTech.CompositeAirframes);
            float was = AirframeFactor(aircraft);
            if (Mathf.Approximately(factor, was))
            {
                continue;
            }

            lightAircraft[aircraft] = factor;
            foreach (UnitPart part in aircraft.partLookup)
            {
                if (part == null)
                {
                    continue;
                }

                part.mass += BaseMassRef(part) * (factor - was);

                // Full physics: every part its own body, the root on the aircraft's.
                if (!aircraft.simplePhysics && part.rb != null)
                {
                    part.rb.mass = part.mass;
                }
            }

            if (aircraft.simplePhysics && aircraft.rb != null)
            {
                aircraft.rb.mass = aircraft.definition.mass * factor;
            }
        }
    }
}
