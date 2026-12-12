using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The NAVAL lines, one per class of ship (escorts, destroyers, carriers), grown like the ARMY's:
/// armour, rate of fire and magazines, through the same hooks. Landing ships have no line of their
/// own; Damage Control and Marine Turbines cover every hull. Marine Turbines is the ship's own
/// propulsion thrust, on every peer like the vehicle speeds; only the peer that simulates the
/// ship feels it.
/// </summary>
internal sealed partial class CommanderEconomyService
{
    private static readonly AccessTools.FieldRef<ShipPropulsion, float> PropulsionThrustRef = AccessTools.FieldRefAccess<ShipPropulsion, float>("thrust");
    private static readonly AccessTools.FieldRef<ShipPropulsion, Ship> PropulsionShipRef = AccessTools.FieldRefAccess<ShipPropulsion, Ship>("ship");

    /// <summary>Marine Turbines: each propulsion touched and its own thrust.</summary>
    private readonly Dictionary<ShipPropulsion, float> boostedPropulsion = new();
    private readonly List<ShipPropulsion> propulsionScratch = new();

    /// <summary>Shadow Fleet: each ship touched and the visibility factor it has on.</summary>
    private readonly Dictionary<Ship, float> shadowShips = new();
    private readonly List<Ship> shipScratch = new();

    /// <summary>Shadow Fleet and Signature Reduction: how far a ship of <paramref name="hq"/> is seen, as a factor.</summary>
    internal static float ShadowFleetFactor(FactionHQ? hq)
    {
        return If(hq, CommanderTech.ShadowFleet, 0.35f) * GetResearchFactor(hq, CommanderTech.SignatureReduction);
    }

    private static ShipType? ShipTypeOf(Unit? unit)
    {
        return (unit?.definition as ShipDefinition)?.shipType;
    }

    /// <summary>A corvette, frigate or patrol boat.</summary>
    private static bool IsEscort(Unit? unit)
    {
        return ShipTypeOf(unit) is ShipType.FFL or ShipType.FFG or ShipType.PB;
    }

    private static bool IsCarrier(Unit? unit)
    {
        return ShipTypeOf(unit) is ShipType.CV or ShipType.LHA;
    }

    /// <summary>The NAVAL line <paramref name="unit"/> belongs to: its armour, rate of fire and magazine techs.</summary>
    private static (CommanderTech? Armour, CommanderTech? Rate, CommanderTech? Magazine) ShipTechs(Unit? unit)
    {
        return ShipTypeOf(unit) switch
        {
            ShipType.FFL or ShipType.FFG or ShipType.PB => (CommanderTech.SplinterPlating, CommanderTech.RapidFireMounts, CommanderTech.EscortMagazines),
            ShipType.DDG => (CommanderTech.ArmouredCitadels, CommanderTech.DestroyerFireControl, CommanderTech.VerticalLaunchCells),
            ShipType.CV or ShipType.LHA => (CommanderTech.ArmouredFlightDecks, CommanderTech.CloseInWeapons, CommanderTech.CarrierMagazines),
            _ => default,
        };
    }

    /// <summary>The factor a ship's top speed runs at.</summary>
    private static float ShipSpeedFactor(Ship ship)
    {
        FactionHQ? hq = ship.NetworkHQ;
        return GetResearchFactor(hq, CommanderTech.MarineTurbines) * GetResearchFactor(hq, CommanderTech.SilentRunning) * (IsEscort(ship) ? If(hq, CommanderTech.WolfPacks, 1.15f) : 1f);
    }

    /// <summary>
    /// Marine Turbines and Wolf Packs on every ship's propulsion. Water drag goes with the square of
    /// speed, so the thrust goes up by the square of the speed factor. A propulsion with no thrust
    /// is a wrecked engine and stays wrecked.
    /// </summary>
    private void RefreshShipSpeeds()
    {
        propulsionScratch.Clear();
        propulsionScratch.AddRange(boostedPropulsion.Keys);
        foreach (ShipPropulsion gone in propulsionScratch)
        {
            if (gone == null)
            {
                boostedPropulsion.Remove(gone!);
            }
        }

        foreach (ShipPropulsion propulsion in Object.FindObjectsOfType<ShipPropulsion>())
        {
            Ship ship = PropulsionShipRef(propulsion);
            if (ship == null || ship.disabled || PropulsionThrustRef(propulsion) == 0f)
            {
                continue;
            }

            float factor = ShipSpeedFactor(ship);
            factor *= factor;
            if (!boostedPropulsion.TryGetValue(propulsion, out float own))
            {
                if (factor == 1f)
                {
                    continue;
                }

                own = PropulsionThrustRef(propulsion);
                boostedPropulsion[propulsion] = own;
            }

            PropulsionThrustRef(propulsion) = own * factor;
        }
    }

    /// <summary>
    /// Shadow Fleet on every ship's visibility. Ships give no radar return of their own: radars and
    /// eyes both find them by line of sight out to visibility times the detector's magnification,
    /// so this one factor hides them from both.
    /// </summary>
    private void RefreshShipVisibility()
    {
        shipScratch.Clear();
        shipScratch.AddRange(shadowShips.Keys);
        foreach (Ship gone in shipScratch)
        {
            if (gone == null)
            {
                shadowShips.Remove(gone!);
            }
        }

        foreach (Ship ship in Object.FindObjectsOfType<Ship>())
        {
            if (ship.definition == null)
            {
                continue;
            }

            float now = ShadowFleetFactor(ship.NetworkHQ);
            float was = shadowShips.TryGetValue(ship, out float applied) ? applied : 1f;
            if (now == was)
            {
                continue;
            }

            shadowShips[ship] = now;
            ship.ModifyVisibility(ship.definition.visibleRange * (now - was));
        }
    }
}
