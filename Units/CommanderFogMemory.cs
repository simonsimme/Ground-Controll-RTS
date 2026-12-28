using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The host's record of what each side has explored and which enemy buildings it has had in sight. Every
/// machine draws the shroud from its own side's units as they are now, so a player who joined late or came
/// back after a disconnect started on black ground. The host remembers for every side, whether anyone is on
/// it or not, and <see cref="CommanderFogOfWarService"/> hands it to whoever plays that side.
/// </summary>
/// <remarks>
/// A few units a frame, and a unit's circle is only written again once it has moved, so standing armies
/// cost almost nothing. A dedicated server has no height map (it is baked on the graphics card), so an
/// aircraft's height over the ground is a raycast.
/// </remarks>
internal sealed class CommanderFogMemory
{
    private const int UnitsPerFrame = 40;

    /// <summary>A circle is written again once it moved this fraction of its radius: 500 m for a 20 km one.</summary>
    private const int MoveFraction = 40;

    private readonly Dictionary<FactionHQ, Side> sides = new();
    private readonly Dictionary<uint, Look> lastLooks = new();
    private readonly List<Unit> buildings = new();
    private Vector2 mapSize;
    private float cell;
    private int vertsX;
    private int vertsZ;
    private int cursor;

    internal static void SelfCheck()
    {
        // Starts explored, a run over one varint byte, and a run to the very end.
        bool[] cells = new bool[1000];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = i < 3 || (i > 400 && i < 700) || i == 999;
        }

        bool[] back = new bool[cells.Length];
        bool same = TryDecode(Encode(cells), back);
        for (int i = 0; same && i < cells.Length; i++)
        {
            same = cells[i] == back[i];
        }

        if (!same || TryDecode(Encode(cells), new bool[999]) || TryDecode(Encode(cells), new bool[1001]))
        {
            CommanderPlugin.Log.LogError("Fog memory self-check FAILED: explored ground does not survive the trip to a guest.");
        }
    }

    /// <summary>Run lengths, unexplored first, as variable-length bytes in base 64: a few kB for a whole map.</summary>
    internal static string Encode(bool[] explored)
    {
        using MemoryStream bytes = new();
        bool state = false;
        int run = 0;
        for (int i = 0; i <= explored.Length; i++)
        {
            if (i < explored.Length && explored[i] == state)
            {
                run++;
                continue;
            }

            int left = run;
            for (; left >= 0x80; left >>= 7)
            {
                bytes.WriteByte((byte)(left | 0x80));
            }

            bytes.WriteByte((byte)left);
            state = !state;
            run = 1;
        }

        return Convert.ToBase64String(bytes.ToArray());
    }

    /// <summary>False when the runs do not fill <paramref name="explored"/> exactly: another map's grid.</summary>
    internal static bool TryDecode(string text, bool[] explored)
    {
        byte[] bytes = Convert.FromBase64String(text);
        bool state = false;
        int at = 0;
        int run = 0;
        int shift = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            run |= (bytes[i] & 0x7f) << shift;
            shift += 7;
            if ((bytes[i] & 0x80) != 0 && shift < 28)
            {
                continue;
            }

            if (run > explored.Length - at)
            {
                return false;
            }

            for (int end = at + run; at < end; at++)
            {
                explored[at] = state;
            }

            state = !state;
            run = 0;
            shift = 0;
        }

        return at == explored.Length;
    }

    internal void ResetSession()
    {
        sides.Clear();
        lastLooks.Clear();
        buildings.Clear();
        cell = 0f;
        cursor = 0;
    }

    internal bool TryGet(FactionHQ hq, out Side side)
    {
        return sides.TryGetValue(hq, out side);
    }

    /// <summary>Per frame, host and singleplayer only.</summary>
    internal void Tick()
    {
        if (cell <= 0f && !TryInit())
        {
            return;
        }

        List<Unit> units = UnitRegistry.allUnits;
        for (int i = Mathf.Min(UnitsPerFrame, units.Count); i > 0; i--)
        {
            if (cursor >= units.Count)
            {
                cursor = 0;
                EndPass(units);
            }

            Unit unit = units[cursor++];
            if (unit != null && !unit.disabled && unit is not PilotDismounted && unit.NetworkHQ != null)
            {
                See(unit, unit.NetworkHQ);
            }
        }
    }

    private bool TryInit()
    {
        MapSettings? map = NetworkSceneSingleton<LevelInfo>.i?.LoadedMapSettings;
        if (map == null)
        {
            return false;
        }

        mapSize = map.MapSize;
        CommanderFogShroud.Grid(mapSize, out cell, out vertsX, out vertsZ);
        return true;
    }

    private void EndPass(List<Unit> units)
    {
        foreach (Side side in sides.Values)
        {
            if (side.Changed)
            {
                side.Changed = false;
                side.Revision++;
            }
        }

        buildings.Clear();
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i] is Building building && building != null && !building.disabled && building.NetworkHQ != null)
            {
                buildings.Add(building);
            }
        }
    }

    private void See(Unit unit, FactionHQ hq)
    {
        float radius = CommanderFogShroud.Sight(unit);
        if (radius <= 0f)
        {
            return;
        }

        GlobalPosition at = unit.GlobalPosition();
        if (unit is Aircraft || unit is Missile)
        {
            // The same smaller circle from up high as the shroud draws.
            float above = Mathf.Max(0f, at.y);
            if (Physics.Raycast(unit.transform.position, Vector3.down, out RaycastHit hit, above + 1f, PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore))
            {
                above = hit.distance;
            }

            if (above >= radius)
            {
                return;
            }

            radius = Mathf.Sqrt((radius * radius) - (above * above));
        }

        if (!sides.TryGetValue(hq, out Side side))
        {
            side = new Side(vertsX * vertsZ);
            sides[hq] = side;
        }

        Look look = new(hq, Column(at.x), Row(at.z), Mathf.CeilToInt(radius / cell));
        int limit = look.Reach * look.Reach;
        for (int i = 0; i < buildings.Count; i++)
        {
            Unit building = buildings[i];
            if (building == null || building.disabled || building.NetworkHQ == hq)
            {
                continue;
            }

            GlobalPosition spot = building.GlobalPosition();
            int dx = Mathf.Clamp(Column(spot.x), 0, vertsX - 1) - look.X;
            int dz = Mathf.Clamp(Row(spot.z), 0, vertsZ - 1) - look.Z;
            if ((dx * dx) + (dz * dz) <= limit && side.SeenBuildings.Add(building.persistentID.Id))
            {
                side.Changed = true;
            }
        }

        uint id = unit.persistentID.Id;
        if (!lastLooks.TryGetValue(id, out Look last) || !last.Covers(look))
        {
            lastLooks[id] = look;
            Explore(side, look);
        }
    }

    private void Explore(Side side, Look look)
    {
        for (int z = Mathf.Max(0, look.Z - look.Reach); z <= Mathf.Min(vertsZ - 1, look.Z + look.Reach); z++)
        {
            int dz = z - look.Z;
            int half = Mathf.FloorToInt(Mathf.Sqrt((look.Reach * look.Reach) - (dz * dz)));
            int end = (z * vertsX) + Mathf.Min(vertsX - 1, look.X + half);
            for (int v = (z * vertsX) + Mathf.Max(0, look.X - half); v <= end; v++)
            {
                if (!side.Explored[v])
                {
                    side.Explored[v] = true;
                    side.Changed = true;
                }
            }
        }
    }

    private int Column(float x)
    {
        return Mathf.RoundToInt((x + (mapSize.x * 0.5f)) / cell);
    }

    private int Row(float z)
    {
        return Mathf.RoundToInt((z + (mapSize.y * 0.5f)) / cell);
    }

    /// <summary>A unit's circle on the grid, for the side it was on.</summary>
    private readonly struct Look
    {
        internal readonly FactionHQ Hq;
        internal readonly int X;
        internal readonly int Z;
        internal readonly int Reach;

        internal Look(FactionHQ hq, int x, int z, int reach)
        {
            Hq = hq;
            X = x;
            Z = z;
            Reach = reach;
        }

        internal bool Covers(Look next)
        {
            int slack = next.Reach / MoveFraction;
            return ReferenceEquals(Hq, next.Hq)
                && next.Reach <= Reach + slack
                && Mathf.Abs(next.X - X) <= slack
                && Mathf.Abs(next.Z - Z) <= slack;
        }
    }

    internal sealed class Side
    {
        private string encoded = string.Empty;
        private int encodedRevision = -1;

        internal Side(int cells)
        {
            Explored = new bool[cells];
        }

        internal bool[] Explored { get; }

        internal HashSet<uint> SeenBuildings { get; } = new();

        internal int Revision { get; set; }

        internal bool Changed { get; set; }

        /// <summary>Kept per revision, so a whole team asking costs one encoding.</summary>
        internal string Encoded()
        {
            if (encodedRevision != Revision)
            {
                encodedRevision = Revision;
                encoded = Encode(Explored);
            }

            return encoded;
        }
    }
}
