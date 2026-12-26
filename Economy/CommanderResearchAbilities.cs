using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Abilities: capstones that, once researched, give a power fired from the research window's
/// ABILITIES tab, which runs for a while and then needs its cooldown. The host owns the timers and
/// copies the guest's own faction's to it, as remaining seconds, since clocks differ between peers.
/// The AI commander fires each one as soon as it is ready.</summary>
internal sealed partial class CommanderEconomyService
{
    /// <summary>Every ability: the tech that unlocks it, how long it runs (0 for at once), and its cooldown.</summary>
    internal static readonly AbilityInfo[] Abilities =
    {
        new(CommanderTech.FireMission, 45f, 240f),
        new(CommanderTech.StrikePackage, 60f, 360f),
        new(CommanderTech.WarBondsDrive, 0f, 480f),
        new(CommanderTech.SatelliteTasking, 20f, 180f),
        new(CommanderTech.Blackout, 30f, 300f),
        new(CommanderTech.SaturationSalvo, 30f, 300f),
    };

    /// <summary>Minutes of income War Bonds Drive pays.</summary>
    private const float WarBondsMinutes = 3f;

    /// <summary>How far enemy radars see under Blackout.</summary>
    private const float BlackoutRadarFactor = 0.5f;

    /// <summary>
    /// What each plan needs from the lab first: the units it fields, then what makes them better.
    /// These jump the AI's order at HIGH (<see cref="PickAiResearch"/>), so a commander that turns to
    /// air defence researches its radar SAMs next rather than whatever its list had come to.</summary>
    private static readonly Dictionary<CommanderEnemyCommanderService.EnemyPlan, CommanderTech[]> AiPlanNeeds = new()
    {
        [CommanderEnemyCommanderService.EnemyPlan.Spearhead] = new[]
        {
            CommanderTech.AssemblyLines, CommanderTech.CompositeArmour, CommanderTech.Autoloaders, CommanderTech.SpacedArmour,
        },
        [CommanderEnemyCommanderService.EnemyPlan.FireSupport] = new[]
        {
            CommanderTech.MobileArtillery, CommanderTech.RocketArtillery, CommanderTech.FireControlNetworks,
            CommanderTech.ArtilleryMagazines, CommanderTech.CounterBatteryRadar,
        },
        [CommanderEnemyCommanderService.EnemyPlan.AirDefence] = new[]
        {
            CommanderTech.FireControlNetworks, CommanderTech.RadarGuidedSams, CommanderTech.RadarCalibration,
            CommanderTech.AirDefenceMagazines, CommanderTech.StratolanceProgramme,
        },
        [CommanderEnemyCommanderService.EnemyPlan.ReconScreen] = new[]
        {
            CommanderTech.RefineryOptimisation, CommanderTech.AssemblyLines, CommanderTech.RadarCalibration,
        },
    };

    /// <summary>Artillery a commander with a front researches whatever its plan.
    /// An Inverno match's Boscali, on
    /// SPEARHEAD all match, never researched a gun.</summary>
    private static readonly CommanderTech[] AiFrontNeeds =
    {
        CommanderTech.MobileArtillery, CommanderTech.RocketArtillery, CommanderTech.ArtilleryMagazines,
    };

    /// <summary>Guest: until when the enemy's Blackout holds this guest's faction's radars.</summary>
    private float blackoutEndsAt;

    internal static int AbilityIndex(CommanderTech tech)
    {
        return System.Array.FindIndex(Abilities, ability => ability.Tech == tech);
    }

    /// <summary>True while <paramref name="hq"/>'s ability runs.</summary>
    internal static bool IsAbilityActive(FactionHQ? hq, CommanderTech tech)
    {
        int index = AbilityIndex(tech);
        return index >= 0
            && hq != null
            && Instance != null
            && Instance.research.TryGetValue(hq, out ResearchState state)
            && state.AbilityActiveUntil[index] > Time.time;
    }

    /// <summary>Seconds the ability still runs, and until it is ready again.</summary>
    internal static void GetAbilityTimes(FactionHQ? hq, CommanderTech tech, out float activeLeft, out float cooldownLeft)
    {
        activeLeft = 0f;
        cooldownLeft = 0f;
        int index = AbilityIndex(tech);
        if (index >= 0 && hq != null && Instance != null && Instance.research.TryGetValue(hq, out ResearchState state))
        {
            activeLeft = Mathf.Max(0f, state.AbilityActiveUntil[index] - Time.time);
            cooldownLeft = Mathf.Max(0f, state.AbilityReadyAt[index] - Time.time);
        }
    }

    /// <summary>Why <paramref name="hq"/> cannot fire the ability now, or empty when it can.</summary>
    internal static string GetAbilityBlock(FactionHQ? hq, CommanderTech tech)
    {
        if (!ResearchEnabled)
        {
            return "Research is off for this match.";
        }

        if (!HasTech(hq, tech))
        {
            return $"Research {GetTechName(tech)} ({ResearchBranchNames[GetTechBranch(tech)]}) first.";
        }

        GetAbilityTimes(hq, tech, out float active, out float cooldown);
        return active > 0f ? "Running."
            : cooldown > 0f ? $"Ready in {CommanderBuildTimes.Format(cooldown)}."
            : string.Empty;
    }

    /// <summary>The ABILITIES tab's USE button, here or on the host.</summary>
    internal void UseAbility(CommanderTech tech)
    {
        if (CommanderNetwork.Forward("research.ability", CommanderNetwork.Num((int)tech)))
        {
            StatusText = CommanderNetwork.HostHasMod ? $"Ordering {GetTechName(tech)}." : CommanderNetwork.HostMissingReason;
            return;
        }

        if (CommanderGameAccess.GetLocalHq() is FactionHQ hq)
        {
            TryUseAbility(hq, tech);
        }
    }

    /// <summary>Whether <paramref name="hq"/>'s radars are under an enemy's Blackout.</summary>
    private static bool IsBlackedOut(FactionHQ? hq)
    {
        CommanderEconomyService? service = Instance;
        if (hq == null || service == null)
        {
            return false;
        }

        if (CommanderNetwork.IsGuest)
        {
            return ReferenceEquals(hq, CommanderGameAccess.GetLocalHq()) && service.blackoutEndsAt > Time.time;
        }

        int blackout = AbilityIndex(CommanderTech.Blackout);
        foreach (KeyValuePair<FactionHQ, ResearchState> entry in service.research)
        {
            if (entry.Key != null && !ReferenceEquals(entry.Key, hq) && entry.Value.AbilityActiveUntil[blackout] > Time.time)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The plan's needs, then <see cref="AiFrontNeeds"/> once it holds more than one land base.</summary>
    private static IEnumerable<CommanderTech> GetAiNeeds(FactionHQ hq, CommanderEnemyCommanderService.EnemyPlan plan)
    {
        foreach (CommanderTech need in AiPlanNeeds[plan])
        {
            yield return need;
        }

        if (CountLandBases(hq) > 1)
        {
            foreach (CommanderTech need in AiFrontNeeds)
            {
                yield return need;
            }
        }
    }

    /// <summary>
    /// An AI commander's research order: its starters, the first <see cref="AiBuildAfter"/> of
    /// <see cref="AiResearchOrder"/>, then its build (two doctrine lines and their synergy), then the rest.
    /// The build follows its plan (armour against a static line, guns against armour, the air
    /// defence net against air power) and is chosen afresh each time until its first doctrine is
    /// queued; RECON SCREEN, with nothing to counter, picks by the faction's name.</summary>
    private static List<CommanderTech> GetAiOrder(FactionHQ hq, ResearchState state)
    {
        if (state.AiOrder != null)
        {
            return state.AiOrder;
        }

        CommanderTech[][] builds =
        {
            new[]
            {
                CommanderTech.ArmouredSpearhead, CommanderTech.TankHunterRounds, CommanderTech.ShockColumns,
                CommanderTech.PointDefence, CommanderTech.ProximityFuzes, CommanderTech.AegisUmbrella, CommanderTech.CombinedArms,
            },
            new[]
            {
                CommanderTech.GrandBattery, CommanderTech.ShootAndScoot, CommanderTech.FireMission,
                CommanderTech.ReconnaissanceDoctrine, CommanderTech.LongRangeOptics, CommanderTech.SatelliteTasking, CommanderTech.DeepBattle,
            },
            new[]
            {
                CommanderTech.IntegratedAirDefence, CommanderTech.SamBatteryDrills, CommanderTech.IadsLink,
                CommanderTech.SignalsDoctrine, CommanderTech.TrackFusion, CommanderTech.TrackSharing, CommanderTech.SensorFusion,
            },
            new[]
            {
                CommanderTech.StrikeAndInterdiction, CommanderTech.PrecisionMunitions, CommanderTech.StrikePackage,
                CommanderTech.Logistics, CommanderTech.SupplyChains, CommanderTech.StrategicReserves, CommanderTech.ArsenalOfDemocracy,
            },
        };
        string name = hq.faction != null ? hq.faction.name : string.Empty;
        int hash = 0;
        foreach (char c in name)
        {
            hash = (hash * 31) + c;
        }

        CommanderTech[] build = CommanderEnemyCommanderService.GetPlan(hq) switch
        {
            CommanderEnemyCommanderService.EnemyPlan.Spearhead => builds[0],
            CommanderEnemyCommanderService.EnemyPlan.FireSupport => builds[1],
            CommanderEnemyCommanderService.EnemyPlan.AirDefence => builds[2],
            _ => builds[Mathf.Abs(hash) % builds.Length],
        };
        List<CommanderTech> order = new()
        {
            CommanderTech.QuartermasterLedgers, CommanderTech.NightShifts, CommanderTech.DrillSergeants,
            CommanderTech.EarlyWarningPickets, CommanderTech.CivilDefence,
        };
        order.AddRange(System.Linq.Enumerable.Take(AiResearchOrder, AiBuildAfter));
        order.AddRange(build);
        order.AddRange(System.Linq.Enumerable.Skip(AiResearchOrder, AiBuildAfter));
        if (CountDoctrines(hq) > 0)
        {
            CommanderPlugin.Log.LogInfo($"Research ({name}): the AI commander plays {GetTechName(build[0])} and {GetTechName(build[3])}.");
            state.AiOrder = order;
        }

        return order;
    }

    /// <summary>Host: fires the ability and starts its timers.</summary>
    private bool TryUseAbility(FactionHQ hq, CommanderTech tech)
    {
        int index = AbilityIndex(tech);
        string block = index < 0 ? "Not an ability." : GetAbilityBlock(hq, tech);
        if (block.Length > 0)
        {
            StatusText = block;
            return false;
        }

        AbilityInfo ability = Abilities[index];
        ResearchState state = GetResearchState(hq);
        state.AbilityActiveUntil[index] = Time.time + ability.Duration;
        state.AbilityReadyAt[index] = Time.time + ability.Cooldown;
        string text = $"{GetTechName(tech)}!";
        switch (tech)
        {
            case CommanderTech.WarBondsDrive:
                float funds = GetIncomePerMinute(hq) * WarBondsMinutes;
                hq.AddFunds(funds);
                text = $"War Bonds Drive raised {FundsLabel(funds)}.";
                break;
            case CommanderTech.FireMission:
                QueueChangedSides();
                text += $" Artillery fires and reloads twice as fast, carries 50% more rounds and its rounds are hardened for {ability.Duration:0} s.";
                break;
            case CommanderTech.SaturationSalvo:
                QueueChangedSides();
                text += $" Fire and reload twice as fast for {ability.Duration:0} s.";
                break;
            case CommanderTech.Blackout:
                QueueChangedSides();
                text += $" Enemy radars see half as far for {ability.Duration:0} s.";
                foreach (FactionHQ other in FactionRegistry.GetAllHQs())
                {
                    if (other != null && !ReferenceEquals(other, hq))
                    {
                        TellFaction(other, $"Enemy Blackout: our radars see half as far for {ability.Duration:0} s.");
                    }
                }

                break;
            case CommanderTech.SatelliteTasking:
                RevealEnemies(hq, buildingsToo: true);
                text += $" Every enemy unit is on the map for {ability.Duration:0} s.";
                break;
            case CommanderTech.StrikePackage:
                text += $" Aircraft and munitions cost half for {ability.Duration:0} s.";
                break;
        }

        NotifyResearch(hq, text);
        StatusText = text;
        return true;
    }

    /// <summary>Host: an AI commander fires every ability it holds as soon as it is ready.</summary>
    private void UseAiAbilities(FactionHQ hq)
    {
        foreach (AbilityInfo ability in Abilities)
        {
            if (GetAbilityBlock(hq, ability.Tech).Length == 0)
            {
                string status = StatusText;
                TryUseAbility(hq, ability.Tech);
                StatusText = status;
            }
        }
    }

    private void RegisterAbilityRemote()
    {
        CommanderNetwork.OnHost("research.ability", (hq, args) =>
        {
            int tech = CommanderNetwork.Int(args, 1);
            if (tech >= 0 && tech < TechCount)
            {
                RunForGuest(() => TryUseAbility(hq, (CommanderTech)tech));
            }
        });

        // abilities, founding pick taken (0/1), seconds of enemy Blackout left, then seconds running and seconds to ready for each ability.
        CommanderNetwork.OnSync((hq, messages) =>
        {
            ResearchState state = research.TryGetValue(hq, out ResearchState found) ? found : new ResearchState();
            float blackout = 0f;
            int index = AbilityIndex(CommanderTech.Blackout);
            foreach (KeyValuePair<FactionHQ, ResearchState> entry in research)
            {
                if (entry.Key != null && !ReferenceEquals(entry.Key, hq))
                {
                    blackout = Mathf.Max(blackout, entry.Value.AbilityActiveUntil[index] - Time.time);
                }
            }

            List<string> message = new() { "abilities", state.FoundingUsed ? "1" : "0", CommanderNetwork.Num(Mathf.Max(0f, blackout)) };
            for (int i = 0; i < Abilities.Length; i++)
            {
                message.Add(CommanderNetwork.Num(Mathf.Max(0f, state.AbilityActiveUntil[i] - Time.time)));
                message.Add(CommanderNetwork.Num(Mathf.Max(0f, state.AbilityReadyAt[i] - Time.time)));
            }

            messages.Add(message.ToArray());
        });
        CommanderNetwork.OnGuest("abilities", args =>
        {
            if (CommanderGameAccess.GetLocalHq() is not FactionHQ hq)
            {
                return;
            }

            ResearchState state = GetResearchState(hq);
            state.FoundingUsed = CommanderNetwork.Int(args, 1) != 0;
            blackoutEndsAt = Time.time + CommanderNetwork.Float(args, 2);
            for (int i = 0; i < Abilities.Length && 4 + (i * 2) < args.Length; i++)
            {
                state.AbilityActiveUntil[i] = Time.time + CommanderNetwork.Float(args, 3 + (i * 2));
                state.AbilityReadyAt[i] = Time.time + CommanderNetwork.Float(args, 4 + (i * 2));
            }
        });
    }

    /// <summary>One entry of <see cref="Abilities"/>.</summary>
    internal readonly struct AbilityInfo
    {
        internal readonly CommanderTech Tech;
        internal readonly float Duration;
        internal readonly float Cooldown;

        internal AbilityInfo(CommanderTech tech, float duration, float cooldown)
        {
            Tech = tech;
            Duration = duration;
            Cooldown = cooldown;
        }
    }
}
