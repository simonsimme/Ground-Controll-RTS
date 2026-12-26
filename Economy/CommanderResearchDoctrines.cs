using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>What a tech is in the tree, beyond its tier.</summary>
internal enum TechKind
{
    Normal,

    /// <summary>A cheap root; the first one a faction picks is researched at once, free.</summary>
    Starter,

    /// <summary>One per branch, and only <see cref="CommanderEconomyService.DoctrineSlots"/> branches.</summary>
    Doctrine,

    /// <summary>The end of a doctrine line, or a synergy of two doctrines.</summary>
    Capstone,

    /// <summary>A capstone that unlocks an ability, fired from the ABILITIES tab.</summary>
    Ability,
}

/// <summary>
/// The doctrine tree on top of the techs: depth gates (a doctrine line needs
/// <see cref="DoctrineDepth"/> levels in its branch, a capstone <see cref="CapstoneDepth"/>), one
/// doctrine per branch in at most <see cref="DoctrineSlots"/> branches, and every factor the
/// starters, doctrines, specialists and capstones add to the hooks the older techs already use.
/// </summary>
internal sealed partial class CommanderEconomyService
{
    internal const int DoctrineDepth = 4;
    internal const int CapstoneDepth = 8;
    internal const int DoctrineSlots = 2;

    private const float InterestSeconds = 300f;
    private const float InterestShare = 0.05f;
    private const float InterestCap = 1000f;
    private const float BreakthroughSeconds = 480f;
    private const float TrackShareSeconds = 3f;
    private const float TrackShareMeters = 6000f;
    private const float ReconSatellitePassSeconds = 75f;

    private readonly List<GlobalPosition> radarScratch = new();

    /// <summary>Levels <paramref name="hq"/> holds across the techs of <paramref name="branch"/>.</summary>
    internal static int GetBranchLevels(FactionHQ? hq, int branch)
    {
        int levels = 0;
        for (int i = 0; i < TechCount; i++)
        {
            if (Techs[i].Branch == branch)
            {
                levels += GetTechLevel(hq, (CommanderTech)i);
            }
        }

        return levels;
    }

    /// <summary>True until <paramref name="hq"/> has taken its free starter.</summary>
    internal static bool IsFoundingPickOpen(FactionHQ? hq)
    {
        return ResearchEnabled
            && hq != null
            && Instance != null
            && !(Instance.research.TryGetValue(hq, out ResearchState state) && state.FoundingUsed);
    }

    /// <summary>Levels its branch needs before <paramref name="tech"/> takes points.</summary>
    internal static int GetDepthRequired(CommanderTech tech)
    {
        return GetTechTier(tech) switch
        {
            4 => DoctrineDepth,
            5 => CapstoneDepth,
            _ => 0,
        };
    }

    /// <summary>The doctrine <paramref name="hq"/> follows, or has queued, in <paramref name="branch"/>.</summary>
    internal static CommanderTech? GetBranchDoctrine(FactionHQ? hq, int branch)
    {
        for (int i = 0; i < TechCount; i++)
        {
            CommanderTech tech = (CommanderTech)i;
            if (Techs[i].Kind == TechKind.Doctrine && Techs[i].Branch == branch && IsDoctrineTaken(hq, tech))
            {
                return tech;
            }
        }

        return null;
    }

    internal static int CountDoctrines(FactionHQ? hq)
    {
        int count = 0;
        for (int b = 0; b < ResearchBranchNames.Length; b++)
        {
            count += GetBranchDoctrine(hq, b) != null ? 1 : 0;
        }

        return count;
    }

    /// <summary>
    /// Why the doctrines <paramref name="tech"/> stands on cannot be taken, or empty: another
    /// doctrine holds its branch, or there are not slots left for all it needs.
    /// </summary>
    internal static string GetDoctrineBlock(FactionHQ? hq, CommanderTech tech)
    {
        List<CommanderTech> needed = new();
        CollectOpenDoctrines(hq, tech, needed);
        foreach (CommanderTech doctrine in needed)
        {
            int branch = GetTechBranch(doctrine);
            if (GetBranchDoctrine(hq, branch) is CommanderTech other)
            {
                return $"Your {ResearchBranchNames[branch]} doctrine is {GetTechName(other)}.";
            }
        }

        int slots = DoctrineSlots;
        if (needed.Count > 0 && CountDoctrines(hq) + needed.Count > slots)
        {
            return $"No doctrine slot free: you follow {slots}.";
        }

        return string.Empty;
    }

    /// <summary>The factor if <paramref name="hq"/> has <paramref name="tech"/>, else 1: for the one-level doctrines and capstones.</summary>
    internal static float If(FactionHQ? hq, CommanderTech tech, float factor)
    {
        return HasTech(hq, tech) ? factor : 1f;
    }

    /// <summary>What income buildings pay, as a factor.</summary>
    internal static float IncomeFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.RefineryOptimisation)
            * GetResearchFactor(hq, CommanderTech.QuartermasterLedgers)
            * If(hq, CommanderTech.WarEconomy, 1.1f);
    }

    internal static float UpkeepFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.LeanUpkeep)
            * If(hq, CommanderTech.Logistics, 0.85f)
            * If(hq, CommanderTech.StrategicReserves, 0.7f);
    }

    internal static float FuelFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.FuelEfficiency)
            * GetResearchFactor(hq, CommanderTech.ForwardFuelDumps)
            * If(hq, CommanderTech.Logistics, 0.85f)
            * If(hq, CommanderTech.ArsenalOfDemocracy, 0.8f);
    }

    /// <summary>What aircraft munitions cost, as a factor; half while Strike Package runs.</summary>
    internal static float MunitionsFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.MunitionsContracts)
            * GetResearchFactor(hq, CommanderTech.HardpointDrills)
            * If(hq, CommanderTech.StrikeAndInterdiction, 0.85f)
            * If(hq, CommanderTech.ArsenalOfDemocracy, 0.8f)
            * (IsAbilityActive(hq, CommanderTech.StrikePackage) ? 0.5f : 1f);
    }

    /// <summary>What an airframe costs at launch, as a factor; half while Strike Package runs.</summary>
    internal static float AirframePriceFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.AirframeContracts)
            * If(hq, CommanderTech.AceProgramme, 0.85f)
            * (IsAbilityActive(hq, CommanderTech.StrikePackage) ? 0.5f : 1f);
    }

    /// <summary>Roll-out time for a ship or a vehicle, as a factor.</summary>
    internal static float BuildTimeFactor(FactionHQ? hq, UnitDefinition definition)
    {
        if (definition is ShipDefinition ship)
        {
            return GetResearchFactor(hq, CommanderTech.Slipways)
                * (ship.shipType is ShipType.FFL or ShipType.FFG or ShipType.PB ? If(hq, CommanderTech.MosquitoFleet, 0.5f) : 1f);
        }

        VehicleType? type = (definition as VehicleDefinition)?.vehicleType;
        return GetResearchFactor(hq, CommanderTech.AssemblyLines)
            * GetResearchFactor(hq, CommanderTech.DrillSergeants)
            * (type == VehicleType.MBT ? If(hq, CommanderTech.ShockColumns, 0.6f) : 1f)
            * (type is VehicleType.AFV or VehicleType.LCV ? If(hq, CommanderTech.MobileWarfare, 0.6f) : 1f);
    }

    /// <summary>How fast repair crews mend buildings, as a factor.</summary>
    internal static float RepairFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.CombatEngineers)
            * GetResearchFactor(hq, CommanderTech.FieldWorkshops)
            * GetResearchFactor(hq, CommanderTech.SupplyChains);
    }

    /// <summary>What a kill pays <paramref name="hq"/>, as a factor, by who made it and on what.</summary>
    internal static float KillRewardFactor(FactionHQ? hq, UnitDefinition? killer, Unit victim)
    {
        float factor = GetResearchFactor(hq, CommanderTech.WarProfiteering);
        if (killer is AircraftDefinition)
        {
            factor *= GetResearchFactor(hq, CommanderTech.GunCameraBounties)
                * (victim is Aircraft ? If(hq, CommanderTech.AceProgramme, 2f) : 1f);
        }
        else if (killer is VehicleDefinition { vehicleType: VehicleType.AAA or VehicleType.IR_SAM })
        {
            factor *= If(hq, CommanderTech.HuntingGrounds, 3f);
        }

        return factor;
    }

    /// <summary>How hard <paramref name="dealer"/> hits <paramref name="victim"/>, as a factor. Host, from the damage prefix.</summary>
    internal static float DamageDealtFactor(Unit? dealer, Unit? victim)
    {
        FactionHQ? hq = dealer == null ? null : dealer.NetworkHQ;
        if (hq == null)
        {
            return 1f;
        }

        if (dealer is Aircraft)
        {
            return victim is Aircraft
                ? GetResearchFactor(hq, CommanderTech.AceTraining)
                : If(hq, CommanderTech.StrikeAndInterdiction, 1.1f) * GetResearchFactor(hq, CommanderTech.PrecisionMunitions)
                    * GetResearchFactor(hq, CommanderTech.NavalAviators);
        }

        if (dealer is Ship)
        {
            return IsEscort(dealer) ? If(hq, CommanderTech.WolfPacks, 1.15f) * GetResearchFactor(hq, CommanderTech.EscortGunnery)
                : ShipTypeOf(dealer) == ShipType.DDG ? If(hq, CommanderTech.DestroyerSquadrons, 1.15f)
                : 1f;
        }

        if (IsLaserUnit(dealer) || dealer!.definition is VehicleDefinition { vehicleType: VehicleType.AAA })
        {
            return If(hq, CommanderTech.PointDefence, 1.15f) * GetResearchFactor(hq, CommanderTech.ProximityFuzes);
        }

        return (dealer.definition as VehicleDefinition)?.vehicleType switch
        {
            VehicleType.MBT => GetResearchFactor(hq, CommanderTech.TankHunterRounds),
            VehicleType.AFV or VehicleType.LCV => If(hq, CommanderTech.MechanisedInfantry, 1.15f),
            VehicleType.ART => If(hq, CommanderTech.GrandBattery, 1.15f) * If(hq, CommanderTech.DeepBattle, 1.2f),
            _ => 1f,
        };
    }

    /// <summary>An aircraft's radar cross-section, as a factor.</summary>
    internal static float RcsFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.LowObservableCoatings)
            * If(hq, CommanderTech.LowObservable, 0.85f)
            * GetResearchFactor(hq, CommanderTech.RadarAbsorbentPaint)
            * If(hq, CommanderTech.GhostSquadron, 0.75f);
    }

    /// <summary>How much harder a jet pushes, as a factor.</summary>
    internal static float ThrustFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.UpratedTurbines) * If(hq, CommanderTech.AirSuperiority, 1.05f);
    }

    /// <summary>How much longer a missile <paramref name="owner"/> fires burns, as a factor.</summary>
    internal static float MissileBurnFactor(Unit owner)
    {
        FactionHQ? hq = owner.NetworkHQ;
        if (owner is Aircraft)
        {
            return GetResearchFactor(hq, CommanderTech.LongBurnMotors) * If(hq, CommanderTech.HunterKiller, 1.15f);
        }

        float factor = GetResearchFactor(hq, CommanderTech.SolidFuelMotors) * If(hq, CommanderTech.ConventionalMissileForce, 1.2f);
        if (owner is Ship)
        {
            factor *= If(hq, CommanderTech.GunboatDiplomacy, 1.25f);
        }

        if (ShipTypeOf(owner) == ShipType.DDG)
        {
            factor *= GetResearchFactor(hq, CommanderTech.LongRangeMissiles) * If(hq, CommanderTech.ArsenalShips, 1.25f);
        }

        if (IsAirDefenceLauncher(owner))
        {
            factor *= If(hq, CommanderTech.IadsLink, 1.25f) * If(hq, CommanderTech.SensorFusion, 1.2f);
        }

        return factor;
    }

    /// <summary>How much harder a missile <paramref name="owner"/> fires turns, as a factor.</summary>
    internal static float MissileAgilityFactor(Unit owner)
    {
        FactionHQ? hq = owner.NetworkHQ;
        if (owner is Aircraft)
        {
            return GetResearchFactor(hq, CommanderTech.AgileSeekers) * If(hq, CommanderTech.HunterKiller, 1.15f);
        }

        return (owner.definition is VehicleDefinition { vehicleType: VehicleType.IR_SAM } ? GetResearchFactor(hq, CommanderTech.SeekerUpgrades) : 1f)
            * (IsAirDefenceLauncher(owner) ? If(hq, CommanderTech.SensorFusion, 1.2f) : 1f);
    }

    /// <summary>
    /// Checks the tree at plugin load: one entry a tech, names in step with the enum, every first
    /// parent in its own branch (the window lays a branch out from them), every synergy across
    /// branches, every ability in the table, and every doctrine line and capstone reachable by the
    /// depth its branch holds without another doctrine of the branch.
    /// </summary>
    internal static void CheckTechTree()
    {
        string[] names = System.Enum.GetNames(typeof(CommanderTech));
        if (Techs.Length != TechCount || names.Length != TechCount)
        {
            CommanderPlugin.Log.LogError($"Research self-check FAILED: {Techs.Length} techs in the table, {names.Length} in the enum, TechCount {TechCount}.");
            return;
        }

        // A tech with no icon throws in the research window's draw, every frame it is open.
        if (CommanderResearchIcons.IconCount != TechCount)
        {
            CommanderPlugin.Log.LogError($"Research self-check FAILED: {CommanderResearchIcons.IconCount} tech icons for {TechCount} techs. Add the new techs to CommanderResearchIcons.Shared.");
            return;
        }

        for (int i = 0; i < TechCount; i++)
        {
            TechInfo info = Techs[i];
            CommanderTech tech = (CommanderTech)i;
            string fail = Squash(info.Name) != Squash(names[i]) ? $"named {info.Name}, enum {names[i]}"
                : info.Parent >= TechCount || (info.Parent >= 0 && Techs[info.Parent].Branch != info.Branch) ? "its parent is not in its branch"
                : info.Also >= 0 && (Techs[info.Also].Kind != TechKind.Doctrine || Techs[info.Also].Branch == info.Branch) ? "its synergy is not another branch's doctrine"
                : info.Tier is < 0 or > 5 || info.Levels is < 1 or > 9 ? "tier or levels out of range"
                : (info.Kind == TechKind.Ability) != (AbilityIndex(tech) >= 0) ? "ability table out of step"
                : CommanderResearchIcons.Get(tech) == null ? "no icon"
                : ReachableDepth(tech) < GetDepthRequired(tech) ? $"its branch can reach only {ReachableDepth(tech)} of the {GetDepthRequired(tech)} levels it needs"
                : string.Empty;
            if (fail.Length > 0)
            {
                CommanderPlugin.Log.LogError($"Research self-check FAILED: {info.Name}: {fail}.");
                return;
            }
        }

        static string Squash(string name)
        {
            System.Text.StringBuilder builder = new();
            foreach (char c in name)
            {
                if (char.IsLetter(c))
                {
                    builder.Append(char.ToLowerInvariant(c));
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>The doctrine side of the damage <paramref name="unit"/> takes, on top of its armour tech.</summary>
    private static float DoctrineArmour(Unit? unit)
    {
        FactionHQ? hq = unit == null ? null : unit.NetworkHQ;
        if (hq == null)
        {
            return 1f;
        }

        switch (unit)
        {
            case Aircraft:
                return If(hq, CommanderTech.AirSuperiority, 0.9f) * If(hq, CommanderTech.GhostSquadron, 0.85f);
            case Ship:
                bool carrier = IsCarrier(unit);
                return GetResearchFactor(hq, CommanderTech.DamageControl)
                    * If(hq, CommanderTech.CarrierBattleGroup, carrier ? 0.85f : 0.9f)
                    * (carrier ? If(hq, CommanderTech.Supercarriers, 0.75f)
                        : IsEscort(unit) ? If(hq, CommanderTech.MosquitoFleet, 0.8f)
                        : ShipTypeOf(unit) == ShipType.DDG ? If(hq, CommanderTech.DestroyerSquadrons, 0.9f)
                        : 1f);
            case Building:
                return GetResearchFactor(hq, CommanderTech.CivilDefence)
                    * If(hq, CommanderTech.NuclearDeterrence, 0.85f)
                    * GetResearchFactor(hq, CommanderTech.HardenedShelters)
                    * If(hq, CommanderTech.SecondStrike, 0.75f)
                    * If(hq, CommanderTech.Fortress, 0.8f);
        }

        if (IsLaserUnit(unit))
        {
            return If(hq, CommanderTech.AegisUmbrella, 0.7f);
        }

        return (unit!.definition as VehicleDefinition)?.vehicleType switch
        {
            VehicleType.AAA => If(hq, CommanderTech.AegisUmbrella, 0.7f),
            VehicleType.MBT => If(hq, CommanderTech.ArmouredSpearhead, 0.9f),
            VehicleType.AFV or VehicleType.LCV => GetResearchFactor(hq, CommanderTech.ReactiveArmourKits),
            VehicleType.IR_SAM => If(hq, CommanderTech.MobileAmbush, 0.9f),
            _ => 1f,
        };
    }

    /// <summary>The factor <paramref name="weapon"/>'s intervals and reloads run at: its line's rate tech, the doctrines, and Fire Mission and Saturation Salvo while they run.</summary>
    private static float RateFactor(Unit unit, Weapon weapon)
    {
        FactionHQ? hq = unit.NetworkHQ;
        float factor = ArmyTechs(unit).Rate is CommanderTech tech ? GetResearchFactor(hq, tech) : 1f;
        bool laser = IsLaserUnit(unit);
        switch ((unit.definition as VehicleDefinition)?.vehicleType)
        {
            case VehicleType.ART:
                factor *= If(hq, CommanderTech.GrandBattery, 0.9f) * (IsAbilityActive(hq, CommanderTech.FireMission) ? 0.5f : 1f);
                break;
            case VehicleType.MBT or VehicleType.AFV or VehicleType.LCV or VehicleType.AAA when !laser:
                factor *= If(hq, CommanderTech.CombinedArms, 0.85f);
                break;
            case VehicleType.R_SAM:
                factor *= If(hq, CommanderTech.IntegratedAirDefence, 0.85f);
                break;
        }

        if (unit is Building && weapon is MissileLauncher)
        {
            factor *= If(hq, CommanderTech.IntegratedAirDefence, 0.85f);
        }

        if (unit is Ship)
        {
            factor *= If(hq, CommanderTech.GunboatDiplomacy, 0.8f);
        }

        if (weapon is MissileLauncher && unit is GroundVehicle or Ship && IsAbilityActive(hq, CommanderTech.SaturationSalvo))
        {
            factor *= 0.5f;
        }

        return factor;
    }

    /// <summary>The factor <paramref name="unit"/>'s magazines hold: its magazine tech, the doctrines and Fire Mission while it runs.</summary>
    private static float MagazineFactor(Unit unit)
    {
        FactionHQ? hq = unit.NetworkHQ;
        float factor = MagazineTech(unit) is CommanderTech tech ? GetResearchFactor(hq, tech) : 1f;
        if (unit is Building || unit.definition is VehicleDefinition { vehicleType: VehicleType.R_SAM })
        {
            factor *= GetResearchFactor(hq, CommanderTech.SamBatteryDrills) * If(hq, CommanderTech.Fortress, 1.3f);
        }
        else if (unit is Ship)
        {
            factor *= ShipTypeOf(unit) == ShipType.DDG ? If(hq, CommanderTech.ArsenalShips, 1.5f)
                : IsCarrier(unit) ? If(hq, CommanderTech.Supercarriers, 1.5f)
                : 1f;
        }
        else if (unit.definition is VehicleDefinition { vehicleType: VehicleType.ART })
        {
            factor *= If(hq, CommanderTech.ConventionalMissileForce, 1.2f) * (IsAbilityActive(hq, CommanderTech.FireMission) ? 1.5f : 1f);
        }

        return factor;
    }

    /// <summary>The factor <paramref name="vehicle"/>'s top speeds run at, or null for one no tech drives.</summary>
    private static float? SpeedFactor(GroundVehicle vehicle)
    {
        FactionHQ? hq = vehicle.NetworkHQ;
        if (CommanderRepairService.IsRepairUnit(vehicle))
        {
            return GetResearchFactor(hq, CommanderTech.EngineerVehicles);
        }

        return (vehicle.definition as VehicleDefinition)?.vehicleType switch
        {
            VehicleType.MBT => GetResearchFactor(hq, CommanderTech.GasTurbines) * If(hq, CommanderTech.ArmouredSpearhead, 1.1f),
            VehicleType.AFV or VehicleType.LCV when !IsLaserUnit(vehicle) => GetResearchFactor(hq, CommanderTech.UpratedEngines)
                * If(hq, CommanderTech.MechanisedInfantry, 1.15f)
                * If(hq, CommanderTech.MobileWarfare, 1.1f),
            VehicleType.ART => GetResearchFactor(hq, CommanderTech.ShootAndScoot),
            VehicleType.IR_SAM => If(hq, CommanderTech.MobileAmbush, 1.2f),
            _ => null,
        };
    }

    /// <summary>How far <paramref name="owner"/> sees by eye, as a factor.</summary>
    private static float VisualFactor(FactionHQ? hq, Unit? owner)
    {
        return GetResearchFactor(hq, CommanderTech.SensorSuites)
            * (owner is Aircraft ? 1f : GetResearchFactor(hq, CommanderTech.SpotterTeams))
            * If(hq, CommanderTech.ReconnaissanceDoctrine, 1.15f)
            * GetResearchFactor(hq, CommanderTech.LongRangeOptics);
    }

    /// <summary>How much <paramref name="owner"/>'s battery holds, as a factor.</summary>
    private static float BatteryFactor(Unit owner)
    {
        FactionHQ? hq = owner.NetworkHQ;
        return GetResearchFactor(hq, CommanderTech.PowerCells)
            * (IsLaserUnit(owner) ? GetResearchFactor(hq, CommanderTech.Supercapacitors) * If(hq, CommanderTech.AegisUmbrella, 1.5f) : 1f)
            * (owner is Aircraft ? If(hq, CommanderTech.ElectronicWarfare, 1.25f) : 1f);
    }

    private static float DispenserFactor(FactionHQ? hq)
    {
        return GetResearchFactor(hq, CommanderTech.ExpandedDispensers) * If(hq, CommanderTech.LowObservable, 1.25f);
    }

    /// <summary>A radar SAM launcher or a SAM site.</summary>
    private static bool IsAirDefenceLauncher(Unit owner)
    {
        return owner is Building || owner.definition is VehicleDefinition { vehicleType: VehicleType.R_SAM };
    }

    /// <summary>The doctrines <paramref name="tech"/> stands on that <paramref name="hq"/> has not taken.</summary>
    private static void CollectOpenDoctrines(FactionHQ? hq, CommanderTech tech, List<CommanderTech> into)
    {
        if (HasTech(hq, tech))
        {
            return;
        }

        if (GetTechKind(tech) == TechKind.Doctrine && !IsDoctrineTaken(hq, tech) && !into.Contains(tech))
        {
            into.Add(tech);
        }

        foreach (int need in new[] { GetTechParent(tech), GetTechAlso(tech) })
        {
            if (need >= 0)
            {
                CollectOpenDoctrines(hq, (CommanderTech)need, into);
            }
        }
    }

    private static bool IsDoctrineTaken(FactionHQ? hq, CommanderTech doctrine)
    {
        return HasTech(hq, doctrine) || TryGetResearchProject(hq, doctrine, out _, out _, out _);
    }

    /// <summary>The doctrine <paramref name="tech"/> stands on in its own branch, or -1.</summary>
    private static int OwnDoctrine(int tech)
    {
        for (int at = tech; at >= 0; at = Techs[at].Parent)
        {
            if (Techs[at].Kind == TechKind.Doctrine)
            {
                return at;
            }
        }

        return -1;
    }

    /// <summary>Levels its branch can hold before <paramref name="tech"/>: every tech of the branch but
    /// those on another doctrine's line, capstones, and <paramref name="tech"/> and what stands on it.</summary>
    private static int ReachableDepth(CommanderTech tech)
    {
        int own = OwnDoctrine((int)tech);
        int levels = 0;
        for (int i = 0; i < TechCount; i++)
        {
            int doctrine = OwnDoctrine(i);
            if (Techs[i].Branch == Techs[(int)tech].Branch
                && Techs[i].Tier < 5
                && (doctrine < 0 || doctrine == own)
                && !StandsOn(i, (int)tech))
            {
                levels += Techs[i].Levels;
            }
        }

        return levels;

        static bool StandsOn(int child, int root)
        {
            for (int at = child; at >= 0; at = Techs[at].Parent)
            {
                if (at == root)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The unlocked queued tech furthest along, for Breakthrough Research.</summary>
    private static ResearchProject? FurthestProject(FactionHQ hq, ResearchState state)
    {
        ResearchProject? best = null;
        float bestShare = -1f;
        foreach (ResearchProject project in state.Projects)
        {
            CommanderTech tech = (CommanderTech)project.Tech;
            float share = project.Progress / Mathf.Max(1f, GetTechCost(hq, tech));
            if (IsTechUnlocked(hq, tech) && share > bestShare)
            {
                best = project;
                bestShare = share;
            }
        }

        return best;
    }

    /// <summary>Every enemy unit on <paramref name="hq"/>'s contacts, buildings only when asked.</summary>
    private static void RevealEnemies(FactionHQ hq, bool buildingsToo)
    {
        foreach (FactionHQ other in FactionRegistry.GetAllHQs())
        {
            if (other == null || ReferenceEquals(other, hq) || other.factionUnits == null)
            {
                continue;
            }

            foreach (PersistentID id in other.factionUnits)
            {
                if (id.TryGetUnit(out Unit unit) && unit != null && !unit.disabled && (buildingsToo || unit is not Building))
                {
                    hq.RpcUpdateTrackingInfo(id);
                }
            }
        }
    }

    /// <summary>
    /// Host, every research tick for a faction with research: Strategic Reserves' interest,
    /// Breakthrough Research, Track Sharing and a running Satellite Tasking.
    /// </summary>
    private void TickDoctrines(FactionHQ hq, ResearchState state)
    {
        float now = Time.time;
        if (HasTech(hq, CommanderTech.StrategicReserves) && Due(state.NextInterestAt, InterestSeconds, out float nextInterest))
        {
            float interest = Mathf.Min(InterestCap, Mathf.Max(0f, hq.factionFunds) * InterestShare);
            if (state.NextInterestAt >= 0f && interest >= 1f)
            {
                hq.AddFunds(interest);
                TellFaction(hq, $"Strategic Reserves: {FundsLabel(interest)} interest paid.");
            }

            state.NextInterestAt = nextInterest;
        }

        if (HasTech(hq, CommanderTech.BreakthroughResearch) && Due(state.NextBreakthroughAt, BreakthroughSeconds, out float nextBreakthrough))
        {
            if (state.NextBreakthroughAt >= 0f && FurthestProject(hq, state) is ResearchProject best)
            {
                CommanderTech tech = (CommanderTech)best.Tech;
                FinishProject(hq, state, best, $"Breakthrough: {GetTechName(tech)}{LevelSuffix(tech, state.Levels[best.Tech] + 1)} finished early. {GetTechEffect(tech)}");
            }

            state.NextBreakthroughAt = nextBreakthrough;
        }

        if (HasTech(hq, CommanderTech.TrackSharing) && now >= state.NextTrackShareAt)
        {
            state.NextTrackShareAt = now + TrackShareSeconds;
            ShareTracks(hq);
        }

        if (IsAbilityActive(hq, CommanderTech.SatelliteTasking))
        {
            RevealEnemies(hq, buildingsToo: false);
        }

        // A first turn only starts the clock, so a capstone never pays out the moment it lands.
        bool Due(float at, float every, out float next)
        {
            next = now + every;
            return at < 0f || now >= at;
        }
    }

    /// <summary>Track Sharing: every enemy vehicle and ship within <see cref="TrackShareMeters"/> of one of <paramref name="hq"/>'s radars goes on its contacts.</summary>
    private void ShareTracks(FactionHQ hq)
    {
        radarScratch.Clear();
        foreach (PersistentID id in hq.factionUnits)
        {
            if (id.TryGetUnit(out Unit unit) && unit != null && !unit.disabled && unit.HasRadarEmission())
            {
                radarScratch.Add(unit.GlobalPosition());
            }
        }

        if (radarScratch.Count == 0)
        {
            return;
        }

        foreach (FactionHQ other in FactionRegistry.GetAllHQs())
        {
            if (other == null || ReferenceEquals(other, hq) || other.factionUnits == null)
            {
                continue;
            }

            foreach (PersistentID id in other.factionUnits)
            {
                if (!id.TryGetUnit(out Unit unit) || unit == null || unit.disabled || !(unit is GroundVehicle || unit is Ship))
                {
                    continue;
                }

                GlobalPosition at = unit.GlobalPosition();
                foreach (GlobalPosition radar in radarScratch)
                {
                    if (FastMath.Distance(at, radar) <= TrackShareMeters * (unit is Ship ? ShadowFleetFactor(other) : 1f))
                    {
                        hq.RpcUpdateTrackingInfo(id);
                        break;
                    }
                }
            }
        }
    }

    /// <summary>One entry of <see cref="Techs"/>.</summary>
    private readonly struct TechInfo
    {
        internal readonly string Name;
        internal readonly string Effect;
        internal readonly float Step;
        internal readonly int Branch;
        internal readonly int Tier;
        internal readonly int Levels;
        internal readonly int Parent;
        internal readonly TechKind Kind;
        internal readonly int Also;

        internal TechInfo(string name, string effect, float step, int branch, int tier, int levels, int parent, TechKind kind = TechKind.Normal, int also = -1)
        {
            Name = name;
            Effect = effect;
            Step = step;
            Branch = branch;
            Tier = tier;
            Levels = levels;
            Parent = parent;
            Kind = kind;
            Also = also;
        }
    }
}
