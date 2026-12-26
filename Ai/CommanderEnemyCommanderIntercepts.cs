using System.Collections.Generic;

namespace GroundControlRts;

/// <summary>
/// Crickets shoot down missiles coming for them, self-defence only. The player can
/// already order an aircraft onto a missile, a Scythe or Scimitar say, and its IRM-S2 goes after it:
/// a <c>Missile</c> as the mission's forced target is the whole order, and the pilot hooks fly the
/// intercept and skip the evasion. The AI's Crickets now give themselves that order: a Cricket has
/// no radar, so no jammer, and against later missiles shooting them is the one defence it has.
/// </summary>
internal sealed partial class CommanderEnemyCommanderService
{
    private const float InterceptPickIntervalSeconds = 2f;

    /// <summary>How close a missile has to be before a Cricket turns onto it.</summary>
    private const float InterceptMeters = 6000f;

    private static readonly List<Aircraft> InterceptsDone = new();

    private readonly Dictionary<Aircraft, (Missile Target, int Shots)> intercepts = new();

    /// <summary>Incoming missiles a Cricket has already fired at: one shot each.</summary>
    private readonly HashSet<Missile> shotAtMissiles = new();

    private float nextInterceptPickAt;

    /// <summary>Air-to-air missiles left aboard; 0 when it carries none.</summary>
    private static int CountAirShots(Aircraft aircraft)
    {
        int shots = 0;
        for (int s = 0; s < aircraft.weaponStations.Count; s++)
        {
            WeaponStation station = aircraft.weaponStations[s];
            WeaponInfo? info = station?.WeaponInfo;
            if (station != null && info != null && info.missile && !info.bomb && info.effectiveness.antiAir > 0f)
            {
                shots += station.Ammo;
            }
        }

        return shots;
    }

    /// <summary>The nearest other faction's missile this commander knows of within reach that is
    /// homing on this Cricket. Self-defence only.</summary>
    private Unit? FindMissileToIntercept(FactionHQ hq, Aircraft aircraft)
    {
        GlobalPosition from = aircraft.GlobalPosition();
        Unit? best = null;
        float bestDistance = InterceptMeters;
        foreach (KeyValuePair<PersistentID, TrackingInfo> entry in hq.trackingDatabase)
        {
            TrackingInfo tracking = entry.Value;
            if (!tracking.TryGetUnit(out Unit unit)
                || unit is not Missile missile
                || unit.disabled
                || !missile.targetID.TryGetUnit(out Unit aimedAt)
                || !ReferenceEquals(aimedAt, aircraft)
                || shotAtMissiles.Contains(missile)
                || unit.NetworkHQ == null
                || ReferenceEquals(unit.NetworkHQ, hq))
            {
                continue;
            }

            float distance = FastMath.Distance(tracking.GetPosition(), from);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = unit;
            }
        }

        return best;
    }

    private void PickMissileIntercepts(FactionHQ localHq)
    {
        CommanderAirCommandService? airCommand = CommanderAirCommandService.Instance;
        if (airCommand == null || !IsDuelMission)
        {
            return;
        }

        // Every frame, and only over the Crickets on an intercept: the moment one has fired, the
        // missile stops being its target, so it fires one round per incoming missile.
        foreach (KeyValuePair<Aircraft, (Missile Target, int Shots)> intercept in intercepts)
        {
            Aircraft aircraft = intercept.Key;
            Missile target = intercept.Value.Target;
            if (aircraft == null || aircraft.disabled || target == null || target.disabled)
            {
                InterceptsDone.Add(aircraft!);
            }
            else if (CountAirShots(aircraft) < intercept.Value.Shots)
            {
                shotAtMissiles.Add(target);
                airCommand.ClearAiForcedTarget(aircraft, target);
                InterceptsDone.Add(aircraft);
            }
        }

        for (int i = 0; i < InterceptsDone.Count; i++)
        {
            intercepts.Remove(InterceptsDone[i]);
        }

        InterceptsDone.Clear();
        if (!CommanderScheduler.IsDue(ref nextInterceptPickAt, InterceptPickIntervalSeconds))
        {
            return;
        }

        shotAtMissiles.RemoveWhere(missile => missile == null || missile.disabled);

        foreach (FactionHQ hq in FactionRegistry.GetAllHQs())
        {
            if (hq == null || !hq.IsServer || hq.faction == null || !IsAiFaction(hq, localHq))
            {
                continue;
            }

            foreach (Aircraft aircraft in EnumerateAircraft(hq))
            {
                if (!CommanderEconomyService.IsCricket(aircraft.definition)
                    || aircraft.weaponStations == null
                    || airCommand.GetForcedTarget(aircraft) is Missile)
                {
                    continue;
                }

                int shots = CountAirShots(aircraft);
                if (shots <= 0
                    || FindMissileToIntercept(hq, aircraft) is not Missile missile
                    || !airCommand.TrySetAiInterceptTarget(aircraft, missile))
                {
                    continue;
                }

                intercepts[aircraft] = (missile, shots);

                CommanderPlugin.Log.LogInfo(
                    $"Enemy commander ({hq.faction.name}) sends {CommanderGameAccess.GetUnitLabel(aircraft)} "
                        + $"after the incoming {CommanderGameAccess.GetUnitLabel(missile)}.");
            }
        }
    }
}
