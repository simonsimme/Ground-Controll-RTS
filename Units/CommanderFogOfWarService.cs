using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Fog of war in the 3D world: an enemy unit is neither drawn nor heard unless it is on the local
/// faction's radar picture. That picture is the game's own spotting, the faction's
/// <c>trackingDatabase</c>, which every detector writes and the host syncs to every client, so each
/// machine hides by its own faction's knowledge with no message of ours. A building stays drawn
/// once it has been seen (it does not move); anything mobile only while its contact is live, the
/// game's own 4 s window (<c>TrackingInfo.Observed</c>), the same one its map and HUD use.
/// What a side has explored and which enemy buildings it has seen is the host's to remember
/// (<see cref="CommanderFogMemory"/>), so it outlives a disconnect and is the same for the whole side.
/// A hidden unit loses its meshes, lights, sounds and wheel dust; enemy blueprints are not drawn.
/// </summary>
/// <remarks>
/// <c>Renderer.forceRenderingOff</c>, <c>AudioSource.mute</c> and <c>Light.cullingMask</c>, not
/// <c>enabled</c>/<c>volume</c>/<c>intensity</c>: the game drives those itself (damage states, LODs,
/// engine revs) and the two would fight. Colliders stay, so a hidden building still stops a bomb.
/// Core tier: it has to hide whether or not RTS mode is open.
/// </remarks>
internal sealed class CommanderFogOfWarService : ICommanderTickPersistent, ICommanderResetSession
{
    private const float IntervalSeconds = 0.25f;
    private const float MobileMemorySeconds = 4f;
    private const float FreshSeconds = 2f;

    /// <summary>How often a guest fetches a memory that has grown. Its own shroud covers the time between.</summary>
    private const float FetchSeconds = 20f;

    private static readonly HashSet<Unit> Hidden = new();

    /// <summary>Enemy buildings the local side has had in sight at least once, by persistent id.</summary>
    private static readonly HashSet<uint> SeenBuildings = new();

    // A hidden light's own mask, put back on reveal.
    private static readonly Dictionary<Light, int> LightMasks = new();
    private static readonly List<Renderer> Renderers = new();
    private static readonly List<AudioSource> Sounds = new();
    private static readonly List<Light> Lights = new();

    /// <summary>Units hidden at spawn, re-hidden every frame until then: their stores and parts arrive a few frames late.</summary>
    private static readonly Dictionary<Unit, float> FreshUntil = new();
    private static readonly List<Unit> FreshScratch = new();

    private readonly CommanderFogShroud shroud = new();
    private readonly CommanderFogMemory memory = new();
    private FactionHQ? shroudHq;

    /// <summary>The side the shroud's ground belongs to; kept while the player is on no side.</summary>
    private FactionHQ? side;
    private bool fogOn;
    private bool recalled;
    private int hostRevision;
    private int fetchedRevision;
    private float nextFetchAt;
    private float nextAt;

    internal CommanderFogOfWarService()
    {
        CommanderNetwork.OnSync(SyncRevision);
        CommanderNetwork.OnHost("fog.get", HostSendMemory);
        CommanderNetwork.OnGuest("fog.rev", HearRevision);
        CommanderNetwork.OnGuest("fog.map", ApplyMemory);
    }

    public void ResetSession()
    {
        // The scene is gone with its units; nothing to restore.
        Hidden.Clear();
        SeenBuildings.Clear();
        LightMasks.Clear();
        FreshUntil.Clear();
        shroud.ResetSession();
        memory.ResetSession();
        shroudHq = null;
        side = null;
        fogOn = false;
        ForgetFetched();
    }

    public void TickPersistent()
    {
        TickFresh();
        shroud.Tick(shroudHq);
        if (fogOn && !CommanderNetwork.IsGuest)
        {
            memory.Tick();
        }

        if (!CommanderScheduler.IsDue(ref nextAt, IntervalSeconds))
        {
            return;
        }

        bool on = CommanderSettings.FogOfWar && CommanderMapSettings.InMatch;
        fogOn = on;
        FactionHQ? local = GameManager.GetLocalHQ(out FactionHQ hq) ? hq : null;
        shroudHq = on ? local : null;
        if (!on || local == null)
        {
            // Off, or a spectator with no side: everything is drawn.
            RevealAll();
            return;
        }

        Recall(local);
        List<Unit> units = UnitRegistry.allUnits;
        for (int i = 0; i < units.Count; i++)
        {
            Unit unit = units[i];
            if (unit == null)
            {
                continue;
            }

            if (ShouldHide(unit, local))
            {
                // Every tick, not just on the change: stores, pylons and effects are added to a
                // unit after it spawns, and would show on a jet hidden before they arrived.
                Hidden.Add(unit);
                SetHidden(unit, true);
            }
            else if (Hidden.Remove(unit))
            {
                SetHidden(unit, false);
            }
        }

        // A unit that left the registry (despawned) is dropped without touching it.
        // A destroyed light's mask entry stays until ResetSession; prune here if matches run very long.
        Hidden.RemoveWhere(unit => unit == null);
    }

    /// <summary>A unit just spawned: hidden before its first frame is drawn, not at the next tick.</summary>
    internal static void OnRegistered(Unit unit)
    {
        if (unit != null
            && CommanderSettings.FogOfWar
            && CommanderMapSettings.InMatch
            && GameManager.GetLocalHQ(out FactionHQ local)
            && ShouldHide(unit, local))
        {
            Hidden.Add(unit);
            SetHidden(unit, true);
            FreshUntil[unit] = Time.time + FreshSeconds;
        }
    }

    /// <summary>Whether fog hides what <paramref name="hq"/> owns from this machine (its blueprints).</summary>
    internal static bool HidesFaction(FactionHQ? hq)
    {
        return CommanderSettings.FogOfWar
            && CommanderMapSettings.InMatch
            && hq != null
            && GameManager.GetLocalHQ(out FactionHQ local)
            && hq != local;
    }

    /// <summary>Whether the local faction has this enemy unit on its radar, for the hostile pickers too.</summary>
    internal static bool HasSeen(Unit unit, FactionHQ local)
    {
        // A building is remembered only once your own eyes (the ground shroud's sight) fell on it while
        // it stood: one built on dimmed ground after you left, or one radar alone picked up, stays hidden.
        if (unit is Building && CommanderFogShroud.TryIsInSight(unit.GlobalPosition(), out bool inSight))
        {
            if (inSight)
            {
                SeenBuildings.Add(unit.persistentID.Id);
            }

            return SeenBuildings.Contains(unit.persistentID.Id);
        }

        TrackingInfo? tracking = local.GetTrackingData(unit.persistentID);
        return tracking != null
            && (unit is Building || Time.timeSinceLevelLoad - tracking.lastSpottedTime <= MobileMemorySeconds);
    }

    internal static bool IsHidden(Unit unit)
    {
        return Hidden.Contains(unit);
    }

    private static string NameOf(FactionHQ hq)
    {
        return hq.faction == null ? string.Empty : hq.faction.factionName;
    }

    private static void TickFresh()
    {
        if (FreshUntil.Count == 0)
        {
            return;
        }

        FreshScratch.Clear();
        FreshScratch.AddRange(FreshUntil.Keys);
        for (int i = 0; i < FreshScratch.Count; i++)
        {
            Unit unit = FreshScratch[i];
            if (unit == null || Time.time > FreshUntil[unit] || !Hidden.Contains(unit))
            {
                FreshUntil.Remove(unit!);
                continue;
            }

            SetHidden(unit, true);
        }
    }

    private static bool ShouldHide(Unit unit, FactionHQ local)
    {
        // Neutral, friendly, dead (a wreck is a wreck) and missiles (their smoke trail is the warning) are drawn.
        return !unit.disabled
            && unit is not Missile
            && unit.NetworkHQ != null
            && unit.NetworkHQ != local
            && !HasSeen(unit, local);
    }

    private static void SetHidden(Unit unit, bool hide)
    {
        SetTreeHidden(unit.transform, hide);

        // A jointed part (an aircraft's wings, tail, gear) is moved out from under the unit to get
        // its own Rigidbody (AeroPart.CreateRB), so the unit's own tree only holds the fuselage.
        List<UnitPart>? parts = unit.partLookup;
        for (int i = 0; parts != null && i < parts.Count; i++)
        {
            UnitPart part = parts[i];
            if (part != null && !part.transform.IsChildOf(unit.transform))
            {
                // A part under another detached part is walked twice; harmless, the writes repeat.
                SetTreeHidden(part.transform, hide);
            }
        }
    }

    private static void SetTreeHidden(Transform root, bool hide)
    {
        root.GetComponentsInChildren(true, Renderers);
        for (int i = 0; i < Renderers.Count; i++)
        {
            Renderers[i].forceRenderingOff = hide;
        }

        root.GetComponentsInChildren(true, Sounds);
        for (int i = 0; i < Sounds.Count; i++)
        {
            Sounds[i].mute = hide;
        }

        root.GetComponentsInChildren(true, Lights);
        for (int i = 0; i < Lights.Count; i++)
        {
            Light light = Lights[i];
            if (hide && !LightMasks.ContainsKey(light))
            {
                LightMasks[light] = light.cullingMask;
                light.cullingMask = 0;
            }
            else if (!hide && LightMasks.TryGetValue(light, out int mask))
            {
                light.cullingMask = mask;
                LightMasks.Remove(light);
            }
        }
    }

    private static void RevealAll()
    {
        foreach (Unit unit in Hidden)
        {
            if (unit != null)
            {
                SetHidden(unit, false);
            }
        }

        Hidden.Clear();
    }

    /// <summary>Brings the local side's memory in: from this machine if it is the host, else by asking.</summary>
    private void Recall(FactionHQ local)
    {
        if (local != side)
        {
            if (side != null)
            {
                shroud.Forget();
                SeenBuildings.Clear();
            }

            side = local;
            ForgetFetched();
        }

        if (!shroud.IsReady)
        {
            return;
        }

        if (CommanderNetwork.IsGuest)
        {
            if (hostRevision != fetchedRevision
                && CommanderNetwork.HostHasMod
                && CommanderScheduler.IsDueRealtime(ref nextFetchAt, FetchSeconds))
            {
                CommanderNetwork.Forward("fog.get");
            }

            return;
        }

        if (!recalled)
        {
            recalled = true;
            if (memory.TryGet(local, out CommanderFogMemory.Side known))
            {
                shroud.Remember(known.Explored);
                SeenBuildings.UnionWith(known.SeenBuildings);
            }
        }
    }

    private void ForgetFetched()
    {
        recalled = false;
        hostRevision = 0;
        fetchedRevision = 0;
        nextFetchAt = 0f;
    }

    /// <summary>Only the number goes out with the sync; the ground itself is a few kB, sent when asked for.</summary>
    private void SyncRevision(FactionHQ hq, List<string[]> messages)
    {
        if (fogOn && memory.TryGet(hq, out CommanderFogMemory.Side known))
        {
            messages.Add(new[] { "fog.rev", NameOf(hq), CommanderNetwork.Num(known.Revision) });
        }
    }

    private void HostSendMemory(FactionHQ hq, string[] args)
    {
        if (fogOn && memory.TryGet(hq, out CommanderFogMemory.Side known))
        {
            CommanderNetwork.Reply(
                "fog.map",
                NameOf(hq),
                CommanderNetwork.Num(known.Revision),
                known.Encoded(),
                string.Join(" ", known.SeenBuildings));
        }
    }

    // Both carry the side's name: one sent just before a change of sides must not land on the new side.
    private void HearRevision(string[] args)
    {
        if (side != null && CommanderNetwork.Arg(args, 1) == NameOf(side))
        {
            hostRevision = CommanderNetwork.Int(args, 2);
        }
    }

    private void ApplyMemory(string[] args)
    {
        if (side == null || !shroud.IsReady || CommanderNetwork.Arg(args, 1) != NameOf(side))
        {
            return;
        }

        fetchedRevision = CommanderNetwork.Int(args, 2);
        bool[] explored = shroud.NewGrid();
        if (!CommanderFogMemory.TryDecode(CommanderNetwork.Arg(args, 3), explored))
        {
            CommanderPlugin.Log.LogWarning("Fog of war: the host's explored ground does not fit this map.");
            return;
        }

        shroud.Remember(explored);
        foreach (string id in CommanderNetwork.Arg(args, 4).Split(' '))
        {
            if (uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out uint value))
            {
                SeenBuildings.Add(value);
            }
        }
    }
}
