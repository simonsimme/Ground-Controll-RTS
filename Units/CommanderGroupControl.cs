using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// GROUP CONTROL's target and volleys: one hostile unit the whole selection is pointed at, and a
/// FIRE per weapon type that every selected unit carrying it fires at that target.
/// </summary>
/// <remarks>
/// The rounds go through <see cref="CommanderFireNow"/>, the single-unit FIRE button's own path, with
/// the target handed in; the target itself is local to this machine and goes to the host with each
/// FIRE. Guns get no volley (a gun only hits what its turret is on): ATTACK gives them the target.
/// </remarks>
internal static class CommanderGroupControl
{
    /// <summary>How far from a map click a known hostile may be and still be picked.</summary>
    private const float MapPickMeters = 400f;

    /// <summary>Each control group keeps its own targets.</summary>
    private static readonly Dictionary<int, List<Unit>> GroupTargets = new();

    /// <summary>A selection that is no control group keeps its targets only until the selection changes.</summary>
    private static readonly List<Unit> LooseTargets = new();
    private static readonly List<Unit> NoTargets = new();
    private static int looseRevision = -1;
    private static int boundGroup;
    private static int boundRevision = -1;

    /// <summary>True while PICK TARGET waits for the click on a hostile unit.</summary>
    internal static bool AwaitingTarget { get; private set; }

    /// <summary>The current selection's first target, or null with none.</summary>
    internal static Unit? Target => Targets.Count > 0 ? Targets[0] : null;

    /// <summary>
    /// The current selection's targets in the order they were picked (shift adds), the dead ones
    /// dropped. The live list: read it, do not keep it.
    /// </summary>
    internal static List<Unit> Targets
    {
        get
        {
            List<Unit> targets = boundGroup > 0
                ? GroupTargets.TryGetValue(boundGroup, out List<Unit> grouped) ? grouped : NoTargets
                : looseRevision == boundRevision ? LooseTargets : NoTargets;
            targets.RemoveAll(t => t == null || t.disabled);
            return targets;
        }
    }

    /// <summary>
    /// Points <see cref="Target"/> at the selection the window is showing: its control group, or
    /// with none (group 0) that exact selection. A hidden window binds revision -1, which has no target.
    /// </summary>
    internal static void Bind(int controlGroup, int selectionRevision)
    {
        boundGroup = controlGroup;
        boundRevision = selectionRevision;
    }

    internal static void Arm()
    {
        CommanderAreaFire.Cancel();
        AwaitingTarget = true;
    }

    internal static void Cancel()
    {
        AwaitingTarget = false;
    }

    internal static void ClearTarget()
    {
        EditableTargets().Clear();
    }

    internal static void Reset()
    {
        GroupTargets.Clear();
        LooseTargets.Clear();
        looseRevision = -1;
        AwaitingTarget = false;
    }

    /// <summary>The bracket on each target, in the world and on the map, at where the faction last saw it.</summary>
    internal static void Draw(Camera camera)
    {
        List<Unit> targets = Targets;
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        if (hq == null)
        {
            return;
        }

        Color color = new(1f, 0.42f, 0.24f, 0.9f);
        CommanderTacticalMapService? map = CommanderTacticalMapService.Instance;
        for (int i = 0; i < targets.Count; i++)
        {
            if (!hq.TryGetKnownPosition(targets[i], out GlobalPosition known))
            {
                continue;
            }

            Vector3 screen = camera.WorldToScreenPoint(known.ToLocalPosition());
            if (screen.z > 0f)
            {
                string label = targets.Count > 1 ? $"GROUP TARGET {i + 1}" : "GROUP TARGET";
                CommanderUiTheme.DrawWorldMarker(CommanderUiScale.ScreenToGui(screen), label, color, 44f);
            }

            if (map != null && map.TryWorldToMapScreen(known, out Vector2 mapScreen))
            {
                CommanderUiTheme.DrawWorldMarker(CommanderUiScale.ScreenToGui(mapScreen), string.Empty, color, 22f);
            }
        }
    }

    /// <summary>
    /// The click that picks the target: the hostile marker or model under the cursor, else on the
    /// map (or bare ground) the known hostile nearest the clicked point. A plain click replaces the
    /// targets and ends picking; with <paramref name="add"/> (shift) it adds one and keeps picking,
    /// so a shift-click never falls through to selection and drops the targets with the selection.
    /// </summary>
    internal static void Pick(Vector2 mousePosition, bool overMap, bool add)
    {
        AwaitingTarget = add;
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        Unit? picked = null;
        if (!overMap)
        {
            if (CommanderMarkerService.Instance?.TryGetMarkerUnitAt(mousePosition, out Unit marker) == true)
            {
                picked = marker;
            }
            else if (CommanderGameAccess.TryRaycastHostileUnit(mousePosition, out Unit hit))
            {
                picked = hit;
            }
        }

        if (picked == null || CommanderGameAccess.IsFriendlyUnit(picked, hq))
        {
            GlobalPosition point = default;
            bool hasPoint = overMap
                ? SceneSingleton<DynamicMap>.i?.TryGetCursorCoordinates(out point) == true
                : CommanderGameAccess.TryRaycastWorldPosition(mousePosition, out point);
            picked = hasPoint && hq != null ? FindKnownHostileNear(hq, point) : null;
        }

        if (picked == null)
        {
            CommanderNotice.Fail("GROUP TARGET: no known enemy there.");
            return;
        }

        List<Unit> targets = EditableTargets();
        if (!add)
        {
            targets.Clear();
        }

        if (!targets.Contains(picked))
        {
            targets.Add(picked);
        }

        CommanderOrderPing.Show(picked.GlobalPosition(), attack: true);
    }

    /// <summary>
    /// A right-click attack on a hostile while the GROUP window is open becomes the group's target
    /// too, the same as PICK TARGET: a plain order replaces the targets, a shift-queued one adds.
    /// </summary>
    internal static void OnAttackOrder(Unit target, bool append)
    {
        if (boundRevision < 0 || target.disabled || CommanderGameAccess.IsFriendlyUnit(target, CommanderGameAccess.GetLocalHq()))
        {
            return;
        }

        List<Unit> targets = EditableTargets();
        if (!append)
        {
            targets.Clear();
        }

        if (!targets.Contains(target))
        {
            targets.Add(target);
        }
    }

    /// <summary>
    /// Every selected unit that carries <paramref name="weaponKey"/> fires it at the targets, or,
    /// with none, at what each one is already on. Several targets are shared out round the carriers,
    /// each unit on the next one it can reach. Only the first press reports a unit's refusal (the
    /// banner holds one line, so the last refusal is what shows); the repeats of a held button stay quiet.
    /// </summary>
    internal static void Volley(IReadOnlyList<Unit> selection, string weaponKey, bool quiet)
    {
        List<Unit> targets = Targets;
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        int carriers = 0;
        int inReach = 0;
        for (int i = 0; i < selection.Count; i++)
        {
            Unit unit = selection[i];
            WeaponStation? station = FindStation(unit, weaponKey);
            if (station == null || !CommanderGameAccess.IsFriendlyUnit(unit, hq))
            {
                continue;
            }

            bool dropsAnyway = station.WeaponInfo.bomb || station.WeaponInfo.glideBomb;
            Unit? aim = null;
            for (int t = 0; t < targets.Count && aim == null; t++)
            {
                Unit candidate = targets[(carriers + t) % targets.Count];
                if (dropsAnyway || CommanderFireNow.CanReach(unit, station, candidate))
                {
                    aim = candidate;
                }
            }

            carriers++;
            if (targets.Count == 0 || aim != null)
            {
                inReach++;
                CommanderFireNow.Request(unit, weaponKey, quiet, aim);
            }
        }

        if (!quiet && carriers > 0 && inReach == 0)
        {
            CommanderNotice.Fail("VOLLEY: the target is out of reach of every unit carrying that weapon.");
        }
    }

    /// <summary>A station on the unit carrying that weapon with rounds left.</summary>
    internal static WeaponStation? FindStation(Unit? unit, string weaponKey)
    {
        if (unit == null || unit.disabled || unit.weaponStations == null)
        {
            return null;
        }

        for (int i = 0; i < unit.weaponStations.Count; i++)
        {
            WeaponStation station = unit.weaponStations[i];
            if (station?.WeaponInfo != null && station.WeaponInfo.name == weaponKey && station.Ammo > 0)
            {
                return station;
            }
        }

        return null;
    }

    /// <summary>The bound selection's target list, made current for it.</summary>
    private static List<Unit> EditableTargets()
    {
        if (boundGroup > 0)
        {
            if (!GroupTargets.TryGetValue(boundGroup, out List<Unit> grouped))
            {
                grouped = new List<Unit>();
                GroupTargets[boundGroup] = grouped;
            }

            return grouped;
        }

        if (looseRevision != boundRevision)
        {
            LooseTargets.Clear();
            looseRevision = boundRevision;
        }

        return LooseTargets;
    }

    private static Unit? FindKnownHostileNear(FactionHQ hq, GlobalPosition point)
    {
        Unit? best = null;
        float bestDistance = MapPickMeters;
        foreach (TrackingInfo info in hq.trackingDatabase.Values)
        {
            if (info == null
                || !info.TryGetUnit(out Unit unit)
                || unit == null
                || unit.disabled
                || unit is Missile
                || CommanderGameAccess.IsFriendlyUnit(unit, hq)
                || !hq.TryGetKnownPosition(unit, out GlobalPosition known))
            {
                continue;
            }

            float distance = CommanderGameAccess.HorizontalDistance(known.ToLocalPosition(), point.ToLocalPosition());
            if (distance < bestDistance)
            {
                best = unit;
                bestDistance = distance;
            }
        }

        return best;
    }
}
