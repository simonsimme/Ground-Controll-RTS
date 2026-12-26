using System;
using System.Collections.Generic;
using NuclearOption.SavedMission;
using UnityEngine;

namespace GroundControlRts;

internal sealed partial class CommanderSupplyHeliService
{
    private static CargoAircraftOption? CreateAircraftOption(AircraftDefinition? definition)
    {
        if (definition?.unitPrefab == null || definition.aircraftParameters == null)
        {
            return null;
        }

        Aircraft? aircraft = definition.unitPrefab.GetComponent<Aircraft>();
        if (aircraft == null || aircraft.weaponManager == null)
        {
            return null;
        }

        // Any airframe the base game will fly on AI and that carries a cargo mount, not helicopters
        // only. A fixed-wing transport — including one a mod added, since the roster comes from
        // Resources rather than a name table — delivers by airdrop instead of by landing, which is
        // what CommanderSupplyHeliLz.cs flies for it. VTOLs are still out: Pilot has no AI state
        // for them at all, so one would drop out of the sky the moment it spawned.
        bool rotary = HasHeloPilot(aircraft);
        if (!rotary && !CommanderAirCommandService.CanAiFly(definition))
        {
            return null;
        }

        HardpointSet[] hardpointSets = aircraft.weaponManager.hardpointSets;
        if (hardpointSets == null || hardpointSets.Length == 0)
        {
            return null;
        }

        Loadout baseline = FindBaselineLoadout(definition, hardpointSets.Length);
        List<CargoSlotOption> cargoSlots = new();

        for (int setIndex = 0; setIndex < hardpointSets.Length; setIndex++)
        {
            HardpointSet? hardpointSet = hardpointSets[setIndex];
            List<CargoChoice> choices = GetCargoChoices(hardpointSet);
            if (choices.Count == 0)
            {
                continue;
            }

            string slotLabel = !string.IsNullOrWhiteSpace(hardpointSet!.name)
                ? hardpointSet.name
                : $"Cargo {setIndex + 1}";
            bool combinedBay = IsCombinedCargoBay(hardpointSets, setIndex, slotLabel);
            cargoSlots.Add(new CargoSlotOption(
                setIndex, slotLabel, choices, combinedBay, new CargoLimits(hardpointSet.dimensions, hardpointSet.massLimit)));
        }

        if (cargoSlots.Count == 0)
        {
            return null;
        }

        return new CargoAircraftOption(
            definition,
            GetAircraftLabel(definition),
            cargoSlots,
            baseline,
            hardpointSets,
            rotary);
    }

    private static bool IsCombinedCargoBay(HardpointSet[] sets, int setIndex, string label)
    {
        if (label.IndexOf("combined", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }

        int cargoConflicts = 0;
        for (int i = 0; i < sets.Length; i++)
        {
            if (i != setIndex && GetCargoBay(sets[i]) != null && SetsConflict(sets, setIndex, i))
            {
                cargoConflicts++;
            }
        }

        return cargoConflicts >= 2;
    }

    private static Loadout FindBaselineLoadout(AircraftDefinition definition, int hardpointCount)
    {
        Loadout? playerDefault = definition.aircraftParameters.DefaultPlayerLoadout;
        if (playerDefault?.mounts?.Count == hardpointCount)
        {
            return CloneLoadout(playerDefault);
        }

        StandardLoadout[]? standardLoadouts = definition.aircraftParameters.StandardLoadouts;
        if (standardLoadouts != null)
        {
            for (int i = 0; i < standardLoadouts.Length; i++)
            {
                Loadout? loadout = standardLoadouts[i]?.loadout;
                if (loadout?.mounts?.Count == hardpointCount)
                {
                    return CloneLoadout(loadout);
                }
            }
        }

        Loadout empty = new();
        for (int i = 0; i < hardpointCount; i++)
        {
            empty.AddWeapon(null);
        }

        return empty;
    }

    private static Loadout BuildSelectedCargoLoadout(
        CargoAircraftOption aircraft,
        Airbase airbase,
        FactionHQ hq,
        bool includeEcm,
        bool includeCountermeasures,
        bool fillRemaining,
        bool airdrop,
        out int cargoCount,
        out string cargoLabel,
        out string supportSummary)
    {
        Loadout loadout = CreateEmptyLoadout(aircraft.HardpointSets.Length);
        List<string> labels = new();
        cargoCount = 0;
        for (int i = 0; i < aircraft.CargoSlots.Count; i++)
        {
            CargoSlotOption slot = aircraft.CargoSlots[i];
            CargoChoice? choice = slot.SelectedChoice;
            if (choice == null)
            {
                continue;
            }

            PlaceCargoAndClearNonCargo(loadout, aircraft.HardpointSets, slot.HardpointIndex, choice);
            cargoCount += Mathf.Max(aircraft.HardpointSets[slot.HardpointIndex].hardpoints?.Count ?? 0, 1) * choice.Count;
            labels.Add(GetCargoLabel(choice));
        }

        // The LOADOUT rows, before ECM and countermeasures take whatever is still free.
        List<WeaponMount> available = new();
        List<string> unavailable = new();
        foreach (CommanderAirCommandService.AirHardpointGroup group in aircraft.GetEquipment(hq))
        {
            WeaponMount? mount = group.SelectedMount;
            if (mount == null)
            {
                continue;
            }

            if (airdrop && aircraft.ParachuteVersions.TryGetValue(mount, out WeaponMount withParachutes))
            {
                mount = withParachutes;
            }

            foreach (int index in group.HardpointIndices)
            {
                WeaponChecker.GetAvailableWeaponsNonAlloc(null, aircraft.HardpointSets[index], airbase, hq, allowEmpty: false, available);
                if (loadout.WeaponAt(index) == null && !SlotBlocked(loadout, aircraft.HardpointSets, index) && available.Contains(mount))
                {
                    loadout.SetWeapon(index, mount);
                    if (IsDroneMount(mount))
                    {
                        int drones = Mathf.Max(aircraft.HardpointSets[index].hardpoints?.Count ?? 0, 1);
                        cargoCount += drones;
                        labels.Add($"{drones}x {CommanderAirCommandService.GetHardpointMountLabel(mount)}");
                    }
                }
                else if (!unavailable.Contains(group.Label))
                {
                    unavailable.Add(group.Label);
                }
            }
        }

        cargoLabel = labels.Count > 0 ? string.Join(" + ", labels) : "Cargo";
        bool ecmAdded = !includeEcm || LoadoutContains(loadout, mount => mount.info?.jammer == true);
        bool countermeasureAdded = !includeCountermeasures || LoadoutContains(loadout, mount => mount.countermeasure);
        if (!ecmAdded)
        {
            ecmAdded = TryAddSupportMount(loadout, aircraft.HardpointSets, airbase, hq, mount => mount.info?.jammer == true);
        }

        if (!countermeasureAdded)
        {
            countermeasureAdded = TryAddSupportMount(loadout, aircraft.HardpointSets, airbase, hq, mount => mount.countermeasure);
        }

        if (fillRemaining)
        {
            FillRemainingMounts(loadout, aircraft.HardpointSets, airbase, hq);
        }

        supportSummary = $"ECM={(includeEcm ? (ecmAdded ? "added" : "unavailable") : "off")}, CM={(includeCountermeasures ? (countermeasureAdded ? "added" : "unavailable") : "off")}, fillRest={fillRemaining}"
            + (unavailable.Count > 0 ? $", not fitted: {string.Join("/", unavailable)}" : string.Empty);
        return loadout;
    }

    private static Loadout CreateEmptyLoadout(int hardpointCount)
    {
        Loadout loadout = new();
        for (int i = 0; i < hardpointCount; i++)
        {
            loadout.AddWeapon(null);
        }

        return loadout;
    }

    private static bool LoadoutContains(Loadout loadout, Predicate<WeaponMount> predicate)
    {
        for (int i = 0; i < loadout.mounts.Count; i++)
        {
            WeaponMount? mount = loadout.WeaponAt(i);
            if (mount != null && predicate(mount))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryAddSupportMount(
        Loadout loadout,
        HardpointSet[] sets,
        Airbase airbase,
        FactionHQ hq,
        Predicate<WeaponMount> predicate)
    {
        List<(int Index, WeaponMount Mount)> candidates = new();
        List<WeaponMount> available = new();
        for (int i = 0; i < sets.Length; i++)
        {
            if (loadout.WeaponAt(i) != null || SlotBlocked(loadout, sets, i))
            {
                continue;
            }

            WeaponChecker.GetAvailableWeaponsNonAlloc(null, sets[i], airbase, hq, allowEmpty: false, available);
            for (int mountIndex = 0; mountIndex < available.Count; mountIndex++)
            {
                WeaponMount mount = available[mountIndex];
                if (!IsRuntimeCargoMount(mount) && predicate(mount))
                {
                    candidates.Add((i, mount));
                }
            }
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        (int selectedIndex, WeaponMount selectedMount) = candidates[UnityEngine.Random.Range(0, candidates.Count)];
        loadout.SetWeapon(selectedIndex, selectedMount);
        return true;
    }

    private static void FillRemainingMounts(Loadout loadout, HardpointSet[] sets, Airbase airbase, FactionHQ hq)
    {
        List<WeaponMount> available = new();
        for (int i = 0; i < sets.Length; i++)
        {
            if (loadout.WeaponAt(i) != null || SlotBlocked(loadout, sets, i))
            {
                continue;
            }

            WeaponChecker.GetAvailableWeaponsNonAlloc(null, sets[i], airbase, hq, allowEmpty: false, available);
            for (int candidateIndex = available.Count - 1; candidateIndex >= 0; candidateIndex--)
            {
                WeaponMount candidate = available[candidateIndex];
                if (IsRuntimeCargoMount(candidate) || candidate.Troops || candidate.info?.troops == true)
                {
                    available.RemoveAt(candidateIndex);
                }
            }

            if (available.Count > 0)
            {
                loadout.SetWeapon(i, available[UnityEngine.Random.Range(0, available.Count)]);
            }
        }
    }

    private static bool SlotBlocked(Loadout loadout, HardpointSet[] sets, int slotIndex)
    {
        for (int i = 0; i < loadout.mounts.Count; i++)
        {
            if (loadout.WeaponAt(i) != null && i != slotIndex && SetsConflict(sets, slotIndex, i))
            {
                return true;
            }
        }

        return false;
    }

    private static void PlaceCargoAndClearNonCargo(
        Loadout loadout,
        HardpointSet[] sets,
        int selectedIndex,
        CargoChoice cargo)
    {
        ClearConflictingStores(loadout, sets, selectedIndex);
        loadout.SetCargo(selectedIndex, cargo.Mount, cargo.Load());
    }

    private static void ClearConflictingStores(Loadout loadout, HardpointSet[] sets, int selectedIndex)
    {
        for (int i = 0; i < loadout.mounts.Count; i++)
        {
            if (i != selectedIndex
                && loadout.WeaponAt(i) != null
                && !IsRuntimeCargoMount(loadout.WeaponAt(i))
                && SetsConflict(sets, selectedIndex, i))
            {
                loadout.SetWeapon(i, null);
            }
        }
    }

    /// <summary>A combined bay and the bays it overlaps cannot both be loaded, as in the game.</summary>
    private static void ClearConflictingBays(CargoAircraftOption aircraft, CargoSlotOption loaded)
    {
        for (int i = 0; i < aircraft.CargoSlots.Count; i++)
        {
            CargoSlotOption other = aircraft.CargoSlots[i];
            if (!ReferenceEquals(other, loaded)
                && other.SelectedChoice != null
                && SetsConflict(aircraft.HardpointSets, loaded.HardpointIndex, other.HardpointIndex))
            {
                other.Clear();
            }
        }

        ClearConflictingEquipment(aircraft, loaded.HardpointIndex, null);
    }

    /// <summary>
    /// The game's own rule (<c>HardpointSet.precludingHardpointSets</c>): a pylon that rules out a
    /// loaded set stays empty. The C-75's cargo bay and its forward and rear drop bays are one or the other.
    /// </summary>
    private static void ClearConflictingEquipment(CargoAircraftOption aircraft, int setIndex, CommanderAirCommandService.AirHardpointGroup? except)
    {
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        if (hq == null)
        {
            return;
        }

        foreach (CommanderAirCommandService.AirHardpointGroup group in aircraft.GetEquipment(hq))
        {
            if (!ReferenceEquals(group, except)
                && group.SelectedMount != null
                && group.HardpointIndices.Exists(index => index == setIndex || SetsConflict(aircraft.HardpointSets, setIndex, index)))
            {
                group.Clear();
            }
        }
    }

    /// <summary>A launchable unit or a demolition bomb in a drop bay: cargo that is dropped in flight.</summary>
    private static bool IsDroneMount(WeaponMount? mount)
    {
        return IsDropBayStore(mount?.info);
    }

    /// <summary>Launchable units the LOADOUT rows put aboard: they are dropped as cargo.</summary>
    private static int CountSelectedDrones(CargoAircraftOption aircraft, bool inFlightOnly = false)
    {
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        int drones = 0;
        if (hq == null)
        {
            return drones;
        }

        foreach (CommanderAirCommandService.AirHardpointGroup group in aircraft.GetEquipment(hq))
        {
            if (IsDroneMount(group.SelectedMount)
                && !(inFlightOnly && group.SelectedMount!.prefab?.GetComponentInChildren<MountedUnit>(true)?.definition is VehicleDefinition))
            {
                foreach (int index in group.HardpointIndices)
                {
                    drones += Mathf.Max(aircraft.HardpointSets[index].hardpoints?.Count ?? 0, 1);
                }
            }
        }

        return drones;
    }

    private static bool SetsConflict(HardpointSet[] sets, int first, int second)
    {
        return ContainsIndex(sets[first].precludingHardpointSets, second)
            || ContainsIndex(sets[second].precludingHardpointSets, first);
    }

    private static bool ContainsIndex(List<byte>? indices, int index)
    {
        return indices != null && index <= byte.MaxValue && indices.Contains((byte)index);
    }

    /// <summary>
    /// The set's cargo bay. The game allows one cargo store per set and fills it with units
    /// (<c>UnitCargo</c>), packed by the set's <c>dimensions</c> and <c>massLimit</c>.
    /// </summary>
    private static WeaponMount? GetCargoBay(HardpointSet? set)
    {
        if (set?.weaponOptions == null)
        {
            return null;
        }

        for (int i = 0; i < set.weaponOptions.Count; i++)
        {
            if (IsRuntimeCargoMount(set.weaponOptions[i]))
            {
                return set.weaponOptions[i];
            }
        }

        return null;
    }

    /// <summary>
    /// One choice per unit type the bay can carry, each as many of that unit as the game's own
    /// packer fits. Mixed loads are left to the game's loadout screen.
    /// </summary>
    private static List<CargoChoice> GetCargoChoices(HardpointSet? set)
    {
        List<CargoChoice> result = new();
        WeaponMount? bay = GetCargoBay(set);
        if (bay == null)
        {
            return result;
        }

        CargoLimits limits = new(set!.dimensions, set.massLimit);
        foreach (UnitDefinition unit in GetCargoCandidates())
        {
            if (!CargoManagerUI.AllowedAndFits(limits, 0f, unit) || CommanderUnitBanService.IsBanned(unit))
            {
                continue;
            }

            int count = CountThatFit(limits, unit);
            if (count > 0)
            {
                result.Add(new CargoChoice(bay, unit, count));
            }
        }

        result.Sort((first, second) => string.Compare(first.Unit.unitName, second.Unit.unitName, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    /// <summary>The same checks, in the same order, as <c>UnitCargo.TryAddUnit</c>.</summary>
    private static int CountThatFit(CargoLimits limits, UnitDefinition unit)
    {
        RectPacker packer = new(limits.dimensions.x, limits.dimensions.z);
        int count = 0;
        float mass = 0f;
        while (count < MaxUnitsPerBay
            && unit.height <= limits.dimensions.y
            && mass + unit.mass <= limits.massLimit
            && packer.Insert(unit.width, unit.length).HasValue)
        {
            mass += unit.mass;
            count++;
        }

        return count;
    }

    /// <summary>
    /// Every unit a bay could ever take: ground vehicles and containers, the two kinds
    /// <c>CarriedUnit.Deploy</c> drives off a ramp or drops under a canopy. Anything else would
    /// spawn as a bare unit behind the aircraft.
    /// </summary>
    private static List<UnitDefinition> GetCargoCandidates()
    {
        if (CargoCandidates.Count == 0 && Encyclopedia.Lookup != null)
        {
            foreach (UnitDefinition unit in Encyclopedia.Lookup.Values)
            {
                GameObject? prefab = unit?.unitPrefab;
                if (prefab != null && (prefab.GetComponent<GroundVehicle>() != null || prefab.GetComponent<Container>() != null))
                {
                    CargoCandidates.Add(unit!);
                }
            }
        }

        return CargoCandidates;
    }

    private static bool IsRuntimeCargoMount(WeaponMount? mount)
    {
        return mount != null && mount.Cargo && mount.prefab != null && mount.prefab.GetComponent<UnitCargo>() != null;
    }

    /// <summary>True when every load in the choice has a parachute.</summary>
    private static bool CargoSupportsAirdrop(CargoChoice choice)
    {
        for (int i = 0; i < choice.Units.Count; i++)
        {
            if (!UnitSupportsAirdrop(choice.Units[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool UnitSupportsAirdrop(UnitDefinition definition)
    {
        if (!AirdropCapable.TryGetValue(definition, out bool capable))
        {
            Unit? unit = definition.unitPrefab != null ? definition.unitPrefab.GetComponent<Unit>() : null;
            capable = unit switch
            {
                GroundVehicle groundVehicle => GroundVehicleParachuteField?.GetValue(groundVehicle) != null,
                Container container => ContainerParachuteField?.GetValue(container) != null,
                _ => false,
            };
            AirdropCapable[definition] = capable;
        }

        return capable;
    }

    private static bool HasHeloPilot(Aircraft aircraft)
    {
        return CommanderAirCommandService.HasRotaryPilot(aircraft);
    }

    private static string GetAircraftLabel(AircraftDefinition definition)
    {
        if (!string.IsNullOrWhiteSpace(definition.unitName))
        {
            return definition.unitName;
        }

        return !string.IsNullOrWhiteSpace(definition.code) ? definition.code : definition.name;
    }

    /// <summary>"4x AFV6 APC", or for a mixed bay "2x AFV6 APC + 1x HLT Flatbed" in load order.</summary>
    private static string GetCargoLabel(CargoChoice choice)
    {
        List<string> parts = new();
        int run = 0;
        for (int i = 0; i < choice.Units.Count; i++)
        {
            run++;
            if (i + 1 < choice.Units.Count && ReferenceEquals(choice.Units[i + 1], choice.Units[i]))
            {
                continue;
            }

            string name = GetUnitName(choice.Units[i]);
            parts.Add(run > 1 ? $"{run}x {name}" : name);
            run = 0;
        }

        return string.Join(" + ", parts);
    }

    private static string GetUnitName(UnitDefinition unit)
    {
        if (!string.IsNullOrWhiteSpace(unit.unitName))
        {
            return unit.unitName;
        }

        return !string.IsNullOrWhiteSpace(unit.code) ? unit.code : unit.name;
    }

    internal sealed class CargoAircraftOption
    {
        private List<CommanderAirCommandService.AirHardpointGroup>? equipment;

        internal CargoAircraftOption(
            AircraftDefinition definition,
            string label,
            List<CargoSlotOption> cargoSlots,
            Loadout baselineLoadout,
            HardpointSet[] hardpointSets,
            bool rotary)
        {
            Definition = definition;
            Label = label;
            CargoSlots = cargoSlots;
            BaselineLoadout = baselineLoadout;
            HardpointSets = hardpointSets;
            Rotary = rotary;
        }

        internal AircraftDefinition Definition { get; }

        internal string Label { get; }

        internal List<CargoSlotOption> CargoSlots { get; }

        internal Loadout BaselineLoadout { get; }

        internal HardpointSet[] HardpointSets { get; }

        /// <summary>Helicopters and tiltwings land at the LZ; anything else can only drop on it.</summary>
        internal bool Rotary { get; }

        /// <summary>By plain squad store, the same squad with parachutes: fitted instead for an airdrop.</summary>
        internal Dictionary<WeaponMount, WeaponMount> ParachuteVersions { get; } = new();

        /// <summary>
        /// The pylons that are not cargo bays (radar, a nose laser, takeoff boosters, pods), one row
        /// each in the LOADOUT section, built on first use because the stores offered depend on the
        /// faction. Takeoff boosters start fitted: a loaded heavy transport needs them, and the AI
        /// fires them on the roll (<c>FireTakeoffBoosters</c>).
        /// </summary>
        internal List<CommanderAirCommandService.AirHardpointGroup> GetEquipment(FactionHQ hq)
        {
            if (equipment != null)
            {
                return equipment;
            }

            equipment = CommanderAirCommandService.BuildHardpointGroups(HardpointSets, hq);
            for (int i = equipment.Count - 1; i >= 0; i--)
            {
                CommanderAirCommandService.AirHardpointGroup group = equipment[i];

                // A cargo bay's own load is picked in the bay; what is left of it here is a boat, if it takes one.
                bool bay = group.HardpointIndices.Exists(index => GetCargoBay(HardpointSets[index]) != null);
                group.Mounts.RemoveAll(mount => IsRuntimeCargoMount(mount) || mount.Troops || mount.info?.troops == true || (bay && !IsBoatMount(mount)));
                if (group.Mounts.Count == 0)
                {
                    equipment.RemoveAt(i);
                    continue;
                }

                MergeParachuteVersions(group.Mounts, ParachuteVersions);
                int booster = group.Mounts.FindIndex(mount => mount.info?.jato == true);
                if (booster >= 0)
                {
                    group.Select(booster);
                }
            }

            return equipment;
        }
    }

    /// <summary>A bay filled with <see cref="Count"/> of one unit.</summary>
    internal sealed class CargoChoice
    {
        internal CargoChoice(WeaponMount mount, UnitDefinition unit, int count)
        {
            Mount = mount;
            List<UnitDefinition> units = new(count);
            for (int i = 0; i < count; i++)
            {
                units.Add(unit);
            }

            Units = units;
        }

        /// <summary>Initializes a new instance of the <see cref="CargoChoice"/> class: a bay loaded by
        /// hand, unit by unit, possibly of several types.</summary>
        internal CargoChoice(WeaponMount mount, List<UnitDefinition> units)
        {
            Mount = mount;
            Units = units;
        }

        /// <summary>The bay store itself, the set's one cargo option.</summary>
        internal WeaponMount Mount { get; }

        /// <summary>Every load, in the order the game packs (and so unloads) them.</summary>
        internal IReadOnlyList<UnitDefinition> Units { get; }

        /// <summary>The first load, which is the only type in a single-type choice.</summary>
        internal UnitDefinition Unit => Units[0];

        internal int Count => Units.Count;

        /// <summary>A new list each call: the loadout keeps it.</summary>
        internal List<UnitDefinition> Load()
        {
            return new List<UnitDefinition>(Units);
        }
    }

    /// <summary>
    /// One cargo bay in the TRANSPORT window. What it carries is a manifest built like the game's own
    /// cargo screen: pick a unit, ADD one at a time (any mix of types), CLEAR. Each add is checked
    /// with the same rules, in the same order, as <c>UnitCargo.TryAddUnit</c> (mass, height, then the
    /// floor packer), and the floor is packed in add order as the game packs it, so what fits here
    /// fits in the aircraft. <see cref="Choices"/> is the catalogue, one full load per type, which
    /// the automatic runs still pick from.
    /// </summary>
    internal sealed class CargoSlotOption
    {
        private readonly List<UnitDefinition> manifest = new();
        private readonly List<Rect> placed = new();

        internal CargoSlotOption(int hardpointIndex, string label, List<CargoChoice> choices, bool combinedBay, CargoLimits limits)
        {
            HardpointIndex = hardpointIndex;
            Label = label;
            Choices = choices;
            IsCombinedBay = combinedBay;
            Limits = limits;
        }

        internal int HardpointIndex { get; }

        internal string Label { get; }

        internal List<CargoChoice> Choices { get; }

        internal bool IsCombinedBay { get; }

        internal CargoLimits Limits { get; }

        /// <summary>What the bay carries now, null when empty.</summary>
        internal CargoChoice? SelectedChoice { get; private set; }

        internal IReadOnlyList<UnitDefinition> Manifest => manifest;

        /// <summary>Where each load sits on the floor, in metres from the corner, for the preview.</summary>
        internal IReadOnlyList<Rect> Placed => placed;

        internal float Mass { get; private set; }

        /// <summary>How many more of <paramref name="unit"/> the bay takes on top of its manifest.</summary>
        internal int CountMoreFit(UnitDefinition unit)
        {
            RectPacker packer = Pack(manifest, null);
            float mass = Mass;
            int count = 0;
            while (manifest.Count + count < MaxUnitsPerBay
                && unit.height <= Limits.dimensions.y
                && mass + unit.mass <= Limits.massLimit
                && packer.Insert(unit.width, unit.length).HasValue)
            {
                mass += unit.mass;
                count++;
            }

            return count;
        }

        /// <summary>Adds up to <paramref name="count"/> of a unit; false when not even one fits.</summary>
        internal bool TryAdd(UnitDefinition unit, int count = 1)
        {
            int fits = Mathf.Min(count, CountMoreFit(unit));
            for (int i = 0; i < fits; i++)
            {
                manifest.Add(unit);
            }

            Rebuild();
            return fits > 0;
        }

        /// <summary>Takes the last load added back out.</summary>
        internal void RemoveLast()
        {
            if (manifest.Count > 0)
            {
                manifest.RemoveAt(manifest.Count - 1);
                Rebuild();
            }
        }

        /// <summary>Fills the bay with one catalogue choice, replacing whatever was in it.</summary>
        internal void Select(int index)
        {
            manifest.Clear();
            if (index >= 0 && index < Choices.Count)
            {
                manifest.AddRange(Choices[index].Units);
            }

            Rebuild();
        }

        internal void CycleSelection()
        {
            CargoChoice? selected = SelectedChoice;
            int current = selected == null ? -1 : Choices.FindIndex(choice => choice.Unit == selected.Unit && choice.Count == selected.Count);
            Select(current + 1 < Choices.Count ? current + 1 : -1);
        }

        internal void Clear()
        {
            manifest.Clear();
            Rebuild();
        }

        private RectPacker Pack(List<UnitDefinition> units, List<Rect>? into)
        {
            RectPacker packer = new(Limits.dimensions.x, Limits.dimensions.z);
            into?.Clear();
            foreach (UnitDefinition unit in units)
            {
                Rect? rect = packer.Insert(unit.width, unit.length);
                if (rect.HasValue)
                {
                    into?.Add(rect.Value);
                }
            }

            return packer;
        }

        private void Rebuild()
        {
            Mass = 0f;
            foreach (UnitDefinition unit in manifest)
            {
                Mass += unit.mass;
            }

            Pack(manifest, placed);
            SelectedChoice = manifest.Count == 0 || Choices.Count == 0
                ? null
                : new CargoChoice(Choices[0].Mount, new List<UnitDefinition>(manifest));
        }
    }

    internal sealed class AirbaseOption
    {
        internal AirbaseOption(Airbase airbase, string label, float distance, bool ready)
        {
            Airbase = airbase;
            Label = label;
            Distance = distance;
            Ready = ready;
        }

        internal Airbase Airbase { get; }

        internal string Label { get; }

        internal float Distance { get; }

        internal bool Ready { get; }
    }
}
