using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Convoy orders: with the PRESET formation, two or more vehicles of one spawned convoy (see
/// <see cref="CommanderConvoyService"/>) drive like any group and end on the spots they were built
/// with instead of the ring, line, column or wedge slots.
/// </summary>
internal sealed partial class CommanderMoveService
{
    /// <summary>A preset spot with a building or a vehicle from outside the group this close is moved.</summary>
    private const float ConvoySpotClearMeters = 8f;

    private static readonly Collider[] ConvoySpotHits = new Collider[32];
    private readonly HashSet<Unit> convoyGroupUnits = new();
    private readonly List<Vector2> convoyChosen = new();
    private readonly List<UnitOrder> convoyOrders = new();

    /// <summary>Convoys keep their own spots; off, they take the chosen shape like any group.</summary>
    internal static bool ConvoyPreset { get; set; } = true;

    /// <summary>The formation button's label: PRESET while it applies to the selection.</summary>
    internal static string FormationLabel => ConvoyPreset && Instance?.SelectionIsConvoy() == true
        ? "PRESET"
        : Formation.ToString().ToUpperInvariant();

    /// <summary>True when two or more selected vehicles share a convoy, so PRESET can apply.</summary>
    internal bool SelectionIsConvoy()
    {
        IReadOnlyList<Unit> selection = selectionService.SelectedUnits;
        for (int i = 0; i < selection.Count; i++)
        {
            if (CommanderConvoyService.TryGetMember(selection[i], out CommanderConvoyService.LiveMember member)
                && CountSelected(member.Convoy) >= 2)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A convoy order that is not a click: the depot sending a convoy it just built to its rally point
    /// or, on AUTO ATTACK, at the enemy's base. The vehicles get the same order a player's move to
    /// <paramref name="point"/> would give them, ending on the convoy's spots.
    /// </summary>
    internal bool IssueConvoyMove(IReadOnlyList<Unit> units, GlobalPosition point, float? fixedHeading = null)
    {
        Vector3 centre = Vector3.zero;
        int count = 0;
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i] != null && !units[i].disabled)
            {
                centre += units[i].transform.position;
                count++;
            }
        }

        if (count == 0)
        {
            return false;
        }

        // FREE SEND sends one vehicle at a time; each turned the layout its own way and two spots overlapped.
        float heading = fixedHeading ?? Yaw(centre / count, point.ToLocalPosition(), 0f);
        OrderGroup group = new();
        for (int i = 0; i < units.Count; i++)
        {
            Unit unit = units[i];
            if (unit == null || unit.disabled || !CommanderGameAccess.ShouldAllowCommanderMove(unit))
            {
                continue;
            }

            UnitOrder order = new()
            {
                Spacing = GroundFormationSpacingMeters,
                Shape = Formation,
                Heading = heading,
                Group = group,
                Convoy = CommanderConvoyService.TryGetMember(unit, out CommanderConvoyService.LiveMember member) ? member : null,
            };
            order.Waypoints.Add(point);
            order.Actions.Add(CommanderWaypointAction.None);
            order.ResetProgress();
            orders[unit] = order;
            stoppedUnits.Remove(unit);
            playerDestinations.Remove(unit);
            CommanderGameAccess.SetUnitHoldPosition(unit, false);
        }

        PickConvoySpots(group);
        RefreshOrderFlags();
        AdvanceRoutes(force: true);
        return true;
    }

    private static float Yaw(Vector3 from, Vector3 to, float fallback)
    {
        Vector3 travel = to - from;
        travel.y = 0f;
        return travel.sqrMagnitude < 1f ? fallback : Mathf.Atan2(travel.x, travel.z) * Mathf.Rad2Deg;
    }

    private static GlobalPosition Offset(GlobalPosition anchor, float yaw, Vector2 meters)
    {
        return anchor + (Quaternion.Euler(0f, yaw, 0f) * new Vector3(meters.x, 0f, meters.y));
    }

    /// <summary>A world point in the order's convoy frame at its last travel point.</summary>
    private static Vector2 Frame(UnitOrder order, GlobalPosition point)
    {
        Vector3 local = Quaternion.Euler(0f, -order.Heading, 0f) * (point.ToLocalPosition() - order.Waypoints[order.Waypoints.Count - 1].ToLocalPosition());
        return new Vector2(local.x, local.z);
    }

    /// <summary>Where a convoy vehicle stands at travel point <paramref name="index"/>.</summary>
    private static GlobalPosition Station(UnitOrder order, int index)
    {
        return order.Convoy == null
            ? CommanderDestinationFormation.ApplyOffset(order.Waypoints[index], order.FormationSlot, order.Spacing, order.Shape, order.Heading)
            : Offset(order.Waypoints[index], order.Heading, order.Convoy.Slot.Deploy + order.ConvoyShift);
    }

    /// <summary>
    /// Moves each convoy spot of <paramref name="group"/> that is built over, has a vehicle from
    /// outside the group parked on it, or sits on another vehicle's spot of this order, to the nearest
    /// free point. A vehicle sent onto a taken spot bumped into what was there and backed off for ever.
    /// </summary>
    private void PickConvoySpots(OrderGroup group)
    {
        convoyGroupUnits.Clear();
        convoyChosen.Clear();
        convoyOrders.Clear();
        foreach (KeyValuePair<Unit, UnitOrder> entry in orders)
        {
            UnitOrder order = entry.Value;
            if (!ReferenceEquals(order.Group, group) || order.Waypoints.Count == 0)
            {
                continue;
            }

            convoyGroupUnits.Add(entry.Key);
            order.ConvoyShift = Vector2.zero;
            if (order.Convoy != null)
            {
                convoyOrders.Add(order);
            }
            else
            {
                // Ring slot 0 is the centre, where a preset vehicle may stand too.
                convoyChosen.Add(Frame(order, Station(order, order.Waypoints.Count - 1)));
            }
        }

        for (int i = 0; i < convoyOrders.Count; i++)
        {
            UnitOrder order = convoyOrders[i];
            Vector2 spot = order.Convoy!.Slot.Deploy;
            Vector2 best = spot;
            for (int ring = 0; ring <= 8; ring++)
            {
                float bestDistance = float.MaxValue;
                for (int dx = -ring; dx <= ring; dx++)
                {
                    for (int dy = -ring; dy <= ring; dy++)
                    {
                        Vector2 candidate = spot + (new Vector2(dx, dy) * 5f);
                        float distance = (candidate - spot).sqrMagnitude;
                        if ((Mathf.Abs(dx) == ring || Mathf.Abs(dy) == ring)
                            && distance < bestDistance
                            && IsConvoySpotFree(order, candidate))
                        {
                            best = candidate;
                            bestDistance = distance;
                        }
                    }
                }

                if (bestDistance < float.MaxValue)
                {
                    break;
                }
            }

            order.ConvoyShift = best - spot;
            convoyChosen.Add(best);
        }
    }

    private bool IsConvoySpotFree(UnitOrder order, Vector2 offset)
    {
        for (int i = 0; i < convoyChosen.Count; i++)
        {
            if ((convoyChosen[i] - offset).sqrMagnitude < CommanderConvoyService.MinGapMeters * CommanderConvoyService.MinGapMeters)
            {
                return false;
            }
        }

        GlobalPosition spot = Offset(order.Waypoints[order.Waypoints.Count - 1], order.Heading, offset);
        if (CommanderBuildPreview.IsBuiltOver(spot, ConvoySpotClearMeters))
        {
            return false;
        }

        int hits = Physics.OverlapSphereNonAlloc(spot.ToLocalPosition(), ConvoySpotClearMeters, ConvoySpotHits, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < hits; i++)
        {
            if (ConvoySpotHits[i] != null
                && ConvoySpotHits[i].GetComponentInParent<Unit>() is GroundVehicle vehicle
                && !vehicle.disabled
                && !convoyGroupUnits.Contains(vehicle))
            {
                return false;
            }
        }

        return true;
    }

    private int CountSelected(CommanderConvoyService.LiveConvoy convoy)
    {
        int count = 0;
        IReadOnlyList<Unit> selection = selectionService.SelectedUnits;
        for (int i = 0; i < selection.Count; i++)
        {
            if (CommanderConvoyService.TryGetMember(selection[i], out CommanderConvoyService.LiveMember member)
                && ReferenceEquals(member.Convoy, convoy))
            {
                count++;
            }
        }

        return count;
    }
}
