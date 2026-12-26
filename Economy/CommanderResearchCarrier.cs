using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The carrier's own work for the fleet round it, within <see cref="CarrierCoverMeters"/> of any
/// of the faction's carriers (CV or LHA): Fleet Tender repairs and rearms ships, Sea Base lets the
/// faction build there and puts blueprints up faster, Decoy Launchers pull missiles off its ships.
/// </summary>
internal sealed partial class CommanderEconomyService
{
    internal const float CarrierCoverMeters = 2000f;

    /// <summary>Fleet Tender: hit points a second each ship part gets back (a part has 100).</summary>
    private const float TenderRepairPerSecond = 0.5f;

    /// <summary>Fleet Tender: share of a full magazine each station gets back every refresh (5 s).</summary>
    private const float TenderRearmShare = 0.05f;

    private const float SeaBaseBuildFactor = 3f;

    /// <summary>A decoyed missile bursts this far short of its ship: harmless there.</summary>
    private const float DecoyBurstMeters = 1500f;

    /// <summary>Closer than this a decoyed missile is let go: a burst here would still hurt the ship.</summary>
    private const float DecoyMinMeters = 250f;

    /// <summary>Warheads from this yield up (the game's own nuclear exclusion-zone line) are never decoyed.</summary>
    private const float DecoyMaxYield = 100000f;

    /// <summary>Each faction's carriers, and when that list was made.</summary>
    private readonly Dictionary<FactionHQ, (float At, List<GlobalPosition> Carriers)> carrierCache = new();
    private readonly HashSet<Missile> decoyRolled = new();
    private readonly List<Missile> decoyed = new();
    private readonly List<Missile> decoyScratch = new();
    private float lastTenderRepairAt = -1f;

    /// <summary>True when <paramref name="at"/> is within <see cref="CarrierCoverMeters"/> of one of <paramref name="hq"/>'s carriers.</summary>
    internal static bool IsNearCarrier(FactionHQ? hq, GlobalPosition at)
    {
        if (hq == null || Instance == null)
        {
            return false;
        }

        foreach (GlobalPosition carrier in Instance.CarriersOf(hq))
        {
            if (FastMath.Distance(at, carrier) <= CarrierCoverMeters)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Sea Base: <paramref name="hq"/> may build at <paramref name="at"/> because a carrier of its own is near.</summary>
    internal static bool IsSeaBaseSite(FactionHQ? hq, GlobalPosition at)
    {
        return HasTech(hq, CommanderTech.SeaBase) && IsNearCarrier(hq, at);
    }

    /// <summary>Sea Base: how much faster a blueprint at <paramref name="at"/> goes up.</summary>
    private static float SeaBaseFactor(FactionHQ? hq, GlobalPosition at)
    {
        return IsSeaBaseSite(hq, at) ? SeaBaseBuildFactor : 1f;
    }

    /// <summary>The ships Fleet Tender works on now: alive, with the tech, near a carrier of their own.</summary>
    private static IEnumerable<Ship> TendedShips()
    {
        foreach (Unit unit in UnitRegistry.allUnits)
        {
            if (unit is not Ship ship)
            {
                continue;
            }

            FactionHQ? hq = ship.NetworkHQ;
            if (!ship.disabled && HasTech(hq, CommanderTech.FleetTender) && IsNearCarrier(hq, ship.GlobalPosition()))
            {
                yield return ship;
            }
        }
    }

    /// <summary>Fleet Tender, host, every 5 s: a share of each station's magazine back, never nuclear rounds or cargo.</summary>
    private static void RearmTendedShips()
    {
        foreach (Ship ship in TendedShips())
        {
            int[] rounds = new int[ship.weaponStations.Count];
            bool any = false;
            for (int i = 0; i < rounds.Length; i++)
            {
                WeaponStation station = ship.weaponStations[i];
                WeaponInfo? info = station?.WeaponInfo;
                if (station == null || info == null || info.cargo || info.nuclear || station.Weapons.Count == 0)
                {
                    continue;
                }

                int missing = station.FullAmmo - station.GetAmmoTotal();
                if (missing > 0)
                {
                    rounds[i] = Mathf.Min(missing, Mathf.Max(1, Mathf.CeilToInt(station.FullAmmo * TenderRearmShare)));
                    any = true;
                }
            }

            if (any)
            {
                ship.RpcRearm(new RearmEventArgs { Rearmer = ship, Stations = rounds });
            }
        }
    }

    private List<GlobalPosition> CarriersOf(FactionHQ hq)
    {
        if (carrierCache.TryGetValue(hq, out (float At, List<GlobalPosition> Carriers) cached) && Time.time - cached.At < 1f)
        {
            return cached.Carriers;
        }

        List<GlobalPosition> carriers = cached.Carriers ?? new List<GlobalPosition>();
        carriers.Clear();
        if (hq.factionUnits != null)
        {
            foreach (PersistentID id in hq.factionUnits)
            {
                if (id.TryGetUnit(out Unit unit) && unit != null && !unit.disabled && IsCarrier(unit))
                {
                    carriers.Add(unit.GlobalPosition());
                }
            }
        }

        carrierCache[hq] = (Time.time, carriers);
        return carriers;
    }

    /// <summary>
    /// Fleet Tender, every peer, every 5 s: hit points back on every part still
    /// on the ship. Damage reaches each peer as its own <c>RpcDamage</c>, so every peer mends its own
    /// copy; a guest only knows its own side's research, so it mends only its own ships.
    /// </summary>
    private void RepairTendedShips()
    {
        float elapsed = lastTenderRepairAt < 0f ? 0f : Mathf.Min(Time.time - lastTenderRepairAt, 10f);
        lastTenderRepairAt = Time.time;
        if (elapsed <= 0f)
        {
            return;
        }

        foreach (Ship ship in TendedShips())
        {
            foreach (ShipPart part in ship.parts)
            {
                if (part != null && !part.IsDetached() && part.hitPoints < 100f)
                {
                    part.hitPoints = Mathf.Min(100f, part.hitPoints + (TenderRepairPerSecond * elapsed));
                }
            }
        }
    }

    /// <summary>
    /// Decoy Launchers, host, every research tick: each new missile aimed at a covered ship rolls
    /// once; one that loses is decoyed and bursts short of the ship (<see cref="TickDecoys"/>).
    /// </summary>
    private void RollDecoys()
    {
        decoyRolled.RemoveWhere(m => m == null || m.disabled);

        // Every missile in the scene, every second: 300-700 of them in a 2v2's late game, for a
        // tech nobody may have researched.
        bool anyDecoys = false;
        foreach (FactionHQ hq in FactionRegistry.GetAllHQs())
        {
            anyDecoys |= hq != null && HasTech(hq, CommanderTech.DecoyLaunchers);
        }

        if (!anyDecoys)
        {
            return;
        }

        foreach (Missile missile in Object.FindObjectsByType<Missile>(FindObjectsSortMode.None))
        {
            if (missile.disabled || !decoyRolled.Add(missile))
            {
                continue;
            }

            if (!missile.targetID.TryGetUnit(out Unit target) || target is not Ship ship || ship.disabled)
            {
                // A missile with no ship target yet rolls when it gets one.
                decoyRolled.Remove(missile);
                continue;
            }

            FactionHQ? hq = ship.NetworkHQ;
            float chance = GetResearchFactor(hq, CommanderTech.DecoyLaunchers) - 1f;
            if (chance > 0f
                && !ReferenceEquals(missile.NetworkHQ, hq)
                && missile.GetYield() < DecoyMaxYield
                && IsNearCarrier(hq, ship.GlobalPosition())
                && Random.value < chance)
            {
                decoyed.Add(missile);
            }
        }
    }

    /// <summary>Decoy Launchers, host, every frame: a decoyed missile bursts once it is <see cref="DecoyBurstMeters"/> from its ship.</summary>
    private void TickDecoys()
    {
        if (decoyed.Count == 0)
        {
            return;
        }

        decoyScratch.Clear();
        decoyScratch.AddRange(decoyed);
        foreach (Missile missile in decoyScratch)
        {
            if (missile == null || missile.disabled || !missile.targetID.TryGetUnit(out Unit target) || target == null)
            {
                decoyed.Remove(missile!);
                continue;
            }

            float distance = FastMath.Distance(missile.GlobalPosition(), target.GlobalPosition());
            if (distance > DecoyBurstMeters)
            {
                continue;
            }

            decoyed.Remove(missile);
            if (distance > DecoyMinMeters)
            {
                CommanderPlugin.Log.LogInfo($"Decoy Launchers: a missile on {target.unitName} is decoyed and bursts {distance:0} m out.");
                missile.Detonate(-missile.transform.forward, false, false);
            }
        }
    }

    private void ResetCarrierTechs()
    {
        carrierCache.Clear();
        decoyRolled.Clear();
        decoyed.Clear();
        lastTenderRepairAt = -1f;
    }
}
