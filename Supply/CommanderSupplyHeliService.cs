using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using NuclearOption.SavedMission;
using UnityEngine;

namespace GroundControlRts;

internal sealed partial class CommanderSupplyHeliService : ICommanderActivate, ICommanderDeactivate, ICommanderTickActive, ICommanderTickPersistent, ICommanderResetSession
{
    /// <summary>Ceiling on the run's cruise/drop height: the AIR MISSIONS slider's 12 km. A
    /// helicopter is held to Air Command's helicopter ceiling on top of it.</summary>
    internal const float MaxTerrainClearanceMeters = CommanderAirCommandService.MaxTargetAltitudeMeters;

    private const string SamSiteCargoSupportSummary = "Automatic SAM-site ammunition run";
    private const string SamSiteCargoSupportPrefix = "SAM-site ammunition:";
    private const string SamSiteFoundationSupportPrefix = "SAM-site foundation:";
    private const string SamSiteJacknifeSupportPrefix = "SAM-site Jacknife:";
    private const float StatusDurationSeconds = 5f;

    /// <summary>How long a fixed-wing run keeps its field busy while it taxis out. A C-75 took up to
    /// 178 s to reach the runway; one stuck for longer must not shut the field for good.</summary>
    private const float TaxiOutBusySeconds = 300f;

    /// <summary>How near a hangar a transport still taxiing out keeps it shut. Two large hangars side
    /// by side stand about 130 m apart, and two C-75s out of those taxied into each other.</summary>
    private const float TaxiOutClearMeters = 150f;

    /// <summary>Radar altitude above which a launched transport has left the field.</summary>
    private const float TaxiOutAirborneMeters = 30f;
    private const float PendingSpawnTimeoutSeconds = 90f;

    // The state's own drop run: 200 m up, released inside 2 km (the run's lead timing picks the moment).
    private const float RotaryAirdropHeightMeters = 200f;
    private const float RotaryAirdropReleaseMeters = 2000f;

    /// <summary>Heading held after each airdrop release: longer than the 1.5 s between loads.</summary>
    private const float RotaryStickHoldSeconds = 6f;

    // The old state unloaded under 2 m of radar altitude; the new one waits for 0.2 m, which skids
    // on a slope never read.
    private const float UnloadRadarAltMeters = 2f;

    /// <summary>A quarter of a second apart, so ten seconds of a load refusing to go.</summary>
    private const int MaxRefusedReleases = 40;

    // A bay of small containers would otherwise list a hundred crates; no airframe carries more.
    private const int MaxUnitsPerBay = 32;

    /// <summary>Whether a cargo unit has a parachute, per definition: the window asks every frame.</summary>
    private static readonly Dictionary<UnitDefinition, bool> AirdropCapable = new();

    // Built once from the Encyclopedia, which does not change during a session.
    private static readonly List<UnitDefinition> CargoCandidates = new();

    private static readonly FieldInfo? AircraftField = AccessTools.Field(typeof(PilotBaseState), "aircraft");
    private static readonly FieldInfo? PilotField = AccessTools.Field(typeof(PilotBaseState), "pilot");
    private static readonly FieldInfo? AirdropField = AccessTools.Field(typeof(AIHeloTransportState), "airdrop");
    private static readonly FieldInfo? TargetAltField = AccessTools.Field(typeof(AIHeloTransportState), "targetAlt");
    private static readonly FieldInfo? CargoWeaponStationField = AccessTools.Field(typeof(AIHeloTransportState), "cargoWeaponStation");
    private static readonly MethodInfo? ManageLandingMethod = AccessTools.Method(typeof(AIHeloTransportState), "ManageLanding", new[] { typeof(float) });

    private static readonly FieldInfo? GroundVehicleParachuteField = AccessTools.Field(typeof(GroundVehicle), "parachuteSystem");
    private static readonly FieldInfo? ContainerParachuteField = AccessTools.Field(typeof(Container), "parachuteSystem");
    private static readonly FieldInfo? LandingStatePointField =
        AccessTools.Field(typeof(AIHeloLandingState), "landingPoint");

    private static readonly FieldInfo? LandingStateReachedApproachField =
        AccessTools.Field(typeof(AIHeloLandingState), "reachedApproachPoint");

    private static readonly FieldInfo? StateNearestAirbaseField =
        AccessTools.Field(typeof(PilotBaseState), "nearestAirbase");

    private static readonly FieldInfo? StateDestinationField =
        AccessTools.Field(typeof(PilotBaseState), "destination");

    private static readonly FieldInfo? WeaponHardpointField = AccessTools.Field(typeof(Weapon), "hardpoint");
    private static readonly FieldInfo? BayDoorOpenTimerField = AccessTools.Field(typeof(BayDoor), "openTimer");
    private static readonly FieldInfo? BayDoorOpenAmountField = AccessTools.Field(typeof(BayDoor), "openAmount");
    private static readonly FieldInfo? SwivelAircraftField = AccessTools.Field(typeof(SwivelDuctSystem), "aircraft");

    /// <summary>The transport state flown by <see cref="FlyRotaryRallyHold"/> this tick, whose own
    /// flying the <c>FixedUpdateState</c> prefix then skips.</summary>
    private static AIHeloTransportState? ownHoldState;

    private static VehicleDefinition? radarTruck;

    private readonly List<CargoAircraftOption> aircraftOptions = new();
    private readonly List<AirbaseOption> airbaseOptions = new();
    private readonly Queue<QueuedCargoSpawn> queuedCargoSpawns = new();
    private readonly Dictionary<Aircraft, CargoMission> assignedMissions = new();
    private readonly Dictionary<Autopilot, float> terrainClearanceAutopilots = new();
    private readonly Dictionary<Autopilot, Aircraft> assignedAutopilotAircraft = new();
    private readonly HashSet<Aircraft> pendingTerrainAutopilotBindings = new();
    private readonly HashSet<Unit> pendingSamCargoDeposits = new();

    // One per airfield, not one for the whole service: a carrier's spawn waits on its elevator doors,
    // and a single slot held every other carrier's launch back until that one aircraft appeared.
    private readonly List<PendingAircraftSpawn> pendingAircraftSpawns = new();

    private PendingTargetSelection? pendingTargetSelection;
    private float terrainClearanceMeters = 250f;
    private float dropAltitudeMeters;
    private bool airdropDelivery;

    /// <summary>An aeroplane's own choice, kept apart: it drops unless told to land, a helicopter lands.</summary>
    private bool fixedWingLands;
    private bool uiVisible;
    private bool cargoRosterLogged;
    private float nextAirbaseRefreshAt;
    private float nextMissionPruneAt;
    private float statusUntil;
    private string statusText = string.Empty;

    internal CommanderSupplyHeliService()
    {
        Instance = this;
        CommanderNetwork.OnHost("cargo", HostCargoRun);
        CommanderNetwork.OnHost("cargo.lz", HostSetLz);
        CommanderNetwork.OnHost("naval.supply", HostNavalSupply);
        CommanderNetwork.OnSync(SyncCargoRoutes);
        CommanderNetwork.OnGuest("cargo.routes", ApplyCargoRoutes);
        CommanderNetwork.OnSync(SyncLzs);
        CommanderNetwork.OnGuest("cargo.lzs", ApplyLzs);
    }

    internal static CommanderSupplyHeliService? Instance { get; private set; }

    internal IReadOnlyList<CargoAircraftOption> AircraftOptions => aircraftOptions;

    internal IReadOnlyList<AirbaseOption> AirbaseOptions => airbaseOptions;

    internal bool AwaitingTargetSelection => pendingTargetSelection != null || AwaitingLzSelection;

    internal int QueuedSpawnCount => queuedCargoSpawns.Count;

    internal string StatusText => pendingTargetSelection != null
        ? pendingTargetSelection.GetTargetPrompt()
        : Time.unscaledTime <= statusUntil
            ? statusText
            : queuedCargoSpawns.Count > 0
                ? $"Waiting for an available supply hangar ({queuedCargoSpawns.Count} queued)."
                : string.Empty;

    internal int SelectedAircraftIndex { get; private set; }

    /// <summary>On whenever a height is set: one slider, where 0 reads STANDARD, instead of a
    /// toggle and a slider for the same number.</summary>
    internal bool HighTerrainClearance => terrainClearanceMeters > 0f;

    internal float TerrainClearanceMeters
    {
        get => terrainClearanceMeters;
        set => terrainClearanceMeters = Mathf.Clamp(value, 0f, MaxTerrainClearanceMeters);
    }

    /// <summary>The height an airdrop changes to on its run-in to the zone; 0 keeps the cruise height.</summary>
    internal float DropAltitudeMeters
    {
        get => dropAltitudeMeters;
        set => dropAltitudeMeters = Mathf.Clamp(value, 0f, MaxTerrainClearanceMeters);
    }

    /// <summary>
    /// Fly-by delivery. Off, a helicopter lands at the zone and an aeroplane at the held field
    /// nearest it (it has no way to put itself down on open ground). Only cargo with a parachute drops.
    /// </summary>
    internal bool AirdropDelivery
    {
        get => (SelectedAircraft?.Rotary == false ? !fixedWingLands || SelectedCarriesDrones : airdropDelivery) && SelectedCargoSupportsAirdrop;
        set
        {
            ropeDelivery = false;
            if (SelectedAircraft?.Rotary == false)
            {
                fixedWingLands = !value;
            }
            else
            {
                airdropDelivery = value;
            }
        }
    }

    internal bool IncludeEcm { get; set; } = true;

    internal bool IncludeCountermeasures { get; set; } = true;

    internal bool FillRemainingHardpoints { get; set; }

    /// <summary>Off: the helicopter skips <see cref="CommanderHeloRoadRoute"/> and flies straight.</summary>
    internal bool FollowRoads { get; set; } = true;

    internal bool SelectedCargoSupportsAirdrop => HasSelectedCargo
        && !SelectedCarriesBoat
        && SelectedAircraft!.CargoSlots.TrueForAll(slot => slot.SelectedChoice == null || CargoSupportsAirdrop(slot.SelectedChoice))
        && SelectedSquadsHaveParachutes(SelectedAircraft);

    /// <summary>A bay with a load, or a drop bay with a UCAV or the like in the LOADOUT rows.</summary>
    internal bool HasSelectedCargo => SelectedAircraft != null
        && (SelectedAircraft.CargoSlots.Exists(slot => slot.SelectedChoice != null) || CountSelectedDrones(SelectedAircraft) > 0);

    /// <summary>Launchable units aboard can only go out in flight, so an aeroplane carrying them drops. Soldiers can walk out.</summary>
    internal bool SelectedCarriesDrones => SelectedAircraft != null && CountSelectedDrones(SelectedAircraft, inFlightOnly: true) > 0;

    internal Airbase? SelectedAirbase { get; private set; }

    /// <summary>A held field takes the selected aircraft but has no hangar free for it right now.</summary>
    internal bool HangarsBusy { get; private set; }

    internal CargoAircraftOption? SelectedAircraft => aircraftOptions.Count == 0
        ? null
        : aircraftOptions[Mathf.Clamp(SelectedAircraftIndex, 0, aircraftOptions.Count - 1)];

    public void Activate()
    {
        if (aircraftOptions.Count == 0)
        {
            RefreshOptions();
        }
    }

    public void Deactivate()
    {
        uiVisible = false;
        CancelTargetSelection(showStatus: false);
    }

    public void TickActive()
    {
        if (AwaitingTargetSelection && CommanderGameInput.CancelDown)
        {
            // The public overload, so the Cancel binding also drops an armed SET LZ.
            CancelTargetSelection();
        }
    }

    public void TickPersistent()
    {
        BindPendingTerrainAutopilots();

        for (int i = pendingAircraftSpawns.Count - 1; i >= 0; i--)
        {
            PendingAircraftSpawn pending = pendingAircraftSpawns[i];
            if (Time.unscaledTime > pending.ExpiresAt)
            {
                CommanderPlugin.Log.LogWarning($"Supply cargo run assignment timed out: aircraft={pending.Definition.name}");
                NotifySamMissionFailed(pending.SupportSummary);
                DropFlightMember(pending.Hq, pending.Flight);
                pendingAircraftSpawns.RemoveAt(i);
            }
        }

        if (CommanderScheduler.IsDue(ref nextAirbaseRefreshAt, 1f))
        {
            if (uiVisible)
            {
                RefreshAirbaseOptions();
            }

            if (queuedCargoSpawns.Count > 0)
            {
                TryProcessQueuedCargoSpawns();
            }
        }

        if (CommanderScheduler.IsDue(ref nextMissionPruneAt, 2f))
        {
            PruneFinishedMissions();
        }

        TickFixedWingDrops();
        LogRotaryLaunches();
    }

    public void ResetSession()
    {
        aircraftOptions.Clear();
        airbaseOptions.Clear();
        assignedMissions.Clear();
        guestRoutes.Clear();
        remoteRuns.Clear();
        terrainClearanceAutopilots.Clear();
        assignedAutopilotAircraft.Clear();
        pendingTerrainAutopilotBindings.Clear();
        pendingSamCargoDeposits.Clear();
        pendingTargetSelection = null;
        pendingAircraftSpawns.Clear();
        pendingLzAircraft = null;
        uiVisible = false;
        cargoRosterLogged = false;
        queuedCargoSpawns.Clear();
        flights.Clear();
        FlightSize = 1;
        SelectedAirbase = null;
        SelectedAircraftIndex = 0;
        terrainClearanceMeters = 0f;
        dropAltitudeMeters = 0f;
        airdropDelivery = false;
        ropeDelivery = false;
        fixedWingLands = false;
        IncludeEcm = true;
        IncludeCountermeasures = true;
        FillRemainingHardpoints = false;
        FollowRoads = true;
        nextAirbaseRefreshAt = CommanderScheduler.Stagger("supply.airbases", 1f, 0.5f);
        nextMissionPruneAt = CommanderScheduler.Stagger("supply.prune", 2f, 0.8f);
        statusText = string.Empty;
    }

    internal static void NotifyFactionUnitRegistered(FactionHQ hq, Unit unit)
    {
        Instance?.TryAssignPendingAircraft(hq, unit);
    }

    /// <summary>True when this tick's hold flew the helicopter itself, so the state must not.</summary>
    internal static bool IsFlyingOwnHold(AIHeloTransportState state)
    {
        return ReferenceEquals(ownHoldState, state);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Called from a Harmony prefix; a throw would break the game's own transport AI, so the aircraft goes back to it instead.")]
    internal static bool TryOverrideTransportTarget(AIHeloTransportState state)
    {
        try
        {
            return Instance != null && Instance.OverrideTransportTarget(state);
        }
        catch (Exception exception)
        {
            CommanderPlugin.Log.LogError($"Supply cargo target hook failed; returning this aircraft to Basegame cargo logic: {exception}");
            Instance?.EndTargetOverrideForState(state);
            return false;
        }
    }

    internal static void NotifyTransportStateLeft(AIHeloTransportState state)
    {
        Instance?.EndTargetOverrideForState(state);
    }

    internal static bool ShouldDelayCargoTakeoff(Pilot pilot, PilotBaseState requestedState)
    {
        return Instance != null && Instance.ShouldDelayAssignedCargoTakeoff(pilot, requestedState);
    }

    internal static bool TryDeployAssignedCargo(AIHeloTransportState state)
    {
        return Instance != null && Instance.DeployNextAssignedCargo(state);
    }

    internal static bool ShouldSuppressAssignedEjection(AIHeloTransportState state)
    {
        return Instance != null && Instance.SuppressEjectionAtAssignedSamSite(state);
    }

    internal static void NotifyAircraftReturned(Aircraft aircraft)
    {
        Instance?.HandleAircraftReturned(aircraft);
    }

    internal static bool TryOverrideAssignedReturnAirbase(AIHeloLandingState state)
    {
        return Instance != null && Instance.OverrideAssignedReturnAirbase(state);
    }

    internal static bool TryOverrideAssignedNearestAirbase(PilotBaseState state)
    {
        return Instance != null && Instance.OverrideAssignedNearestAirbase(state);
    }

    internal static void NotifyCargoActivated(Aircraft aircraft, Unit cargoUnit)
    {
        Instance?.HoldDeployedCargo(aircraft, cargoUnit);
    }

    internal static void PrepareAssignedTerrainFlight(
        Autopilot autopilot,
        GlobalPosition destination,
        ref float altitudeHold,
        bool followTerrain)
    {
        HoldCargoRunCruiseClearance(autopilot, destination, ref altitudeHold, followTerrain);
        if (Instance == null
            || !Instance.terrainClearanceAutopilots.TryGetValue(autopilot, out float clearance))
        {
            return;
        }

        CargoMission? mission = null;
        if (Instance.assignedAutopilotAircraft.TryGetValue(autopilot, out Aircraft aircraft))
        {
            Instance.assignedMissions.TryGetValue(aircraft, out mission);
        }

        // On the drop run-in the drop height is the state's targetAlt, lower or higher than cruise.
        if (followTerrain && mission?.DropRunActive != true)
        {
            altitudeHold = Mathf.Max(altitudeHold, Mathf.Min(clearance, CommanderAirCommandService.MaxHeloAltitudeMeters));
        }

        if (mission == null
            || !mission.TargetOverrideActive
            || mission.FoundationSiteId < 0)
        {
            return;
        }

        altitudeHold = Mathf.Max(altitudeHold, mission.SteepLanding ? 100f : 60f);
    }

    internal static void ForceAssignedVerticalTakeoff(SwivelDuctSystem swivelDuct)
    {
        if (Instance == null
            || Instance.assignedMissions.Count == 0
            || SwivelAircraftField?.GetValue(swivelDuct) is not Aircraft aircraft
            || !Instance.assignedMissions.TryGetValue(aircraft, out CargoMission mission)
            || !mission.VerticalDepartureActive)
        {
            return;
        }

        if (aircraft.radarAlt >= 35f)
        {
            mission.VerticalDepartureActive = false;
            return;
        }

        aircraft.GetInputs().customAxis1 = 0f;
    }

    /// <summary>The same total as <see cref="GetCargoCost"/>, read off the window's bays.</summary>
    /// <summary>Loads the bays will carry in all: what the drop plan shares out.</summary>
    internal static int GetSelectedCargoLoads(CargoAircraftOption aircraft)
    {
        int loads = 0;
        for (int i = 0; i < aircraft.CargoSlots.Count; i++)
        {
            CargoSlotOption slot = aircraft.CargoSlots[i];
            loads += slot.SelectedChoice == null ? 0 : Mathf.Max(aircraft.HardpointSets[slot.HardpointIndex].hardpoints?.Count ?? 0, 1) * slot.SelectedChoice.Count;
        }

        return loads + CountSelectedDrones(aircraft);
    }

    internal static float GetSelectedCargoCost(CargoAircraftOption aircraft)
    {
        float cost = 0f;
        for (int i = 0; i < aircraft.CargoSlots.Count; i++)
        {
            CargoSlotOption slot = aircraft.CargoSlots[i];
            if (slot.SelectedChoice != null)
            {
                float load = 0f;
                foreach (UnitDefinition unit in slot.SelectedChoice.Units)
                {
                    load += GetCargoUnitCost(unit);
                }

                cost += Mathf.Max(aircraft.HardpointSets[slot.HardpointIndex].hardpoints?.Count ?? 0, 1) * load;
            }
        }

        return cost;
    }

    /// <summary>
    /// Loads the price editor has no vehicle row for, or whose vehicle row is not what they cost:
    /// containers, and the radar trailers priced off the truck.
    /// </summary>
    internal static List<UnitDefinition> FindCargoOnlyUnits()
    {
        List<UnitDefinition> units = new();
        foreach (UnitDefinition cargo in GetCargoCandidates())
        {
            if (!string.IsNullOrEmpty(cargo.unitName)
                && (cargo is not VehicleDefinition vehicle
                    || (vehicle.vehicleType == VehicleType.RDR && CommanderGameAccess.IsTrailerVehicleDefinition(vehicle))))
            {
                units.Add(cargo);
            }
        }

        return units;
    }

    internal static float GetDefaultCargoUnitCost(UnitDefinition cargo)
    {
        if (cargo is VehicleDefinition vehicle)
        {
            return vehicle.vehicleType == VehicleType.RDR ? GetRadarTruckPrice(vehicle) : CommanderEconomyService.PriceOf(vehicle);
        }

        // Against a bunker's shelf, so a tonne in a container costs what a tonne bought at the bunker does.
        Rearmer? rearmer = cargo.unitPrefab.GetComponentInChildren<Rearmer>(true);
        return rearmer != null && rearmer.Capacity > 0f
            ? CommanderSupplyStoreService.GetBaseCost(
                CommanderSettings.SupplyAmmoPurchaseCost, rearmer.Capacity, CommanderSupplyStoreService.GetBunkerAmmoKg())
            : CommanderEconomyService.PriceOf(cargo);
    }

    internal static string GetCargoSlotButtonLabel(CargoSlotOption slot)
    {
        string cargo = slot.SelectedChoice != null
            ? GetCargoLabel(slot.SelectedChoice)
            : "None";
        return $"{slot.Label}\n{cargo}";
    }

    /// <summary>A row in the cargo manager: the unit and whether it has a parachute.</summary>
    internal static string GetCargoUnitLabel(UnitDefinition unit)
    {
        return GetUnitName(unit) + (UnitSupportsAirdrop(unit) ? "  [Airdrop]" : "  [LAND]");
    }

    internal static string GetCargoChoiceLabel(CargoChoice choice)
    {
        string suffix = CargoSupportsAirdrop(choice) ? " [Airdrop]" : " [LAND]";
        return GetCargoLabel(choice) + suffix;
    }

    internal static string GetAircraftButtonLabel(CargoAircraftOption option)
    {
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        int supply = hq?.GetUnitSupply(option.Definition) ?? 0;
        string cost = UnitConverter.ValueReading(CommanderEconomyService.PriceOf(option.Definition)) ?? CommanderEconomyService.PriceOf(option.Definition).ToString("F1", CultureInfo.CurrentCulture);
        return $"{option.Label} | Supply {supply} | {cost}";
    }

    internal static string GetAirbaseButtonLabel(AirbaseOption option)
    {
        string distance = UnitConverter.DistanceReading(option.Distance) ?? $"{option.Distance:F0} m";
        return $"{(option.Ready ? "READY" : "WAIT")} | {option.Label} | {distance}";
    }

    /// <summary>The LZs still to be delivered to: every run's, or only those of our selected transports.</summary>
    internal void CopyActiveDeliveryTargets(List<GlobalPosition> targets, bool selectedOnly)
    {
        targets.Clear();
        foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
        {
            CargoMission mission = entry.Value;
            if (entry.Key == null || entry.Key.disabled || mission.Cancelled || (selectedOnly && !IsSelectedOwnTransport(entry.Key)))
            {
                continue;
            }

            AddRemainingTargets(mission, targets);
        }

        foreach (KeyValuePair<Aircraft, RemoteRun> entry in remoteRuns)
        {
            if (entry.Key != null && !entry.Key.disabled && (!selectedOnly || IsSelectedOwnTransport(entry.Key)))
            {
                targets.AddRange(entry.Value.Points);
            }
        }

        // Points already clicked for an armed plan that wants more.
        if (!selectedOnly)
        {
            targets.AddRange(planClicks);
        }
    }

    /// <summary>Start and end of every LINE drop still to fly, in pairs, for the green line between its markers.</summary>
    internal void CopyActiveDropLines(List<GlobalPosition> ends, bool selectedOnly)
    {
        ends.Clear();
        foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
        {
            CargoMission mission = entry.Value;
            if (entry.Key != null && !entry.Key.disabled && !mission.Cancelled && mission.FixedWing && mission.DropLine && mission.DeliveryTargets.Count >= 2
                && (!selectedOnly || IsSelectedOwnTransport(entry.Key)))
            {
                ends.Add(mission.DeliveryTargets[0]);
                ends.Add(mission.DeliveryTargets[1]);
            }
        }

        foreach (KeyValuePair<Aircraft, RemoteRun> entry in remoteRuns)
        {
            if (entry.Value.Line && entry.Value.Points.Count >= 2 && entry.Key != null && !entry.Key.disabled
                && (!selectedOnly || IsSelectedOwnTransport(entry.Key)))
            {
                ends.Add(entry.Value.Points[0]);
                ends.Add(entry.Value.Points[1]);
            }
        }
    }

    /// <summary>The start of a LINE drop being clicked, once it is in and the end is not.</summary>
    internal bool TryGetArmedLineStart(out GlobalPosition start)
    {
        bool armed = AwaitingTargetSelection && PlanMode == DropPlanMode.Line && planClicks.Count == 1;
        start = armed ? planClicks[0] : default;
        return armed;
    }

    internal void SetUiVisible(bool visible)
    {
        uiVisible = visible;
    }

    internal void CancelTargetSelection()
    {
        CancelLzRetarget();
        if (pendingTargetSelection != null)
        {
            CancelTargetSelection(showStatus: true);
        }
    }

    internal void CancelDeploymentSelection()
    {
        CancelTargetSelection(showStatus: false);
        SetStatus("Deployment selection cleared.");
    }

    internal void CancelSamSiteMissions(int siteId)
    {
        foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
        {
            CargoMission mission = entry.Value;
            if (mission.FoundationSiteId != siteId
                && mission.DepositSiteId != siteId
                && mission.JacknifeSiteId != siteId)
            {
                continue;
            }

            CancelMission(entry.Key, mission);
            IssueSupplyReturnToBase(entry.Key, mission);
        }

        pendingAircraftSpawns.RemoveAll(pending => SupportSummaryMatchesSite(pending.SupportSummary, siteId));

        int queuedCount = queuedCargoSpawns.Count;
        for (int i = 0; i < queuedCount; i++)
        {
            QueuedCargoSpawn request = queuedCargoSpawns.Dequeue();
            if (!SupportSummaryMatchesSite(request.SupportSummary, siteId))
            {
                queuedCargoSpawns.Enqueue(request);
            }
        }
    }

    internal void RefreshOptions()
    {
        // An airframe already listed keeps its option object, which is where its bays, pylons and
        // selection live: reopening the window shows the loadout last used, not an empty one.
        AircraftDefinition? selected = SelectedAircraft?.Definition;
        Dictionary<AircraftDefinition, CargoAircraftOption> previous = new();
        for (int i = 0; i < aircraftOptions.Count; i++)
        {
            previous[aircraftOptions[i].Definition] = aircraftOptions[i];
        }

        aircraftOptions.Clear();
        AircraftDefinition[] definitions = Resources.FindObjectsOfTypeAll<AircraftDefinition>();
        HashSet<AircraftDefinition> seenDefinitions = new();
        for (int i = 0; i < definitions.Length; i++)
        {
            AircraftDefinition definition = definitions[i];
            if (!seenDefinitions.Add(definition))
            {
                continue;
            }

            CargoAircraftOption? option = previous.TryGetValue(definition, out CargoAircraftOption kept)
                ? kept
                : CreateAircraftOption(definition);
            if (option != null)
            {
                aircraftOptions.Add(option);
            }
        }

        aircraftOptions.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
        int keptIndex = aircraftOptions.FindIndex(option => ReferenceEquals(option.Definition, selected));
        SelectedAircraftIndex = keptIndex >= 0
            ? keptIndex
            : Mathf.Clamp(SelectedAircraftIndex, 0, Mathf.Max(aircraftOptions.Count - 1, 0));
        LogCargoRosterOnce();
        RefreshAirbaseOptions();
    }

    internal void SelectAircraft(int index)
    {
        if (index < 0 || index >= aircraftOptions.Count)
        {
            return;
        }

        SelectedAircraftIndex = index;
        RefreshAirbaseOptions();
    }

    internal void SelectAirbase(int index)
    {
        if (index < 0 || index >= airbaseOptions.Count)
        {
            return;
        }

        SelectedAirbase = airbaseOptions[index].Airbase;
    }

    internal void CycleCargoSlot(int slotIndex)
    {
        CargoAircraftOption? aircraft = SelectedAircraft;
        if (aircraft == null || slotIndex < 0 || slotIndex >= aircraft.CargoSlots.Count)
        {
            return;
        }

        CargoSlotOption selectedSlot = aircraft.CargoSlots[slotIndex];
        selectedSlot.CycleSelection();
        if (selectedSlot.SelectedChoice == null)
        {
            return;
        }

        for (int i = 0; i < aircraft.CargoSlots.Count; i++)
        {
            CargoSlotOption other = aircraft.CargoSlots[i];
            if (!ReferenceEquals(other, selectedSlot)
                && other.SelectedChoice != null
                && SetsConflict(aircraft.HardpointSets, selectedSlot.HardpointIndex, other.HardpointIndex))
            {
                other.Clear();
            }
        }
    }

    /// <summary>The cargo manager's ADD / FILL: up to <paramref name="count"/> more of one unit.</summary>
    internal void AddCargo(int slotIndex, UnitDefinition unit, int count)
    {
        CargoAircraftOption? aircraft = SelectedAircraft;
        if (aircraft == null || slotIndex < 0 || slotIndex >= aircraft.CargoSlots.Count || count <= 0)
        {
            return;
        }

        if (IsCargoHeld(CommanderGameAccess.GetLocalHq(), unit, out _, out _))
        {
            return;
        }

        CargoSlotOption slot = aircraft.CargoSlots[slotIndex];
        if (slot.TryAdd(unit, count))
        {
            ClearConflictingBays(aircraft, slot);
        }
    }

    /// <summary>A LOADOUT row's click: what that pylon carries, clearing any bay or pylon it rules out.</summary>
    internal void SelectEquipment(CommanderAirCommandService.AirHardpointGroup group, int mountIndex)
    {
        CargoAircraftOption? aircraft = SelectedAircraft;
        group.Select(mountIndex);
        if (aircraft == null || group.SelectedMount == null)
        {
            return;
        }

        foreach (int index in group.HardpointIndices)
        {
            for (int i = 0; i < aircraft.CargoSlots.Count; i++)
            {
                CargoSlotOption slot = aircraft.CargoSlots[i];
                if (slot.SelectedChoice != null && (index == slot.HardpointIndex || SetsConflict(aircraft.HardpointSets, index, slot.HardpointIndex)))
                {
                    slot.Clear();
                }
            }

            ClearConflictingEquipment(aircraft, index, group);
        }

        // A boat goes into the water and everything else that is dropped or walks out does not: one or the other.
        if (IsDroneMount(group.SelectedMount) && CommanderGameAccess.GetLocalHq() is FactionHQ hq)
        {
            bool boat = IsBoatMount(group.SelectedMount);
            foreach (CommanderAirCommandService.AirHardpointGroup other in aircraft.GetEquipment(hq))
            {
                if (IsDroneMount(other.SelectedMount) && IsBoatMount(other.SelectedMount) != boat)
                {
                    other.Clear();
                }
            }
        }
    }

    internal void RemoveLastCargo(int slotIndex)
    {
        CargoAircraftOption? aircraft = SelectedAircraft;
        if (aircraft != null && slotIndex >= 0 && slotIndex < aircraft.CargoSlots.Count)
        {
            aircraft.CargoSlots[slotIndex].RemoveLast();
        }
    }

    internal void SelectCargoMount(int slotIndex, int mountIndex)
    {
        CargoAircraftOption? aircraft = SelectedAircraft;
        if (aircraft == null || slotIndex < 0 || slotIndex >= aircraft.CargoSlots.Count)
        {
            return;
        }

        CargoSlotOption selectedSlot = aircraft.CargoSlots[slotIndex];
        selectedSlot.Select(mountIndex);
        if (selectedSlot.SelectedChoice != null)
        {
            ClearConflictingEquipment(aircraft, selectedSlot.HardpointIndex, null);
            for (int i = 0; i < aircraft.CargoSlots.Count; i++)
            {
                CargoSlotOption other = aircraft.CargoSlots[i];
                if (!ReferenceEquals(other, selectedSlot)
                    && other.SelectedChoice != null
                    && SetsConflict(aircraft.HardpointSets, selectedSlot.HardpointIndex, other.HardpointIndex))
                {
                    other.Clear();
                }
            }
        }
    }

    /// <summary>EMPTY ALL: every cargo bay and every LOADOUT pylon.</summary>
    internal void ClearSelectedCargo()
    {
        CargoAircraftOption? aircraft = SelectedAircraft;
        if (aircraft == null)
        {
            return;
        }

        for (int i = 0; i < aircraft.CargoSlots.Count; i++)
        {
            aircraft.CargoSlots[i].Clear();
        }

        airdropDelivery = false;

        // The LOADOUT pylons as well: drop bays and infantry seats are cargo to the player.
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        if (hq == null)
        {
            return;
        }

        foreach (CommanderAirCommandService.AirHardpointGroup group in aircraft.GetEquipment(hq))
        {
            group.Clear();
        }
    }

    internal void BeginSelectedCargoRun()
    {
        CargoAircraftOption? aircraftOption = SelectedAircraft;
        if (aircraftOption == null)
        {
            SetStatus("No cargo-capable aircraft is selected.");
            return;
        }

        // A guest plans the run in its own window and the host flies it (SpawnCargoRun forwards).
        FactionHQ? hq;
        if (CommanderNetwork.IsGuest)
        {
            hq = CommanderGameAccess.GetLocalHq();
            if (hq == null || !CommanderNetwork.HostHasMod)
            {
                SetStatus(CommanderNetwork.HostMissingReason);
                return;
            }
        }
        else if (!CanHostSpawn(out hq, out string error))
        {
            SetStatus(error);
            return;
        }

        Airbase? airbase = SelectedAirbase;
        if (!IsCompatibleAirbase(airbase, hq!, aircraftOption.Definition))
        {
            SetStatus("Select a friendly airbase that supports this aircraft.");
            return;
        }

        bool airdrop = AirdropDelivery;
        Loadout cargoLoadout = BuildSelectedCargoLoadout(
            aircraftOption,
            airbase!,
            hq!,
            IncludeEcm,
            IncludeCountermeasures,
            FillRemainingHardpoints,
            airdrop,
            out int cargoCount,
            out string cargoLabel,
            out string supportSummary);
        if (cargoCount <= 0)
        {
            SetStatus("Select cargo for at least one cargo bay.");
            return;
        }

        // Checked on the final loadout: a store fitted for the free pylons can take cabin room too.
        if (CommanderInfantryService.TryGetSeats(aircraftOption.Definition.unitPrefab.GetComponent<Aircraft>(), cargoLoadout, out int seatsTaken, out int seats)
            && seatsTaken > 0
            && seatsTaken > seats)
        {
            SetStatus($"The squads need {seatsTaken} seats and there are {seats}. Take some out.");
            return;
        }

        // A flight is an aeroplane airdrop or any helicopter run: an aeroplane landing goes alone.
        int flightSize = aircraftOption.Rotary || airdrop ? Mathf.Clamp(FlightSize, 1, MaxFlightSize) : 1;

        // Only the airframes stock does not cover are bought: one in stock used to read as all of a
        // flight's airframes free, and two of four Tarantulas were then refused at launch.
        int bought = Mathf.Max(0, flightSize - hq!.GetUnitSupply(aircraftOption.Definition));
        float discount = CommanderEconomyService.TransportCostFactor(hq);
        float airframeCost = bought * CommanderEconomyService.PriceOf(aircraftOption.Definition) * discount;
        if (hq.factionFunds < airframeCost + (GetSelectedCargoCost(aircraftOption) * discount * flightSize))
        {
            SetStatus(flightSize > 1
                ? $"The faction cannot afford {flightSize} supply aircraft and their cargo."
                : "The faction cannot afford this supply aircraft and its cargo.");
            return;
        }

        pendingTargetSelection = new PendingTargetSelection(
            aircraftOption,
            cargoLoadout,
            cargoLabel,
            airbase!,
            HighTerrainClearance,
            terrainClearanceMeters,
            airdrop,
            supportSummary,
            useOtherAirfields: true,
            FollowRoads)
        {
            DropAltitudeMeters = airdrop ? dropAltitudeMeters : 0f,
            FlightSize = flightSize,
            Boat = SelectedCarriesBoat,
        };

        // An aeroplane drops by the plan, a click per point; a helicopter lands on one.
        if (!aircraftOption.Rotary)
        {
            pendingTargetSelection.DropPlan = airdrop ? PlanCode : LandPlanCode;
            pendingTargetSelection.ClicksNeeded = airdrop ? PlanClicksNeeded : 1;
        }
        else if (RopeDelivery)
        {
            pendingTargetSelection.DropPlan = RopePlanCode;
        }

        planClicks.Clear();
        SetStatus(aircraftOption.Rotary
            ? pendingTargetSelection.GetTargetPrompt()
            : airdrop ? GetPlanClickPrompt() : "Click near the held airfield to land at and unload.");
    }

    internal bool RequestAutomaticCargoRun(GlobalPosition target)
    {
        if (!CanHostSpawn(out FactionHQ? hq, out string error))
        {
            SetStatus(error);
            return false;
        }

        if (aircraftOptions.Count == 0)
        {
            RefreshOptions();
        }

        List<(CargoAircraftOption Aircraft, Airbase Airbase, CargoSlotOption Slot, CargoChoice Mount, float Capacity)> choices = new();
        for (int aircraftIndex = 0; aircraftIndex < aircraftOptions.Count; aircraftIndex++)
        {
            CargoAircraftOption aircraft = aircraftOptions[aircraftIndex];
            foreach (Airbase airbase in hq!.GetAirbases())
            {
                if (!IsCompatibleAirbase(airbase, hq, aircraft.Definition)
                    || !IsSamSupplyAirbaseSafe(airbase, target))
                {
                    continue;
                }

                for (int slotIndex = 0; slotIndex < aircraft.CargoSlots.Count; slotIndex++)
                {
                    CargoSlotOption slot = aircraft.CargoSlots[slotIndex];
                    for (int mountIndex = 0; mountIndex < slot.Choices.Count; mountIndex++)
                    {
                        CargoChoice mount = slot.Choices[mountIndex];
                        if (WeaponChecker.MountAllowedHQ(mount.Mount, hq)
                            && WeaponChecker.MountAllowedAirbase(mount.Mount, airbase)
                            && TryGetAmmunitionCargoCapacity(mount, out float capacity))
                        {
                            choices.Add((aircraft, airbase, slot, mount, capacity));
                        }
                    }
                }
            }
        }

        if (choices.Count == 0)
        {
            SetStatus("No compatible ammunition cargo helicopter and airbase combination is available.");
            return false;
        }

        float largestCapacity = 0f;
        for (int i = 0; i < choices.Count; i++)
        {
            largestCapacity = Mathf.Max(largestCapacity, choices[i].Capacity);
        }

        choices.RemoveAll(choice => choice.Capacity < largestCapacity - 0.01f);
        (CargoAircraftOption Aircraft, Airbase Airbase, CargoSlotOption Slot, CargoChoice Mount, float Capacity) choice = choices[UnityEngine.Random.Range(0, choices.Count)];
        Loadout loadout = CreateEmptyLoadout(choice.Aircraft.HardpointSets.Length);
        PlaceCargoAndClearNonCargo(
            loadout,
            choice.Aircraft.HardpointSets,
            choice.Slot.HardpointIndex,
            choice.Mount);
        string cargoLabel = GetCargoLabel(choice.Mount);
        SpawnCargoRun(
            choice.Aircraft,
            loadout,
            cargoLabel,
            choice.Airbase,
            useHighTerrainClearance: true,
            terrainClearanceMeters: 100f,
            useAirdrop: false,
            supportSummary: SamSiteCargoSupportSummary,
            useOtherAirfields: true,
            target);
        return true;
    }

    internal bool RequestSamSiteFoundationDrop(int siteId, GlobalPosition target)
    {
        if (!CanHostSpawn(out FactionHQ? hq, out string error))
        {
            SetStatus(error);
            return false;
        }

        if (aircraftOptions.Count == 0)
        {
            RefreshOptions();
        }

        (CargoAircraftOption Aircraft, Airbase Airbase, CargoSlotOption JackSlot, CargoChoice JackMount,
            CargoSlotOption AmmoSlot, CargoChoice AmmoMount, float AmmoCapacity)? best = null;
        (CargoAircraftOption Aircraft, Airbase Airbase, CargoSlotOption Slot, CargoChoice Mount)? bestJack = null;
        (CargoAircraftOption Aircraft, Airbase Airbase, CargoSlotOption Slot, CargoChoice Mount, float Capacity)? bestAmmo = null;
        float bestDistance = float.MaxValue;
        float bestJackDistance = float.MaxValue;
        float bestAmmoDistance = float.MaxValue;
        for (int aircraftIndex = 0; aircraftIndex < aircraftOptions.Count; aircraftIndex++)
        {
            CargoAircraftOption aircraft = aircraftOptions[aircraftIndex];
            foreach (Airbase airbase in hq!.GetAirbases())
            {
                if (!IsAvailableAirbase(airbase, hq, aircraft.Definition)
                    || !IsSamSupplyAirbaseSafe(airbase, target))
                {
                    continue;
                }

                Transform airbaseTransform = airbase.center != null ? airbase.center : airbase.transform;
                float airbaseDistance = HorizontalSquareDistance(
                    airbaseTransform.GlobalPosition(),
                    target);

                for (int jackSlotIndex = 0; jackSlotIndex < aircraft.CargoSlots.Count; jackSlotIndex++)
                {
                    CargoSlotOption jackSlot = aircraft.CargoSlots[jackSlotIndex];
                    for (int jackMountIndex = 0; jackMountIndex < jackSlot.Choices.Count; jackMountIndex++)
                    {
                        CargoChoice jackMount = jackSlot.Choices[jackMountIndex];
                        if (IsJacknifeCargo(jackMount)
                            && WeaponChecker.MountAllowedHQ(jackMount.Mount, hq)
                            && WeaponChecker.MountAllowedAirbase(jackMount.Mount, airbase))
                        {
                            if (bestJack == null || airbaseDistance < bestJackDistance)
                            {
                                bestJack = (aircraft, airbase, jackSlot, jackMount);
                                bestJackDistance = airbaseDistance;
                            }
                        }

                        if (TryGetAmmunitionCargoCapacity(jackMount, out float standaloneCapacity)
                            && WeaponChecker.MountAllowedHQ(jackMount.Mount, hq)
                            && WeaponChecker.MountAllowedAirbase(jackMount.Mount, airbase)
                            && (bestAmmo == null
                                || airbaseDistance < bestAmmoDistance - 1f
                                || (Mathf.Abs(airbaseDistance - bestAmmoDistance) <= 1f
                                    && standaloneCapacity > bestAmmo.Value.Capacity)))
                        {
                            bestAmmo = (aircraft, airbase, jackSlot, jackMount, standaloneCapacity);
                            bestAmmoDistance = airbaseDistance;
                        }

                        if (!IsJacknifeCargo(jackMount)
                            || !WeaponChecker.MountAllowedHQ(jackMount.Mount, hq)
                            || !WeaponChecker.MountAllowedAirbase(jackMount.Mount, airbase))
                        {
                            continue;
                        }

                        for (int ammoSlotIndex = 0; ammoSlotIndex < aircraft.CargoSlots.Count; ammoSlotIndex++)
                        {
                            CargoSlotOption ammoSlot = aircraft.CargoSlots[ammoSlotIndex];
                            if (ammoSlot.HardpointIndex == jackSlot.HardpointIndex
                                || SetsConflict(
                                    aircraft.HardpointSets,
                                    jackSlot.HardpointIndex,
                                    ammoSlot.HardpointIndex))
                            {
                                continue;
                            }

                            for (int ammoMountIndex = 0; ammoMountIndex < ammoSlot.Choices.Count; ammoMountIndex++)
                            {
                                CargoChoice ammoMount = ammoSlot.Choices[ammoMountIndex];
                                if (!TryGetAmmunitionCargoCapacity(ammoMount, out float capacity)
                                    || !WeaponChecker.MountAllowedHQ(ammoMount.Mount, hq)
                                    || !WeaponChecker.MountAllowedAirbase(ammoMount.Mount, airbase))
                                {
                                    continue;
                                }

                                if (best == null
                                    || airbaseDistance < bestDistance - 1f
                                    || (Mathf.Abs(airbaseDistance - bestDistance) <= 1f
                                        && capacity > best.Value.AmmoCapacity))
                                {
                                    best = (aircraft, airbase, jackSlot, jackMount, ammoSlot, ammoMount, capacity);
                                    bestDistance = airbaseDistance;
                                }
                            }
                        }
                    }
                }
            }
        }

        if (best == null)
        {
            if (bestJack == null || bestAmmo == null)
            {
                SetStatus("No compatible Jacknife and ammunition cargo combination is available.");
                return false;
            }

            string supportSummary = SamSiteFoundationSupportPrefix + siteId;
            (CargoAircraftOption aircraft, Airbase airbase, CargoSlotOption slot, CargoChoice mount) = bestJack.Value;
            Loadout jackLoadout = CreateEmptyLoadout(aircraft.HardpointSets.Length);
            PlaceCargoAndClearNonCargo(
                jackLoadout,
                aircraft.HardpointSets,
                slot.HardpointIndex,
                mount);
            SpawnCargoRun(
                aircraft,
                jackLoadout,
                GetCargoLabel(mount),
                airbase,
                useHighTerrainClearance: true,
                terrainClearanceMeters: 100f,
                useAirdrop: false,
                supportSummary,
                useOtherAirfields: false,
                target);

            (CargoAircraftOption Aircraft, Airbase Airbase, CargoSlotOption Slot, CargoChoice Mount, float Capacity) ammoChoice = bestAmmo.Value;
            Loadout ammoLoadout = CreateEmptyLoadout(ammoChoice.Aircraft.HardpointSets.Length);
            PlaceCargoAndClearNonCargo(
                ammoLoadout,
                ammoChoice.Aircraft.HardpointSets,
                ammoChoice.Slot.HardpointIndex,
                ammoChoice.Mount);
            SpawnCargoRun(
                ammoChoice.Aircraft,
                ammoLoadout,
                GetCargoLabel(ammoChoice.Mount),
                ammoChoice.Airbase,
                useHighTerrainClearance: true,
                terrainClearanceMeters: 100f,
                useAirdrop: false,
                supportSummary,
                useOtherAirfields: false,
                target);
            CommanderPlugin.Log.LogInfo(
                $"SAM foundation cargo split across two landing sorties: "
                + $"Jacknife={GetCargoLabel(mount)}, "
                + $"ammo={GetCargoLabel(ammoChoice.Mount)} ({ammoChoice.Capacity:0}).");
            return true;
        }

        (CargoAircraftOption Aircraft, Airbase Airbase, CargoSlotOption JackSlot, CargoChoice JackMount, CargoSlotOption AmmoSlot, CargoChoice AmmoMount, float AmmoCapacity) choice = best.Value;
        CommanderPlugin.Log.LogInfo(
            $"SAM foundation cargo selected: aircraft={choice.Aircraft.Label}, "
            + $"Jacknife={GetCargoLabel(choice.JackMount)}, "
            + $"ammo={GetCargoLabel(choice.AmmoMount)} ({choice.AmmoCapacity:0}).");
        Loadout loadout = CreateEmptyLoadout(choice.Aircraft.HardpointSets.Length);
        PlaceCargoAndClearNonCargo(
            loadout,
            choice.Aircraft.HardpointSets,
            choice.JackSlot.HardpointIndex,
            choice.JackMount);
        PlaceCargoAndClearNonCargo(
            loadout,
            choice.Aircraft.HardpointSets,
            choice.AmmoSlot.HardpointIndex,
            choice.AmmoMount);
        SpawnCargoRun(
            choice.Aircraft,
            loadout,
            "Jacknife + ammunition",
            choice.Airbase,
            useHighTerrainClearance: true,
            terrainClearanceMeters: 100f,
            useAirdrop: false,
            supportSummary: SamSiteFoundationSupportPrefix + siteId,
            useOtherAirfields: false,
            target);
        return true;
    }

    internal bool TrySpawnAtWorldPoint(Vector2 screenPosition)
    {
        // SET LZ shares the armed-click path, so it is answered before the launch selection.
        if (TryCompleteLzRetarget(screenPosition))
        {
            return true;
        }

        if (pendingTargetSelection == null)
        {
            return false;
        }

        // An airdrop may go into the sea (drones are released in flight); a landing may not.
        PendingTargetSelection selection = pendingTargetSelection;
        if (!(selection.Airdrop || selection.Boat
                ? CommanderGameAccess.TryRaycastWorldOrSea(screenPosition, out GlobalPosition target)
                : CommanderGameAccess.TryRaycastWorldPosition(screenPosition, out target)))
        {
            SetStatus("No valid terrain point was found. Click visible terrain or a surface.");
            CommanderUiSounds.Say(CommanderUiSound.Denied);
            return true;
        }

        if (selection.Boat && !TryFindBoatWater(target, null, out target))
        {
            SetStatus(NoBoatWaterStatus);
            CommanderUiSounds.Say(CommanderUiSound.Denied);
            return true;
        }

        if (!TryCollectPlanClick(target, selection.ClicksNeeded, selection.Targets))
        {
            return true;
        }

        bool repeatSelection = CommanderShortcutInput.IsPressed(CommanderSettings.RepeatDeployment);
        if (!repeatSelection)
        {
            pendingTargetSelection = null;
        }

        CommanderUiSounds.Say(CommanderUiSound.Buy);
        if (selection.FlightSize > 1)
        {
            LaunchFlight(selection);
        }
        else
        {
            SpawnCargoRun(
                selection.Aircraft,
                selection.Loadout,
                selection.CargoLabel,
                selection.Airbase,
                selection.HighTerrainClearance,
                selection.TerrainClearanceMeters,
                selection.Airdrop,
                selection.SupportSummary,
                selection.UseOtherAirfields,
                selection.Targets,
                selection.FollowRoads,
                selection.DropPlan,
                selection.DropAltitudeMeters);
        }

        if (repeatSelection)
        {
            selection.Targets.Clear();
            SetStatus("Supply run queued. Hold Shift and click another destination, or release Shift for the final run.");
        }

        return true;
    }

    private static void AddRemainingTargets(CargoMission mission, List<GlobalPosition> targets)
    {
        if (mission.FixedWing)
        {
            // Every drop point still to come, so a split plan shows where the rest will land.
            for (int i = Mathf.Clamp(mission.DropLegIndex, 0, mission.DeliveryTargets.Count); i < mission.DeliveryTargets.Count; i++)
            {
                targets.Add(mission.DeliveryTargets[i]);
            }
        }
        else if (mission.TargetOverrideActive)
        {
            targets.Add(mission.Target);
        }
    }

    /// <summary>An enemy transport can be selected to inspect it, but where it is going is not ours to see.</summary>
    private static bool IsSelectedOwnTransport(Aircraft aircraft)
    {
        return CommanderSelectionService.Instance?.IsSelected(aircraft) == true
            && CommanderGameAccess.IsFriendlyUnit(aircraft, CommanderGameAccess.GetLocalHq());
    }

    private static bool TryGetAmmunitionCargoCapacity(CargoChoice choice, out float capacity)
    {
        Rearmer? rearmer = choice.Unit.unitPrefab != null
            ? choice.Unit.unitPrefab.GetComponentInChildren<Rearmer>(true)
            : null;
        capacity = rearmer != null ? Mathf.Max(0f, rearmer.Capacity) * choice.Count : 0f;
        return capacity > 0.01f;
    }

    private static bool IsJacknifeCargo(CargoChoice choice)
    {
        return IsJacknifeCargoDefinition(choice.Unit);
    }

    /// <summary>
    /// What the cargo itself costs (nothing rides free). A vehicle costs
    /// what the depot sells it for, live, so the Unit Prices profile reaches it. The depot sells no
    /// containers, so a load with a shelf is priced by the kilogram like a BUY.
    /// </summary>
    private static float GetCargoCost(AircraftDefinition aircraft, Loadout? loadout)
    {
        HardpointSet[]? sets = aircraft.unitPrefab != null
            ? aircraft.unitPrefab.GetComponent<Aircraft>()?.weaponManager?.hardpointSets
            : null;
        if (loadout == null || sets == null)
        {
            return 0f;
        }

        // Every hardpoint of a cargo set spawns its own bay holding the set's whole load.
        float cost = 0f;
        for (int i = 0; i < loadout.mounts.Count && i < sets.Length; i++)
        {
            Loadout.Mount mount = loadout.mounts[i];
            if (mount.MountType != MountType.Cargo || mount.CargoLoad?.CarriedUnits == null)
            {
                continue;
            }

            foreach (string key in mount.CargoLoad.CarriedUnits)
            {
                if (key != null && Encyclopedia.Lookup.TryGetValue(key, out UnitDefinition? unit) && unit != null)
                {
                    cost += Mathf.Max(sets[i].hardpoints.Count, 1) * GetCargoUnitCost(unit);
                }
            }
        }

        return cost;
    }

    /// <summary>A SAM site's own runs stay free: the player never picked that load.</summary>
    private static bool IsSamSiteRun(string supportSummary)
    {
        return supportSummary.IndexOf("SAM-site", StringComparison.Ordinal) >= 0;
    }

    /// <summary>The profile's price wins for every load, whatever it would cost by default.</summary>
    private static float GetCargoUnitCost(UnitDefinition cargo)
    {
        return CommanderPriceProfile.TryGetUnitPrice(cargo.unitName, out float price) ? price : GetDefaultCargoUnitCost(cargo);
    }

    private static float GetRadarTruckPrice(VehicleDefinition cargo)
    {
        if (!CommanderGameAccess.IsTrailerVehicleDefinition(cargo))
        {
            return CommanderEconomyService.PriceOf(cargo);
        }

        // The cargo is the trailer the depot does not sell, priced at its authored value.
        if (radarTruck == null)
        {
            foreach (VehicleDefinition definition in Resources.FindObjectsOfTypeAll<VehicleDefinition>())
            {
                if (definition != null && definition.unitName == "HLT Radar Truck")
                {
                    radarTruck = definition;
                    break;
                }
            }
        }

        return CommanderEconomyService.PriceOf(radarTruck != null ? radarTruck : cargo);
    }

    private static int ParseFoundationSiteId(string supportSummary)
    {
        if (string.IsNullOrWhiteSpace(supportSummary)
            || !supportSummary.StartsWith(
                SamSiteFoundationSupportPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }

        return int.TryParse(
            supportSummary.Substring(SamSiteFoundationSupportPrefix.Length),
            out int siteId)
            ? siteId
            : -1;
    }

    private static int ParseJacknifeSiteId(string supportSummary)
    {
        if (string.IsNullOrWhiteSpace(supportSummary)
            || !supportSummary.StartsWith(
                SamSiteJacknifeSupportPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }

        return int.TryParse(
            supportSummary.Substring(SamSiteJacknifeSupportPrefix.Length),
            out int siteId)
            ? siteId
            : -1;
    }

    private static int ParseCargoSiteId(string supportSummary)
    {
        if (string.IsNullOrWhiteSpace(supportSummary)
            || !supportSummary.StartsWith(
                SamSiteCargoSupportPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }

        return int.TryParse(
            supportSummary.Substring(SamSiteCargoSupportPrefix.Length),
            out int siteId)
            ? siteId
            : -1;
    }

    private static bool SupportSummaryMatchesSite(string supportSummary, int siteId)
    {
        return ParseFoundationSiteId(supportSummary) == siteId
            || ParseCargoSiteId(supportSummary) == siteId
            || ParseJacknifeSiteId(supportSummary) == siteId;
    }

    private static void NotifySamMissionFailed(string supportSummary)
    {
        CommanderSamSiteService.NotifySupplyMissionFailed(
            ParseFoundationSiteId(supportSummary),
            ParseCargoSiteId(supportSummary),
            ParseJacknifeSiteId(supportSummary));
    }

    private static bool RequiresProtectedSamAirbase(string supportSummary)
    {
        return string.Equals(
                supportSummary,
                SamSiteCargoSupportSummary,
                StringComparison.OrdinalIgnoreCase)
            || ParseCargoSiteId(supportSummary) >= 0
            || ParseFoundationSiteId(supportSummary) >= 0
            || ParseJacknifeSiteId(supportSummary) >= 0;
    }

    private static bool IsJacknifeUnit(Unit unit)
    {
        string identity =
            $"{unit.unitName} {unit.definition?.unitName} {unit.definition?.code} {unit.definition?.jsonKey}";
        return identity.IndexOf("jacknife", StringComparison.OrdinalIgnoreCase) >= 0
            || identity.IndexOf("jackknife", StringComparison.OrdinalIgnoreCase) >= 0
            || unit.GetComponentInChildren<Repairer>(true) != null;
    }

    private static bool IsSamSupplyAirbaseSafe(Airbase airbase, GlobalPosition sitePosition)
    {
        Transform sourceTransform = airbase.center != null ? airbase.center : airbase.transform;
        GlobalPosition sourcePosition = sourceTransform.GlobalPosition();
        if (CommanderSamSiteAnalyzerService.TryEvaluateLogisticsRisk(
            sourcePosition,
            sitePosition,
            null,
            out float influenceRisk,
            out _))
        {
            return influenceRisk <= 0.62f;
        }

        GlobalPosition nearestEnemyPosition = default;
        float nearestEnemyDistance = float.MaxValue;

        foreach (FactionHQ candidateHq in FactionRegistry.GetAllHQs())
        {
            if (candidateHq == null || DynamicMap.GetFactionMode(candidateHq) != FactionMode.Enemy)
            {
                continue;
            }

            foreach (Airbase enemyAirbase in candidateHq.GetAirbases())
            {
                if (enemyAirbase == null || enemyAirbase.disabled)
                {
                    continue;
                }

                Transform enemyTransform = enemyAirbase.center != null
                    ? enemyAirbase.center
                    : enemyAirbase.transform;
                GlobalPosition enemyPosition = enemyTransform.GlobalPosition();
                float sourceDistance = HorizontalSquareDistance(sourcePosition, enemyPosition);
                if (sourceDistance < nearestEnemyDistance)
                {
                    nearestEnemyDistance = sourceDistance;
                    nearestEnemyPosition = enemyPosition;
                }
            }
        }

        return nearestEnemyDistance == float.MaxValue
            || nearestEnemyDistance >= HorizontalSquareDistance(sitePosition, nearestEnemyPosition);
    }

    private static float HorizontalSquareDistance(GlobalPosition left, GlobalPosition right)
    {
        float x = left.x - right.x;
        float z = left.z - right.z;
        return (x * x) + (z * z);
    }

    private static bool CanHostSpawn(out FactionHQ? hq, out string error)
    {
        hq = null;
        if (CommanderGameAccess.NetworkManager == null || !CommanderGameAccess.NetworkManager.Server.Active)
        {
            error = "Supply aircraft can only be spawned by the host.";
            return false;
        }

        hq = CommanderGameAccess.GetLocalHq();
        if (hq == null)
        {
            error = "No local faction HQ is available.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool IsAvailableAirbase(Airbase? airbase, FactionHQ hq, AircraftDefinition definition)
    {
        return airbase != null
            && !airbase.disabled
            && airbase.CurrentHQ == hq
            && airbase.CanSpawnAircraft(definition);
    }

    private static bool IsCompatibleAirbase(Airbase? airbase, FactionHQ hq, AircraftDefinition definition)
    {
        if (airbase == null || airbase.disabled || airbase.CurrentHQ != hq)
        {
            return false;
        }

        List<AircraftDefinition> availableAircraft = airbase.GetAvailableAircraft();
        return availableAircraft != null && availableAircraft.Contains(definition);
    }

    private static string GetAirbaseLabel(Airbase airbase)
    {
        if (airbase.SavedAirbase != null)
        {
            if (!string.IsNullOrWhiteSpace(airbase.SavedAirbase.DisplayName))
            {
                return airbase.SavedAirbase.DisplayName;
            }

            if (!string.IsNullOrWhiteSpace(airbase.SavedAirbase.UniqueName))
            {
                return airbase.SavedAirbase.UniqueName;
            }
        }

        return airbase.name;
    }

    private static Loadout CloneLoadout(Loadout source)
    {
        return source.Clone();
    }

    /// <summary>
    /// Names every cargo-capable airframe the mission has, with its pilot types and which half of
    /// the feature will fly it. `Pilot.pilotType` is asset data on the prefab, so for a modded
    /// transport there is no other way to find out whether the mod can steer it — and a run that
    /// spawns and then sits in the hangar looks identical whichever the reason.
    /// </summary>
    private void LogCargoRosterOnce()
    {
        if (cargoRosterLogged || aircraftOptions.Count == 0)
        {
            return;
        }

        cargoRosterLogged = true;
        for (int i = 0; i < aircraftOptions.Count; i++)
        {
            CargoAircraftOption option = aircraftOptions[i];
            Aircraft? prefab = option.Definition.unitPrefab != null
                ? option.Definition.unitPrefab.GetComponent<Aircraft>()
                : null;
            CommanderPlugin.Log.LogInfo(
                $"Cargo roster: {option.Label} pilots {(prefab != null ? DescribePilotTypes(prefab) : "none")}, "
                    + $"{(option.Rotary ? "rotary (lands at the LZ)" : "fixed-wing (airdrop only)")}, "
                    + $"{option.CargoSlots.Count} cargo bay(s), value {CommanderEconomyService.PriceOf(option.Definition)}.");
            for (int slot = 0; slot < option.CargoSlots.Count; slot++)
            {
                foreach (CargoChoice choice in option.CargoSlots[slot].Choices)
                {
                    CommanderPlugin.Log.LogInfo($"Cargo price: {GetCargoLabel(choice)} {choice.Count * GetCargoUnitCost(choice.Unit):0.#} per hardpoint.");
                }
            }
        }
    }

    private void BindPendingTerrainAutopilots()
    {
        if (pendingTerrainAutopilotBindings.Count == 0)
        {
            return;
        }

        List<Aircraft>? completed = null;
        foreach (Aircraft aircraft in pendingTerrainAutopilotBindings)
        {
            if (aircraft == null
                || aircraft.disabled
                || !assignedMissions.TryGetValue(aircraft, out CargoMission mission)
                || !mission.HighTerrainClearance)
            {
                completed ??= new List<Aircraft>();
                completed.Add(aircraft!);
                continue;
            }

            if (aircraft.autopilot == null)
            {
                continue;
            }

            TryBindTerrainAutopilot(aircraft, mission);
            completed ??= new List<Aircraft>();
            completed.Add(aircraft);
        }

        if (completed == null)
        {
            return;
        }

        for (int i = 0; i < completed.Count; i++)
        {
            pendingTerrainAutopilotBindings.Remove(completed[i]);
        }
    }

    private bool TryBindTerrainAutopilot(Aircraft aircraft, CargoMission mission)
    {
        Autopilot? autopilot = aircraft.autopilot;
        if (autopilot == null)
        {
            return false;
        }

        bool newlyBound = !assignedAutopilotAircraft.ContainsKey(autopilot);
        terrainClearanceAutopilots[autopilot] = mission.TerrainClearanceMeters;
        assignedAutopilotAircraft[autopilot] = aircraft;
        if (newlyBound)
        {
            CommanderPlugin.Log.LogInfo(
                $"Supply terrain profile bound: aircraft={CommanderGameAccess.GetUnitLabel(aircraft)}, "
                + $"clearance={mission.TerrainClearanceMeters:0}m, foundation={mission.FoundationSiteId >= 0}, "
                + $"steepLanding={mission.SteepLanding}, routeWaypoints={mission.ApproachRoute.Count}.");
        }

        return true;
    }

    /// <summary>Can launch this airframe right now: a hangar is open, no run of ours is still
    /// waiting to come out of this field, and no transport of ours is still taxiing near that hangar.</summary>
    private bool IsFreeAirbase(Airbase? airbase, FactionHQ hq, AircraftDefinition definition)
    {
        return IsAvailableAirbase(airbase, hq, definition) && !HasPendingSpawnAt(airbase!) && PickFreeHangar(airbase!, definition) != null;
    }

    /// <summary>
    /// The hangar a run leaves from: the field's first open one for this airframe with no transport of
    /// ours still taxiing beside it. The whole field used to wait, so a second large hangar built
    /// across the field could not launch while a C-75 stood in the first one's doors.
    /// </summary>
    private Hangar? PickFreeHangar(Airbase airbase, AircraftDefinition definition)
    {
        foreach (Hangar hangar in airbase.hangars)
        {
            if (hangar != null && hangar.CanSpawnAircraft(definition) && !HasTransportTaxiingNear(airbase, hangar))
            {
                return hangar;
            }
        }

        return null;
    }

    /// <summary>
    /// True while a fixed-wing run launched here in the last few minutes is still on the ground near
    /// <paramref name="hangar"/> with its load. The pending spawn is cleared the moment the airframe registers, which is the same
    /// frame, so a flight's next member came out of the hangar beside it and two C-75s taxied into
    /// each other: one wrecked in every 3x and 4x flight launched from Borealis.
    /// </summary>
    private bool HasTransportTaxiingNear(Airbase airbase, Hangar hangar)
    {
        float now = Time.timeSinceLevelLoad;
        Vector3 doors = hangar.GetSpawnTransform().position;
        foreach (KeyValuePair<Aircraft, CargoMission> entry in assignedMissions)
        {
            CargoMission mission = entry.Value;
            if (entry.Key != null
                && !entry.Key.disabled
                && mission.FixedWing
                && ReferenceEquals(mission.OriginAirbase, airbase)
                && mission.ReleasedCargoCount == 0
                && now - mission.AssignedAt < TaxiOutBusySeconds
                && entry.Key.radarAlt < TaxiOutAirborneMeters
                && CommanderGameAccess.HorizontalDistance(entry.Key.transform.position, doors) < TaxiOutClearMeters)
            {
                return true;
            }
        }

        return false;
    }

    private bool HasPendingSpawnAt(Airbase airbase)
    {
        for (int i = 0; i < pendingAircraftSpawns.Count; i++)
        {
            if (ReferenceEquals(pendingAircraftSpawns[i].OriginAirbase, airbase))
            {
                return true;
            }
        }

        return false;
    }

    private void RefreshAirbaseOptions()
    {
        Airbase? previousSelection = SelectedAirbase;
        airbaseOptions.Clear();
        HangarsBusy = false;

        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        CargoAircraftOption? aircraft = SelectedAircraft;
        if (hq == null || aircraft == null)
        {
            SelectedAirbase = null;
            return;
        }

        Camera? camera = SceneSingleton<CameraStateManager>.i?.mainCamera;
        Vector3 cameraPosition = camera != null ? camera.transform.position : Vector3.zero;
        foreach (Airbase airbase in hq.GetAirbases())
        {
            if (!IsCompatibleAirbase(airbase, hq, aircraft.Definition))
            {
                continue;
            }

            if (!IsFreeAirbase(airbase, hq, aircraft.Definition))
            {
                HangarsBusy = true;
                continue;
            }

            Transform positionTransform = airbase.center != null ? airbase.center : airbase.transform;
            float distance = Vector3.Distance(cameraPosition, positionTransform.position);
            airbaseOptions.Add(new AirbaseOption(airbase, GetAirbaseLabel(airbase), distance, true));
        }

        airbaseOptions.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        SelectedAirbase = null;
        for (int i = 0; i < airbaseOptions.Count; i++)
        {
            if (ReferenceEquals(airbaseOptions[i].Airbase, previousSelection))
            {
                SelectedAirbase = previousSelection;
                break;
            }
        }

        if (SelectedAirbase == null && airbaseOptions.Count > 0)
        {
            SelectedAirbase = airbaseOptions[0].Airbase;
        }
    }

    private void CancelTargetSelection(bool showStatus)
    {
        if (pendingTargetSelection == null)
        {
            return;
        }

        pendingTargetSelection = null;
        planClicks.Clear();
        if (showStatus)
        {
            SetStatus("Cargo run target selection cancelled.");
        }
    }

    private void SetStatus(string text)
    {
        statusText = text;
        statusUntil = Time.unscaledTime + StatusDurationSeconds;
    }
}
