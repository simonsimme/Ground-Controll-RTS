using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Puts the research techs' effects on the units themselves: radar and eye range, batteries,
/// magazines and rates of fire, airframes, vehicle and ship speeds, ship visibility and transport
/// loads. A unit's figures only change when it spawns, changes hands, an aircraft takes a new
/// loadout, or its side's techs, abilities or an enemy's Blackout change, so that is when it is
/// touched: <see cref="CommanderResearchEffectsPatches"/> queues the first three, and a once a
/// second look at each side's tech state queues every unit of a side that changed.
/// </summary>
internal sealed partial class CommanderEconomyService
{
    /// <summary>How often each side's tech state is compared with the one its units carry.</summary>
    private const float EffectCheckSeconds = 1f;

    /// <summary>How long a frame may spend putting effects on queued units.</summary>
    private const double EffectBudgetMs = 1.0;

    private static readonly long EffectBudgetTicks = (long)(EffectBudgetMs * Stopwatch.Frequency / 1000.0);

    /// <summary>Units waiting for their effects, oldest first from <see cref="effectHead"/>.</summary>
    private readonly List<Unit> effectQueue = new();
    private readonly HashSet<Unit> effectQueued = new();

    /// <summary>Each side's tech state as its units last had it put on them.</summary>
    private readonly Dictionary<FactionHQ, int> appliedTechState = new();

    private readonly List<TargetDetector> detectorParts = new();
    private readonly List<PowerSupply> supplyParts = new();
    private readonly List<Weapon> weaponParts = new();
    private readonly List<ShipPropulsion> propulsionParts = new();
    private readonly List<Rearmer> rearmerParts = new();
    private int effectHead;
    private float nextEffectCheckAt;

    /// <summary>From the spawn, change of hands and loadout hooks: <paramref name="unit"/> gets its side's effects soon.</summary>
    internal static void QueueTechEffects(Unit? unit)
    {
        CommanderEconomyService? service = Instance;
        if (service == null || unit == null || unit is Missile || !ResearchEnabled)
        {
            return;
        }

        if (service.effectQueued.Add(unit))
        {
            service.effectQueue.Add(unit);
        }
    }

    /// <summary>Every peer, every frame from <see cref="TickResearch"/>.</summary>
    private void TickTechEffects()
    {
        if (CommanderScheduler.IsDue(ref nextEffectCheckAt, EffectCheckSeconds))
        {
            QueueChangedSides();
        }

        if (CommanderScheduler.IsDue(ref nextSignalsCheckAt, SignalsCheckSeconds))
        {
            PruneTechEffects();
            RepairTendedShips();
            if (!CommanderNetwork.IsGuest)
            {
                RearmTendedShips();
            }
        }

        if (effectHead >= effectQueue.Count)
        {
            return;
        }

        long stopAt = Stopwatch.GetTimestamp() + EffectBudgetTicks;
        do
        {
            Unit unit = effectQueue[effectHead++];
            effectQueued.Remove(unit);
            if (unit != null)
            {
                ApplyTechEffects(unit);
            }
        }
        while (effectHead < effectQueue.Count && Stopwatch.GetTimestamp() < stopAt);

        if (effectHead >= effectQueue.Count)
        {
            effectQueue.Clear();
            effectHead = 0;
        }
    }

    /// <summary>A side whose techs, running abilities or Blackout changed: every unit of it is queued.</summary>
    private void QueueChangedSides()
    {
        foreach (FactionHQ hq in FactionRegistry.GetAllHQs())
        {
            if (hq == null)
            {
                continue;
            }

            int state = TechState(hq);
            if (appliedTechState.TryGetValue(hq, out int applied) && applied == state)
            {
                continue;
            }

            appliedTechState[hq] = state;
            foreach (Unit unit in UnitRegistry.allUnits)
            {
                if (unit != null && ReferenceEquals(unit.NetworkHQ, hq))
                {
                    QueueTechEffects(unit);
                }
            }
        }
    }

    /// <summary>Everything the effects read from <paramref name="hq"/>'s side, as one number.</summary>
    private int TechState(FactionHQ hq)
    {
        unchecked
        {
            int hash = 17;
            for (int i = 0; i < TechCount; i++)
            {
                hash = (hash * 31) + GetTechLevel(hq, (CommanderTech)i);
            }

            if (research.TryGetValue(hq, out ResearchState state))
            {
                foreach (float until in state.AbilityActiveUntil)
                {
                    hash = (hash * 31) + (until > Time.time ? 1 : 0);
                }
            }

            return (hash * 31) + (IsBlackedOut(hq) ? 1 : 0);
        }
    }

    /// <summary>Every tech effect on one unit, in the order the old scene-wide refresh ran them.</summary>
    private void ApplyTechEffects(Unit unit)
    {
        ApplySensors(unit);
        ApplyMagazines(unit);
        if (unit is Aircraft aircraft)
        {
            ApplyAirframe(aircraft);
            ApplyAirTechs(aircraft);
        }
        else if (unit is GroundVehicle vehicle)
        {
            ApplyBuilderSpeed(vehicle);
        }
        else if (unit is Ship ship)
        {
            ApplyShipSpeed(ship);
            ApplyShipVisibility(ship);
        }

        ApplyTransportLoads(unit);
    }

    /// <summary>Drops what the effects kept for parts that are gone.</summary>
    private void PruneTechEffects()
    {
        PruneSensors();
        PruneMagazines();
        PruneAirframes();
        PruneAirTechs();
        PruneBuilderSpeeds();
        PruneShipSpeeds();
        PruneShipVisibility();
        PruneTransportLoads();
    }

    private void ResetTechEffects()
    {
        effectQueue.Clear();
        effectQueued.Clear();
        effectHead = 0;
        appliedTechState.Clear();
    }
}
