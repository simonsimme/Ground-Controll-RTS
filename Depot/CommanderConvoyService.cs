using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Saved convoys: a named list of vehicles, each with a spot in a formation, bought from the
/// selected depot in one click. FREE SEND drives each vehicle to its spot at the rally point as
/// soon as it is built. WAIT FOR ALL parks them in the same formation just outside the depot and
/// sends the whole convoy once the last one is out.
/// </summary>
/// <remarks>
/// Offsets are metres in the convoy's own frame: +Z is the way it faces, which on the ground is
/// from the depot towards its rally point. Each vehicle has one spot, where it stands at a
/// destination. A spawned convoy stays a convoy: with the PRESET formation the move service reads
/// the spots off <see cref="TryGetMember"/> for every order given to two or more of its vehicles.
/// Presets live in the BepInEx config, like the air loadout presets, one per line.
/// </remarks>
internal static class CommanderConvoyService
{
    /// <summary>Two vehicles' spots closer than this are moved apart: sent to one spot,
    /// two vehicles shove each other round it for ever.</summary>
    internal const float MinGapMeters = 10f;

    /// <summary>How long a convoy waits for its first purchase to reach the queue before deciding
    /// nothing more is coming. A guest's purchase answers through the host, so it is not instant.</summary>
    private const float QueueGraceSeconds = 8f;

    /// <summary>Mirrors the spawn service: past this a new vehicle is out of the depot's doorway.</summary>
    private const float DepotClearedMeters = 30f;

    private static readonly char[] LineSeparator = { '\n' };
    private static readonly char[] NameBreaks = { '\t', '\n', '\r', ';' };
    private static readonly List<Run> Runs = new();
    private static readonly Dictionary<Unit, LiveMember> Membership = new();
    private static readonly List<Unit> Batch = new();
    private static List<ConvoyPreset>? presets;

    internal static List<ConvoyPreset> Presets => presets ??= Parse(CommanderSettings.ConvoyPresets);

    internal static void SavePresets()
    {
        CommanderSettings.ConvoyPresets = Serialize(Presets);
    }

    internal static string CleanName(string name)
    {
        return string.Join(" ", name.Split(NameBreaks, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    /// <summary>Line: name, F or W, then <c>key;x;z</c> per vehicle, all tab separated. Lines saved
    /// with march and engage layouts (<c>@road;..</c> and seven-field slots) keep only x;z.</summary>
    internal static string Serialize(List<ConvoyPreset> list)
    {
        StringBuilder builder = new();
        for (int i = 0; i < list.Count; i++)
        {
            ConvoyPreset preset = list[i];
            builder.Append(preset.Name).Append('\t').Append(preset.WaitForAll ? 'W' : 'F');
            for (int s = 0; s < preset.Slots.Count; s++)
            {
                ConvoySlot slot = preset.Slots[s];
                builder.Append('\t').Append(slot.Key)
                    .Append(';').Append(Num(slot.Deploy.x)).Append(';').Append(Num(slot.Deploy.y));
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    internal static List<ConvoyPreset> Parse(string? stored)
    {
        List<ConvoyPreset> parsed = new();
        string[] lines = (stored ?? string.Empty).Split(LineSeparator, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            string[] parts = lines[i].TrimEnd('\r').Split('\t');
            if (parts.Length < 2)
            {
                continue;
            }

            ConvoyPreset preset = new() { Name = parts[0], WaitForAll = parts[1] == "W" };
            for (int p = 2; p < parts.Length; p++)
            {
                string[] fields = parts[p].Split(';');
                if (fields.Length != 3 && fields.Length != 7)
                {
                    continue;
                }

                if (float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    && float.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    preset.Slots.Add(new ConvoySlot(fields[0], new Vector2(x, z)));
                }
            }

            parsed.Add(preset);
        }

        return parsed;
    }

    /// <summary>Moves every spot that sits within <see cref="MinGapMeters"/> of an earlier vehicle's
    /// spot to the nearest free 5 m grid point. Returns how many it moved.</summary>
    internal static int Separate(List<ConvoySlot> slots)
    {
        int moved = 0;
        for (int i = 1; i < slots.Count; i++)
        {
            Vector2 spot = slots[i].Deploy;
            if (!Crowded(slots, i, spot))
            {
                continue;
            }

            Vector2 best = spot;
            float bestDistance = float.MaxValue;
            for (int ring = 1; ring <= 40 && bestDistance == float.MaxValue; ring++)
            {
                for (int dx = -ring; dx <= ring; dx++)
                {
                    for (int dy = -ring; dy <= ring; dy++)
                    {
                        Vector2 candidate = spot + (new Vector2(dx, dy) * 5f);
                        float distance = (candidate - spot).sqrMagnitude;
                        if ((Mathf.Abs(dx) == ring || Mathf.Abs(dy) == ring) && distance < bestDistance && !Crowded(slots, i, candidate))
                        {
                            best = candidate;
                            bestDistance = distance;
                        }
                    }
                }
            }

            slots[i] = new ConvoySlot(slots[i].Key, best);
            moved++;
        }

        return moved;
    }

    /// <summary>A convoy that does not survive the config string spawns wrong vehicles in wrong
    /// places, which nobody notices until a match; checked once at load instead.</summary>
    internal static void SelfCheck()
    {
        List<ConvoyPreset> saved = new()
        {
            new ConvoyPreset { Name = CleanName(" ARMOR\tCOLUMN; "), WaitForAll = true },
            new ConvoyPreset { Name = "EMPTY", WaitForAll = false },
        };
        saved[0].Slots.Add(new ConvoySlot("tank_a", new Vector2(-12.5f, 30f)));
        saved[0].Slots.Add(new ConvoySlot("truck", new Vector2(0f, -40f)));

        List<ConvoyPreset> parsed = Parse(Serialize(saved));
        List<ConvoyPreset> legacy = Parse("OLD\tF\t@road;12;engage;2\ttruck;5;-10;0;20;-40;10\n");
        bool failed = parsed.Count != 2
            || parsed[0].Name != "ARMOR COLUMN"
            || !parsed[0].WaitForAll
            || parsed[1].WaitForAll
            || parsed[1].Slots.Count != 0
            || parsed[0].Slots.Count != 2
            || parsed[0].Slots[0].Key != "tank_a"
            || parsed[0].Slots[0].Deploy != new Vector2(-12.5f, 30f)
            || parsed[0].Slots[1].Deploy != new Vector2(0f, -40f)
            || legacy.Count != 1
            || legacy[0].Slots.Count != 1
            || legacy[0].Slots[0].Deploy != new Vector2(5f, -10f);
        if (failed)
        {
            CommanderPlugin.Log.LogError("Convoy self-check FAILED: saved convoy presets do not survive being stored.");
        }

        List<ConvoySlot> stacked = new() { new ConvoySlot("a", Vector2.zero), new ConvoySlot("b", Vector2.zero), new ConvoySlot("c", new Vector2(3f, 0f)) };
        if (Separate(stacked) != 2
            || (stacked[1].Deploy - stacked[0].Deploy).magnitude < MinGapMeters
            || (stacked[2].Deploy - stacked[1].Deploy).magnitude < MinGapMeters
            || (stacked[2].Deploy - stacked[0].Deploy).magnitude < MinGapMeters)
        {
            CommanderPlugin.Log.LogError("Convoy self-check FAILED: two vehicles of a convoy can still share a spot.");
        }
    }

    internal static void ResetSession()
    {
        Runs.Clear();
        Membership.Clear();
    }

    /// <summary>The convoy <paramref name="unit"/> was bought in, while it is alive.</summary>
    internal static bool TryGetMember(Unit? unit, out LiveMember member)
    {
        member = null!;
        if (unit == null || !Membership.TryGetValue(unit, out LiveMember found))
        {
            return false;
        }

        if (unit.disabled)
        {
            Membership.Remove(unit);
            found.Convoy.Members.Remove(found);
            return false;
        }

        member = found;
        return true;
    }

    /// <summary>Takes the vehicle out of its convoy, for the builder's own tests and a player who
    /// wants it to drive on its own again.</summary>
    internal static void Leave(Unit unit)
    {
        if (Membership.TryGetValue(unit, out LiveMember member))
        {
            Membership.Remove(unit);
            member.Convoy.Members.Remove(member);
        }
    }

    internal static void Join(Unit unit, LiveConvoy convoy, ConvoySlot slot)
    {
        Leave(unit);
        LiveMember live = new(unit, convoy, slot);
        Membership[unit] = live;
        convoy.Members.Add(live);
    }

    /// <summary>Queues every vehicle of <paramref name="preset"/> at the selected depot and starts
    /// routing them. Returns how many were queued.</summary>
    internal static int Spawn(CommanderSpawnService spawnService, ConvoyPreset preset, IReadOnlyList<VehicleDefinition> catalog)
    {
        CommanderSpawnService.DepotSpawnQueue? queue = spawnService.GetSelectedQueue();
        VehicleDepot? depot = spawnService.SelectedDepot;
        if (queue == null || depot == null)
        {
            return 0;
        }

        // All or nothing: half a convoy from a depot that cannot build the rest is not the convoy.
        if (IsLocked(spawnService, preset, catalog, out _))
        {
            return 0;
        }

        Vector3 depotPosition = depot.transform.position;
        GlobalPosition destination = queue.HasRallyPoint ? queue.RallyPoint : depotPosition.ToGlobalPosition();
        GlobalPosition staging = CommanderSpawnService.TryGetStagingPoint(depot, out GlobalPosition stage) ? stage : destination;
        Run run = new(depot, false, new LiveConvoy(preset))
        {
            Destination = destination,
            Staging = staging,
            StagingHeading = HeadingFrom(depotPosition, staging),
            Heading = HeadingFrom(depotPosition, destination),
        };

        // Convoys saved before spots were kept apart can still have two vehicles on one spot.
        List<ConvoySlot> slots = new(preset.Slots);
        Separate(slots);
        for (int i = 0; i < slots.Count; i++)
        {
            VehicleDefinition? definition = Find(catalog, slots[i].Key);
            if (definition == null)
            {
                continue;
            }

            int before = queue.PendingDefinitions.Count;
            spawnService.QueueVehicle(definition);

            // A guest's purchase lands in the queue when the host answers, so it counts as queued.
            if (queue.PendingDefinitions.Count > before || CommanderNetwork.IsGuest)
            {
                run.Unclaimed.Add(new ClaimSlot(definition, slots[i]));
            }
        }

        if (run.Unclaimed.Count > 0)
        {
            Runs.Add(run);
        }

        return run.Unclaimed.Count;
    }

    /// <summary>True when the selected depot is too low a level for any vehicle of <paramref name="preset"/>;
    /// <paramref name="level"/> is the depot level the whole convoy needs.</summary>
    internal static bool IsLocked(CommanderSpawnService spawnService, ConvoyPreset preset, IReadOnlyList<VehicleDefinition> catalog, out int level)
    {
        bool locked = false;
        level = 0;
        for (int i = 0; i < preset.Slots.Count; i++)
        {
            VehicleDefinition? definition = Find(catalog, preset.Slots[i].Key);
            if (definition != null)
            {
                level = Mathf.Max(level, CommanderEconomyService.GetRequiredDepotLevel(definition));
                locked |= spawnService.IsLockedAtSelectedDepot(definition);
            }
        }

        return locked;
    }

    /// <summary>Called by the spawn service for each new vehicle out of <paramref name="depot"/>.
    /// True when a convoy took it, so the depot's own rally order must leave it alone.</summary>
    internal static bool Claim(VehicleDepot depot, Unit unit)
    {
        for (int r = 0; r < Runs.Count; r++)
        {
            Run run = Runs[r];
            if (!ReferenceEquals(run.Depot, depot))
            {
                continue;
            }

            for (int s = 0; s < run.Unclaimed.Count; s++)
            {
                if (!CommanderSpawnService.MatchesDefinition(unit, run.Unclaimed[s].Definition))
                {
                    continue;
                }

                ConvoySlot slot = run.Unclaimed[s].Slot;
                run.Members.Add(new Member(unit, slot.Deploy));
                run.Unclaimed.RemoveAt(s);
                Join(unit, run.Convoy, slot);
                return true;
            }
        }

        return false;
    }

    internal static void Tick(CommanderSpawnService spawnService)
    {
        for (int r = Runs.Count - 1; r >= 0; r--)
        {
            if (TickRun(spawnService, Runs[r]))
            {
                Runs.RemoveAt(r);
            }
        }
    }

    internal static VehicleDefinition? Find(IReadOnlyList<VehicleDefinition> catalog, string key)
    {
        for (int i = 0; i < catalog.Count; i++)
        {
            if (string.Equals(catalog[i].jsonKey, key, StringComparison.Ordinal))
            {
                return catalog[i];
            }
        }

        return null;
    }

    private static bool TickRun(CommanderSpawnService spawnService, Run run)
    {
        if (run.Depot == null || run.Depot.disabled)
        {
            run.Unclaimed.Clear();
        }

        // Nothing more on its way: a purchase failed, or the player cleared the queue.
        CommanderSpawnService.DepotSpawnQueue? queue = run.Depot != null ? spawnService.GetQueue(run.Depot) : null;
        if (run.Unclaimed.Count > 0
            && Time.time - run.StartedAt > QueueGraceSeconds
            && (queue == null || (queue.PendingDefinitions.Count == 0 && queue.ExpectedSpawnDefinitions.Count == 0)))
        {
            run.Unclaimed.Clear();
        }

        bool release = !run.WaitForAll || run.Unclaimed.Count == 0;
        bool allClear = true;
        Batch.Clear();
        for (int m = run.Members.Count - 1; m >= 0; m--)
        {
            Member member = run.Members[m];
            Unit? unit = member.Unit;

            // The player's own order wins: the roll-out lets go of that vehicle, which stays in the convoy.
            if (unit == null || unit.disabled || CommanderMoveService.Instance?.HasOrder(unit) == true)
            {
                run.Members.RemoveAt(m);
                continue;
            }

            if (run.Depot != null
                && CommanderGameAccess.HorizontalDistance(unit.transform.position, CommanderGameAccess.GetDepotSpawnPosition(run.Depot)) <= DepotClearedMeters)
            {
                allClear = false;
                continue;
            }

            if (release)
            {
                Batch.Add(unit);
            }
            else if (!member.Ordered
                && CommanderGameAccess.TrySetDestination(unit, SlotPosition(run.Staging, run.StagingHeading, member.Offset)))
            {
                member.Ordered = true;
            }
        }

        // WAIT FOR ALL leaves as one group once the last vehicle is out of the door; FREE SEND
        // sends each as it clears. Either way through the move service, so they end up on their
        // spots, and on AUTO ATTACK at the enemy base instead of the rally point.
        if (Batch.Count > 0 && (!run.WaitForAll || allClear))
        {
            bool attack = queue?.AutoAttack == true && run.Depot != null
                && CommanderSpawnService.TryGetAutoAttackPoint(run.Depot, out GlobalPosition attackPoint)
                && CommanderMoveService.Instance?.IssueConvoyMove(Batch, attackPoint, HeadingFrom(run.Depot.transform.position, attackPoint)) == true;
            if (attack)
            {
                for (int i = 0; i < Batch.Count; i++)
                {
                    CommanderSpawnService.ReleaseFromRearmAi(Batch[i]);
                }
            }
            else if (CommanderMoveService.Instance?.IssueConvoyMove(Batch, run.Destination, run.Heading) != true)
            {
                Batch.Clear();
            }

            run.Members.RemoveAll(member => Batch.Contains(member.Unit));
        }

        return run.Unclaimed.Count == 0 && run.Members.Count == 0;
    }

    private static bool Crowded(List<ConvoySlot> slots, int index, Vector2 spot)
    {
        for (int j = 0; j < index; j++)
        {
            if ((slots[j].Deploy - spot).sqrMagnitude < MinGapMeters * MinGapMeters)
            {
                return true;
            }
        }

        return false;
    }

    private static string Num(float value)
    {
        return value.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private static GlobalPosition SlotPosition(GlobalPosition anchor, float heading, Vector2 offset)
    {
        return CommanderGameAccess.SnapToTerrain(anchor + (Quaternion.Euler(0f, heading, 0f) * new Vector3(offset.x, 0f, offset.y)));
    }

    private static float HeadingFrom(Vector3 from, GlobalPosition to)
    {
        Vector3 direction = to.ToLocalPosition() - from;
        return (direction.x * direction.x) + (direction.z * direction.z) < 1f
            ? 0f
            : Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
    }

    internal readonly struct ConvoySlot
    {
        internal ConvoySlot(string key, Vector2 deploy)
        {
            Key = key;
            Deploy = deploy;
        }

        internal string Key { get; }

        /// <summary>Metres: x to the right, y forward. Where it stands at a destination.</summary>
        internal Vector2 Deploy { get; }
    }

    private readonly struct ClaimSlot
    {
        internal ClaimSlot(VehicleDefinition definition, ConvoySlot slot)
        {
            Definition = definition;
            Slot = slot;
        }

        internal VehicleDefinition Definition { get; }

        internal ConvoySlot Slot { get; }
    }

    internal sealed class ConvoyPreset
    {
        internal string Name { get; set; } = string.Empty;

        internal bool WaitForAll { get; set; }

        internal List<ConvoySlot> Slots { get; } = new();
    }

    /// <summary>A spawned convoy: its vehicles and the settings it was bought with.</summary>
    internal sealed class LiveConvoy
    {
        internal LiveConvoy(ConvoyPreset preset)
        {
            Name = preset.Name;
        }

        internal string Name { get; }

        internal List<LiveMember> Members { get; } = new();
    }

    internal sealed class LiveMember
    {
        internal LiveMember(Unit unit, LiveConvoy convoy, ConvoySlot slot)
        {
            Unit = unit;
            Convoy = convoy;
            Slot = slot;
        }

        internal Unit Unit { get; }

        internal LiveConvoy Convoy { get; }

        internal ConvoySlot Slot { get; }
    }

    private sealed class Member
    {
        internal Member(Unit unit, Vector2 offset)
        {
            Unit = unit;
            Offset = offset;
        }

        internal Unit Unit { get; }

        internal Vector2 Offset { get; }

        /// <summary>Sent to its staging spot, waiting for the rest of the convoy.</summary>
        internal bool Ordered { get; set; }
    }

    private sealed class Run
    {
        internal Run(VehicleDepot depot, bool waitForAll, LiveConvoy convoy)
        {
            Depot = depot;
            WaitForAll = waitForAll;
            Convoy = convoy;
            StartedAt = Time.time;
        }

        internal VehicleDepot Depot { get; }

        internal LiveConvoy Convoy { get; }

        internal bool WaitForAll { get; }

        internal float StartedAt { get; }

        internal GlobalPosition Destination { get; set; }

        internal GlobalPosition Staging { get; set; }

        internal float StagingHeading { get; set; }

        /// <summary>Which way the convoy faces at its destination: from the depot to it.</summary>
        internal float Heading { get; set; }

        internal List<ClaimSlot> Unclaimed { get; } = new();

        internal List<Member> Members { get; } = new();
    }
}
