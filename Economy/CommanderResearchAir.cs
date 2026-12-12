using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The AIR techs that sit on the aircraft itself, on every peer, like Composite Airframes:
/// Low-Observable Coatings on its radar cross-section, Uprated Turbines on helicopter turbines,
/// Expanded Dispensers on flares and chaff, Stressed Airframes on its joints, Cooled Gun Barrels
/// on its guns' heat. Jet thrust, fuel and missiles are patched where the game uses them, in
/// <see cref="CommanderJetThrustPatches"/>, <see cref="CommanderLeanBurnPatches"/> and <see cref="CommanderMissileResearchPatches"/>; Reinforced Airframes is the armour patch's.
/// </summary>
internal sealed partial class CommanderEconomyService
{
    private static readonly AccessTools.FieldRef<FlareEjector, int> FlareMaxAmmoRef = AccessTools.FieldRefAccess<FlareEjector, int>("maxAmmo");
    private static readonly AccessTools.FieldRef<ChaffEjector, int> ChaffMaxAmmoRef = AccessTools.FieldRefAccess<ChaffEjector, int>("maxAmmo");
    private static readonly System.Reflection.FieldInfo GunHeatField = AccessTools.Field(typeof(Gun), "heat");
    private static readonly System.Reflection.FieldInfo HeatPerShotField = AccessTools.Field(AccessTools.Inner(typeof(Gun), "Heat"), "heatPerShot");

    /// <summary>Each aircraft the AIR techs touched, and the factors applied to it now.</summary>
    private readonly Dictionary<Aircraft, (float Rcs, float Power, float Dispensers, float Joints)> tunedAircraft = new();

    /// <summary>Each flare or chaff dispenser touched, and its own full load.</summary>
    private readonly Dictionary<Countermeasure, int> ownDispenserAmmo = new();

    /// <summary>Each aircraft gun Cooled Gun Barrels touched, and its own heat a shot.</summary>
    private readonly Dictionary<Gun, float> cooledGuns = new();

    private readonly List<Countermeasure> dispenserScratch = new();
    private readonly List<Gun> gunScratch = new();

    /// <summary>Stressed Airframes: every wing and part joint, and the live joint of a fully simulated aircraft, by <paramref name="scale"/>.</summary>
    private static void StrengthenJoints(Aircraft aircraft, float scale)
    {
        foreach (UnitPart part in aircraft.partLookup)
        {
            if (part is not AeroPart aero || aero.Joints == null)
            {
                continue;
            }

            foreach (PartJoint joint in aero.Joints)
            {
                joint.breakForce *= scale;
                joint.breakTorque *= scale;

                // A joint whose tensor broke is held at 0 and stays there.
                if (joint.joint != null)
                {
                    joint.joint.breakForce *= scale;
                    joint.joint.breakTorque *= scale;
                }
            }
        }
    }

    private void RefreshAirTechs()
    {
        aircraftScratch.Clear();
        aircraftScratch.AddRange(tunedAircraft.Keys);
        foreach (Aircraft gone in aircraftScratch)
        {
            if (gone == null)
            {
                tunedAircraft.Remove(gone!);
            }
        }

        dispenserScratch.Clear();
        dispenserScratch.AddRange(ownDispenserAmmo.Keys);
        foreach (Countermeasure gone in dispenserScratch)
        {
            if (gone == null)
            {
                ownDispenserAmmo.Remove(gone!);
            }
        }

        foreach (Aircraft aircraft in UnitRegistry.allAircraft)
        {
            if (aircraft == null || aircraft.definition == null)
            {
                continue;
            }

            FactionHQ? hq = aircraft.NetworkHQ;
            (float Rcs, float Power, float Dispensers, float Joints) now = (
                RcsFactor(hq),
                GetResearchFactor(hq, CommanderTech.UpratedTurbines),
                DispenserFactor(hq),
                GetResearchFactor(hq, CommanderTech.StressedAirframes));
            (float Rcs, float Power, float Dispensers, float Joints) was = tunedAircraft.TryGetValue(aircraft, out (float Rcs, float Power, float Dispensers, float Joints) applied) ? applied : (1f, 1f, 1f, 1f);
            if (now == was)
            {
                continue;
            }

            tunedAircraft[aircraft] = now;

            // Stores on the pylons add their own return on top; only the airframe's is cut.
            aircraft.RCS += aircraft.definition.radarSize * (now.Rcs - was.Rcs);

            if (now.Power != was.Power)
            {
                foreach (TurbineEngine turbine in aircraft.GetComponentsInChildren<TurbineEngine>(true))
                {
                    turbine.maxPower *= now.Power / was.Power;
                }
            }

            if (now.Dispensers != was.Dispensers)
            {
                foreach (Countermeasure dispenser in aircraft.GetComponentsInChildren<Countermeasure>(true))
                {
                    GrowDispenser(dispenser, now.Dispensers);
                }
            }

            if (now.Joints != was.Joints && aircraft.partLookup != null)
            {
                StrengthenJoints(aircraft, now.Joints / was.Joints);
            }
        }
    }

    /// <summary>Expanded Dispensers on one flare or chaff dispenser: its full load and what it holds, from its own load.</summary>
    private void GrowDispenser(Countermeasure dispenser, float factor)
    {
        // A dispenser that has not counted its load yet reads -1.
        int max = dispenser switch
        {
            FlareEjector flare => FlareMaxAmmoRef(flare),
            ChaffEjector chaff => ChaffMaxAmmoRef(chaff),
            _ => -1,
        };
        if (max < 0)
        {
            return;
        }

        if (!ownDispenserAmmo.TryGetValue(dispenser, out int own))
        {
            own = max;
            ownDispenserAmmo[dispenser] = own;
        }

        int extra = Mathf.RoundToInt(own * factor) - max;
        if (dispenser is FlareEjector flareEjector)
        {
            FlareMaxAmmoRef(flareEjector) = max + extra;
        }
        else
        {
            ChaffMaxAmmoRef((ChaffEjector)dispenser) = max + extra;
        }

        dispenser.ammo = Mathf.Max(0, dispenser.ammo + extra);
    }

    /// <summary>Cooled Gun Barrels on an aircraft gun that heats: its heat a shot, from its own.</summary>
    private void RefreshGunHeat(Gun gun, Unit unit)
    {
        object? heat = GunHeatField.GetValue(gun);
        float factor = unit is Aircraft ? GetResearchFactor(unit.NetworkHQ, CommanderTech.CooledGunBarrels) : 1f;
        if (heat == null || !GunHeatRef(gun))
        {
            return;
        }

        if (!cooledGuns.TryGetValue(gun, out float own))
        {
            if (factor == 1f)
            {
                return;
            }

            own = (float)HeatPerShotField.GetValue(heat);
            cooledGuns[gun] = own;
        }

        HeatPerShotField.SetValue(heat, own * factor);
    }

    /// <summary>Drops the guns that are gone.</summary>
    private void PruneCooledGuns()
    {
        gunScratch.Clear();
        gunScratch.AddRange(cooledGuns.Keys);
        foreach (Gun gone in gunScratch)
        {
            if (gone == null)
            {
                cooledGuns.Remove(gone!);
            }
        }
    }
}
