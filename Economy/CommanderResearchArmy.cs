using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The ARMY lines, one per kind of ground unit (tanks, APCs and light vehicles, artillery, AA guns,
/// IR SAMs, ground lasers), each grown on its own: armour, rate of fire, magazines, and for lasers
/// their burn, tracking and batteries. Every peer runs it on its own units' weapons, like the
/// magazines; armour is the host's, in <see cref="CommanderArmourPatches"/>.
/// </summary>
internal sealed partial class CommanderEconomyService
{
    private static readonly AccessTools.FieldRef<Gun, float> GunReloadRef = AccessTools.FieldRefAccess<Gun, float>("reloadTime");
    private static readonly AccessTools.FieldRef<Gun, float> GunFireRateRef = AccessTools.FieldRefAccess<Gun, float>("fireRate");
    private static readonly AccessTools.FieldRef<Gun, float> GunFireIntervalRef = AccessTools.FieldRefAccess<Gun, float>("fireInterval");
    private static readonly AccessTools.FieldRef<Gun, bool> GunHeatRef = AccessTools.FieldRefAccess<Gun, bool>("heatEnabled");
    private static readonly AccessTools.FieldRef<MissileLauncher, float> LauncherIntervalRef = AccessTools.FieldRefAccess<MissileLauncher, float>("fireInterval");
    private static readonly AccessTools.FieldRef<MissileLauncher, float> LauncherReloadRef = AccessTools.FieldRefAccess<MissileLauncher, float>("reloadTime");
    private static readonly AccessTools.FieldRef<Laser, float> LaserBlastRef = AccessTools.FieldRefAccess<Laser, float>("blastDamage");
    private static readonly AccessTools.FieldRef<Laser, float> LaserFireRef = AccessTools.FieldRefAccess<Laser, float>("fireDamage");
    private static readonly AccessTools.FieldRef<Laser, float> LaserTrackingRef = AccessTools.FieldRefAccess<Laser, float>("trackingRate");

    /// <summary>Whether a definition's units carry a laser, from the first one seen.</summary>
    private static readonly Dictionary<UnitDefinition, bool> LaserDefinitions = new();

    /// <summary>Each weapon a rate tech touched, and the factor its intervals run at now.</summary>
    private readonly Dictionary<Weapon, float> quickWeapons = new();

    /// <summary>Each laser the laser techs touched, and its own burn and tracking.</summary>
    private readonly Dictionary<Laser, (float Blast, float Fire, float Tracking)> tunedLasers = new();

    /// <summary>The fraction of weapon damage <paramref name="unit"/> takes, after its armour tech: an aircraft's is Reinforced Airframes.</summary>
    internal static float ArmourFactor(Unit? unit)
    {
        float own = unit is Aircraft ? GetResearchFactor(unit.NetworkHQ, CommanderTech.ReinforcedAirframes)
            : ArmyTechs(unit).Armour is CommanderTech tech ? GetResearchFactor(unit!.NetworkHQ, tech)
            : 1f;
        return own * DoctrineArmour(unit);
    }

    /// <summary>
    /// Hardened munitions: the fraction of a laser's burn a shell, rocket or missile from artillery
    /// takes, after its launcher's Armoured Gun Carriages, so a LADS needs longer to bring it down.
    /// While Fire Mission runs, artillery rounds take 40% of any interceptor's damage on top.
    /// </summary>
    internal static float HardenedMunitionFactor(Missile missile, Unit? dealer)
    {
        if (missile.owner is not Unit owner || owner == null
            || owner.definition is not VehicleDefinition { vehicleType: VehicleType.ART } || IsLaserUnit(owner))
        {
            return 1f;
        }

        FactionHQ? hq = owner.NetworkHQ;
        return (IsLaserUnit(dealer) ? GetResearchFactor(hq, CommanderTech.ArmouredGunCarriages) : 1f)
            * (IsAbilityActive(hq, CommanderTech.FireMission) ? 0.4f : 1f);
    }

    /// <summary>A ground unit or emplacement armed with a laser: the LADS and the HEL.</summary>
    internal static bool IsLaserUnit(Unit? unit)
    {
        if (unit == null || unit is Aircraft || unit is Ship || unit.definition == null)
        {
            return false;
        }

        if (!LaserDefinitions.TryGetValue(unit.definition, out bool laser))
        {
            laser = unit.GetComponentInChildren<Laser>(true) != null;
            LaserDefinitions[unit.definition] = laser;
        }

        return laser;
    }

    /// <summary>The ARMY line <paramref name="unit"/> belongs to, or a ship's NAVAL line: its armour, rate of fire and magazine techs. Lasers have their own.</summary>
    private static (CommanderTech? Armour, CommanderTech? Rate, CommanderTech? Magazine) ArmyTechs(Unit? unit)
    {
        if (unit is Ship)
        {
            return ShipTechs(unit);
        }

        if (unit?.definition is not VehicleDefinition vehicle || IsLaserUnit(unit))
        {
            return default;
        }

        return vehicle.vehicleType switch
        {
            VehicleType.MBT => (CommanderTech.CompositeArmour, CommanderTech.Autoloaders, CommanderTech.TankAmmoRacks),
            VehicleType.AFV or VehicleType.LCV => (CommanderTech.SpacedArmour, CommanderTech.QuickChangeBarrels, CommanderTech.ApcAmmoRacks),
            VehicleType.ART => (CommanderTech.ArmouredGunCarriages, CommanderTech.RapidReloading, CommanderTech.ArtilleryMagazines),
            VehicleType.AAA => (CommanderTech.ArmouredAaMounts, CommanderTech.BarrelCooling, CommanderTech.FlakMagazines),
            VehicleType.IR_SAM => (CommanderTech.HardenedSamHulls, CommanderTech.RapidLaunchRails, CommanderTech.IrSamMagazines),
            _ => default,
        };
    }

    /// <summary>The rate tech on a gun or launcher: its intervals and reloads by the factor, the change since the last pass only.</summary>
    private void RefreshRate(Weapon weapon, Unit unit)
    {
        float factor = RateFactor(unit, weapon);
        float was = quickWeapons.TryGetValue(weapon, out float applied) ? applied : 1f;
        if (Mathf.Approximately(factor, was))
        {
            return;
        }

        quickWeapons[weapon] = factor;
        float scale = factor / was;
        if (weapon is MissileLauncher launcher)
        {
            LauncherIntervalRef(launcher) *= scale;
            LauncherReloadRef(launcher) *= scale;
            return;
        }

        Gun gun = (Gun)weapon;
        GunReloadRef(gun) *= scale;

        // A gun that heats sets its own rate from its heat every frame; only its reload is ours.
        if (!GunHeatRef(gun) && GunFireRateRef(gun) > 0f)
        {
            GunFireRateRef(gun) /= scale;
            GunFireIntervalRef(gun) = 60f / GunFireRateRef(gun);
        }
    }

    /// <summary>Focusing Optics and Beam Directors on a ground laser, from its own figures.</summary>
    private void RefreshLaser(Laser laser, Unit unit)
    {
        FactionHQ? hq = IsLaserUnit(unit) ? unit.NetworkHQ : null;
        float burn = GetResearchFactor(hq, CommanderTech.FocusingOptics);
        float tracking = GetResearchFactor(hq, CommanderTech.BeamDirectors);
        if (!tunedLasers.TryGetValue(laser, out (float Blast, float Fire, float Tracking) own))
        {
            if (burn == 1f && tracking == 1f)
            {
                return;
            }

            own = (LaserBlastRef(laser), LaserFireRef(laser), LaserTrackingRef(laser));
            tunedLasers[laser] = own;
        }

        LaserBlastRef(laser) = own.Blast * burn;
        LaserFireRef(laser) = own.Fire * burn;
        LaserTrackingRef(laser) = own.Tracking * tracking;
    }

    /// <summary>Drops the weapons and lasers that are gone.</summary>
    private void PruneArmyWeapons()
    {
        weaponScratch.Clear();
        weaponScratch.AddRange(quickWeapons.Keys);
        weaponScratch.AddRange(tunedLasers.Keys);
        foreach (Weapon gone in weaponScratch)
        {
            if (gone == null)
            {
                quickWeapons.Remove(gone!);
                if (gone is Laser laser)
                {
                    tunedLasers.Remove(laser);
                }
            }
        }
    }
}
