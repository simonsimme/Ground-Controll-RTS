using System;
using System.Globalization;
using NuclearOption.SavedMission;
using UnityEngine;

namespace GroundControlRts;

internal sealed partial class CommanderSupplyHeliService
{
    internal string GetNavalSupplyButtonLabel()
    {
        CargoAircraftOption? option = FindNavalSupplyAircraft();
        if (option == null)
        {
            return "NAVAL SUPPLY UNAVAILABLE";
        }

        string price = UnitConverter.ValueReading(CommanderEconomyService.PriceOf(option.Definition)) ?? CommanderEconomyService.PriceOf(option.Definition).ToString("F1", CultureInfo.CurrentCulture);
        return $"REQUEST NAVAL SUPPLY  |  {price}";
    }

    internal void RequestNavalSupply(Ship ship)
    {
        if (ship == null || ship.disabled)
        {
            SetStatus("The selected ship is unavailable.");
            return;
        }

        if (CommanderNetwork.Forward("naval.supply", CommanderNetwork.Id(ship)))
        {
            if (CommanderNetwork.HostHasMod)
            {
                SetStatus($"Naval supply requested for {CommanderGameAccess.GetUnitLabel(ship)}.");
            }

            return;
        }

        if (!CanHostSpawn(out FactionHQ? hq, out string error))
        {
            NavalSupplyFailed(error);
            return;
        }

        if (!CommanderGameAccess.IsFriendlyUnit(ship, hq))
        {
            NavalSupplyFailed("Naval supply can only be requested for a friendly ship.");
            return;
        }

        CargoAircraftOption? aircraft = FindNavalSupplyAircraft();
        if (aircraft == null || !TryFindNavalCargo(aircraft, out CargoSlotOption? slot, out CargoChoice? choice))
        {
            NavalSupplyFailed("No helicopter can carry a naval supply crate.");
            return;
        }

        Airbase? airbase = FindNearestNavalSupplyAirbase(hq!, aircraft.Definition, choice!.Mount, ship.transform.position);
        if (airbase == null)
        {
            NavalSupplyFailed("No friendly airfield can currently spawn a naval-supply run.");
            return;
        }

        if (CommanderUnitCap.GetRefusal(hq!, aircraft.Definition, 0, 0, 0, 0) is string refusal)
        {
            NavalSupplyFailed(refusal);
            return;
        }

        bool purchased = false;
        float cargoCost = Mathf.Max(aircraft.HardpointSets[slot!.HardpointIndex].hardpoints?.Count ?? 0, 1)
            * choice.Count * GetCargoUnitCost(choice.Unit);
        bool fromStock = hq!.GetUnitSupply(aircraft.Definition) > 0;
        if (hq.factionFunds < cargoCost + (fromStock ? 0f : CommanderEconomyService.PriceOf(aircraft.Definition)))
        {
            NavalSupplyFailed("The faction cannot afford the naval-supply aircraft and its cargo.");
            return;
        }

        hq.AddFunds(-cargoCost);
        if (!fromStock)
        {
            float cost = CommanderEconomyService.PriceOf(aircraft.Definition);
            hq.AddFunds(-cost);
            hq.ModifyUnitSupply(aircraft.Definition, 1);
            purchased = true;
        }

        Loadout loadout = CreateEmptyLoadout(aircraft.HardpointSets.Length);
        PlaceCargoAndClearNonCargo(loadout, aircraft.HardpointSets, slot.HardpointIndex, choice);
        PendingAircraftSpawn pendingSpawn = new(
            hq,
            aircraft.Definition,
            airbase,
            "Naval supplies",
            ship.GlobalPosition(),
            false,
            0f,
            true,
            "Basegame naval supply",
            purchased,
            purchased ? CommanderEconomyService.PriceOf(aircraft.Definition) : 0f,
            new[] { ship.GlobalPosition() },
            Time.unscaledTime + PendingSpawnTimeoutSeconds,
            ship);
        pendingAircraftSpawns.Add(pendingSpawn);

        int liveryIndex = aircraft.Definition.aircraftParameters.GetRandomLiveryForFaction(hq.faction);

        // Out of the hangar found free, not the field's first: that one can have a transport in its doors.
        Hangar? hangar = PickFreeHangar(airbase, aircraft.Definition);
        Airbase.TrySpawnResult result = hangar == null ? default : hangar.TrySpawnAircraft(
            null,
            aircraft.Definition,
            new LiveryKey(liveryIndex),
            loadout,
            null,
            CommanderAirCommandService.GetSafeFuelLevel(airbase, aircraft.Definition));
        if (!result.Allowed)
        {
            pendingAircraftSpawns.Remove(pendingSpawn);
            if (purchased)
            {
                hq.ModifyUnitSupply(aircraft.Definition, -1);
                hq.AddFunds(CommanderEconomyService.PriceOf(aircraft.Definition));
            }

            hq.AddFunds(cargoCost);
            NavalSupplyFailed("The nearest compatible airfield rejected the naval-supply spawn.");
            return;
        }

        ship.RequestRearm();
        if (!CommanderNetwork.IsHandlingGuest)
        {
            SetStatus($"Naval supply dispatched to {CommanderGameAccess.GetUnitLabel(ship)}.");
        }
    }

    /// <summary>
    /// Naval supply is a crate with a naval <c>Rearmer</c> carried in a cargo bay now, the load the
    /// helicopter AI itself flies to ships.
    /// </summary>
    private static bool TryFindNavalCargo(CargoAircraftOption option, out CargoSlotOption? selectedSlot, out CargoChoice? selectedChoice)
    {
        for (int slotIndex = 0; slotIndex < option.CargoSlots.Count; slotIndex++)
        {
            CargoSlotOption slot = option.CargoSlots[slotIndex];
            for (int i = 0; i < slot.Choices.Count; i++)
            {
                Rearmer? rearmer = slot.Choices[i].Unit.unitPrefab != null
                    ? slot.Choices[i].Unit.unitPrefab.GetComponent<Rearmer>()
                    : null;
                if (rearmer != null && rearmer.Naval)
                {
                    selectedSlot = slot;
                    selectedChoice = slot.Choices[i];
                    return true;
                }
            }
        }

        selectedSlot = null;
        selectedChoice = null;
        return false;
    }

    /// <summary>
    /// Keeps a naval run's zone on its ship, led by 30 s of the ship's way like the state's own naval
    /// mode, and the run an airdrop: the crate comes down under its canopy beside the ship.
    /// </summary>
    private static bool TrackNavalTarget(CargoMission mission)
    {
        Ship? ship = mission.NavalTarget;
        if (ship == null || ship.disabled || ship.NetworkHQ != mission.Hq)
        {
            mission.TargetOverrideActive = false;
            return false;
        }

        Vector3 lead = ship.rb != null ? ship.rb.linearVelocity * 30f : Vector3.zero;
        mission.DeliveryTargets[0] = ship.GlobalPosition() + lead;
        mission.Airdrop = true;
        return true;
    }

    private CargoAircraftOption? FindNavalSupplyAircraft()
    {
        if (aircraftOptions.Count == 0)
        {
            RefreshOptions();
        }

        // The UH-90K first, as before the cargo rework; any other helicopter whose bay takes the
        // naval crate after it.
        CargoAircraftOption? fallback = null;
        for (int i = 0; i < aircraftOptions.Count; i++)
        {
            CargoAircraftOption option = aircraftOptions[i];
            if (!option.Rotary || !TryFindNavalCargo(option, out _, out _))
            {
                continue;
            }

            string identity = $"{option.Definition.unitName} {option.Definition.code} {option.Definition.jsonKey}";
            if (identity.IndexOf("UH-90K", StringComparison.OrdinalIgnoreCase) >= 0
                || identity.IndexOf("UtilityHelo1", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return option;
            }

            fallback ??= option;
        }

        return fallback;
    }

    /// <summary>The host's half of a guest's REQUEST NAVAL SUPPLY, run with the guest's faction acting.</summary>
    private void HostNavalSupply(FactionHQ hq, string[] args)
    {
        if (CommanderNetwork.TryUnit(args, 1, out Unit unit) && unit is Ship ship && ReferenceEquals(ship.NetworkHQ, hq))
        {
            RequestNavalSupply(ship);
        }
    }

    // A guest's refusal goes back to the guest; the host's own status line is not what they see.
    private void NavalSupplyFailed(string text)
    {
        if (CommanderNetwork.IsHandlingGuest)
        {
            CommanderNotice.Fail(text);
        }
        else
        {
            SetStatus(text);
        }
    }

    private Airbase? FindNearestNavalSupplyAirbase(
        FactionHQ hq,
        AircraftDefinition definition,
        WeaponMount mount,
        Vector3 targetPosition)
    {
        Airbase? nearest = null;
        float nearestSqrDistance = float.MaxValue;
        foreach (Airbase candidate in hq.GetAirbases())
        {
            if (!IsFreeAirbase(candidate, hq, definition)
                || !WeaponChecker.MountAllowedHQ(mount, hq)
                || !WeaponChecker.MountAllowedAirbase(mount, candidate))
            {
                continue;
            }

            Transform position = candidate.center != null ? candidate.center : candidate.transform;
            float sqrDistance = (position.position - targetPosition).sqrMagnitude;
            if (sqrDistance < nearestSqrDistance)
            {
                nearestSqrDistance = sqrDistance;
                nearest = candidate;
            }
        }

        return nearest;
    }
}
