using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Carrier commanders: a hired commander on a carrier's deck (CV or LHA). The AI commander runs its
/// air wing exactly as it does for a base, and as a side with only ship decks it buys and flies
/// aircraft and helicopters and no ground army (<c>IsLandless</c>); against a fleet that wing goes
/// anti-ship. On top of that it sails the ships the player assigned to it: an escort screen ahead of
/// the carrier, the carrier held back out of the enemy fleet's reach, and synced missile volleys from
/// the whole fleet at the enemy's most valuable ship, the way GROUP CONTROL's FIRE does it.
/// </summary>
/// <remarks>
/// Research it reads: Fleet Tender keeps the screen and the hurt ships inside the carrier's cover,
/// where they are mended and rearmed; Shadow Fleet lets the carrier stand closer; Saturation Salvo is
/// fired as a volley goes out, when it is ready. The carrier going down takes the commander with it.
/// </remarks>
internal sealed partial class CommanderEconomyService
{
    private const float FleetTickSeconds = 5f;

    /// <summary>The escort screen ahead of the carrier: inside its Fleet Tender cover, or a wider picket without it.</summary>
    private const float TenderScreenMeters = 1700f;
    private const float PicketScreenMeters = 3000f;

    /// <summary>How far a strike group may run ahead of its carrier to get its missiles into reach.</summary>
    private const float StrikeLeashMeters = 15000f;

    /// <summary>The carrier keeps the nearest enemy ship this far off: at full DEFENCE, and at full ATTACK.</summary>
    private const float CarrierStandoffDefenceMeters = 45000f;
    private const float CarrierStandoffAttackMeters = 20000f;

    /// <summary>Known enemy ships further than this from the carrier are not the fleet's business.</summary>
    private const float FleetSearchMeters = 150000f;

    /// <summary>A post this close to the last one sent is not sent again.</summary>
    private const float FleetPostSlackMeters = 400f;

    /// <summary>Time for one volley's missiles to land before the next is weighed.</summary>
    private const float VolleyCooldownSeconds = 30f;

    /// <summary>Below this condition a ship falls back beside the carrier.</summary>
    private const float FleetHurtCondition = 0.5f;

    private readonly List<(Unit Ship, string Key)> volleyScratch = new();
    private readonly List<Ship> fleetScratch = new();

    /// <summary>A carrier deck (CV or LHA) that is still afloat, and its ship.</summary>
    internal static bool IsCarrierDeck(Airbase? airbase, out Ship carrier)
    {
        carrier = null!;
        if (airbase == null || airbase.disabled || airbase.center == null || !airbase.TryGetAttachedUnit(out Unit unit))
        {
            return false;
        }

        carrier = (unit as Ship)!;
        return carrier != null && !carrier.disabled && IsCarrier(carrier);
    }

    /// <summary>The selection's ships go under this carrier's commander, out of any other's.</summary>
    internal void AssignFleet(Airbase airbase, IReadOnlyList<Unit> selection)
    {
        List<string> args = new() { CommanderNetwork.Key(airbase), "add" };
        for (int i = 0; i < selection.Count; i++)
        {
            if (selection[i] is Ship ship && !ship.disabled)
            {
                // The player's own order would keep steering it against the commander's.
                CommanderMoveService.Instance?.ClearOrder(ship);
                args.Add(CommanderNetwork.Id(ship));
            }
        }

        if (args.Count == 2 || CommanderNetwork.Forward("hired.fleet", args.ToArray()))
        {
            return;
        }

        if (CommanderGameAccess.GetLocalHq() is FactionHQ hq)
        {
            AddFleet(hq, airbase, args, 2);
        }
    }

    /// <summary>Hands every assigned ship back to the player where it stands.</summary>
    internal void ReleaseFleet(Airbase airbase)
    {
        CommanderNetwork.Forward("hired.fleet", CommanderNetwork.Key(airbase), "clear");
        if (hiredCommanders.TryGetValue(airbase, out HiredCommander hired))
        {
            hired.Fleet.Clear();
            hired.FleetPosts.Clear();
            hired.FleetSize = 0;
        }
    }

    /// <summary>
    /// The carrier never closes: inside its standoff from the nearest enemy ship it backs away along
    /// the threat axis, otherwise it holds where it is and lets its air wing do the reaching.
    /// </summary>
    private static void PlaceCarrier(FactionHQ hq, Ship carrier, HiredCommander hired, Unit? threat, GlobalPosition threatAt, Vector3 axis)
    {
        CommanderGameAccess.SetUnitHoldPosition(carrier, true);
        float standoff = Mathf.Lerp(CarrierStandoffDefenceMeters, CarrierStandoffAttackMeters, hired.Focus)
            * (HasTech(hq, CommanderTech.ShadowFleet) ? 0.8f : 1f);
        if (threat != null && FastMath.InRange(carrier.GlobalPosition(), threatAt, standoff))
        {
            PostShip(hired, carrier, threatAt - (axis * standoff));
        }
    }

    /// <summary>The longest reach of the anti-ship missiles <paramref name="ship"/> still has rounds for; 0 with none.</summary>
    private static float AntiShipReach(Ship ship)
    {
        float reach = 0f;
        for (int i = 0; ship.weaponStations != null && i < ship.weaponStations.Count; i++)
        {
            WeaponStation station = ship.weaponStations[i];
            if (IsAntiShip(station) && station.Ammo > 0)
            {
                reach = Mathf.Max(reach, station.WeaponInfo.targetRequirements.maxRange);
            }
        }

        return reach;
    }

    private static bool HasAntiShipStations(Ship ship)
    {
        for (int i = 0; ship.weaponStations != null && i < ship.weaponStations.Count; i++)
        {
            if (IsAntiShip(ship.weaponStations[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A missile made for surface targets: not a gun, a SAM, cargo or a nuclear round.</summary>
    private static bool IsAntiShip(WeaponStation? station)
    {
        WeaponInfo? info = station?.WeaponInfo;
        return info != null
            && !info.gun
            && !info.cargo
            && !info.nuclear
            && info.targetRequirements.minAltitude <= 0f
            && info.targetRequirements.maxRange > 0f
            && info.targetRequirements.maxAltitude < 1000f;
    }

    /// <summary>A known enemy ship within <see cref="FleetSearchMeters"/>: the nearest, or the dearest (its carrier first, by price).</summary>
    private static Unit? FindEnemyShip(FactionHQ hq, GlobalPosition from, bool dearest, out GlobalPosition at)
    {
        at = default;
        Unit? best = null;
        float bestScore = float.MinValue;
        foreach (TrackingInfo info in hq.trackingDatabase.Values)
        {
            if (info == null
                || !info.TryGetUnit(out Unit unit)
                || unit is not Ship
                || unit.disabled
                || unit.definition == null
                || CommanderGameAccess.IsFriendlyUnit(unit, hq)
                || !hq.TryGetKnownPosition(unit, out GlobalPosition known)
                || !FastMath.InRange(known, from, FleetSearchMeters))
            {
                continue;
            }

            float score = dearest ? unit.definition.value : -FastMath.Distance(from, known);
            if (score > bestScore)
            {
                best = unit;
                bestScore = score;
                at = known;
            }
        }

        return best;
    }

    /// <summary>Sends <paramref name="ship"/> to <paramref name="post"/> (onto the nearest sea lane if that is land) unless it is already headed near there.</summary>
    private static void PostShip(HiredCommander hired, Ship ship, GlobalPosition post)
    {
        post.y = 0f;
        if (CommanderGameAccess.SnapToTerrain(post).y > 0f && CommanderNavalPurchaseService.TryGetSeaLanePoint(post, out GlobalPosition lane))
        {
            post = lane;
        }

        if (hired.FleetPosts.TryGetValue(ship.persistentID, out GlobalPosition sent) && FastMath.InRange(sent, post, FleetPostSlackMeters))
        {
            return;
        }

        hired.FleetPosts[ship.persistentID] = post;
        CommanderGameAccess.SendDestination(ship, post, playerCommand: true);
    }

    private static Vector3 Flat(Vector3 direction)
    {
        direction.y = 0f;
        return direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward;
    }

    /// <summary>Hurt, or with Fleet Tender out of anti-ship rounds: it waits beside the carrier.</summary>
    private static bool FallsBack(Ship ship, bool tender)
    {
        return CommanderGameAccess.GetUnitCondition(ship) < FleetHurtCondition || (tender && AntiShipReach(ship) <= 0f && HasAntiShipStations(ship));
    }

    /// <summary>Host: the ships named from <paramref name="first"/> on, if they are <paramref name="hq"/>'s and not the carrier.</summary>
    private void AddFleet(FactionHQ hq, Airbase airbase, IReadOnlyList<string> ids, int first)
    {
        if (!hiredCommanders.TryGetValue(airbase, out HiredCommander hired)
            || !ReferenceEquals(hired.Hq, hq)
            || !IsCarrierDeck(airbase, out Ship carrier))
        {
            return;
        }

        int added = 0;
        for (int i = first; i < ids.Count; i++)
        {
            if (CommanderNetwork.TryUnit(ids[i], out Unit unit)
                && unit is Ship
                && !unit.disabled
                && !ReferenceEquals(unit, carrier)
                && ReferenceEquals(unit.NetworkHQ, hq))
            {
                foreach (HiredCommander other in hiredCommanders.Values)
                {
                    other.Fleet.Remove(unit.persistentID);
                }

                hired.Fleet.Add(unit.persistentID);
                added++;
            }
        }

        hired.FleetSize = hired.Fleet.Count;
        if (added > 0)
        {
            hired.Status = $"{added} ships joined the fleet.";
        }
    }

    /// <summary>Host, from the hired tick: formation every <see cref="FleetTickSeconds"/>, and a volley when one is due.</summary>
    private void TickFleet(FactionHQ hq, Ship carrier, HiredCommander hired)
    {
        if (Time.time < hired.NextFleetAt)
        {
            return;
        }

        hired.NextFleetAt = Time.time + FleetTickSeconds;
        fleetScratch.Clear();
        hired.Fleet.RemoveWhere(id => !id.TryGetUnit(out Unit unit) || unit is not Ship || unit.disabled || unit.NetworkHQ != hq);
        foreach (PersistentID id in hired.Fleet)
        {
            if (id.TryGetUnit(out Unit unit))
            {
                fleetScratch.Add((Ship)unit);
            }
        }

        hired.FleetSize = fleetScratch.Count;
        GlobalPosition home = carrier.GlobalPosition();
        Unit? threat = FindEnemyShip(hq, home, dearest: false, out GlobalPosition threatAt);
        Unit? target = FindEnemyShip(hq, home, dearest: true, out GlobalPosition targetAt);

        // The fleet faces whatever it knows of; with nothing known, the way the carrier points.
        Vector3 axis = threat != null ? Flat(threatAt - home) : Flat(carrier.transform.forward);
        PlaceCarrier(hq, carrier, hired, threat, threatAt, axis);
        PlaceEscorts(hq, carrier, hired, target, targetAt, axis);
        string volley = target != null ? TryFleetVolley(hq, carrier, hired, target) : string.Empty;
        hired.FleetStatus = fleetScratch.Count == 0
            ? " No ships assigned."
            : target != null
                ? $" Fleet of {fleetScratch.Count} on {CommanderGameAccess.GetUnitLabel(target)}.{volley}"
                : $" Fleet of {fleetScratch.Count} screening.";
    }

    /// <summary>
    /// The healthy ships fan out on an arc ahead of the carrier; at ATTACK focus, with a target their
    /// missiles cannot reach yet, the arc moves out towards it, never past <see cref="StrikeLeashMeters"/>.
    /// Hurt ships, and with Fleet Tender the empty ones too, fall in beside the carrier.
    /// </summary>
    private void PlaceEscorts(FactionHQ hq, Ship carrier, HiredCommander hired, Unit? target, GlobalPosition targetAt, Vector3 axis)
    {
        bool tender = HasTech(hq, CommanderTech.FleetTender);
        GlobalPosition home = carrier.GlobalPosition();
        float screen = tender ? TenderScreenMeters : PicketScreenMeters;
        if (target != null && hired.Focus > HiredDefenceFocus)
        {
            float reach = 0f;
            for (int i = 0; i < fleetScratch.Count; i++)
            {
                reach = Mathf.Max(reach, AntiShipReach(fleetScratch[i]));
            }

            float gap = FastMath.Distance(home, targetAt) - (reach * 0.85f);
            axis = Flat(targetAt - home);
            screen = Mathf.Clamp(gap, screen, StrikeLeashMeters * hired.Focus);
        }

        int line = 0;
        int lineCount = 0;
        for (int i = 0; i < fleetScratch.Count; i++)
        {
            lineCount += FallsBack(fleetScratch[i], tender) ? 0 : 1;
        }

        int back = 0;
        for (int i = 0; i < fleetScratch.Count; i++)
        {
            Ship ship = fleetScratch[i];
            CommanderGameAccess.SetUnitHoldPosition(ship, true);
            Vector3 offset;
            if (FallsBack(ship, tender))
            {
                // Beside the carrier, astern of it, alternating sides.
                float side = (back % 2 == 0 ? 1f : -1f) * (400f + (200f * (back / 2)));
                offset = (Quaternion.Euler(0f, 90f, 0f) * axis * side) - (axis * 500f);
                back++;
            }
            else
            {
                // An arc 120 degrees wide, centred on the axis.
                float angle = lineCount > 1 ? Mathf.Lerp(-60f, 60f, line / (float)(lineCount - 1)) : 0f;
                offset = Quaternion.Euler(0f, angle, 0f) * axis * screen;
                line++;
            }

            PostShip(hired, ship, home + offset);
        }
    }

    /// <summary>
    /// Every ship (the carrier too) whose missiles reach <paramref name="target"/> fires them at it
    /// in the same tick, so the salvo arrives together and saturates its defences. Not one ship
    /// alone while another could join in later; a fleet with one missile ship fires what it has.
    /// </summary>
    private string TryFleetVolley(FactionHQ hq, Ship carrier, HiredCommander hired, Unit target)
    {
        if (Time.time < hired.NextVolleyAt)
        {
            return string.Empty;
        }

        volleyScratch.Clear();
        int armed = HasAntiShipStations(carrier) ? 1 : 0;
        CollectVolley(carrier, target);
        for (int i = 0; i < fleetScratch.Count; i++)
        {
            armed += HasAntiShipStations(fleetScratch[i]) ? 1 : 0;
            CollectVolley(fleetScratch[i], target);
        }

        int ships = 0;
        Unit? last = null;
        for (int i = 0; i < volleyScratch.Count; i++)
        {
            ships += ReferenceEquals(volleyScratch[i].Ship, last) ? 0 : 1;
            last = volleyScratch[i].Ship;
        }

        if (ships == 0 || ships < Mathf.Min(2, armed))
        {
            return string.Empty;
        }

        if (HasTech(hq, CommanderTech.SaturationSalvo) && GetAbilityBlock(hq, CommanderTech.SaturationSalvo).Length == 0)
        {
            string status = StatusText;
            TryUseAbility(hq, CommanderTech.SaturationSalvo);
            StatusText = status;
        }

        for (int i = 0; i < volleyScratch.Count; i++)
        {
            CommanderFireNow.Request(volleyScratch[i].Ship, volleyScratch[i].Key, quiet: true, target);
        }

        hired.NextVolleyAt = Time.time + VolleyCooldownSeconds;
        return $" Volley from {ships} ships.";
    }

    /// <summary>Each missile type aboard <paramref name="ship"/> with rounds left and <paramref name="target"/> in its reach.</summary>
    private void CollectVolley(Ship ship, Unit target)
    {
        if (ship.weaponStations == null)
        {
            return;
        }

        for (int i = 0; i < ship.weaponStations.Count; i++)
        {
            WeaponStation station = ship.weaponStations[i];
            string key = IsAntiShip(station) ? CommanderFireNow.GetFireKey(station.WeaponInfo) : string.Empty;
            if (key.Length > 0
                && station.Ammo > 0
                && CommanderFireNow.CanReach(ship, station, target)
                && !volleyScratch.Contains((ship, key)))
            {
                volleyScratch.Add((ship, key));
            }
        }
    }
}
