using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Research, three techs a branch, in order: <c>(int)tech / 3</c> is the branch and
/// <c>(int)tech % 3</c> the tier, so each one needs the one before it. Append only: the value is
/// what goes over the network and into the finished mask.
/// </summary>
internal enum CommanderTech
{
    AssemblyLines,
    CombatEngineers,
    CapturedIntelligence,
    MarineTurbines,
    NavalSearchRadar,
    ArmouredFlightDecks,
    MunitionsContracts,
    AirframeContracts,
    GunCameraBounties,
    RefineryOptimisation,
    FuelEfficiency,
    LeanUpkeep,
    EnrichmentProgramme,
    TacticalClearance,
    StrategicClearance,

    // Appended, not slotted into its branch: the index is the bit in the faction's done mask.
    BallisticMissiles,
    MobileArtillery,
    RocketArtillery,
    FireControlNetworks,
    RadarGuidedSams,
    StratolanceProgramme,
    CounterBatteryRadar,
    WarBonds,
    SignalsIntelligence,
    SatelliteReconnaissance,
    RadarCalibration,
    SensorSuites,
    PowerCells,
    JammingArrays,
    WidebandJamming,
    LabAutomation,
    ResearchEfficiency,
    PeerReview,
    ArtilleryMagazines,
    AircraftMagazines,
    AirDefenceMagazines,
    CompositeAirframes,
    EngineerVehicles,
    Prefabrication,
    EngineeringCorps,

    // ARMY, one line per kind of ground unit, so each can be grown on its own.
    CompositeArmour,
    Autoloaders,
    TankAmmoRacks,
    SpacedArmour,
    QuickChangeBarrels,
    ApcAmmoRacks,
    ArmouredGunCarriages,
    RapidReloading,
    FlakMagazines,
    BarrelCooling,
    ArmouredAaMounts,
    IrSamMagazines,
    RapidLaunchRails,
    HardenedSamHulls,
    FocusingOptics,
    BeamDirectors,
    Supercapacitors,
    GasTurbines,
    UpratedEngines,

    // AIR: how aircraft fly, survive and fight.
    UpratedTurbines,
    ExpandedDispensers,
    LowObservableCoatings,
    ReinforcedAirframes,
    LongBurnMotors,
    AgileSeekers,
    CooledGunBarrels,
    LeanBurnEngines,
    StressedAirframes,

    // Starters: cheap roots, one free.
    DrillSergeants,
    FieldWorkshops,
    EarlyWarningPickets,
    HardpointDrills,
    ForwardFuelDumps,
    QuartermasterLedgers,
    NightShifts,
    SpotterTeams,
    CivilDefence,
    DamageControl,

    // Doctrines: one per branch, two branches a faction. Each has a
    // specialist line and a capstone; a synergy capstone needs a doctrine of another branch too.
    ArmouredSpearhead,
    MechanisedInfantry,
    GrandBattery,
    TankHunterRounds,
    ReactiveArmourKits,
    ShootAndScoot,
    ShockColumns,
    MobileWarfare,
    FireMission,
    IntegratedAirDefence,
    PointDefence,
    MobileAmbush,
    SamBatteryDrills,
    ProximityFuzes,
    SeekerUpgrades,
    IadsLink,
    AegisUmbrella,
    HuntingGrounds,
    AirSuperiority,
    StrikeAndInterdiction,
    LowObservable,
    AceTraining,
    PrecisionMunitions,
    RadarAbsorbentPaint,
    AceProgramme,
    StrikePackage,
    GhostSquadron,
    WarEconomy,
    Logistics,
    IndustrialScience,
    WarProfiteering,
    SupplyChains,
    ResearchGrants,
    WarBondsDrive,
    StrategicReserves,
    BreakthroughResearch,
    SignalsDoctrine,
    ReconnaissanceDoctrine,
    ElectronicWarfare,
    TrackFusion,
    LongRangeOptics,
    DirectionalJammers,
    TrackSharing,
    SatelliteTasking,
    Blackout,
    NuclearDeterrence,
    ConventionalMissileForce,
    HardenedShelters,
    SolidFuelMotors,
    SecondStrike,
    SaturationSalvo,
    WolfPacks,
    DestroyerSquadrons,
    EscortGunnery,
    LongRangeMissiles,
    ArsenalShips,
    Supercarriers,
    CombinedArms,
    DeepBattle,
    SensorFusion,
    HunterKiller,
    ArsenalOfDemocracy,
    Fortress,
    GunboatDiplomacy,

    // INTEL: rescue helicopters and the enemy pilots they bring in.
    CombatSearchAndRescue,
    InterrogationTechniques,
    FollowUpLeads,
    Debriefing,

    // ECONOMY: what supply transports carry.
    PalletisedMunitions,
    FuelBladders,

    // ECONOMY: hired base commanders.
    StaffCollege,
    CrossTraining,
    WarCollege,
    SuccessionPlan,

    // NAVAL: one line per kind of ship (escorts, destroyers, carriers), each grown on its own.
    SplinterPlating,
    RapidFireMounts,
    EscortMagazines,
    ArmouredCitadels,
    DestroyerFireControl,
    VerticalLaunchCells,
    CloseInWeapons,
    CarrierMagazines,
    CarrierBattleGroup,
    NavalAviators,
    MosquitoFleet,
    ShadowFleet,

    // NAVAL: what a carrier does for the ships round it.
    FleetTender,
    SeaBase,
    DecoyLaunchers,

    // NAVAL: Shadow Fleet's lines.
    SilentRunning,
    SignatureReduction,

    // NAVAL: the naval dock's own line.
    Slipways,
    NavalProcurement,
    ModularDocks,

    // ECONOMY: Fuel Efficiency's twin for ammunition.
    MunitionEfficiency,

    // ECONOMY: what transport runs cost and what a hook can lift.
    BulkFreightContracts,
    LighterCargo,
    InsurancePolicy,
    HeavyLiftRigging,

    // AIR: beside Lean-Burn Engines.
    LightweightFuel,
}

/// <summary>
/// Research labs and the techs they unlock. Every lab the faction holds makes research points into
/// one pool; the pool pours into the queued techs at a capped rate, split by their priority, so a
/// bank of points speeds research up but never finishes a tech at once. Any number of techs can be
/// queued, locked ones too: they wait for the tech they need and start themselves. Points and
/// finished techs stay when a lab is lost. Both commanders play by it: the AI builds labs from its
/// economy ladder and queues its techs here. The host owns all of it and copies the guest's own
/// faction's state to the guest.
/// </summary>
/// <remarks>
/// A lab is the vertical factory prefab with the radar station's own dome on its roof. The
/// dome is a child drawn on every peer, so it goes when the lab is despawned.
/// </remarks>
internal sealed partial class CommanderEconomyService
{
    internal const float ResearchLabBuildCost = 600f;

    /// <summary>Follows the enum's last member: add new techs at its end.</summary>
    internal const int TechCount = (int)CommanderTech.LightweightFuel + 1;

    internal static readonly string[] ResearchBranchNames = { "ARMY", "AIR DEFENCE", "AIR", "ECONOMY", "INTEL", "STRATEGIC", "NAVAL" };

    internal static readonly string[] PriorityNames = { "LOW", "NORMAL", "HIGH" };

    private const string RadomeName = "GCRTS Radome";

    /// <summary>The radar station's dome is about this wide.</summary>
    private const float RadomeDiameterMeters = 11f;

    /// <summary>The lab's dome is drawn this much bigger than the station's.</summary>
    private const float RadomeScale = 1.4f;

    /// <summary>
    /// Where on the lab's roof the dome's tower stands, along the prefab's own x: the clear lane
    /// between the second and third rows of cooling units on <c>factory_tall</c> (x -1.7 to 11.2).
    /// </summary>
    private const float RadomeRoofSpotX = 4.8f;

    private const float ResearchTickSeconds = 1f;

    /// <summary>Research points a lab makes a second.</summary>
    private const float PointsPerLabSecond = 1f;

    /// <summary>Points a second the pool pours into research before any lab; Research Efficiency multiplies the total.</summary>
    private const float FlowPerSecond = 3f;

    /// <summary>Flow each built lab adds.</summary>
    private const float FlowPerLabSecond = 0.25f;

    /// <summary>Techs an AI commander keeps queued at once.</summary>
    private const int AiQueuedTechs = 2;

    /// <summary>Techs of <see cref="AiResearchOrder"/> an AI commander researches before its build's doctrine lines.</summary>
    private const int AiBuildAfter = 12;

    /// <summary>Income a minute at which an AI commander builds its second research lab.</summary>
    private const float EnemySecondLabIncome = 600f;

    /// <summary>How long Counter-Battery Radar keeps a gun that hit you on your contact list.</summary>
    private const float CounterBatterySeconds = 30f;

    /// <summary>Seconds between two Satellite Reconnaissance passes.</summary>
    private const float SatellitePassSeconds = 120f;

    /// <summary>How often radars are checked for Signals Intelligence.</summary>
    private const float SignalsCheckSeconds = 5f;

    /// <summary>A tech's share of the flow, by priority.</summary>
    private static readonly float[] PriorityWeights = { 1f, 2f, 4f };

    /// <summary>
    /// Every tech, in <see cref="CommanderTech"/> order: name, effect ({0} is its step in percent),
    /// what each level adds to the factor it multiplies (0 for an unlock), branch, tier (0 starter,
    /// 1-3, 4 doctrine line, 5 capstone), levels, the tech it needs first (-1 only for a
    /// starter, the root every tree grows from; always in its own branch, so the window lays the
    /// tree out from it), its kind, and for a synergy the doctrine of another branch it needs too.
    /// </summary>
    // ARMY: tanks, APCs, artillery. AIR DEFENCE: radar SAMs, AA guns, IR SAMs, lasers. AIR: costs,
    // weapons, airframes, survival. ECONOMY: money, research, depots and engineers.
    // INTEL: radar, signals, sensors, jamming. STRATEGIC: the bomb. NAVAL: ships, one line a class.
    private static readonly TechInfo[] Techs =
    {
        new("Assembly Lines", "Depots roll vehicles out {0}% faster per level.", -0.12f, 3, 1, 3, (int)CommanderTech.QuartermasterLedgers),
        new("Combat Engineers", "Builders build and repair crews repair {0}% faster per level.", 0.17f, 3, 2, 3, (int)CommanderTech.AssemblyLines),
        new("Captured Intelligence", "Capturing an enemy base steals one tech level its owner is ahead in.", 0f, 4, 3, 1, (int)CommanderTech.SignalsIntelligence),
        new("Marine Turbines", "Ships sail {0}% faster per level.", 0.08f, 6, 1, 3, (int)CommanderTech.DamageControl),
        new("Naval Search Radar", "Ship radars see {0}% farther per level.", 0.1f, 6, 2, 3, (int)CommanderTech.MarineTurbines),
        new("Armoured Flight Decks", "Carriers take {0}% less damage from weapons per level.", -0.08f, 6, 1, 3, (int)CommanderTech.DamageControl),
        new("Munitions Contracts", "Aircraft munitions cost {0}% less per level.", -0.13f, 2, 1, 3, (int)CommanderTech.HardpointDrills),
        new("Airframe Contracts", "Aircraft bought at launch cost {0}% less per level.", -0.07f, 2, 2, 3, (int)CommanderTech.MunitionsContracts),
        new("Gun Camera Bounties", "Kills made by your aircraft pay {0}% more kill reward per level.", 0.33f, 2, 3, 3, (int)CommanderTech.AirframeContracts),
        new("Refinery Optimisation", "Income buildings pay {0}% more per level.", 0.05f, 3, 1, 3, (int)CommanderTech.QuartermasterLedgers),
        new("Fuel Efficiency", "Fuel bought for your bases costs {0}% less per level.", -0.13f, 3, 2, 3, (int)CommanderTech.RefineryOptimisation),
        new("Lean Upkeep", "Defence upkeep is {0}% lower per level.", -0.13f, 3, 3, 3, (int)CommanderTech.FuelEfficiency),
        new("Enrichment Programme", "Starts the nuclear programme. The enrichment plant follows with Tactical Clearance.", 0f, 5, 1, 1, (int)CommanderTech.CivilDefence),
        new("Tactical Clearance", "Clears your side for tactical nuclear weapons and unlocks the nuclear enrichment plant.", 0f, 5, 2, 1, (int)CommanderTech.EnrichmentProgramme),
        new("Strategic Clearance", "Clears your side for strategic nuclear weapons.", 0f, 5, 3, 1, (int)CommanderTech.TacticalClearance),
        new("Ballistic Missiles", "Unlocks the MSV and HLT ballistic missile launchers, high explosive and nuclear.", 0f, 0, 2, 1, (int)CommanderTech.MobileArtillery),
        new("Mobile Artillery", "Unlocks the HLT Mobile Artillery.", 0f, 0, 1, 1, (int)CommanderTech.FieldWorkshops),
        new("Rocket Artillery", "Unlocks the MSV MLRS.", 0f, 0, 2, 1, (int)CommanderTech.MobileArtillery),
        new("Fire Control Networks", "Unlocks the HLT Fire Control and the MSV Fire Control.", 0f, 1, 1, 1, (int)CommanderTech.EarlyWarningPickets),
        new("Radar-Guided SAMs", "Unlocks the T9K41 Boltstrike and the Boltstrike RAM45 Launcher.", 0f, 1, 2, 1, (int)CommanderTech.FireControlNetworks),
        new("Stratolance Programme", "Unlocks the R9 Stratolance launchers and SAM site batteries.", 0f, 1, 3, 1, (int)CommanderTech.RadarGuidedSams),
        new("Counter-Battery Radar", "Enemy artillery that hits your units stays on your radar for 30 s.", 0f, 0, 3, 1, (int)CommanderTech.RocketArtillery),
        new("War Bonds", "New buildings cost {0}% less per level.", -0.08f, 3, 3, 3, (int)CommanderTech.FuelEfficiency),
        new("Signals Intelligence", "Your radars see {0}% farther per level.", 0.08f, 4, 2, 3, (int)CommanderTech.RadarCalibration),
        new("Satellite Reconnaissance", "Every 2 minutes a satellite pass puts every enemy building on your map.", 0f, 4, 3, 1, (int)CommanderTech.SignalsIntelligence),
        new("Radar Calibration", "Your radars see {0}% farther.", 0.1f, 4, 1, 1, (int)CommanderTech.SpotterTeams),
        new("Sensor Suites", "Your radars and lookouts see {0}% farther per level.", 0.08f, 4, 1, 3, (int)CommanderTech.SpotterTeams),
        new("Power Cells", "Aircraft batteries hold {0}% more charge per level, so radars and jammers run longer.", 0.25f, 4, 2, 3, (int)CommanderTech.SensorSuites),
        new("Jamming Arrays", "Your jammers jam {0}% harder per level.", 0.15f, 4, 3, 3, (int)CommanderTech.PowerCells),
        new("Wideband Jamming", "Your jammers also jam one more enemy radar at once per level, the nearest no farther than their target.", 1f, 4, 3, 3, (int)CommanderTech.JammingArrays),
        new("Lab Automation", "Research flows {0}% faster into the queue per level.", 0.2f, 3, 1, 3, (int)CommanderTech.NightShifts),
        new("Research Efficiency", "Banked research points pour into the queue {0}% faster per level. Each lab also adds 0.25/s to the flow.", 0.5f, 3, 2, 3, (int)CommanderTech.LabAutomation),
        new("Peer Review", "Every tech takes {0}% fewer research points per level.", -0.08f, 3, 3, 3, (int)CommanderTech.ResearchEfficiency),
        new("Artillery Magazines", "Artillery carries {0}% more shells, rockets and missiles per level. Not nuclear ones.", 0.2f, 0, 2, 5, (int)CommanderTech.MobileArtillery),
        new("Aircraft Magazines", "Aircraft guns and rocket pods carry {0}% more rounds per level.", 0.2f, 2, 1, 5, (int)CommanderTech.HardpointDrills),
        new("Air Defence Magazines", "Radar SAM launchers and air defence sites carry {0}% more rounds and missiles per level.", 0.2f, 1, 2, 5, (int)CommanderTech.FireControlNetworks),
        new("Composite Airframes", "Aircraft airframes weigh {0}% less per level.", -0.04f, 2, 2, 5, (int)CommanderTech.ForwardFuelDumps),
        new("Engineer Vehicles", "Repair vehicles drive {0}% faster per level.", 0.15f, 3, 2, 3, (int)CommanderTech.AssemblyLines),
        new("Prefabrication", "Blueprints go up {0}% faster per level, on top of Combat Engineers.", 0.2f, 3, 2, 3, (int)CommanderTech.CombatEngineers),
        new("Engineering Corps", "Every blueprint with a builder on it works as if one more builder were there, per level.", 1f, 3, 3, 3, (int)CommanderTech.Prefabrication),
        new("Composite Armour", "Tanks take {0}% less damage from weapons per level.", -0.08f, 0, 1, 5, (int)CommanderTech.DrillSergeants),
        new("Autoloaders", "Tank guns and launchers fire and reload {0}% faster per level.", -0.1f, 0, 2, 3, (int)CommanderTech.CompositeArmour),
        new("Tank Ammo Racks", "Tanks carry {0}% more rounds and missiles per level.", 0.2f, 0, 2, 5, (int)CommanderTech.Autoloaders),
        new("Spaced Armour", "APCs and light vehicles take {0}% less damage from weapons per level.", -0.08f, 0, 1, 5, (int)CommanderTech.DrillSergeants),
        new("Quick-Change Barrels", "APC and light vehicle guns and launchers fire and reload {0}% faster per level.", -0.1f, 0, 2, 3, (int)CommanderTech.SpacedArmour),
        new("APC Ammo Racks", "APCs and light vehicles carry {0}% more rounds and missiles per level.", 0.2f, 0, 2, 5, (int)CommanderTech.QuickChangeBarrels),
        new("Armoured Gun Carriages", "Artillery takes {0}% less damage from weapons per level, and its hardened shells, rockets and missiles take {0}% less from lasers, so LADS need longer to intercept them.", -0.08f, 0, 2, 5, (int)CommanderTech.MobileArtillery),
        new("Rapid Reloading", "Artillery fires and reloads {0}% faster per level. Not nuclear rounds.", -0.1f, 0, 3, 3, (int)CommanderTech.ArtilleryMagazines),
        new("Flak Magazines", "AA guns, CRAM included, carry {0}% more rounds per level.", 0.2f, 1, 1, 5, (int)CommanderTech.EarlyWarningPickets),
        new("Barrel Cooling", "AA guns, CRAM included, fire and reload {0}% faster per level.", -0.1f, 1, 2, 3, (int)CommanderTech.FlakMagazines),
        new("Armoured AA Mounts", "AA guns, CRAM included, take {0}% less damage from weapons per level.", -0.08f, 1, 2, 5, (int)CommanderTech.BarrelCooling),
        new("IR SAM Magazines", "IR SAM vehicles carry {0}% more missiles and rounds per level.", 0.2f, 1, 1, 5, (int)CommanderTech.EarlyWarningPickets),
        new("Rapid Launch Rails", "IR SAM vehicles launch and reload {0}% faster per level.", -0.1f, 1, 2, 3, (int)CommanderTech.IrSamMagazines),
        new("Hardened SAM Hulls", "IR SAM vehicles take {0}% less damage from weapons per level.", -0.08f, 1, 2, 5, (int)CommanderTech.RapidLaunchRails),
        new("Focusing Optics", "Ground lasers (LADS, HEL) burn {0}% harder per level.", 0.15f, 1, 1, 5, (int)CommanderTech.EarlyWarningPickets),
        new("Beam Directors", "Ground lasers swing onto their targets {0}% faster per level.", 0.2f, 1, 2, 3, (int)CommanderTech.FocusingOptics),
        new("Supercapacitors", "Ground lasers' batteries hold {0}% more charge per level, so they fire longer.", 0.25f, 1, 2, 3, (int)CommanderTech.BeamDirectors),
        new("Gas Turbines", "Tanks drive {0}% faster per level.", 0.1f, 0, 2, 3, (int)CommanderTech.CompositeArmour),
        new("Uprated Engines", "APCs and light vehicles drive {0}% faster per level.", 0.1f, 0, 2, 3, (int)CommanderTech.SpacedArmour),
        new("Uprated Turbines", "Jet engines push {0}% harder per level, afterburners too; helicopter turbines make {0}% more power.", 0.05f, 2, 2, 3, (int)CommanderTech.CompositeAirframes),
        new("Expanded Dispensers", "Aircraft carry {0}% more flares and chaff per level.", 0.25f, 2, 1, 3, (int)CommanderTech.ForwardFuelDumps),
        new("Low-Observable Coatings", "Aircraft have a {0}% smaller radar cross-section per level, so radars and radar seekers find them later.", -0.15f, 2, 3, 3, (int)CommanderTech.ExpandedDispensers),
        new("Reinforced Airframes", "Aircraft take {0}% less damage from weapons per level.", -0.06f, 2, 2, 3, (int)CommanderTech.CompositeAirframes),
        new("Long-Burn Motors", "Missiles your aircraft fire burn their motors {0}% longer per level, so they reach farther.", 0.1f, 2, 2, 3, (int)CommanderTech.AircraftMagazines),
        new("Agile Seekers", "Missiles your aircraft fire turn {0}% harder per level.", 0.1f, 2, 3, 3, (int)CommanderTech.LongBurnMotors),
        new("Cooled Gun Barrels", "Aircraft guns build {0}% less heat a shot per level, so they fire longer before they overheat.", -0.12f, 2, 2, 3, (int)CommanderTech.AircraftMagazines),
        new("Lean-Burn Engines", "Aircraft engines burn {0}% less fuel per level.", -0.1f, 2, 2, 3, (int)CommanderTech.UpratedTurbines),
        new("Stressed Airframes", "Aircraft wings and parts take {0}% more load per level before they tear off.", 0.15f, 2, 3, 3, (int)CommanderTech.ReinforcedAirframes),

        // Starters: cheap roots, one level, and the first one a faction picks is free.
        new("Drill Sergeants", "Depots roll vehicles out {0}% faster.", -0.1f, 0, 0, 1, -1, TechKind.Starter),
        new("Field Workshops", "Repair crews repair buildings {0}% faster.", 0.15f, 0, 0, 1, -1, TechKind.Starter),
        new("Early Warning Pickets", "Your radars see {0}% farther.", 0.08f, 1, 0, 1, -1, TechKind.Starter),
        new("Hardpoint Drills", "Aircraft munitions cost {0}% less.", -0.08f, 2, 0, 1, -1, TechKind.Starter),
        new("Forward Fuel Dumps", "Fuel bought for your bases costs {0}% less.", -0.1f, 2, 0, 1, -1, TechKind.Starter),
        new("Quartermaster Ledgers", "Income buildings pay {0}% more.", 0.06f, 3, 0, 1, -1, TechKind.Starter),
        new("Night Shifts", "Research labs make {0}% more research points.", 0.15f, 3, 0, 1, -1, TechKind.Starter),
        new("Spotter Teams", "Ground units and buildings see {0}% farther by eye.", 0.15f, 4, 0, 1, -1, TechKind.Starter),
        new("Civil Defence", "Your buildings take {0}% less damage from weapons per level.", -0.05f, 5, 0, 3, -1, TechKind.Starter),
        new("Damage Control", "Ships take {0}% less damage from weapons.", -0.05f, 6, 0, 1, -1, TechKind.Starter),

        // ARMY doctrines, each with its specialist line and capstone.
        new("Armoured Spearhead", "Tanks drive 10% faster and take 10% less damage from weapons.", 0f, 0, 4, 1, (int)CommanderTech.CompositeArmour, TechKind.Doctrine),
        new("Mechanised Infantry", "APCs and light vehicles drive 15% faster and hit 15% harder.", 0f, 0, 4, 1, (int)CommanderTech.SpacedArmour, TechKind.Doctrine),
        new("Grand Battery", "Artillery hits 15% harder and fires and reloads 10% faster.", 0f, 0, 4, 1, (int)CommanderTech.MobileArtillery, TechKind.Doctrine),
        new("Tank Hunter Rounds", "Tanks hit {0}% harder per level.", 0.08f, 0, 4, 3, (int)CommanderTech.ArmouredSpearhead),
        new("Reactive Armour Kits", "APCs and light vehicles take {0}% less damage from weapons per level.", -0.06f, 0, 4, 3, (int)CommanderTech.MechanisedInfantry),
        new("Shoot and Scoot", "Artillery drives {0}% faster per level.", 0.1f, 0, 4, 3, (int)CommanderTech.GrandBattery),
        new("Shock Columns", "Tanks roll out of depots 40% faster.", 0f, 0, 5, 1, (int)CommanderTech.TankHunterRounds, TechKind.Capstone),
        new("Mobile Warfare", "APCs and light vehicles roll out of depots 40% faster and drive 10% faster.", 0f, 0, 5, 1, (int)CommanderTech.ReactiveArmourKits, TechKind.Capstone),
        new("Fire Mission", "Ability: for 45 s all your artillery fires and reloads twice as fast, carries 50% more rounds, and its rounds take 60% less damage from interceptors. Ready every 4 minutes.", 0f, 0, 5, 1, (int)CommanderTech.ShootAndScoot, TechKind.Ability),

        // AIR DEFENCE doctrines.
        new("Integrated Air Defence", "Radar SAM launchers and SAM sites fire and reload 15% faster, and your radars see 10% farther.", 0f, 1, 4, 1, (int)CommanderTech.FireControlNetworks, TechKind.Doctrine),
        new("Point Defence", "AA guns, CRAM and ground lasers hit 15% harder.", 0f, 1, 4, 1, (int)CommanderTech.FlakMagazines, TechKind.Doctrine),
        new("Mobile Ambush", "IR SAM vehicles drive 20% faster and take 10% less damage from weapons.", 0f, 1, 4, 1, (int)CommanderTech.IrSamMagazines, TechKind.Doctrine),
        new("SAM Battery Drills", "Radar SAM launchers and SAM sites carry {0}% more missiles per level.", 0.1f, 1, 4, 3, (int)CommanderTech.IntegratedAirDefence),
        new("Proximity Fuzes", "AA guns, CRAM and ground lasers hit {0}% harder per level.", 0.08f, 1, 4, 3, (int)CommanderTech.PointDefence),
        new("Seeker Upgrades", "Missiles your IR SAM vehicles fire turn {0}% harder per level.", 0.1f, 1, 4, 3, (int)CommanderTech.MobileAmbush),
        new("IADS Link", "Your radars see 25% farther, and missiles your radar SAMs and SAM sites fire burn 25% longer.", 0f, 1, 5, 1, (int)CommanderTech.SamBatteryDrills, TechKind.Capstone),
        new("Aegis Umbrella", "AA guns, CRAM and ground lasers take 30% less damage, and ground lasers' batteries hold 50% more.", 0f, 1, 5, 1, (int)CommanderTech.ProximityFuzes, TechKind.Capstone),
        new("Hunting Grounds", "Kills made by IR SAM vehicles and AA guns pay three times the kill reward.", 0f, 1, 5, 1, (int)CommanderTech.SeekerUpgrades, TechKind.Capstone),

        // AIR doctrines.
        new("Air Superiority", "Aircraft take 10% less damage from weapons and their jets push 5% harder.", 0f, 2, 4, 1, (int)CommanderTech.AgileSeekers, TechKind.Doctrine),
        new("Strike and Interdiction", "Aircraft munitions cost 15% less and your aircraft hit ground targets 10% harder.", 0f, 2, 4, 1, (int)CommanderTech.MunitionsContracts, TechKind.Doctrine),
        new("Low Observable", "Aircraft have a 15% smaller radar cross-section and carry 25% more flares and chaff.", 0f, 2, 4, 1, (int)CommanderTech.LowObservableCoatings, TechKind.Doctrine),
        new("Ace Training", "Your aircraft hit other aircraft {0}% harder per level.", 0.08f, 2, 4, 3, (int)CommanderTech.AirSuperiority),
        new("Precision Munitions", "Your aircraft hit ground units, ships and buildings {0}% harder per level.", 0.08f, 2, 4, 3, (int)CommanderTech.StrikeAndInterdiction),
        new("Radar-Absorbent Paint", "Aircraft have a {0}% smaller radar cross-section per level.", -0.06f, 2, 4, 3, (int)CommanderTech.LowObservable),
        new("Ace Programme", "Air-to-air kills pay double kill reward, and aircraft cost 15% less at launch.", 0f, 2, 5, 1, (int)CommanderTech.AceTraining, TechKind.Capstone),
        new("Strike Package", "Ability: for 60 s aircraft and their munitions cost half. Ready every 6 minutes.", 0f, 2, 5, 1, (int)CommanderTech.PrecisionMunitions, TechKind.Ability),
        new("Ghost Squadron", "Aircraft have a further 25% smaller radar cross-section and take 15% less damage from weapons.", 0f, 2, 5, 1, (int)CommanderTech.RadarAbsorbentPaint, TechKind.Capstone),

        // ECONOMY doctrines.
        new("War Economy", "Income buildings pay 10% more and new buildings cost 10% less.", 0f, 3, 4, 1, (int)CommanderTech.RefineryOptimisation, TechKind.Doctrine),
        new("Logistics", "Defence upkeep is 15% lower and fuel 15% cheaper.", 0f, 3, 4, 1, (int)CommanderTech.FuelEfficiency, TechKind.Doctrine),
        new("Industrial Science", "Research flows 25% faster into the queue and every tech takes 10% fewer points.", 0f, 3, 4, 1, (int)CommanderTech.LabAutomation, TechKind.Doctrine),
        new("War Profiteering", "Every kill pays {0}% more kill reward per level.", 0.1f, 3, 4, 3, (int)CommanderTech.WarEconomy),
        new("Supply Chains", "Builders and repair crews work {0}% faster per level.", 0.1f, 3, 4, 3, (int)CommanderTech.Logistics),
        new("Research Grants", "Research flows {0}% faster into the queue per level.", 0.15f, 3, 4, 3, (int)CommanderTech.IndustrialScience),
        new("War Bonds Drive", "Ability: pays three minutes of your income at once. Ready every 8 minutes.", 0f, 3, 5, 1, (int)CommanderTech.WarProfiteering, TechKind.Ability),
        new("Strategic Reserves", "Defence upkeep is a further 30% lower, and every 5 minutes your funds earn 5% interest, at most 1,000.", 0f, 3, 5, 1, (int)CommanderTech.SupplyChains, TechKind.Capstone),
        new("Breakthrough Research", "Every 8 minutes the queued tech furthest along finishes its level at once.", 0f, 3, 5, 1, (int)CommanderTech.ResearchGrants, TechKind.Capstone),

        // INTEL doctrines.
        new("Signals Doctrine", "Your radars see 15% farther and your jammers jam 15% harder.", 0f, 4, 4, 1, (int)CommanderTech.SignalsIntelligence, TechKind.Doctrine),
        new("Reconnaissance Doctrine", "Everything you own sees 15% farther by eye, and Satellite Reconnaissance passes every 75 s.", 0f, 4, 4, 1, (int)CommanderTech.SensorSuites, TechKind.Doctrine),
        new("Electronic Warfare", "Your jammers jam 25% harder and aircraft batteries hold 25% more charge.", 0f, 4, 4, 1, (int)CommanderTech.JammingArrays, TechKind.Doctrine),
        new("Track Fusion", "Your radars see {0}% farther per level.", 0.08f, 4, 4, 3, (int)CommanderTech.SignalsDoctrine),
        new("Long-Range Optics", "Everything you own sees {0}% farther by eye per level.", 0.1f, 4, 4, 3, (int)CommanderTech.ReconnaissanceDoctrine),
        new("Directional Jammers", "Your jammers jam {0}% harder per level.", 0.1f, 4, 4, 3, (int)CommanderTech.ElectronicWarfare),
        new("Track Sharing", "Every enemy vehicle and ship within 6 km of one of your radars stays on your map.", 0f, 4, 5, 1, (int)CommanderTech.TrackFusion, TechKind.Capstone),
        new("Satellite Tasking", "Ability: for 20 s every enemy unit is on your map. Ready every 3 minutes.", 0f, 4, 5, 1, (int)CommanderTech.LongRangeOptics, TechKind.Ability),
        new("Blackout", "Ability: for 30 s every enemy radar sees half as far. Ready every 5 minutes.", 0f, 4, 5, 1, (int)CommanderTech.DirectionalJammers, TechKind.Ability),

        // STRATEGIC doctrines.
        new("Nuclear Deterrence", "Your buildings take 15% less damage, and Tactical and Strategic Clearance take half the points.", 0f, 5, 4, 1, (int)CommanderTech.EnrichmentProgramme, TechKind.Doctrine),
        new("Conventional Missile Force", "Missiles your ground launchers and ships fire burn 20% longer, and artillery carries 20% more rounds.", 0f, 5, 4, 1, (int)CommanderTech.CivilDefence, TechKind.Doctrine),
        new("Hardened Shelters", "Your buildings take {0}% less damage from weapons per level.", -0.08f, 5, 4, 3, (int)CommanderTech.NuclearDeterrence),
        new("Solid-Fuel Motors", "Missiles your ground launchers and ships fire burn {0}% longer per level.", 0.1f, 5, 4, 3, (int)CommanderTech.ConventionalMissileForce),
        new("Second Strike", "Your buildings take a further 25% less damage, and capturing your bases never steals your research.", 0f, 5, 5, 1, (int)CommanderTech.HardenedShelters, TechKind.Capstone),
        new("Saturation Salvo", "Ability: for 30 s every missile launcher on your vehicles and ships fires and reloads twice as fast. Ready every 5 minutes.", 0f, 5, 5, 1, (int)CommanderTech.SolidFuelMotors, TechKind.Ability),

        // NAVAL doctrines, one a class of ship: the one taken decides what the fleet is built around.
        new("Wolf Packs", "Corvettes, frigates and patrol boats sail 15% faster and hit 15% harder.", 0f, 6, 4, 1, (int)CommanderTech.EscortMagazines, TechKind.Doctrine),
        new("Destroyer Squadrons", "Destroyers take 10% less damage from weapons and hit 15% harder.", 0f, 6, 4, 1, (int)CommanderTech.VerticalLaunchCells, TechKind.Doctrine),
        new("Escort Gunnery", "Corvettes, frigates and patrol boats hit {0}% harder per level.", 0.08f, 6, 4, 3, (int)CommanderTech.WolfPacks),
        new("Long-Range Missiles", "Missiles your destroyers fire burn {0}% longer per level, so they reach farther.", 0.1f, 6, 4, 3, (int)CommanderTech.DestroyerSquadrons),
        new("Arsenal Ships", "Destroyers carry 50% more missiles and rounds, and their missiles burn 25% longer.", 0f, 6, 5, 1, (int)CommanderTech.LongRangeMissiles, TechKind.Capstone),
        new("Supercarriers", "Carriers take a further 25% less damage from weapons and carry 50% more rounds and missiles.", 0f, 6, 5, 1, (int)CommanderTech.NavalAviators, TechKind.Capstone),

        // Synergies: a capstone that needs a doctrine of another branch too.
        new("Combined Arms", "Tanks, APCs, light vehicles and AA guns fire and reload 15% faster.", 0f, 0, 5, 1, (int)CommanderTech.ArmouredSpearhead, TechKind.Capstone, (int)CommanderTech.PointDefence),
        new("Deep Battle", "Artillery hits 20% harder, and enemy artillery that hits you stays on your radar as with Counter-Battery Radar.", 0f, 0, 5, 1, (int)CommanderTech.GrandBattery, TechKind.Capstone, (int)CommanderTech.ReconnaissanceDoctrine),
        new("Sensor Fusion", "Missiles your radar SAMs and SAM sites fire turn 20% harder and burn 20% longer.", 0f, 1, 5, 1, (int)CommanderTech.IntegratedAirDefence, TechKind.Capstone, (int)CommanderTech.SignalsDoctrine),
        new("Hunter-Killer", "Missiles your aircraft fire turn 15% harder and burn 15% longer.", 0f, 2, 5, 1, (int)CommanderTech.AirSuperiority, TechKind.Capstone, (int)CommanderTech.ElectronicWarfare),
        new("Arsenal of Democracy", "Aircraft munitions and fuel cost 20% less.", 0f, 3, 5, 1, (int)CommanderTech.Logistics, TechKind.Capstone, (int)CommanderTech.StrikeAndInterdiction),
        new("Fortress", "Your buildings take 20% less damage, and SAM sites and radar SAMs carry 30% more missiles.", 0f, 5, 5, 1, (int)CommanderTech.NuclearDeterrence, TechKind.Capstone, (int)CommanderTech.IntegratedAirDefence),
        new("Gunboat Diplomacy", "Ships fire and reload 20% faster and their missiles burn 25% longer.", 0f, 6, 5, 1, (int)CommanderTech.DestroyerSquadrons, TechKind.Capstone, (int)CommanderTech.ConventionalMissileForce),

        // INTEL: the RECOVERY duty of hook helicopters.
        new("Combat Search and Rescue", "Each of your pilots a rescue helicopter brings home pays {0}% more per level.", 0.5f, 4, 1, 3, (int)CommanderTech.SpotterTeams),
        new("Interrogation Techniques", "A captured enemy pilot gives away units {0}% farther around where he was picked up, per level.", 0.3f, 4, 2, 3, (int)CommanderTech.CombatSearchAndRescue),
        new("Follow-Up Leads", "Enemy units a captured pilot gives away stay on your radar 20 s longer per level.", 0f, 4, 3, 3, (int)CommanderTech.InterrogationTechniques),
        new("Debriefing", "Each captured enemy pilot interrogated puts 100 research points into your pool.", 0f, 4, 3, 1, (int)CommanderTech.InterrogationTechniques),

        // ECONOMY: supply transports, never the bunkers and dumps they fill from.
        new("Palletised Munitions", "Munitions trucks, supply ships and airdropped ammo containers carry {0}% more ammunition per level.", 0.25f, 3, 1, 3, (int)CommanderTech.QuartermasterLedgers),
        new("Fuel Bladders", "Fuel and munitions trucks, supply ships and airdropped containers carry {0}% more fuel per level.", 0.25f, 3, 2, 3, (int)CommanderTech.PalletisedMunitions),

        // ECONOMY: hired base commanders.
        new("Staff College", "Base commanders rise to rank 7 instead of 5.", 0f, 3, 1, 1, (int)CommanderTech.QuartermasterLedgers),
        new("Cross-Training", "A base commander's upgrades outside its own trait are worth about 80% of the full step instead of 60%.", 0f, 3, 2, 1, (int)CommanderTech.StaffCollege),
        new("War College", "Base commanders rise to rank 10.", 0f, 3, 3, 1, (int)CommanderTech.CrossTraining),
        new("Succession Plan", "A base commander killed at its base is replaced by its deputy, one rank lower, who keeps its units, budget and orders.", 0f, 3, 2, 1, (int)CommanderTech.StaffCollege),

        // NAVAL: escorts (corvettes, frigates, patrol boats), destroyers and carriers, each grown on its own.
        new("Splinter Plating", "Corvettes, frigates and patrol boats take {0}% less damage from weapons per level.", -0.08f, 6, 1, 3, (int)CommanderTech.DamageControl),
        new("Rapid-Fire Mounts", "Corvette, frigate and patrol boat guns and launchers fire and reload {0}% faster per level.", -0.1f, 6, 2, 3, (int)CommanderTech.SplinterPlating),
        new("Escort Magazines", "Corvettes, frigates and patrol boats carry {0}% more rounds and missiles per level.", 0.2f, 6, 3, 3, (int)CommanderTech.RapidFireMounts),
        new("Armoured Citadels", "Destroyers take {0}% less damage from weapons per level.", -0.08f, 6, 1, 3, (int)CommanderTech.DamageControl),
        new("Destroyer Fire Control", "Destroyer guns and launchers fire and reload {0}% faster per level.", -0.1f, 6, 2, 3, (int)CommanderTech.ArmouredCitadels),
        new("Vertical Launch Cells", "Destroyers carry {0}% more missiles and rounds per level.", 0.2f, 6, 3, 3, (int)CommanderTech.DestroyerFireControl),
        new("Close-In Weapons", "Carrier guns and launchers fire and reload {0}% faster per level.", -0.1f, 6, 2, 3, (int)CommanderTech.ArmouredFlightDecks),
        new("Carrier Magazines", "Carriers carry {0}% more rounds and missiles per level.", 0.2f, 6, 3, 3, (int)CommanderTech.CloseInWeapons),
        new("Carrier Battle Group", "Carriers take 15% less damage from weapons, and every other ship of yours 10% less.", 0f, 6, 4, 1, (int)CommanderTech.CarrierMagazines, TechKind.Doctrine),
        new("Naval Aviators", "Your aircraft hit ships, ground units and buildings {0}% harder per level.", 0.08f, 6, 4, 3, (int)CommanderTech.CarrierBattleGroup),
        new("Mosquito Fleet", "Corvettes, frigates and patrol boats roll out of docks 50% faster and take 20% less damage.", 0f, 6, 5, 1, (int)CommanderTech.EscortGunnery, TechKind.Capstone),
        new("Shadow Fleet", "Your ships are seen by eye and by radar at 35% of the usual range, and enemy track sharing picks them up as close.", 0f, 6, 4, 1, (int)CommanderTech.NavalSearchRadar, TechKind.Doctrine),

        // NAVAL: the carrier's work for the ships within 2 km of it.
        new("Fleet Tender", "Your ships within 2 km of one of your carriers, the carriers too, slowly repair their hulls and are rearmed a little every few seconds. Never nuclear rounds.", 0f, 6, 4, 1, (int)CommanderTech.CarrierBattleGroup),
        new("Sea Base", "You can build within 2 km of your carriers as if they were a base, and blueprints there go up three times faster.", 0f, 6, 5, 1, (int)CommanderTech.FleetTender, TechKind.Capstone),
        new("Decoy Launchers", "Each missile fired at one of your ships within 2 km of one of your carriers has a {0}% chance per level to be decoyed and burst short. Not nuclear ones.", 0.15f, 6, 3, 3, (int)CommanderTech.CloseInWeapons),

        // NAVAL: Shadow Fleet's lines.
        new("Silent Running", "Your ships sail {0}% faster per level.", 0.05f, 6, 4, 3, (int)CommanderTech.ShadowFleet),
        new("Signature Reduction", "Your ships are seen by eye and by radar {0}% closer per level, and enemy track sharing picks them up as close.", -0.1f, 6, 4, 3, (int)CommanderTech.ShadowFleet),

        // NAVAL: the naval dock's own line.
        new("Slipways", "Ships roll out of docks {0}% faster per level.", -0.1f, 6, 1, 3, (int)CommanderTech.DamageControl),
        new("Naval Procurement", "Ships cost {0}% less per level.", -0.08f, 6, 2, 3, (int)CommanderTech.Slipways),
        new("Modular Docks", "New naval docks are built at level 2, their first upgrade already done.", 0f, 6, 3, 1, (int)CommanderTech.NavalProcurement),

        // ECONOMY: beside Fuel Efficiency.
        new("Munition Efficiency", "Ammunition bought for your bases costs {0}% less per level.", -0.13f, 3, 2, 3, (int)CommanderTech.RefineryOptimisation),

        // ECONOMY: transport runs, their cargo and the sling hook.
        new("Bulk Freight Contracts", "Transport runs cost {0}% less per level, aircraft and cargo together.", -0.05f, 3, 1, 3, (int)CommanderTech.QuartermasterLedgers),
        new("Lighter Cargo", "Cargo and slung loads weigh {0}% less on your transports per level.", -0.05f, 3, 2, 3, (int)CommanderTech.BulkFreightContracts),
        new("Insurance Policy", "A transport lost on a run pays back {0}% of its aircraft and undelivered cargo per level.", 0.05f, 3, 2, 3, (int)CommanderTech.BulkFreightContracts),
        new("Heavy Lift Rigging", "Hook helicopters lift vehicles the game keeps off a hook: up to 15 t at level 1, 30 t at level 2, and any ground vehicle at level 3. Never ballistic missile launchers.", 0f, 3, 3, 3, (int)CommanderTech.LighterCargo),

        // AIR: beside Lean-Burn Engines.
        new("Lightweight Fuel", "Aircraft fuel weighs {0}% less per level.", -0.1f, 2, 3, 3, (int)CommanderTech.LeanBurnEngines),
    };

    private static readonly AccessTools.FieldRef<TargetDetector, float> VisualRangeRef = AccessTools.FieldRefAccess<TargetDetector, float>("visualRange");
    private static readonly AccessTools.FieldRef<TargetDetector, float> MagnificationRef = AccessTools.FieldRefAccess<TargetDetector, float>("magnification");
    private static readonly AccessTools.FieldRef<PowerSupply, float> MaxChargeRef = AccessTools.FieldRefAccess<PowerSupply, float>("maxCharge");
    private static readonly AccessTools.FieldRef<GroundVehicle, NuclearOption.Jobs.PtrAllocation<NuclearOption.Jobs.GroundVehicleFields>> BuilderJobFields =
        AccessTools.FieldRefAccess<GroundVehicle, NuclearOption.Jobs.PtrAllocation<NuclearOption.Jobs.GroundVehicleFields>>("JobFields");

    private static readonly AccessTools.FieldRef<PowerSupply, float> ChargeRef = AccessTools.FieldRefAccess<PowerSupply, float>("charge");

    /// <summary>A tech's first level by tier, starter to capstone.</summary>
    private static readonly float[] TierPoints = { 60f, 120f, 240f, 360f, 480f, 720f };
    private static readonly float[] StrategicPoints = { 120f, 240f, 360f, 480f, 600f, 840f };

    /// <summary>The AI's research order: money and its radar SAMs first, then its army, then the bomb.
    /// Its starters go before it and its build's doctrine lines after the first <see cref="AiBuildAfter"/>.</summary>
    private static readonly CommanderTech[] AiResearchOrder =
    {
        CommanderTech.RefineryOptimisation,
        CommanderTech.LabAutomation,
        CommanderTech.FireControlNetworks,
        CommanderTech.RadarGuidedSams,
        CommanderTech.AssemblyLines,
        CommanderTech.MobileArtillery,
        CommanderTech.BallisticMissiles,
        CommanderTech.RocketArtillery,
        CommanderTech.CombatEngineers,
        CommanderTech.EngineerVehicles,
        CommanderTech.Prefabrication,
        CommanderTech.RadarCalibration,
        CommanderTech.SignalsIntelligence,
        CommanderTech.EnrichmentProgramme,
        CommanderTech.LeanUpkeep,
        CommanderTech.ResearchEfficiency,
        CommanderTech.StratolanceProgramme,
        CommanderTech.TacticalClearance,
        CommanderTech.AirframeContracts,
        CommanderTech.MunitionsContracts,
        CommanderTech.MarineTurbines,
        CommanderTech.FuelEfficiency,
        CommanderTech.MunitionEfficiency,
        CommanderTech.WarBonds,
        CommanderTech.PeerReview,
        CommanderTech.CounterBatteryRadar,
        CommanderTech.ArmouredCitadels,
        CommanderTech.StrategicClearance,
        CommanderTech.SatelliteReconnaissance,
        CommanderTech.NavalSearchRadar,
        CommanderTech.GunCameraBounties,
        CommanderTech.CapturedIntelligence,
        CommanderTech.SensorSuites,
        CommanderTech.PowerCells,
        CommanderTech.JammingArrays,
        CommanderTech.WidebandJamming,
        CommanderTech.AirDefenceMagazines,
        CommanderTech.ArtilleryMagazines,
        CommanderTech.AircraftMagazines,
        CommanderTech.CompositeAirframes,
        CommanderTech.EngineeringCorps,
        CommanderTech.FlakMagazines,
        CommanderTech.IrSamMagazines,
        CommanderTech.FocusingOptics,
        CommanderTech.CompositeArmour,
        CommanderTech.SpacedArmour,
        CommanderTech.RapidReloading,
        CommanderTech.BarrelCooling,
        CommanderTech.RapidLaunchRails,
        CommanderTech.BeamDirectors,
        CommanderTech.Autoloaders,
        CommanderTech.QuickChangeBarrels,
        CommanderTech.GasTurbines,
        CommanderTech.ArmouredGunCarriages,
        CommanderTech.ArmouredAaMounts,
        CommanderTech.HardenedSamHulls,
        CommanderTech.Supercapacitors,
        CommanderTech.UpratedEngines,
        CommanderTech.TankAmmoRacks,
        CommanderTech.ApcAmmoRacks,
        CommanderTech.ReinforcedAirframes,
        CommanderTech.ExpandedDispensers,
        CommanderTech.UpratedTurbines,
        CommanderTech.LongBurnMotors,
        CommanderTech.AgileSeekers,
        CommanderTech.CooledGunBarrels,
        CommanderTech.LeanBurnEngines,
        CommanderTech.StressedAirframes,
        CommanderTech.LowObservableCoatings,
        CommanderTech.PalletisedMunitions,
        CommanderTech.FuelBladders,
        CommanderTech.BulkFreightContracts,
        CommanderTech.LighterCargo,
        CommanderTech.InsurancePolicy,
        CommanderTech.HeavyLiftRigging,
        CommanderTech.LightweightFuel,
    };

    private readonly Dictionary<FactionHQ, ResearchState> research = new();
    private readonly HashSet<Unit> researchLabs = new();

    /// <summary>Counter-Battery Radar: each gun that hit a faction, until when it stays on that faction's contacts.</summary>
    private readonly Dictionary<(FactionHQ Hq, PersistentID Gun), float> batteryFixes = new();
    private readonly List<(FactionHQ Hq, PersistentID Gun)> batteryScratch = new();

    /// <summary>Each detector the sensor techs touched, and its own radar range, visual range and magnification.</summary>
    private readonly Dictionary<TargetDetector, (float Radar, float Visual, float Magnification)> boostedDetectors = new();

    /// <summary>Power Cells: each battery touched and its own capacity.</summary>
    private readonly Dictionary<PowerSupply, float> boostedBatteries = new();

    /// <summary>Engineer Vehicles: each repair vehicle touched and its own on-road and off-road top speeds.</summary>
    private readonly Dictionary<GroundVehicle, (float Onroad, float Offroad)> boostedBuilders = new();
    private readonly List<GroundVehicle> builderSpeedScratch = new();
    private readonly List<Object> sensorScratch = new();
    private float nextResearchTickAt;
    private float lastResearchTickAt = -1f;
    private Transform? radarStationDebris;
    private Material? radomeMaterial;

    private Material? radomeMastMaterial;

    private Mesh? radomeTowerBox;

    private BuildingDefinition? labPicture;

    private BuildingDefinition? labPictureSource;
    private float nextSignalsCheckAt;

    /// <summary>Research is on for this match: GC RTS Settings, on by default.</summary>
    internal static bool ResearchEnabled => CommanderSettings.ResearchEnabled;

    internal static string GetTechName(CommanderTech tech)
    {
        return Techs[(int)tech].Name;
    }

    internal static string GetTechEffect(CommanderTech tech)
    {
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, Techs[(int)tech].Effect, Mathf.RoundToInt(Mathf.Abs(Techs[(int)tech].Step) * 100f));
    }

    /// <summary>Levels the tech goes to: 3 for most that add a percentage, 5 for the deep ones, 1 for an unlock.</summary>
    internal static int GetTechMaxLevel(CommanderTech tech)
    {
        return Techs[(int)tech].Levels;
    }

    /// <summary>Levels of <paramref name="tech"/> <paramref name="hq"/> has researched.</summary>
    internal static int GetTechLevel(FactionHQ? hq, CommanderTech tech)
    {
        return ResearchEnabled
            && hq != null
            && Instance != null
            && Instance.research.TryGetValue(hq, out ResearchState state)
                ? state.Levels[(int)tech]
                : 0;
    }

    internal static bool IsTechMaxed(FactionHQ? hq, CommanderTech tech)
    {
        return GetTechLevel(hq, tech) >= GetTechMaxLevel(tech);
    }

    /// <summary>" 2/3" for a levelled tech, empty for an unlock.</summary>
    internal static string LevelSuffix(CommanderTech tech, int level)
    {
        int max = GetTechMaxLevel(tech);
        return max > 1 ? $" {level}/{max}" : string.Empty;
    }

    /// <summary>The tech that has to be done first, or -1 for a root. The research window lays its tree out from this.</summary>
    internal static int GetTechParent(CommanderTech tech)
    {
        return Techs[(int)tech].Parent;
    }

    /// <summary>The doctrine of another branch a synergy needs as well, or -1.</summary>
    internal static int GetTechAlso(CommanderTech tech)
    {
        return Techs[(int)tech].Also;
    }

    internal static TechKind GetTechKind(CommanderTech tech)
    {
        return Techs[(int)tech].Kind;
    }

    internal static int GetTechBranch(CommanderTech tech)
    {
        return Techs[(int)tech].Branch;
    }

    internal static int GetTechTier(CommanderTech tech)
    {
        return Techs[(int)tech].Tier;
    }

    /// <summary>Research points <paramref name="hq"/>'s next level of the tech takes: one lab makes one a second. Each level
    /// costs half the first more; Peer Review and Industrial Science take off, Nuclear Deterrence halves the clearances.</summary>
    internal static float GetTechCost(FactionHQ? hq, CommanderTech tech)
    {
        int level = Mathf.Min(GetTechLevel(hq, tech), GetTechMaxLevel(tech) - 1);
        bool strategic = GetTechBranch(tech) == 5 || tech is CommanderTech.RadarCalibration or CommanderTech.SignalsIntelligence or CommanderTech.SatelliteReconnaissance;
        bool clearance = tech is CommanderTech.TacticalClearance or CommanderTech.StrategicClearance;
        return (strategic ? StrategicPoints : TierPoints)[GetTechTier(tech)] * (1f + (0.5f * level))
            * GetResearchFactor(hq, CommanderTech.PeerReview)
            * If(hq, CommanderTech.IndustrialScience, 0.9f)
            * (clearance ? If(hq, CommanderTech.NuclearDeterrence, 0.5f) : 1f);
    }

    internal static string PointsLabel(float points)
    {
        return $"{points:0} RP";
    }

    /// <summary>At least one level: enough for what needs it.</summary>
    internal static bool HasTech(FactionHQ? hq, CommanderTech tech)
    {
        return GetTechLevel(hq, tech) > 0;
    }

    /// <summary>The enrichment plant waits on Tactical Clearance, or on nothing with research off.</summary>
    internal static bool EnrichmentUnlocked(FactionHQ? hq)
    {
        return !ResearchEnabled || HasTech(hq, CommanderTech.TacticalClearance);
    }

    /// <summary>The tech a vehicle or aircraft waits on, or null.</summary>
    internal static CommanderTech? GetRequiredTech(UnitDefinition definition)
    {
        return definition.unitName switch
        {
            "MSV Ballistic Missile Launcher" or "MSV Nuclear Ballistic Missile Launcher"
                or "HLT TBM Launcher" or "HLT Nuclear TBM Launcher" => CommanderTech.BallisticMissiles,
            "HLT Mobile Artillery" => CommanderTech.MobileArtillery,
            "MSV MLRS" => CommanderTech.RocketArtillery,
            "HLT Fire Control" or "MSV Fire Control" => CommanderTech.FireControlNetworks,
            "T9K41 Boltstrike" or "Boltstrike RAM45 Launcher" => CommanderTech.RadarGuidedSams,
            "MSV R9 Stratolance Launcher" or "StratoLance R9 Launcher" => CommanderTech.StratolanceProgramme,
            _ => null,
        };
    }

    /// <summary>True while <paramref name="hq"/> still has to research <paramref name="tech"/>.
    /// Never with research off or in a draft, where nothing is researched.</summary>
    internal static bool IsTechLocked(FactionHQ? hq, CommanderTech tech)
    {
        return ResearchEnabled && !CommanderDraftService.IsDraftMission && !HasTech(hq, tech);
    }

    /// <summary>True while <paramref name="hq"/> still has to research the tech <paramref name="definition"/> needs.</summary>
    internal static bool IsResearchLocked(FactionHQ? hq, UnitDefinition definition)
    {
        return GetRequiredTech(definition) is CommanderTech tech && IsTechLocked(hq, tech);
    }

    /// <summary>True while a unit in a cargo load, which the game stores by its jsonKey, is not
    /// researched by <paramref name="hq"/> or is banned for the match.</summary>
    internal static bool IsCargoLocked(FactionHQ? hq, string? key)
    {
        return Instance != null
            && !string.IsNullOrEmpty(key)
            && Encyclopedia.Lookup.TryGetValue(key!, out UnitDefinition? unit)
            && unit != null
            && (CommanderUnitBanService.IsBanned(unit) || IsResearchLocked(hq, unit));
    }

    /// <summary>The first unit aboard <paramref name="loadout"/> that is banned or that <paramref name="hq"/> has not researched, or null.</summary>
    internal static UnitDefinition? FindLockedCargo(FactionHQ? hq, NuclearOption.SavedMission.Loadout loadout)
    {
        foreach (NuclearOption.SavedMission.Loadout.Mount mount in loadout.mounts)
        {
            if (mount.CargoLoad?.CarriedUnits is not List<string> units)
            {
                continue;
            }

            foreach (string key in units)
            {
                if (IsCargoLocked(hq, key))
                {
                    return Encyclopedia.Lookup[key];
                }
            }
        }

        return null;
    }

    /// <summary>What <paramref name="hq"/> pays for a new building, after War Bonds.</summary>
    internal static float BuildPriceFor(FactionHQ? hq, float cost)
    {
        return cost * GetResearchFactor(hq, CommanderTech.WarBonds) * If(hq, CommanderTech.WarEconomy, 0.9f)
            * HiredPriceFactor(hq, HiredTrait.Engineer);
    }

    /// <summary>A jamming pod.</summary>
    internal static bool IsJammerMount(WeaponMount? mount)
    {
        return mount != null
            && (mount.info?.jammer == true || mount.prefab?.GetComponentInChildren<JammingPod>(true) != null);
    }

    /// <summary>Host, from the <c>Unit.RecordDamage</c> postfix: with Counter-Battery Radar, the enemy
    /// gun that hit <paramref name="unit"/> goes on its owner's contact list for <see cref="CounterBatterySeconds"/>.</summary>
    internal static void NotifyDamaged(Unit? unit, PersistentID by)
    {
        FactionHQ? hq = unit == null ? null : unit.NetworkHQ;
        if (Instance == null
            || hq == null
            || !hq.IsServer
            || !(HasTech(hq, CommanderTech.CounterBatteryRadar) || HasTech(hq, CommanderTech.DeepBattle))
            || !by.TryGetUnit(out Unit gun)
            || gun == null
            || gun.disabled
            || ReferenceEquals(gun.NetworkHQ, hq)
            || gun.definition is not VehicleDefinition { vehicleType: VehicleType.ART })
        {
            return;
        }

        Instance.batteryFixes[(hq, by)] = Time.time + CounterBatterySeconds;
    }

    /// <summary>Host: keeps <paramref name="id"/> on <paramref name="hq"/>'s contacts for <paramref name="seconds"/>, like a Counter-Battery fix.</summary>
    internal static void HoldContact(FactionHQ hq, PersistentID id, float seconds)
    {
        if (Instance != null && seconds > 0f)
        {
            Instance.batteryFixes[(hq, id)] = Time.time + seconds;
        }
    }

    /// <summary>Host: banks <paramref name="points"/> research points in <paramref name="hq"/>'s pool.</summary>
    internal static void AddResearchPoints(FactionHQ hq, float points)
    {
        if (Instance != null && Instance.research.TryGetValue(hq, out ResearchState state))
        {
            state.Points += points;
        }
    }

    /// <summary>The tech's factor at <paramref name="hq"/>'s level: 1 plus a step a level.</summary>
    internal static float GetResearchFactor(FactionHQ? hq, CommanderTech tech)
    {
        return 1f + (Techs[(int)tech].Step * GetTechLevel(hq, tech));
    }

    /// <summary>Host, from the <c>Unit.Jam</c> prefix: how much harder <paramref name="jammer"/>'s side jams.</summary>
    internal static float JamFactor(Unit? jammer)
    {
        FactionHQ? hq = jammer == null ? null : jammer.NetworkHQ;
        return GetResearchFactor(hq, CommanderTech.JammingArrays)
            * If(hq, CommanderTech.SignalsDoctrine, 1.15f)
            * If(hq, CommanderTech.ElectronicWarfare, 1.25f)
            * GetResearchFactor(hq, CommanderTech.DirectionalJammers);
    }

    /// <summary>Labs <paramref name="hq"/> holds that are still standing.</summary>
    internal static int CountResearchLabs(FactionHQ? hq)
    {
        int count = 0;
        if (hq == null || Instance == null)
        {
            return 0;
        }

        foreach (Unit lab in Instance.researchLabs)
        {
            if (lab != null && !lab.disabled && lab.NetworkHQ == hq)
            {
                count++;
            }
        }

        return count;
    }

    internal static bool IsResearchLab(Unit? unit)
    {
        return unit != null && Instance != null && Instance.researchLabs.Contains(unit);
    }

    /// <summary>Banked research points <paramref name="hq"/> holds.</summary>
    internal static float GetResearchPoints(FactionHQ? hq)
    {
        return hq != null && Instance != null && Instance.research.TryGetValue(hq, out ResearchState state) ? state.Points : 0f;
    }

    /// <summary>Points a second <paramref name="hq"/>'s labs make, and the most the pool pours into research.</summary>
    internal static void GetResearchRates(FactionHQ? hq, out float made, out float flow)
    {
        GetResearchRates(hq, CountResearchLabs(hq), out made, out flow);
    }

    /// <summary>
    /// <paramref name="tech"/> as <paramref name="hq"/> has it queued, or false. A guest runs the
    /// host's last figure on at the host's last rate between syncs.
    /// </summary>
    internal static bool TryGetResearchProject(FactionHQ? hq, CommanderTech tech, out float progress, out float rate, out int priority)
    {
        progress = 0f;
        rate = 0f;
        priority = 1;
        if (hq == null || Instance == null || !Instance.research.TryGetValue(hq, out ResearchState state))
        {
            return false;
        }

        ResearchProject? project = state.Projects.Find(p => p.Tech == (int)tech);
        if (project == null)
        {
            return false;
        }

        float worked = project.Progress + (CommanderNetwork.IsGuest ? project.Rate * (Time.time - state.ReceivedAt) : 0f);
        progress = Mathf.Clamp01(worked / GetTechCost(hq, tech));
        rate = project.Rate;
        priority = project.Priority;
        return true;
    }

    /// <summary>The techs <paramref name="hq"/> has queued, in the order they were queued.</summary>
    internal static List<CommanderTech> GetResearchQueue(FactionHQ? hq)
    {
        List<CommanderTech> queue = new();
        if (hq != null && Instance != null && Instance.research.TryGetValue(hq, out ResearchState state))
        {
            foreach (ResearchProject project in state.Projects)
            {
                queue.Add((CommanderTech)project.Tech);
            }
        }

        return queue;
    }

    /// <summary>True once what <paramref name="tech"/> needs is done (the tech before it, a synergy's
    /// other doctrine, and its branch's depth), so it takes points.</summary>
    internal static bool IsTechUnlocked(FactionHQ? hq, CommanderTech tech)
    {
        int parent = GetTechParent(tech);
        int also = GetTechAlso(tech);
        return (parent < 0 || HasTech(hq, (CommanderTech)parent))
            && (also < 0 || HasTech(hq, (CommanderTech)also))
            && GetBranchLevels(hq, GetTechBranch(tech)) >= GetDepthRequired(tech);
    }

    /// <summary>Why <paramref name="hq"/> cannot queue <paramref name="tech"/> now, or empty when it can.</summary>
    internal static string GetResearchBlock(FactionHQ? hq, CommanderTech tech)
    {
        if (hq == null || Instance == null)
        {
            return "No faction HQ.";
        }

        if (!ResearchEnabled)
        {
            return "Research is off for this match.";
        }

        if (IsTechMaxed(hq, tech))
        {
            return "Researched.";
        }

        if (CountResearchLabs(hq) == 0)
        {
            return "No research lab. Build one first.";
        }

        return TryGetResearchProject(hq, tech, out _, out _, out _) ? "Queued." : GetDoctrineBlock(hq, tech);
    }

    /// <summary>The RESEARCH button: queues it, and whatever it needs first, here or on the host.</summary>
    internal void StartResearch(CommanderTech tech, bool allLevels = false)
    {
        if (CommanderNetwork.Forward("research.start", CommanderNetwork.Num((int)tech), CommanderNetwork.Num(allLevels ? 1 : 0)))
        {
            StatusText = CommanderNetwork.HostHasMod ? $"Queuing {GetTechName(tech)}." : CommanderNetwork.HostMissingReason;
            CommanderUiSounds.Say(CommanderUiSound.Produce);
            return;
        }

        if (CommanderGameAccess.GetLocalHq() is FactionHQ hq)
        {
            CommanderUiSounds.Say(TryStartResearch(hq, tech, allLevels) ? CommanderUiSound.Produce : CommanderUiSound.Denied);
        }
    }

    internal void CancelResearch(CommanderTech tech)
    {
        CommanderUiSounds.Say(CommanderUiSound.Cancel);
        if (CommanderNetwork.Forward("research.cancel", CommanderNetwork.Num((int)tech)))
        {
            StatusText = CommanderNetwork.HostHasMod ? "Cancelling research." : CommanderNetwork.HostMissingReason;
            return;
        }

        if (CommanderGameAccess.GetLocalHq() is FactionHQ hq)
        {
            CancelResearch(hq, tech);
        }
    }

    /// <summary>Steps the tech's priority on: LOW, NORMAL, HIGH, LOW.</summary>
    internal void CycleResearchPriority(CommanderTech tech)
    {
        if (CommanderNetwork.Forward("research.priority", CommanderNetwork.Num((int)tech)))
        {
            return;
        }

        if (CommanderGameAccess.GetLocalHq() is FactionHQ hq)
        {
            CycleResearchPriority(hq, tech);
        }
    }

    /// <summary>
    /// Capture with Captured Intelligence: one level of a random tech the loser is ahead in
    /// changes hands. Host only, from <see cref="CommanderCaptureSpoils.HandOver"/>.
    /// </summary>
    internal void StealResearch(FactionHQ winner, FactionHQ loser)
    {
        if (!HasTech(winner, CommanderTech.CapturedIntelligence)
            || HasTech(loser, CommanderTech.SecondStrike)
            || !research.TryGetValue(loser, out ResearchState lost))
        {
            return;
        }

        ResearchState state = GetResearchState(winner);
        List<int> open = new();
        for (int i = 0; i < TechCount; i++)
        {
            // Never a doctrine (or what stands on one) the winner may not follow.
            if (lost.Levels[i] > state.Levels[i] && GetDoctrineBlock(winner, (CommanderTech)i).Length == 0)
            {
                open.Add(i);
            }
        }

        if (open.Count == 0)
        {
            return;
        }

        int stolen = open[Random.Range(0, open.Count)];
        ResearchProject? project = state.Projects.Find(p => p.Tech == stolen);
        if (project != null)
        {
            state.Points += project.Progress;
            state.Projects.Remove(project);
        }

        CompleteTech(winner, state, (CommanderTech)stolen, $"Captured intelligence: {GetTechName((CommanderTech)stolen)}{LevelSuffix((CommanderTech)stolen, state.Levels[stolen] + 1)} taken from the enemy.");
        TellFaction(loser, $"The enemy captured our {GetTechName((CommanderTech)stolen)} research.");
    }

    /// <summary>The rates for <paramref name="labs"/> labs, after Lab Automation and Research Efficiency.</summary>
    private static void GetResearchRates(FactionHQ? hq, int labs, out float made, out float flow)
    {
        made = labs * PointsPerLabSecond * GetResearchFactor(hq, CommanderTech.LabAutomation)
            * GetResearchFactor(hq, CommanderTech.NightShifts);
        flow = (FlowPerSecond + (labs * FlowPerLabSecond)) * GetResearchFactor(hq, CommanderTech.ResearchEfficiency)
            * If(hq, CommanderTech.IndustrialScience, 1.25f)
            * GetResearchFactor(hq, CommanderTech.ResearchGrants);
    }

    /// <summary>Radar range: every radar tech together, halved while an enemy's Blackout is on.</summary>
    private static float RadarFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.RadarCalibration)
            * GetResearchFactor(hq, CommanderTech.SignalsIntelligence)
            * GetResearchFactor(hq, CommanderTech.SensorSuites)
            * GetResearchFactor(hq, CommanderTech.EarlyWarningPickets)
            * If(hq, CommanderTech.IntegratedAirDefence, 1.1f)
            * If(hq, CommanderTech.SignalsDoctrine, 1.15f)
            * GetResearchFactor(hq, CommanderTech.TrackFusion)
            * If(hq, CommanderTech.IadsLink, 1.25f)
            * (IsBlackedOut(hq) ? BlackoutRadarFactor : 1f);
    }

    private static void TellFaction(FactionHQ hq, string text)
    {
        NetworkSceneSingleton<MessageManager>.i?.RpcHQMessage(hq, text);
    }

    private static void NotifyResearch(FactionHQ hq, string text)
    {
        CommanderPlugin.Log.LogInfo($"Research ({hq.faction?.name}): {text}");
        TellFaction(hq, text);
    }

    private static void CompleteTech(FactionHQ hq, ResearchState state, CommanderTech tech, string message)
    {
        state.Levels[(int)tech]++;
        NotifyResearch(hq, message);
        if (tech == CommanderTech.TacticalClearance || tech == CommanderTech.StrategicClearance)
        {
            CommanderEscalationPatches.OnClearanceResearched(hq, tech == CommanderTech.StrategicClearance);
        }
    }

    /// <summary>
    /// The labs' points into the pool, then the pool into the unlocked queued techs, split by
    /// priority and capped by the flow. A share a tech cannot take stays in the pool.
    /// </summary>
    private static void WorkResearch(FactionHQ hq, ResearchState state, int labs, float elapsed)
    {
        GetResearchRates(hq, labs, out float made, out float rate);
        state.Points += made * elapsed;
        float weights = 0f;
        foreach (ResearchProject project in state.Projects)
        {
            project.Rate = 0f;
            weights += IsTechUnlocked(hq, (CommanderTech)project.Tech) ? PriorityWeights[project.Priority] : 0f;
        }

        if (weights <= 0f || elapsed <= 0f)
        {
            return;
        }

        float flow = Mathf.Min(state.Points, rate * elapsed);
        List<CommanderTech> finished = new();
        foreach (ResearchProject project in state.Projects)
        {
            CommanderTech tech = (CommanderTech)project.Tech;
            if (!IsTechUnlocked(hq, tech))
            {
                continue;
            }

            float cost = GetTechCost(hq, tech);
            float take = Mathf.Min(flow * PriorityWeights[project.Priority] / weights, cost - project.Progress);
            project.Progress += take;
            project.Rate = take / elapsed;
            state.Points -= take;
            if (project.Progress >= cost - 0.001f)
            {
                finished.Add(tech);
            }
        }

        foreach (CommanderTech tech in finished)
        {
            FinishProject(hq, state, state.Projects.Find(p => p.Tech == (int)tech), $"Research complete: {GetTechName(tech)}{LevelSuffix(tech, state.Levels[(int)tech] + 1)}. {GetTechEffect(tech)}");
        }
    }

    /// <summary>Takes a done project off the queue and completes its level; one queued for every level goes back on for the next.</summary>
    private static void FinishProject(FactionHQ hq, ResearchState state, ResearchProject project, string message)
    {
        state.Projects.Remove(project);
        CompleteTech(hq, state, (CommanderTech)project.Tech, message);
        if (project.AllLevels && !IsTechMaxed(hq, (CommanderTech)project.Tech))
        {
            state.Projects.Add(new ResearchProject { Tech = project.Tech, Priority = project.Priority, AllLevels = true });
        }
    }

    /// <summary>Satellite Reconnaissance: every <see cref="SatellitePassSeconds"/>, every enemy
    /// building goes on the faction's contacts. Fog keeps a building drawn once it has been seen.</summary>
    private static void PassSatellite(FactionHQ hq, ResearchState state)
    {
        if (Time.time < state.NextSatellitePassAt)
        {
            return;
        }

        state.NextSatellitePassAt = Time.time + (HasTech(hq, CommanderTech.ReconnaissanceDoctrine) ? ReconSatellitePassSeconds : SatellitePassSeconds);
        foreach (FactionHQ other in FactionRegistry.GetAllHQs())
        {
            if (other == null || ReferenceEquals(other, hq) || other.factionUnits == null)
            {
                continue;
            }

            foreach (PersistentID id in other.factionUnits)
            {
                if (id.TryGetUnit(out Unit unit) && unit is Building && !unit.disabled)
                {
                    hq.RpcUpdateTrackingInfo(id);
                }
            }
        }
    }

    private ResearchState GetResearchState(FactionHQ hq)
    {
        if (!research.TryGetValue(hq, out ResearchState state))
        {
            state = new ResearchState();
            research[hq] = state;
        }

        return state;
    }

    /// <summary>Queues <paramref name="tech"/>, after whatever it needs that is not done or queued.</summary>
    private bool TryStartResearch(FactionHQ hq, CommanderTech tech, bool allLevels = false)
    {
        ResearchState state = GetResearchState(hq);
        if (allLevels && GetTechMaxLevel(tech) > 1 && state.Projects.Find(p => p.Tech == (int)tech) is ResearchProject queued)
        {
            queued.AllLevels = true;
            StatusText = $"Queued every level of {GetTechName(tech)}.";
            return true;
        }

        string block = GetResearchBlock(hq, tech);
        if (block.Length > 0)
        {
            StatusText = block;
            return false;
        }

        if (GetTechKind(tech) == TechKind.Starter && !state.FoundingUsed && !HasTech(hq, tech))
        {
            state.FoundingUsed = true;
            CompleteTech(hq, state, tech, $"Founding pick: {GetTechName(tech)}, free. {GetTechEffect(tech)}");
            StatusText = $"{GetTechName(tech)} is your founding pick: researched at once, free.";
            return true;
        }

        foreach (int need in new[] { GetTechParent(tech), GetTechAlso(tech) })
        {
            if (need >= 0 && !HasTech(hq, (CommanderTech)need) && GetResearchBlock(hq, (CommanderTech)need).Length == 0)
            {
                TryStartResearch(hq, (CommanderTech)need);
            }
        }

        bool every = allLevels && GetTechMaxLevel(tech) > 1;
        state.Projects.Add(new ResearchProject { Tech = (int)tech, AllLevels = every });
        StatusText = every ? $"Queued every level of {GetTechName(tech)}." : $"Queued {GetTechName(tech)}.";
        CommanderPlugin.Log.LogInfo($"Research ({hq.faction?.name}): queued {GetTechName(tech)}.");
        return true;
    }

    /// <summary>Takes the tech off the queue, with everything queued after it that still waits on it; their points go back to the pool.</summary>
    private void CancelResearch(FactionHQ hq, CommanderTech tech)
    {
        if (!research.TryGetValue(hq, out ResearchState state))
        {
            return;
        }

        ResearchProject? project = state.Projects.Find(p => p.Tech == (int)tech);
        if (project == null)
        {
            return;
        }

        state.Points += project.Progress;
        state.Projects.Remove(project);
        foreach (ResearchProject child in state.Projects.FindAll(p => !HasTech(hq, tech)
            && (GetTechParent((CommanderTech)p.Tech) == (int)tech || GetTechAlso((CommanderTech)p.Tech) == (int)tech)))
        {
            CancelResearch(hq, (CommanderTech)child.Tech);
        }

        StatusText = $"{GetTechName(tech)} cancelled. Its points are back in the pool.";
    }

    private void CycleResearchPriority(FactionHQ hq, CommanderTech tech)
    {
        if (research.TryGetValue(hq, out ResearchState state) && state.Projects.Find(p => p.Tech == (int)tech) is ResearchProject project)
        {
            project.Priority = (project.Priority + 1) % PriorityWeights.Length;
        }
    }

    /// <summary>Host only: works every faction's research on, and lets each AI commander queue its next.</summary>
    private void TickResearch()
    {
        // Every peer: a guest flies its own aircraft, so its batteries are its own to grow.
        if (ResearchEnabled)
        {
            TickTechEffects();
        }

        if (!CommanderNetwork.IsGuest)
        {
            TickDecoys();
        }

        if (CommanderNetwork.IsGuest || !ResearchEnabled || !CommanderScheduler.IsDue(ref nextResearchTickAt, ResearchTickSeconds))
        {
            return;
        }

        // Scaled time, so a pause holds research and 2x/4x speeds it like a build. Capped so a long
        // hitch or a mission load does not make a heap of points in one tick.
        float elapsed = lastResearchTickAt < 0f ? 0f : Mathf.Min(Time.time - lastResearchTickAt, 5f);
        lastResearchTickAt = Time.time;
        FactionHQ? localHq = CommanderGameAccess.GetLocalHq();
        bool aiResearch = !CommanderDraftService.IsDraftMission
            && CommanderEnemyCommanderService.EffectiveMode != CommanderEnemyCommanderService.ModeOff;
        foreach (FactionHQ hq in FactionRegistry.GetAllHQs())
        {
            if (hq == null)
            {
                continue;
            }

            // A test map starts with every tech at its top level.
            if (CommanderMapSettings.Sandbox)
            {
                int[] levels = GetResearchState(hq).Levels;
                for (int i = 0; i < levels.Length; i++)
                {
                    levels[i] = GetTechMaxLevel((CommanderTech)i);
                }
            }

            int labs = CountResearchLabs(hq);
            if (labs > 0 || research.ContainsKey(hq))
            {
                QueueDepthFillers(hq, GetResearchState(hq));
                WorkResearch(hq, GetResearchState(hq), labs, elapsed);
            }

            if (aiResearch && labs > 0 && CommanderEnemyCommanderService.IsAiFaction(hq, localHq))
            {
                PickAiResearch(hq);
            }

            if (HasTech(hq, CommanderTech.SatelliteReconnaissance))
            {
                PassSatellite(hq, GetResearchState(hq));
            }

            if (research.TryGetValue(hq, out ResearchState doctrines))
            {
                TickDoctrines(hq, doctrines);
                if (aiResearch && CommanderEnemyCommanderService.IsAiFaction(hq, localHq))
                {
                    UseAiAbilities(hq);
                }
            }
        }

        RefreshBatteryFixes();
        RollDecoys();
    }

    /// <summary>Counter-Battery Radar: re-stamps every fixed gun, so it stays live past the game's 4 s contact window.</summary>
    private void RefreshBatteryFixes()
    {
        batteryScratch.Clear();
        batteryScratch.AddRange(batteryFixes.Keys);
        foreach ((FactionHQ Hq, PersistentID Gun) key in batteryScratch)
        {
            if (key.Hq == null
                || Time.time > batteryFixes[key]
                || !key.Gun.TryGetUnit(out Unit gun)
                || gun == null
                || gun.disabled)
            {
                batteryFixes.Remove(key);
                continue;
            }

            key.Hq.RpcUpdateTrackingInfo(key.Gun);
        }
    }

    /// <summary>
    /// Engineer Vehicles on every repair vehicle, Gas Turbines on tanks and Uprated Engines on APCs: its top speeds, and the copy the game's drive job
    /// took of them when it spawned. Each one's own speeds are kept, so one that changes hands goes back.
    /// </summary>
    private void PruneBuilderSpeeds()
    {
        builderSpeedScratch.Clear();
        builderSpeedScratch.AddRange(boostedBuilders.Keys);
        foreach (GroundVehicle gone in builderSpeedScratch)
        {
            if (gone == null)
            {
                boostedBuilders.Remove(gone!);
            }
        }
    }

    private void ApplyBuilderSpeed(GroundVehicle vehicle)
    {
        if (vehicle.disabled || SpeedFactor(vehicle) is not float factor)
        {
            return;
        }

        if (!boostedBuilders.TryGetValue(vehicle, out (float Onroad, float Offroad) own))
        {
            if (factor == 1f)
            {
                return;
            }

            own = (TopSpeedOnroad(vehicle), TopSpeedOffroad(vehicle));
            boostedBuilders[vehicle] = own;
        }

        float onroad = own.Onroad * factor;
        float offroad = own.Offroad * factor;
        if (Mathf.Approximately(onroad, TopSpeedOnroad(vehicle)))
        {
            return;
        }

        TopSpeedOnroad(vehicle) = onroad;
        TopSpeedOffroad(vehicle) = offroad;
        if (BuilderJobFields(vehicle).IsCreated)
        {
            ref NuclearOption.Jobs.GroundVehicleFields fields = ref BuilderJobFields(vehicle).Ref();
            fields.topSpeedOnroad = onroad;
            fields.topSpeedOffroad = offroad;
        }
    }

    /// <summary>
    /// The sensor techs on every detector and battery: radar range from Radar Calibration, Signals
    /// Intelligence and Sensor Suites, visual range from Sensor Suites, battery capacity from Power
    /// Cells. Each one's own figures are kept, so a unit that changes hands goes back to them. A
    /// radar's signal is linear in its <c>maxRange</c>, so that is all it takes.
    /// </summary>
    private void PruneSensors()
    {
        sensorScratch.Clear();
        sensorScratch.AddRange(boostedDetectors.Keys);
        sensorScratch.AddRange(boostedBatteries.Keys);
        foreach (Object gone in sensorScratch)
        {
            if (gone is TargetDetector detector && detector == null)
            {
                boostedDetectors.Remove(detector!);
            }
            else if (gone is PowerSupply supply && supply == null)
            {
                boostedBatteries.Remove(supply!);
            }
        }
    }

    private void ApplySensors(Unit unit)
    {
        unit.GetComponentsInChildren(true, detectorParts);
        foreach (TargetDetector detector in detectorParts)
        {
            Unit owner = detector.GetAttachedUnit();
            FactionHQ? hq = owner != null ? owner.NetworkHQ : null;
            float radar = RadarFactor(hq) * (owner is Ship ? GetResearchFactor(hq, CommanderTech.NavalSearchRadar) : 1f);
            float visual = VisualFactor(hq, owner);
            if (!boostedDetectors.TryGetValue(detector, out (float Radar, float Visual, float Magnification) own))
            {
                if (radar == 1f && visual == 1f)
                {
                    continue;
                }

                own = (detector is Radar r ? r.RadarParameters.maxRange : 0f, VisualRangeRef(detector), MagnificationRef(detector));
                boostedDetectors[detector] = own;
            }

            if (detector is Radar boosted)
            {
                boosted.RadarParameters.maxRange = own.Radar * radar;
            }

            VisualRangeRef(detector) = own.Visual * visual;
            MagnificationRef(detector) = own.Magnification * visual;
        }

        unit.GetComponentsInChildren(true, supplyParts);
        foreach (PowerSupply supply in supplyParts)
        {
            Unit owner = supply.GetComponentInParent<Unit>();
            float factor = owner == null ? 1f : BatteryFactor(owner);
            if (!boostedBatteries.TryGetValue(supply, out float own))
            {
                if (factor == 1f)
                {
                    continue;
                }

                own = MaxChargeRef(supply);
                boostedBatteries[supply] = own;
            }

            float max = own * factor;
            float was = MaxChargeRef(supply);
            if (Mathf.Approximately(max, was))
            {
                continue;
            }

            // A full battery stays full; the game refills the rest from the engines.
            float charge = ChargeRef(supply);
            MaxChargeRef(supply) = max;
            ChargeRef(supply) = charge >= was - 0.01f ? max : Mathf.Min(charge, max);
        }
    }

    /// <summary>
    /// A queued doctrine or capstone whose branch is not deep enough yet: queues the cheapest
    /// open techs of that branch below it until the queued levels cover the depth. The queue
    /// holds one level of a tech, so a levelled tech is queued again once its level is done.
    /// Never the nuclear clearances, and never a starter while the free founding pick is open.
    /// </summary>
    private void QueueDepthFillers(FactionHQ hq, ResearchState state)
    {
        for (int p = 0; p < state.Projects.Count; p++)
        {
            CommanderTech target = (CommanderTech)state.Projects[p].Tech;
            int branch = GetTechBranch(target);
            int tier = GetTechTier(target);
            int queued = state.Projects.FindAll(q => GetTechBranch((CommanderTech)q.Tech) == branch && GetTechTier((CommanderTech)q.Tech) < tier).Count;
            int missing = GetDepthRequired(target) - GetBranchLevels(hq, branch) - queued;
            while (missing > 0)
            {
                CommanderTech? best = null;
                for (int i = 0; i < TechCount; i++)
                {
                    CommanderTech tech = (CommanderTech)i;
                    TechKind kind = GetTechKind(tech);
                    if (GetTechBranch(tech) == branch
                        && GetTechTier(tech) < tier
                        && kind is not (TechKind.Doctrine or TechKind.Capstone)
                        && !(kind == TechKind.Starter && IsFoundingPickOpen(hq))
                        && tech is not (CommanderTech.TacticalClearance or CommanderTech.StrategicClearance)
                        && IsTechUnlocked(hq, tech)
                        && GetResearchBlock(hq, tech).Length == 0
                        && (best == null || GetTechCost(hq, tech) < GetTechCost(hq, best.Value)))
                    {
                        best = tech;
                    }
                }

                if (best == null)
                {
                    break;
                }

                string status = StatusText;
                TryStartResearch(hq, best.Value);
                StatusText = status;
                missing--;
            }
        }
    }

    /// <summary>Keeps <see cref="AiQueuedTechs"/> techs queued, the next ones of its order (see <see cref="GetAiOrder"/>):
    /// a first level of everything before any second. A tech its branch is not deep enough for yet waits its turn.
    /// First, one more slot goes to what its plan needs (<see cref="AiPlanNeeds"/>), at HIGH.</summary>
    private void PickAiResearch(FactionHQ hq)
    {
        ResearchState state = GetResearchState(hq);
        CommanderEnemyCommanderService.EnemyPlan plan = CommanderEnemyCommanderService.GetPlan(hq);
        foreach (CommanderTech need in GetAiNeeds(hq, plan))
        {
            if (state.Projects.Exists(p => p.Priority == PriorityWeights.Length - 1) || state.Projects.Count > AiQueuedTechs)
            {
                break;
            }

            if (!HasTech(hq, need)
                && GetBranchLevels(hq, GetTechBranch(need)) >= GetDepthRequired(need)
                && GetResearchBlock(hq, need).Length == 0)
            {
                string status = StatusText;
                TryStartResearch(hq, need);
                StatusText = status;
                if (state.Projects.Find(p => p.Tech == (int)need) is ResearchProject project)
                {
                    project.Priority = PriorityWeights.Length - 1;
                    CommanderPlugin.Log.LogInfo($"Research ({hq.faction?.name}): {CommanderEnemyCommanderService.GetPlanLabel(plan)} needs {GetTechName(need)}, at HIGH.");
                }
            }
        }

        List<CommanderTech> order = GetAiOrder(hq, state);
        for (int i = 0; i < order.Count * 2 && state.Projects.Count < AiQueuedTechs; i++)
        {
            CommanderTech tech = order[i % order.Count];
            if ((i >= order.Count || !HasTech(hq, tech))
                && GetBranchLevels(hq, GetTechBranch(tech)) >= GetDepthRequired(tech)
                && GetResearchBlock(hq, tech).Length == 0)
            {
                string status = StatusText;
                TryStartResearch(hq, tech);
                StatusText = status;
            }
        }
    }

    /// <summary>
    /// An AI commander's labs, beside its home base (any held land base where there is none): one as soon as its home income stands (its rung
    /// sits right after it), a second at <see cref="EnemySecondLabIncome"/>. The price,
    /// 0 when the rung is closed, so the reserve and the build ask the same question.
    /// </summary>
    private float GetEnemyLabCost(FactionHQ hq, out BuildingDefinition? lab, out GlobalPosition anchor)
    {
        lab = null;
        anchor = default;

        // A hired base commander does no research: research is the player's call.
        if (!ResearchEnabled || CommanderBaseScope.Active)
        {
            return 0f;
        }

        float income = GetIncomePerMinute(hq);
        int wanted = income >= EnemySecondLabIncome ? 2 : 1;
        if (CountResearchLabs(hq) + CountBlueprints(hq, CommanderBuildKind.ResearchLab) >= wanted)
        {
            return 0f;
        }

        // Champions has no home base: any land base it holds that is not being taken.
        Airbase? home = CommanderVictoryService.TryGetHomeBase(hq, out Airbase duelHome) && CommanderGameAccess.IsLandBase(duelHome) ? duelHome : null;
        foreach (Airbase airbase in hq.GetAirbases())
        {
            if (home == null && airbase != null && !airbase.disabled && CommanderGameAccess.IsLandBase(airbase) && !CommanderCaptureService.IsBeingCaptured(airbase))
            {
                home = airbase;
            }
        }

        if (home == null)
        {
            return 0f;
        }

        lab = ResolveDefinition(CommanderBuildKind.ResearchLab);
        anchor = home.center.GlobalPosition();
        return lab == null ? 0f : ResearchLabBuildCost;
    }

    private bool TryBuildEnemyLab(FactionHQ hq)
    {
        float cost = GetEnemyLabCost(hq, out BuildingDefinition? lab, out GlobalPosition anchor);
        return cost > 0f
            && TryFindSiteNear(hq, lab!, anchor, out GlobalPosition site)
            && QueueEnemyBlueprint(hq, CommanderBuildKind.ResearchLab, lab!, null, site, cost, BuildLabel(CommanderBuildKind.ResearchLab));
    }

    private Unit? SpawnResearchLab(FactionHQ hq, GlobalPosition position, Quaternion rotation)
    {
        Unit? lab = SpawnBuilding(hq, position, ResolveDefinition(CommanderBuildKind.ResearchLab), "Research Lab", facing: rotation);
        if (lab != null)
        {
            researchLabs.Add(lab);
            AddRadome(lab.transform);
        }

        return lab;
    }

    /// <summary>
    /// What the BUILD card, the placement ghost and a blueprint picture for <paramref name="kind"/>:
    /// <paramref name="definition"/> itself, except a lab, which is drawn with its dome and tower.
    /// </summary>
    private BuildingDefinition? GetPictureDefinition(CommanderBuildKind kind, BuildingDefinition? definition)
    {
        if (kind != CommanderBuildKind.ResearchLab || definition == null || definition.unitPrefab == null)
        {
            return definition;
        }

        if (labPicture != null && labPicture.unitPrefab != null && labPictureSource == definition)
        {
            return labPicture;
        }

        // A copy of the definition whose prefab is an inactive copy of the hall with the dome on.
        // Under an inactive parent nothing on it wakes, so no networked unit is registered; it is
        // only ever read for its meshes, never spawned.
        GameObject holder = new(RadomeName + " Picture") { hideFlags = HideFlags.HideAndDontSave };
        holder.SetActive(false);
        GameObject copy = UnityEngine.Object.Instantiate(definition.unitPrefab, holder.transform);
        AddRadome(copy.transform);
        labPicture = UnityEngine.Object.Instantiate(definition);
        labPicture.unitPrefab = copy;
        labPictureSource = definition;
        return labPicture;
    }

    /// <summary>
    /// The radar station's dome on the lab's roof. The intact station bakes it into one unreadable
    /// mesh, so it comes from the destroyed prefab's shards. Every peer adds its own.
    /// </summary>
    private void AddRadome(Transform lab)
    {
        if (lab == null || lab.Find(RadomeName) != null)
        {
            return;
        }

        // Bounds from the meshes, not the renderers: a renderer that has never drawn (the build
        // card's inactive copy) has none.
        static Bounds WorldBounds(MeshRenderer renderer)
        {
            Bounds local = renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null ? filter.sharedMesh.bounds : default;
            Matrix4x4 matrix = renderer.transform.localToWorldMatrix;
            Bounds world = new(matrix.MultiplyPoint3x4(local.center), Vector3.zero);
            for (int corner = 0; corner < 8; corner++)
            {
                world.Encapsulate(matrix.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents, new Vector3(
                    (corner & 1) == 0 ? -1f : 1f,
                    (corner & 2) == 0 ? -1f : 1f,
                    (corner & 4) == 0 ? -1f : 1f))));
            }

            return world;
        }

        // The lab's roof, before the dome adds to it.
        Bounds roof = default;
        Material? labMaterial = null;
        foreach (MeshRenderer renderer in lab.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (renderer.enabled)
            {
                if (labMaterial != null)
                {
                    roof.Encapsulate(WorldBounds(renderer));
                }
                else
                {
                    roof = WorldBounds(renderer);
                    labMaterial = renderer.sharedMaterial;
                }
            }
        }

        if (labMaterial == null)
        {
            return;
        }

        GameObject dome = new(RadomeName);
        dome.transform.SetParent(lab, false);
        dome.transform.localScale = RadomeScale * new Vector3(
            1f / Mathf.Max(lab.lossyScale.x, 0.01f),
            1f / Mathf.Max(lab.lossyScale.y, 0.01f),
            1f / Mathf.Max(lab.lossyScale.z, 0.01f));

        // The station's own geodesic dome: the two shards its destroyed prefab breaks it into,
        // put back together. Only their outer skin, not the burnt fracture faces inside.
        Transform? destroyed = FindRadarStationDebris();
        Transform? lower = destroyed?.Find("debris7");
        Transform? upper = destroyed?.Find("debris8");
        if (lower != null && upper != null)
        {
            foreach (Transform shard in new[] { lower, upper })
            {
                GameObject part = new(shard.name);
                part.AddComponent<MeshFilter>().sharedMesh = shard.GetComponent<MeshFilter>().sharedMesh;
                part.AddComponent<MeshRenderer>().sharedMaterial = shard.GetComponent<MeshRenderer>().sharedMaterials[0];
                part.transform.SetParent(dome.transform, false);
                part.transform.localPosition = shard.localPosition;
            }
        }
        else
        {
            // Game update moved the shards: a grey sphere of the same size.
            radomeMaterial ??= new Material(labMaterial) { name = RadomeName, mainTexture = null, color = new Color(0.82f, 0.83f, 0.85f) };
            GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            UnityEngine.Object.DestroyImmediate(sphere.GetComponent<Collider>());
            sphere.GetComponent<MeshRenderer>().sharedMaterial = radomeMaterial;
            sphere.transform.SetParent(dome.transform, false);
            sphere.transform.localScale = Vector3.one * RadomeDiameterMeters;
        }

        // In the roof's clear lane, raised above the tallest part of the lab, on a tower.
        Bounds domeBounds = default;
        bool any = false;
        foreach (MeshRenderer renderer in dome.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (any)
            {
                domeBounds.Encapsulate(WorldBounds(renderer));
            }
            else
            {
                domeBounds = WorldBounds(renderer);
                any = true;
            }
        }

        Vector3 spot = lab.TransformPoint(new Vector3(RadomeRoofSpotX, 0f, 0f));
        Vector3 target = new(spot.x, roof.max.y + 1f, spot.z);
        Vector3 foot = new(domeBounds.center.x, domeBounds.min.y, domeBounds.center.z);
        dome.transform.position += target - foot;

        // A steel lattice tower from the flat roof up to the dome, like the radar station's.
        // Its foot is sunk to the lab's mid-height, hidden inside, so it always meets the roof:
        // the lab's collider is one box up to the stacks, so the roof can't be found by a ray.
        float radius = Mathf.Min(domeBounds.extents.x, domeBounds.extents.z);
        float top = target.y + (radius * 0.15f);
        float bottom = roof.center.y;

        radomeMastMaterial ??= new Material(labMaterial) { name = RadomeName + " Tower", mainTexture = null, color = new Color(0.42f, 0.44f, 0.46f) };
        GameObject tower = new("Tower");
        tower.AddComponent<MeshFilter>().sharedMesh = BuildLatticeTower(radius * 1.3f, top - bottom);
        tower.AddComponent<MeshRenderer>().sharedMaterial = radomeMastMaterial;
        tower.transform.SetPositionAndRotation(new Vector3(target.x, bottom, target.z), lab.rotation);
        tower.transform.SetParent(dome.transform, true);
    }

    /// <summary>
    /// A square lattice tower <paramref name="width"/> wide and <paramref name="height"/> tall,
    /// its foot at the origin: corner legs, a ring and a deck at every level, X braces between.
    /// </summary>
    private Mesh BuildLatticeTower(float width, float height)
    {
        if (radomeTowerBox == null)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            radomeTowerBox = cube.GetComponent<MeshFilter>().sharedMesh;
            UnityEngine.Object.DestroyImmediate(cube);
        }

        Mesh box = radomeTowerBox;

        const float Beam = 0.35f;
        float a = width * 0.5f;
        int levels = Mathf.Max(1, Mathf.RoundToInt(height / (width * 0.8f)));
        float section = height / levels;
        float brace = Mathf.Sqrt((width * width) + (section * section));
        float tilt = Mathf.Atan2(section, width) * Mathf.Rad2Deg;
        List<CombineInstance> parts = new();
        void Add(Vector3 center, Vector3 size, Quaternion rotation)
        {
            parts.Add(new CombineInstance { mesh = box, transform = Matrix4x4.TRS(center, rotation, size) });
        }

        foreach (float x in new[] { -a, a })
        {
            foreach (float z in new[] { -a, a })
            {
                Add(new Vector3(x, height * 0.5f, z), new Vector3(Beam, height, Beam), Quaternion.identity);
            }
        }

        for (int level = 0; level <= levels; level++)
        {
            float y = level * section;
            foreach (float side in new[] { -a, a })
            {
                Add(new Vector3(0f, y, side), new Vector3(width, Beam, Beam), Quaternion.identity);
                Add(new Vector3(side, y, 0f), new Vector3(Beam, Beam, width), Quaternion.identity);
            }

            if (level > 0)
            {
                Add(new Vector3(0f, y, 0f), new Vector3(width, 0.15f, width), Quaternion.identity);
            }

            if (level < levels)
            {
                float mid = y + (section * 0.5f);
                foreach (float side in new[] { -a, a })
                {
                    foreach (float sign in new[] { -1f, 1f })
                    {
                        Add(new Vector3(0f, mid, side), new Vector3(brace, Beam, Beam), Quaternion.Euler(0f, 0f, sign * tilt));
                        Add(new Vector3(side, mid, 0f), new Vector3(Beam, Beam, brace), Quaternion.Euler(sign * tilt, 0f, 0f));
                    }
                }
            }
        }

        Mesh mesh = new() { name = RadomeName + " Tower" };
        mesh.CombineMeshes(parts.ToArray(), true, true);
        return mesh;
    }

    /// <summary>The radar station's destroyed prefab, which holds its dome as two shards.</summary>
    private Transform? FindRadarStationDebris()
    {
        if (radarStationDebris == null)
        {
            foreach (GameObject candidate in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (candidate.name == "radarStation1_destroyed" && candidate.transform.parent == null)
                {
                    radarStationDebris = candidate.transform;
                    break;
                }
            }
        }

        return radarStationDebris;
    }

    private void RegisterResearchRemote()
    {
        CommanderNetwork.OnHost("research.start", (hq, args) =>
        {
            CommanderTech tech = (CommanderTech)CommanderNetwork.Int(args, 1);
            if ((int)tech >= 0 && (int)tech < TechCount)
            {
                RunForGuest(() => TryStartResearch(hq, tech, CommanderNetwork.Int(args, 2) == 1));
            }
        });
        CommanderNetwork.OnHost("research.cancel", (hq, args) =>
        {
            int tech = CommanderNetwork.Int(args, 1);
            if (tech >= 0 && tech < TechCount)
            {
                RunForGuest(() => CancelResearch(hq, (CommanderTech)tech));
            }
        });
        CommanderNetwork.OnHost("research.priority", (hq, args) =>
        {
            int tech = CommanderNetwork.Int(args, 1);
            if (tech >= 0 && tech < TechCount)
            {
                RunForGuest(() => CycleResearchPriority(hq, (CommanderTech)tech));
            }
        });

        // research, levels (a digit a tech), points, then tech, progress, rate, priority for each queued tech.
        CommanderNetwork.OnSync((hq, messages) =>
        {
            ResearchState state = research.TryGetValue(hq, out ResearchState found) ? found : new ResearchState();
            List<string> message = new() { "research", string.Concat(state.Levels), CommanderNetwork.Num(state.Points) };
            foreach (ResearchProject project in state.Projects)
            {
                message.Add(CommanderNetwork.Num(project.Tech));
                message.Add(CommanderNetwork.Num(project.Progress));
                message.Add(CommanderNetwork.Num(project.Rate));
                message.Add(CommanderNetwork.Num(project.Priority));
            }

            messages.Add(message.ToArray());
        });
        CommanderNetwork.OnGuest("research", args =>
        {
            if (CommanderGameAccess.GetLocalHq() is not FactionHQ hq)
            {
                return;
            }

            ResearchState state = GetResearchState(hq);
            string levels = args.Length > 1 ? args[1] : string.Empty;
            for (int i = 0; i < TechCount; i++)
            {
                state.Levels[i] = i < levels.Length ? Mathf.Clamp(levels[i] - '0', 0, GetTechMaxLevel((CommanderTech)i)) : 0;
            }

            state.Points = CommanderNetwork.Float(args, 2);
            state.Projects.Clear();
            for (int i = 3; i + 3 < args.Length; i += 4)
            {
                int tech = CommanderNetwork.Int(args, i);
                if (tech >= 0 && tech < TechCount)
                {
                    state.Projects.Add(new ResearchProject
                    {
                        Tech = tech,
                        Progress = CommanderNetwork.Float(args, i + 1),
                        Rate = CommanderNetwork.Float(args, i + 2),
                        Priority = Mathf.Clamp(CommanderNetwork.Int(args, i + 3), 0, PriorityWeights.Length - 1),
                    });
                }
            }

            state.ReceivedAt = Time.time;
        });
        RegisterAbilityRemote();
    }

    private void ResetResearch()
    {
        research.Clear();
        blackoutEndsAt = 0f;
        researchLabs.Clear();
        batteryFixes.Clear();
        boostedDetectors.Clear();
        boostedBatteries.Clear();
        boostedBuilders.Clear();
        boostedPropulsion.Clear();
        shadowShips.Clear();
        deepWeapons.Clear();
        lightAircraft.Clear();
        quickWeapons.Clear();
        tunedLasers.Clear();
        ResetCarrierTechs();
        lastResearchTickAt = -1f;
        ResetTechEffects();
    }

    private sealed class ResearchState
    {
        /// <summary>Levels researched, one a tech.</summary>
        internal int[] Levels { get; } = new int[TechCount];

        /// <summary>Banked research points, not yet poured into a tech.</summary>
        internal float Points { get; set; }

        /// <summary>Queued techs, in the order they were queued.</summary>
        internal List<ResearchProject> Projects { get; } = new();

        /// <summary>When a guest last heard from the host.</summary>
        internal float ReceivedAt { get; set; }

        /// <summary>Host: when Satellite Reconnaissance next passes over.</summary>
        internal float NextSatellitePassAt { get; set; }

        /// <summary>The free starter has been taken.</summary>
        internal bool FoundingUsed { get; set; }

        /// <summary>Per ability (an index into <see cref="Abilities"/>), when it is ready again and until when it runs.</summary>
        internal float[] AbilityReadyAt { get; } = new float[Abilities.Length];

        internal float[] AbilityActiveUntil { get; } = new float[Abilities.Length];

        /// <summary>Host: Strategic Reserves' and Breakthrough Research's and Track Sharing's next turns.</summary>
        internal float NextInterestAt { get; set; } = -1f;

        internal float NextBreakthroughAt { get; set; } = -1f;

        internal float NextTrackShareAt { get; set; }

        /// <summary>An AI commander's research order, its build's doctrine lines worked in; made on first use.</summary>
        internal List<CommanderTech>? AiOrder { get; set; }
    }

    private sealed class ResearchProject
    {
        internal int Tech { get; set; }

        /// <summary>Points poured in so far.</summary>
        internal float Progress { get; set; }

        /// <summary>Points a second it took at the last tick, for the time left and a guest's bar.</summary>
        internal float Rate { get; set; }

        /// <summary>An index into <see cref="PriorityWeights"/>.</summary>
        internal int Priority { get; set; } = 1;

        /// <summary>Goes back on the queue for its next level until it is maxed.</summary>
        internal bool AllLevels { get; set; }
    }
}
