using System;
using System.Collections.Generic;
using NuclearOption.Effects;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GroundControlRts;

/// <summary>
/// The ground half of fog of war, drawn the way an Age of Empires map is: black where the local
/// faction has never looked, dimmed where it has looked before, clear inside the sight of its own
/// units and buildings right now. Sight is each unit's eyes, the largest <c>visualRange</c> of its
/// <c>TargetDetector</c>s (for an aircraft, the ground circle that range reaches from its altitude); radar does not lift the shroud (it finds contacts, not ground), but a
/// contact radar holds is still drawn on top of it by <see cref="CommanderFogOfWarService"/>.
/// </summary>
/// <remarks>
/// A grid of black vertices draped over the whole map, a little above the highest ground around each
/// vertex so trees and resources sit under it, and above any map structure taller than that (houses,
/// windmills, pylons). Where the state changes, a wall of the darker side's shade drops from that roof
/// to the ground (marching squares, so a sight circle's edge is smooth), so a low camera looking
/// sideways sees the shade too, and the camera is kept above the roof over ground it cannot see now.
/// Each vertex's alpha is its state. URP has no
/// projector and a plugin cannot compile a shader, so this is a mesh in the game's own
/// <c>Hidden/Internal-Colored</c>, cut into chunks so a change re-uploads only the chunks it touched.
/// Explored ground is remembered all match; the shroud is drawn in every view but your own aircraft's.
/// </remarks>
internal sealed class CommanderFogShroud
{
    private const int ChunkCells = 64;
    private const float MinimumCell = 100f;
    private const int MaximumCellsPerSide = 800;
    private const float LiftMeters = 30f;
    private const float StampSeconds = 0.5f;
    private const int ChunksBuiltPerFrame = 4;

    /// <summary>Height-map rows folded into <see cref="peak"/> a frame: 16 frames for a 4096 px bake.</summary>
    private const int PeakRowsPerFrame = 256;

    private const float MinimumSight = 500f;

    // Aircraft eyes reach far further than a vehicle's: a Cricket spotted targets well outside the old
    // 3 km clamp. This only bounds the stamp's cost (a 20 km circle is ~125k cells at 100 m).
    private const float MaximumSight = 20000f;

    private const float BuildingSight = 800f;
    private const float UnitSight = 1500f;

    /// <summary>A renderer wider than this is terrain, sea or sky, not a structure to roof over.</summary>
    private const float MaxStructureSpan = 2000f;

    /// <summary>Nothing built on the map is taller than this; anything above it is sky or a plane.</summary>
    private const float MaxStructureHeight = 400f;

    private const float CameraClearance = 5f;

    /// <summary><see cref="GroundLight"/> at noon under a clear sky, measured in the game.</summary>
    private const float NoonLight = 4.9f;

    private const byte Visible = 0;
    private const byte Explored = 1;
    private const byte Unexplored = 2;

    // Explored ground is light grey, not dim black: the roof is translucent and draped over the hills,
    // so a low look across a ridge (or over a roofed relic) passes through it two or three times. Black
    // layers stacked into black bands there; grey layers only ever stack towards grey.
    private static readonly Color32[] Shades = { new(0, 0, 0, 0), new(190, 190, 190, 120), new(0, 0, 0, 255) };

    // Marching squares: for each corner mask (c0 bottom-left, c1 bottom-right, c2 top-right, c3 top-left
    // inside), up to two segments between edge midpoints (e0 bottom, e1 right, e2 top, e3 left).
    private static readonly int[][] Segments =
    {
        Array.Empty<int>(), new[] { 3, 0 }, new[] { 0, 1 }, new[] { 3, 1 },
        new[] { 1, 2 }, new[] { 3, 0, 1, 2 }, new[] { 0, 2 }, new[] { 3, 2 },
        new[] { 2, 3 }, new[] { 0, 2 }, new[] { 0, 1, 2, 3 }, new[] { 1, 2 },
        new[] { 1, 3 }, new[] { 0, 1 }, new[] { 3, 0 }, Array.Empty<int>(),
    };

    private static readonly Dictionary<UnitDefinition, float> SightByDefinition = new();
    private static readonly List<TargetDetector> Detectors = new();

    private static CommanderFogShroud? current;

    private readonly CommanderStrategicHeightMap heightMap = new(50f);
    private readonly List<Vector3> wallVertices = new();
    private readonly List<Color32> wallColors = new();
    private readonly List<int> wallTriangles = new();

    /// <summary>Map scenery (not units) by nearest vertex, hidden until that vertex is first seen.</summary>
    private readonly Dictionary<int, List<Renderer>> scenery = new();
    private List<int> visibleNow = new();
    private List<int> visiblePrevious = new();

    private Vector2 mapSize;
    private float cell;
    private int vertsX;
    private int vertsZ;
    private int chunksX;
    private int chunksZ;
    private byte[]? shade;
    private int[]? stamp;
    private int stampId;
    private bool[]? dirty;
    private Mesh?[]? meshes;
    private Color32[]?[]? colors;
    private Mesh?[]? walls;

    // Per vertex, global y: the roof, the ground under it, and the roof a structure asks for.
    private float[]? roof;
    private float[]? floor;
    private float[]? raise;

    // Per vertex, global y: the highest height pixel whose nearest vertex it is. Filled a few rows a frame.
    private float[]? peak;
    private int peakRow;
    private int built;
    private GameObject? root;
    private Material? material;
    private float appliedDim = 1f;
    private float nextStampAt;
    private bool sceneryHidden;

    /// <summary>The shroud is laid and can be told what its side has explored.</summary>
    internal bool IsReady => shade != null;

    /// <summary>
    /// The lowest the RTS camera may go here, local y: just above the roof over ground the local side
    /// cannot see now, so it never looks out from under the shade. Negative infinity elsewhere.
    /// </summary>
    internal static float CameraFloor(Vector3 local)
    {
        CommanderFogShroud? shroud = current;
        if (shroud?.root == null || !shroud.root.activeSelf)
        {
            return float.NegativeInfinity;
        }

        return shroud.FloorAt(local.ToGlobalPosition());
    }

    /// <summary>
    /// Whether this spot is inside the local side's sight right now, by eye, not radar.
    /// False when the shroud is not laid yet (still baking, or fog off), and the caller decides alone.
    /// </summary>
    internal static bool TryIsInSight(GlobalPosition at, out bool inSight)
    {
        CommanderFogShroud? shroud = current;
        if (shroud?.shade == null)
        {
            inSight = false;
            return false;
        }

        inSight = shroud.shade[shroud.NearestVertex(at)] == Visible;
        return true;
    }

    /// <summary>Whether this spot is in sight now or was once (not the black ground). True when the shroud is not laid.</summary>
    internal static bool IsExplored(GlobalPosition at)
    {
        CommanderFogShroud? shroud = current;
        return shroud?.shade == null || shroud.shade[shroud.NearestVertex(at)] != Unexplored;
    }

    /// <summary>How far a unit sees ground by eye, metres; 0 for a missile with only a seeker.</summary>
    internal static float Sight(Unit unit)
    {
        UnitDefinition? definition = unit.definition;
        if (definition != null && SightByDefinition.TryGetValue(definition, out float cached))
        {
            return cached;
        }

        // A missile sees only through an optical detector, the Eyeball Mk.II's sensor suite (the same
        // test as CommanderFireNow.IsSensorStore); a seeker is a Radar and lifts no shade.
        bool missile = unit is Missile;
        unit.GetComponentsInChildren(true, Detectors);
        float sight = 0f;
        for (int i = 0; i < Detectors.Count; i++)
        {
            if (!missile || Detectors[i] is not Radar)
            {
                sight = Mathf.Max(sight, Detectors[i].GetVisualRange());
            }
        }

        sight = missile
            ? (sight > 0f ? Mathf.Clamp(sight, MinimumSight, MaximumSight) : 0f)
            : Mathf.Clamp(sight > 0f ? sight : (unit is Building ? BuildingSight : UnitSight), MinimumSight, MaximumSight);

        if (definition != null)
        {
            SightByDefinition[definition] = sight;
            if (sight > 0f)
            {
                CommanderPlugin.Log.LogInfo($"Fog shroud: {definition.unitName} sees {sight:0} m.");
            }
        }

        return sight;
    }

    /// <summary>The grid for a map this size, the same on every machine.</summary>
    internal static void Grid(Vector2 size, out float cellSize, out int columns, out int rows)
    {
        cellSize = Mathf.Max(MinimumCell, Mathf.Max(size.x, size.y) / MaximumCellsPerSide);
        columns = Mathf.CeilToInt(size.x / cellSize) + 1;
        rows = Mathf.CeilToInt(size.y / cellSize) + 1;
    }

    /// <summary>The player changed sides: what the old side explored is not the new side's to see.</summary>
    internal void Forget()
    {
        if (shade == null)
        {
            return;
        }

        for (int i = 0; i < shade.Length; i++)
        {
            shade[i] = Unexplored;
        }

        for (int i = 0; i < dirty!.Length; i++)
        {
            dirty[i] = true;
        }

        visiblePrevious.Clear();
        SetSceneryHidden(true);
    }

    /// <summary>Ground the side has explored without this machine there to see it, from the host's memory.</summary>
    internal void Remember(bool[] explored)
    {
        for (int v = 0; v < explored.Length; v++)
        {
            if (explored[v] && shade![v] == Unexplored)
            {
                RevealScenery(v);
                shade[v] = Explored;
                MarkDirty(v % vertsX, v / vertsX);
            }
        }
    }

    /// <summary>An empty grid to decode the host's memory into, <see cref="IsReady"/> first.</summary>
    internal bool[] NewGrid()
    {
        return new bool[shade!.Length];
    }

    internal void ResetSession()
    {
        if (root != null)
        {
            Object.Destroy(root);
        }

        root = null;
        heightMap.Reset();
        shade = null;
        stamp = null;
        dirty = null;
        meshes = null;
        colors = null;
        walls = null;
        roof = null;
        floor = null;
        raise = null;
        peak = null;
        peakRow = 0;
        current = null;
        built = 0;
        visibleNow.Clear();
        visiblePrevious.Clear();
        SightByDefinition.Clear();

        // The scene went with its scenery; nothing to show again.
        scenery.Clear();
        sceneryHidden = false;
    }

    /// <summary>Per frame. <paramref name="local"/> is null when fog is off or there is no side to see for.</summary>
    internal void Tick(FactionHQ? local)
    {
        if (local == null)
        {
            if (root != null)
            {
                root.SetActive(false);
            }

            if (sceneryHidden)
            {
                SetSceneryHidden(false);
            }

            return;
        }

        if (shade == null && !TryInit())
        {
            return;
        }

        if (!sceneryHidden)
        {
            SetSceneryHidden(true);
        }

        if (CommanderScheduler.IsDue(ref nextStampAt, StampSeconds))
        {
            Stamp(local);
        }

        if (peakRow < heightMap.ResolutionY)
        {
            FoldPeakRows();
        }

        for (int i = 0; peakRow >= heightMap.ResolutionY && built < meshes!.Length && i < ChunksBuiltPerFrame; i++)
        {
            BuildChunk(built++);
        }

        for (int i = 0; i < built; i++)
        {
            if (dirty![i])
            {
                dirty[i] = false;
                Paint(i);
            }
        }

        // The shade is unlit, so at night its grey glowed white over dark ground, more so through the
        // goggles. Dimmed with the light on the ground, both go through the same exposure.
        float dim = Mathf.Clamp01(GroundLight() / NoonLight);
        if (!Mathf.Approximately(dim, appliedDim))
        {
            appliedDim = dim;

            // SetColor converts to linear, and the factor is meant in linear light.
            material!.SetColor("_Color", new Color(dim, dim, dim, 1f).gamma);
        }

        // The game's floating origin moves the world under us; the grid is laid out from global zero.
        root!.transform.position = new GlobalPosition(0f, 0f, 0f).ToLocalPosition();
        root.SetActive(CommanderPlugin.Instance?.IsCommanderModeActive == true || !ViewingOwnAircraft());
    }

    /// <summary>
    /// The game's own cameras on your own aircraft (cockpit, chase, orbit): the one view with no shade,
    /// the pilot has to see the ground below. Every other view (the spawn screen, the free camera,
    /// following another unit) is shaded, or it would see past the fog.
    /// </summary>
    private static bool ViewingOwnAircraft()
    {
        Unit? following = SceneSingleton<CameraStateManager>.i?.followingUnit;
        return following != null && GameManager.IsLocalAircraft(following);
    }

    /// <summary>
    /// Light falling on level ground now, linear: the sky's ambient (which holds night vision's fill
    /// light too) plus the sun and the moon by their height.
    /// </summary>
    private static float GroundLight()
    {
        CameraStateManager? camera = SceneSingleton<CameraStateManager>.i;
        return RenderSettings.ambientSkyColor.linear.grayscale + FromAbove(camera?.sunLight) + FromAbove(camera?.moonLight);
    }

    private static float FromAbove(Light? light)
    {
        return light == null
            ? 0f
            : light.intensity * light.color.linear.grayscale * Mathf.Max(0f, -light.transform.forward.y);
    }

    /// <summary>The map's own meshes, not the mod's markers and ghosts (Internal-Colored) or anything kept across scenes.</summary>
    private static bool IsScenery(Renderer renderer)
    {
        Material? shared = renderer.sharedMaterial;
        return renderer.gameObject.scene.name != "DontDestroyOnLoad"
            && (shared == null || shared.shader == null || shared.shader.name != "Hidden/Internal-Colored");
    }

    private static Material? CreateMaterial()
    {
        Shader shader = Shader.Find("Hidden/Internal-Colored");
        if (shader == null)
        {
            return null;
        }

        Material material = new(shader)
        {
            hideFlags = HideFlags.DontUnloadUnusedAsset,
            renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent,
        };
        material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_ZWrite", 0f);
        material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
        material.SetColor("_Color", Color.white);
        return material;
    }

    /// <summary>A disabled or inactive renderer reports empty bounds; its mesh's box says where it stands.</summary>
    private static Bounds WorldBounds(Renderer renderer)
    {
        Bounds bounds = renderer.bounds;
        if (bounds.size != Vector3.zero || !renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
        {
            return bounds;
        }

        Bounds local = filter.sharedMesh.bounds;
        Matrix4x4 matrix = renderer.transform.localToWorldMatrix;
        Bounds world = new(matrix.MultiplyPoint3x4(local.center), Vector3.zero);
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = local.center + Vector3.Scale(local.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            world.Encapsulate(matrix.MultiplyPoint3x4(corner));
        }

        return world;
    }

    /// <summary>
    /// Every height pixel raises the peak of its nearest vertex. The roof over a vertex is the highest peak
    /// of it and its eight neighbours, which covers every pixel within a cell and a half: every point of a
    /// cell is within a cell of its four corners, so the roof drawn between them clears every summit in it.
    /// Nine samples at half a cell left sharp Inverno peaks (205 m cells, 40 m pixels) standing out of the black.
    /// </summary>
    private void FoldPeakRows()
    {
        int resX = heightMap.ResolutionX;
        int resY = heightMap.ResolutionY;
        float halfX = mapSize.x * 0.5f;
        float halfZ = mapSize.y * 0.5f;
        int end = Mathf.Min(resY, peakRow + PeakRowsPerFrame);
        for (; peakRow < end; peakRow++)
        {
            float gz = ((peakRow / (float)(resY - 1)) - 0.5f) * mapSize.y;
            int vz = Mathf.Clamp(Mathf.RoundToInt((gz + halfZ) / cell), 0, vertsZ - 1) * vertsX;
            for (int x = 0; x < resX; x++)
            {
                float gx = ((x / (float)(resX - 1)) - 0.5f) * mapSize.x;
                int v = vz + Mathf.Clamp(Mathf.RoundToInt((gx + halfX) / cell), 0, vertsX - 1);
                float h = heightMap.GetPixelHeight(x, peakRow);
                if (h > peak![v])
                {
                    peak[v] = h;
                }
            }
        }
    }

    private float RoofPeak(int x, int z)
    {
        float top = 0f;
        for (int oz = Mathf.Max(0, z - 1); oz <= Mathf.Min(vertsZ - 1, z + 1); oz++)
        {
            for (int ox = Mathf.Max(0, x - 1); ox <= Mathf.Min(vertsX - 1, x + 1); ox++)
            {
                top = Mathf.Max(top, peak![(oz * vertsX) + ox]);
            }
        }

        return top;
    }

    private bool TryInit()
    {
        MapSettings? map = NetworkSceneSingleton<LevelInfo>.i?.LoadedMapSettings;
        if (map == null)
        {
            return false;
        }

        if (!heightMap.IsReady)
        {
            heightMap.TryStart(map);
            return false;
        }

        material ??= CreateMaterial();
        if (material == null)
        {
            return false;
        }

        mapSize = map.MapSize;
        Grid(mapSize, out cell, out vertsX, out vertsZ);
        chunksX = Mathf.CeilToInt((vertsX - 1) / (float)ChunkCells);
        chunksZ = Mathf.CeilToInt((vertsZ - 1) / (float)ChunkCells);
        shade = new byte[vertsX * vertsZ];
        for (int i = 0; i < shade.Length; i++)
        {
            shade[i] = Unexplored;
        }

        stamp = new int[shade.Length];
        dirty = new bool[chunksX * chunksZ];
        meshes = new Mesh?[dirty.Length];
        colors = new Color32[]?[dirty.Length];
        roof = new float[shade.Length];
        floor = new float[shade.Length];
        raise = new float[shade.Length];
        peak = new float[shade.Length];
        peakRow = 0;
        walls = new Mesh?[dirty.Length];
        RaiseOverStructures();
        root = new GameObject("GroundControl_FogShroud");
        current = this;
        return true;
    }

    private void Stamp(FactionHQ local)
    {
        stampId++;
        List<Unit> units = UnitRegistry.allUnits;
        for (int i = 0; i < units.Count; i++)
        {
            Unit unit = units[i];
            if (unit == null || unit.disabled || unit is PilotDismounted || unit.NetworkHQ != local)
            {
                continue;
            }

            GlobalPosition at = unit.GlobalPosition();
            float radius = Sight(unit);
            if (radius <= 0f)
            {
                continue;
            }

            // The game's eye check is a 3D distance from the sensor, so an aircraft or an Eyeball up
            // high sees a smaller circle of ground than its range.
            if (unit is Aircraft || unit is Missile)
            {
                float ground = heightMap.TryGetHeightNearest(at.x, at.z, out float h) ? Mathf.Max(h, 0f) : 0f;
                float above = Mathf.Max(0f, at.y - ground);
                radius = Mathf.Sqrt(Mathf.Max(0f, (radius * radius) - (above * above)));
                if (radius <= 0f)
                {
                    continue;
                }
            }

            int reach = Mathf.CeilToInt(radius / cell);
            int cx = Mathf.RoundToInt((at.x + (mapSize.x * 0.5f)) / cell);
            int cz = Mathf.RoundToInt((at.z + (mapSize.y * 0.5f)) / cell);
            int limit = reach * reach;
            for (int z = Mathf.Max(0, cz - reach); z <= Mathf.Min(vertsZ - 1, cz + reach); z++)
            {
                int dz = z - cz;
                for (int x = Mathf.Max(0, cx - reach); x <= Mathf.Min(vertsX - 1, cx + reach); x++)
                {
                    int dx = x - cx;
                    int v = (z * vertsX) + x;
                    if ((dx * dx) + (dz * dz) > limit || stamp![v] == stampId)
                    {
                        continue;
                    }

                    stamp[v] = stampId;
                    visibleNow.Add(v);
                    if (shade![v] != Visible)
                    {
                        if (shade[v] == Unexplored)
                        {
                            RevealScenery(v);
                        }

                        shade[v] = Visible;
                        MarkDirty(x, z);
                    }
                }
            }
        }

        // Seen last time, not this time: back to remembered ground.
        for (int i = 0; i < visiblePrevious.Count; i++)
        {
            int v = visiblePrevious[i];
            if (stamp![v] != stampId)
            {
                shade![v] = Explored;
                MarkDirty(v % vertsX, v / vertsX);
            }
        }

        (visiblePrevious, visibleNow) = (visibleNow, visiblePrevious);
        visibleNow.Clear();
    }

    /// <summary>A vertex on a chunk's edge is drawn by the chunk on each side of it.</summary>
    private void MarkDirty(int x, int z)
    {
        int cx = x / ChunkCells;
        int cz = z / ChunkCells;
        for (int ox = 0; ox < 2; ox++)
        {
            int chunkX = cx - ox;
            if (chunkX < 0 || chunkX >= chunksX || (ox == 1 && x % ChunkCells != 0))
            {
                continue;
            }

            for (int oz = 0; oz < 2; oz++)
            {
                int chunkZ = cz - oz;
                if (chunkZ >= 0 && chunkZ < chunksZ && (oz == 0 || z % ChunkCells == 0))
                {
                    dirty![(chunkZ * chunksX) + chunkX] = true;
                }
            }
        }
    }

    private void BuildChunk(int index)
    {
        int x0 = (index % chunksX) * ChunkCells;
        int z0 = (index / chunksX) * ChunkCells;
        int width = Mathf.Min(ChunkCells, vertsX - 1 - x0) + 1;
        int depth = Mathf.Min(ChunkCells, vertsZ - 1 - z0) + 1;
        float originX = (x0 * cell) - (mapSize.x * 0.5f);
        float originZ = (z0 * cell) - (mapSize.y * 0.5f);

        Vector3[] vertices = new Vector3[width * depth];
        for (int z = 0; z < depth; z++)
        {
            for (int x = 0; x < width; x++)
            {
                float localX = x * cell;
                float localZ = z * cell;
                int v = ((z0 + z) * vertsX) + x0 + x;
                Measure(originX + localX, originZ + localZ, out float top, out float bottom);
                roof![v] = Mathf.Max(Mathf.Max(top, RoofPeak(x0 + x, z0 + z) + LiftMeters), raise![v]);
                floor![v] = bottom;
                vertices[(z * width) + x] = new Vector3(localX, roof[v], localZ);
            }
        }

        int[] triangles = new int[(width - 1) * (depth - 1) * 6];
        int t = 0;
        for (int z = 0; z < depth - 1; z++)
        {
            for (int x = 0; x < width - 1; x++)
            {
                int a = (z * width) + x;
                int b = a + width;
                triangles[t++] = a;
                triangles[t++] = b;
                triangles[t++] = a + 1;
                triangles[t++] = a + 1;
                triangles[t++] = b;
                triangles[t++] = b + 1;
            }
        }

        Mesh mesh = new() { name = "GroundControl_FogShroudChunk", vertices = vertices, triangles = triangles };
        mesh.RecalculateBounds();
        meshes![index] = mesh;
        colors![index] = new Color32[vertices.Length];
        walls![index] = new Mesh { name = "GroundControl_FogShroudWalls" };
        Paint(index);

        GameObject chunk = new("FogShroudChunk");
        chunk.transform.SetParent(root!.transform, false);
        chunk.transform.localPosition = new Vector3(originX, 0f, originZ);
        chunk.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = chunk.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        GameObject wall = new("FogShroudWalls");
        wall.transform.SetParent(chunk.transform, false);
        wall.AddComponent<MeshFilter>().sharedMesh = walls[index];
        MeshRenderer wallRenderer = wall.AddComponent<MeshRenderer>();
        wallRenderer.sharedMaterial = material;
        wallRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        wallRenderer.receiveShadows = false;
    }

    private void Paint(int index)
    {
        Mesh? mesh = meshes![index];
        Color32[]? buffer = colors![index];
        if (mesh == null || buffer == null)
        {
            return;
        }

        int x0 = (index % chunksX) * ChunkCells;
        int z0 = (index / chunksX) * ChunkCells;
        int width = Mathf.Min(ChunkCells, vertsX - 1 - x0) + 1;
        for (int i = 0; i < buffer.Length; i++)
        {
            int v = ((z0 + (i / width)) * vertsX) + x0 + (i % width);
            buffer[i] = Shades[shade![v]];
        }

        mesh.colors32 = buffer;
        PaintWalls(index, x0, z0, width, buffer.Length / width);
    }

    /// <summary>A wall wherever the shade changes inside this chunk's cells, one per level (dim, black).</summary>
    private void PaintWalls(int index, int x0, int z0, int width, int depth)
    {
        Mesh? mesh = walls![index];
        if (mesh == null)
        {
            return;
        }

        wallVertices.Clear();
        wallColors.Clear();
        wallTriangles.Clear();
        for (int z = z0; z < z0 + depth - 1; z++)
        {
            for (int x = x0; x < x0 + width - 1; x++)
            {
                int c0 = (z * vertsX) + x;
                int c1 = c0 + 1;
                int c2 = c1 + vertsX;
                int c3 = c0 + vertsX;
                for (byte level = Explored; level <= Unexplored; level++)
                {
                    int mask = (shade![c0] >= level ? 1 : 0)
                        | (shade[c1] >= level ? 2 : 0)
                        | (shade[c2] >= level ? 4 : 0)
                        | (shade[c3] >= level ? 8 : 0);
                    int[] segments = Segments[mask];
                    for (int i = 0; i < segments.Length; i += 2)
                    {
                        AddWall(x - x0, z - z0, c0, segments[i], segments[i + 1], Shades[level]);
                    }
                }
            }
        }

        mesh.Clear();
        mesh.SetVertices(wallVertices);
        mesh.SetColors(wallColors);
        mesh.SetTriangles(wallTriangles, 0);
        mesh.RecalculateBounds();
    }

    private void AddWall(int cellX, int cellZ, int c0, int from, int to, Color32 color)
    {
        int start = wallVertices.Count;
        AddWallEdge(cellX, cellZ, c0, from);
        AddWallEdge(cellX, cellZ, c0, to);
        for (int i = 0; i < 4; i++)
        {
            wallColors.Add(color);
        }

        wallTriangles.Add(start);
        wallTriangles.Add(start + 1);
        wallTriangles.Add(start + 2);
        wallTriangles.Add(start + 2);
        wallTriangles.Add(start + 1);
        wallTriangles.Add(start + 3);
    }

    /// <summary>The bottom and top of the wall at one cell edge's midpoint, from that edge's two vertices.</summary>
    private void AddWallEdge(int cellX, int cellZ, int c0, int edge)
    {
        int a;
        int b;
        float x = cellX;
        float z = cellZ;
        switch (edge)
        {
            case 0:
                a = c0;
                b = c0 + 1;
                x += 0.5f;
                break;
            case 1:
                a = c0 + 1;
                b = c0 + 1 + vertsX;
                x += 1f;
                z += 0.5f;
                break;
            case 2:
                a = c0 + vertsX;
                b = c0 + 1 + vertsX;
                x += 0.5f;
                z += 1f;
                break;
            default:
                a = c0;
                b = c0 + vertsX;
                z += 0.5f;
                break;
        }

        // The roof between two vertices is their average; the wall meets it there.
        float top = (roof![a] + roof[b]) * 0.5f;
        float bottom = Mathf.Min(floor![a], floor[b]);
        wallVertices.Add(new Vector3(x * cell, bottom, z * cell));
        wallVertices.Add(new Vector3(x * cell, top, z * cell));
    }

    private float FloorAt(GlobalPosition at)
    {
        float gx = (at.x + (mapSize.x * 0.5f)) / cell;
        float gz = (at.z + (mapSize.y * 0.5f)) / cell;
        int x = Mathf.FloorToInt(gx);
        int z = Mathf.FloorToInt(gz);
        if (x < 0 || z < 0 || x >= vertsX - 1 || z >= vertsZ - 1)
        {
            return float.NegativeInfinity;
        }

        float highest = float.NegativeInfinity;
        for (int i = 0; i < 4; i++)
        {
            int v = ((z + (i / 2)) * vertsX) + x + (i % 2);
            if (shade![v] != Visible && roof![v] > 0f)
            {
                highest = Mathf.Max(highest, roof[v]);
            }
        }

        return float.IsNegativeInfinity(highest)
            ? highest
            : new GlobalPosition(at.x, highest + CameraClearance, at.z).ToLocalPosition().y;
    }

    /// <summary>
    /// Houses, windmills, pylons and the like stand taller than the roof: lift it over every cell they
    /// touch. Once, when the shroud is first laid; scenery does not move.
    /// </summary>
    private void RaiseOverStructures()
    {
        HashSet<Renderer> terrain = new();
        TerrainHeightMap? source = SceneSingleton<TerrainHeightMap>.i;
        if (source != null)
        {
            List<TerrainHeightMap.Entry> providers = new();
            List<TerrainHeightMap.Entry> blockers = new();
            source.GetObjectsInBounds(new GlobalPosition(0f, 0f, 0f), Mathf.Max(mapSize.x, mapSize.y), providers, blockers);
            for (int i = 0; i < providers.Count; i++)
            {
                terrain.Add(providers[i].renderer);
            }
        }

        // Inactive and disabled ones too: a mesh the map switches on later (a level of detail, a part
        // shown by distance) was never hidden, and stood lit in the black once it came on.
        Renderer[] all = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int raised = 0;
        int hiddenScenery = 0;
        sceneryHidden = true;
        for (int i = 0; i < all.Length; i++)
        {
            Renderer renderer = all[i];

            // Meshes only: particles, trails and lines are smoke and tracers, not scenery.
            if (renderer is not MeshRenderer || terrain.Contains(renderer))
            {
                continue;
            }

            // Terrain, sea and sky are wide both ways. A bridge is long but narrow and a city tower tall
            // but narrow: both stood lit in the black when this skipped anything 2 km long or 400 m tall.
            Bounds bounds = WorldBounds(renderer);
            if (Mathf.Min(bounds.size.x, bounds.size.z) > MaxStructureSpan)
            {
                continue;
            }

            GlobalPosition low = bounds.min.ToGlobalPosition();
            GlobalPosition high = bounds.max.ToGlobalPosition();
            GlobalPosition middle = bounds.center.ToGlobalPosition();
            float ground = heightMap.TryGetHeightNearest(middle.x, middle.z, out float h) ? Mathf.Max(h, 0f) : 0f;

            // A side's unit is the fog of war service's to hide: it knows who has seen it. A neutral
            // building or scenery unit (bridges, stadiums) belongs to no side, so it is map scenery here.
            Unit? unit = renderer.GetComponentInParent<Unit>(true);
            bool neutral = unit != null && unit.NetworkHQ == null && (unit is Building || unit is Scenery);
            if ((unit == null || neutral) && IsScenery(renderer))
            {
                int at = NearestVertex(middle);
                if (!scenery.TryGetValue(at, out List<Renderer> bucket))
                {
                    bucket = new List<Renderer>();
                    scenery[at] = bucket;
                }

                bucket.Add(renderer);
                renderer.forceRenderingOff = true;
                hiddenScenery++;
            }

            // The roof only rises over what fits the old limits: a tower or bridge is hidden, not roofed.
            if (!renderer.enabled
                || !renderer.gameObject.activeInHierarchy
                || high.y < ground + (LiftMeters * 0.8f)
                || high.y > ground + MaxStructureHeight
                || Mathf.Max(bounds.size.x, bounds.size.z) > MaxStructureSpan
                || (unit != null && unit is not Building))
            {
                continue;
            }

            int xMin = Mathf.Clamp(Mathf.FloorToInt((low.x + (mapSize.x * 0.5f)) / cell), 0, vertsX - 1);
            int xMax = Mathf.Clamp(Mathf.CeilToInt((high.x + (mapSize.x * 0.5f)) / cell), 0, vertsX - 1);
            int zMin = Mathf.Clamp(Mathf.FloorToInt((low.z + (mapSize.y * 0.5f)) / cell), 0, vertsZ - 1);
            int zMax = Mathf.Clamp(Mathf.CeilToInt((high.z + (mapSize.y * 0.5f)) / cell), 0, vertsZ - 1);
            for (int z = zMin; z <= zMax; z++)
            {
                for (int x = xMin; x <= xMax; x++)
                {
                    int v = (z * vertsX) + x;
                    raise![v] = Mathf.Max(raise[v], high.y + CameraClearance);
                }
            }

            raised++;
        }

        CommanderPlugin.Log.LogInfo(
            $"Fog shroud: roofed over {raised} of {all.Length} renderers, {hiddenScenery} scenery meshes hidden until seen.");
    }

    private int NearestVertex(GlobalPosition at)
    {
        int x = Mathf.Clamp(Mathf.RoundToInt((at.x + (mapSize.x * 0.5f)) / cell), 0, vertsX - 1);
        int z = Mathf.Clamp(Mathf.RoundToInt((at.z + (mapSize.y * 0.5f)) / cell), 0, vertsZ - 1);
        return (z * vertsX) + x;
    }

    /// <summary>First sight of a vertex: the scenery standing there is drawn from now on.</summary>
    private void RevealScenery(int vertex)
    {
        if (!scenery.TryGetValue(vertex, out List<Renderer> bucket))
        {
            return;
        }

        for (int i = 0; i < bucket.Count; i++)
        {
            if (bucket[i] != null)
            {
                bucket[i].forceRenderingOff = false;
            }
        }
    }

    /// <summary>Fog switched off (or back on) mid-match: every scenery mesh drawn, or hidden again where never seen.</summary>
    private void SetSceneryHidden(bool hide)
    {
        sceneryHidden = hide;
        foreach (KeyValuePair<int, List<Renderer>> entry in scenery)
        {
            bool off = hide && shade![entry.Key] == Unexplored;
            for (int i = 0; i < entry.Value.Count; i++)
            {
                if (entry.Value[i] != null)
                {
                    entry.Value[i].forceRenderingOff = off;
                }
            }
        }
    }

    /// <summary>
    /// The roof over a vertex from nine samples round it (the peak grid raises it further), and the
    /// lowest ground round it, where a wall stops.
    /// </summary>
    private void Measure(float globalX, float globalZ, out float roofY, out float floorY)
    {
        float top = 0f;
        float bottom = float.PositiveInfinity;
        float half = cell * 0.5f;
        for (int oz = -1; oz <= 1; oz++)
        {
            for (int ox = -1; ox <= 1; ox++)
            {
                if (heightMap.TryGetHeightNearest(globalX + (ox * half), globalZ + (oz * half), out float height))
                {
                    top = Mathf.Max(top, height);
                    bottom = Mathf.Min(bottom, height);
                }
            }
        }

        roofY = top + LiftMeters;

        // Over the sea the wall stops just under the water, not on the seabed.
        floorY = float.IsPositiveInfinity(bottom) ? -5f : Mathf.Max(bottom, 0f) - 5f;
    }
}
