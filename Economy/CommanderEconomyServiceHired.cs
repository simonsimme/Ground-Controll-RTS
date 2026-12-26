using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>A candidate's starting strength. Each rank the player picks a trait to grow: its own by
/// the full step, any other by a smaller one.</summary>
internal enum HiredTrait
{
    /// <summary>Gets more out of the same share of income.</summary>
    Quartermaster,

    /// <summary>Ranks up sooner.</summary>
    FastLearner,

    /// <summary>Puts up its buildings for less.</summary>
    Engineer,

    /// <summary>Pays less for everything it buys.</summary>
    Procurement,
}

/// <summary>
/// Hired base commanders: the AI commander itself, run for one of the player's bases and fenced to
/// it (<see cref="CommanderBaseScope"/>, <c>CommanderEnemyCommanderService.TickHired</c>). It builds,
/// buys its guard, air defence and air wing, sends squads at neutral bases, attacks and fields
/// nuclear launchers exactly as an AI faction does, out of that base's depots and airfield.
/// </summary>
/// <remarks>
/// Its budget is an allowance, not the treasury: the share of the faction's net income the player
/// set for it (<see cref="HiredCommander.IncomePercent"/>), saved up until it buys something. Each
/// rank it rises with service adds a tenth to that pay, so a commander kept on a base all match
/// gets more done.
/// </remarks>
internal sealed partial class CommanderEconomyService
{
    internal const float HireCost = 500f;

    /// <summary>What each commander costs a minute to keep, billed on the income tick.</summary>
    internal const float HiredWagePerMinute = 250f;
    internal const int HiredShareStep = 5;
    internal const int HiredMaxShare = 50;
    internal const int HiredUnitCapStep = 5;
    internal const int HiredMaxUnitCap = 100;

    /// <summary>The focus slider's middle: the AI commander as it plays an AI faction.</summary>
    internal const float HiredBalancedFocus = 0.5f;

    /// <summary>At or below this the commander keeps its army home: guard, air defence and capture squads only.</summary>
    internal const float HiredDefenceFocus = 0.25f;

    internal static readonly HiredTrait[] AllTraits = (HiredTrait[])System.Enum.GetValues(typeof(HiredTrait));

    /// <summary>Extra pay per rank above the first, in percent.</summary>
    private const int HiredRankPayPercent = 10;
    private const int HiredDefaultShare = 10;
    private const int HiredDefaultUnitCap = 20;
    private const int HiredCandidateCount = 4;

    /// <summary>Scaled minutes of service per rank.</summary>
    private const float HiredRankMinutes = 8f;

    /// <summary>How often a commander whose base is under attack risks being killed.</summary>
    private const float HiredRiskCheckSeconds = 10f;

    /// <summary>Chance per check per threat: about one in five a minute under one threat, two in five under both.</summary>
    private const float HiredDeathChance = 0.04f;

    /// <summary>How long a building hit at the base keeps the commander under fire.</summary>
    private const float HiredUnderFireSeconds = 30f;

    private static readonly string[] CandidateNames =
    {
        "Holt", "Varga", "Okafor", "Lindqvist", "Reyes", "Novak", "Brandt", "Achterberg", "Moreau", "Kowalski",
        "Sato", "Haldane", "Ibarra", "Petrov", "Quinn", "Dahl", "Mercer", "Rossi", "Tanaka", "Whitlock",
    };

    private static readonly string[] CandidateRanks = { "Lt.", "Capt.", "Maj.", "Col." };

    private readonly Dictionary<Airbase, HiredCommander> hiredCommanders = new();
    private readonly List<HiredCandidate> hiredCandidates = new();
    private readonly List<Airbase> hiredScratch = new();

    /// <summary>The highest rank a commander can earn: 5, 7 with Staff College, 10 with War College.</summary>
    internal static int HiredMaxRank
    {
        get
        {
            FactionHQ? hq = CommanderGameAccess.GetLocalHq();
            return HasTech(hq, CommanderTech.WarCollege) ? 10 : HasTech(hq, CommanderTech.StaffCollege) ? 7 : 5;
        }
    }

    /// <summary>The local team's land bases and carrier decks, which are the ones a commander can be hired for.</summary>
    internal static void CollectHireableBases(List<Airbase> into)
    {
        into.Clear();
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        if (hq == null)
        {
            return;
        }

        foreach (Airbase airbase in hq.GetAirbases())
        {
            if (airbase != null && airbase.center != null && (CommanderGameAccess.IsLandBase(airbase) || IsCarrierDeck(airbase, out _)))
            {
                into.Add(airbase);
            }
        }
    }

    /// <summary>Host, from the damage hook: a building hit inside a hired base's ring puts its commander under fire.</summary>
    internal static void NoteHiredBaseHit(Unit? unit)
    {
        if (Instance == null || Instance.hiredCommanders.Count == 0 || unit is not Building || unit.disabled)
        {
            return;
        }

        GlobalPosition at = unit.GlobalPosition();
        foreach (KeyValuePair<Airbase, HiredCommander> entry in Instance.hiredCommanders)
        {
            if (entry.Key != null
                && entry.Key.center != null
                && ReferenceEquals(entry.Key.CurrentHQ, unit.NetworkHQ)
                && FastMath.InRange(at, entry.Key.center.GlobalPosition(), CommanderBaseScope.BaseRadiusMeters))
            {
                entry.Value.UnderFireUntil = Time.time + HiredUnderFireSeconds;
            }
        }
    }

    internal static string GetTraitName(HiredTrait trait)
    {
        return trait switch
        {
            HiredTrait.Quartermaster => "QUARTERMASTER",
            HiredTrait.FastLearner => "FAST LEARNER",
            HiredTrait.Engineer => "ENGINEER",
            _ => "PROCUREMENT",
        };
    }

    /// <summary>What one level of <paramref name="trait"/> is worth, in percent: the full step for a
    /// commander whose own trait it is, about 60% of it for anyone else (80% with Cross-Training,
    /// read from <paramref name="hq"/>, the side the commander serves: on a host it is not always the local one).</summary>
    internal static int GetTraitStep(HiredTrait trait, bool own, FactionHQ? hq)
    {
        int full = trait switch
        {
            HiredTrait.Engineer => 5,
            HiredTrait.Procurement => 3,
            _ => 10,
        };
        return own ? full
            : HasTech(hq, CommanderTech.CrossTraining) ? Mathf.CeilToInt(full * 0.8f)
            : Mathf.CeilToInt(full * 0.6f);
    }

    /// <summary>How big a commander's own trait is at <paramref name="rank"/> if every rank went into it.</summary>
    internal static int GetTraitBonus(HiredTrait trait, int rank)
    {
        return rank * GetTraitStep(trait, own: true, null);
    }

    internal static string DescribeTrait(HiredTrait trait, int rank)
    {
        return DescribeBonus(trait, GetTraitBonus(trait, rank));
    }

    internal static string DescribeBonus(HiredTrait trait, int bonus)
    {
        return trait switch
        {
            HiredTrait.Quartermaster => $"+{bonus}% allowance",
            HiredTrait.FastLearner => $"next rank {bonus}% sooner",
            HiredTrait.Engineer => $"buildings {bonus}% cheaper",
            _ => $"everything {bonus}% cheaper",
        };
    }

    /// <summary>Every trait it has a level in: "ENGINEER buildings 10% cheaper, ...".</summary>
    internal static string DescribeSkills(HiredCommander hired)
    {
        System.Text.StringBuilder text = new();
        foreach (HiredTrait trait in AllTraits)
        {
            int bonus = hired.Bonus(trait);
            if (bonus > 0)
            {
                text.Append(text.Length > 0 ? ",   " : string.Empty)
                    .Append(GetTraitName(trait)).Append(' ')
                    .Append(DescribeBonus(trait, bonus));
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// The price factor <paramref name="trait"/> gives inside a hired commander's own turn on
    /// <paramref name="hq"/>, else 1. Engineer is read by <see cref="BuildPriceFor"/>, Procurement by
    /// <see cref="CommanderGameAccess.TrySpend"/>.
    /// </summary>
    internal static float HiredPriceFactor(FactionHQ? hq, HiredTrait trait)
    {
        HiredCommander? hired = CommanderBaseScope.Hired;
        return hired != null && CommanderBaseScope.Covers(hq) ? 1f - (hired.Bonus(trait) / 100f) : 1f;
    }

    /// <summary>The commanders on offer, topped up to <see cref="HiredCandidateCount"/>.</summary>
    internal IReadOnlyList<HiredCandidate> GetCandidates()
    {
        while (hiredCandidates.Count < HiredCandidateCount)
        {
            hiredCandidates.Add(new HiredCandidate(
                $"{CandidateRanks[Random.Range(0, CandidateRanks.Length)]} {CandidateNames[Random.Range(0, CandidateNames.Length)]}",
                AllTraits[Random.Range(0, AllTraits.Length)]));
        }

        return hiredCandidates;
    }

    internal HiredCommander? GetHiredCommander(Airbase airbase)
    {
        return hiredCommanders.TryGetValue(airbase, out HiredCommander hired) ? hired : null;
    }

    /// <summary>Commanders on <paramref name="hq"/>'s payroll. A guest's copy holds only its own, with no Hq set.</summary>
    internal int HiredCount(FactionHQ? hq)
    {
        int count = 0;
        foreach (HiredCommander hired in hiredCommanders.Values)
        {
            if (hired.Hq == null || ReferenceEquals(hired.Hq, hq))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>The fee is the commander's starting budget.</summary>
    internal void HireCommander(Airbase airbase, HiredCandidate candidate)
    {
        if (hiredCommanders.ContainsKey(airbase) || !hiredCandidates.Contains(candidate))
        {
            return;
        }

        // The commander runs and spends on the host, so a guest's hire is carried out there.
        if (CommanderNetwork.Forward("hire", CommanderNetwork.Key(airbase), candidate.Name, CommanderNetwork.Num((int)candidate.Trait)))
        {
            hiredCandidates.Remove(candidate);
            return;
        }

        if (CommanderGameAccess.GetLocalHq() is FactionHQ hq && Hire(hq, airbase, candidate.Name, candidate.Trait))
        {
            hiredCandidates.Remove(candidate);
        }
    }

    /// <summary>Ranks earned and not yet claimed by the local player's own commanders.</summary>
    internal int PendingRankUps()
    {
        FactionHQ? localHq = GameManager.GetLocalHQ(out FactionHQ hq) ? hq : null;
        int total = 0;
        foreach (KeyValuePair<Airbase, HiredCommander> entry in hiredCommanders)
        {
            if (localHq != null && entry.Key != null && ReferenceEquals(entry.Key.CurrentHQ, localHq))
            {
                total += Mathf.Max(0, entry.Value.PendingRanks);
            }
        }

        return total;
    }

    /// <summary>Spends one earned rank on <paramref name="trait"/>.</summary>
    internal void ClaimRankUp(Airbase airbase, HiredTrait trait)
    {
        CommanderNetwork.Forward("hired.rank", CommanderNetwork.Key(airbase), CommanderNetwork.Num((int)trait));
        if (hiredCommanders.TryGetValue(airbase, out HiredCommander hired) && hired.PendingRanks > 0)
        {
            hired.Levels[(int)trait]++;
            hired.Status = $"Promoted to rank {hired.Rank}.";
        }
    }

    /// <summary>Changes the share of the faction's net income this commander is paid, in percent.</summary>
    internal void AdjustHiredShare(Airbase airbase, int delta)
    {
        CommanderNetwork.Forward("hired.pay", CommanderNetwork.Key(airbase), CommanderNetwork.Num(delta));
        if (hiredCommanders.TryGetValue(airbase, out HiredCommander hired))
        {
            hired.IncomePercent = Mathf.Clamp(hired.IncomePercent + delta, 0, HiredMaxShare);
        }
    }

    /// <summary>Changes how many units this commander may field; 0 is no cap.</summary>
    internal void AdjustHiredUnitCap(Airbase airbase, int delta)
    {
        CommanderNetwork.Forward("hired.cap", CommanderNetwork.Key(airbase), CommanderNetwork.Num(delta));
        if (hiredCommanders.TryGetValue(airbase, out HiredCommander hired))
        {
            hired.UnitCap = Mathf.Clamp(hired.UnitCap + delta, 0, HiredMaxUnitCap);
        }
    }

    /// <summary>0 is all defence, <see cref="HiredBalancedFocus"/> balanced, 1 all attack.</summary>
    internal void SetHiredFocus(Airbase airbase, float focus)
    {
        if (!hiredCommanders.TryGetValue(airbase, out HiredCommander hired) || Mathf.Approximately(hired.Focus, focus))
        {
            return;
        }

        hired.Focus = Mathf.Clamp01(focus);
        hired.Status = "New orders received.";
        CommanderNetwork.Forward("hired.focus", CommanderNetwork.Key(airbase), CommanderNetwork.Num(hired.Focus));
    }

    /// <summary>A hired commander's economy review: the AI faction's own, run inside its turn.</summary>
    internal void ReviewHiredEconomy(FactionHQ hq)
    {
        ReviewEnemy(hq);
    }

    /// <summary>Lets the commander go. Its unspent budget was never taken out of the treasury, and
    /// what it fielded stays with the player.</summary>
    internal void DismissCommander(Airbase airbase)
    {
        CommanderNetwork.Forward("hired.dismiss", CommanderNetwork.Key(airbase));
        hiredCommanders.Remove(airbase);
    }

    /// <summary>Host: news about a hired commander goes to its own faction, the host's screen or the guests'.</summary>
    private static void TellOwner(FactionHQ? hq, string text, bool fail)
    {
        if (hq == null)
        {
            return;
        }

        CommanderNetwork.SendToFaction(hq, fail ? "notice" : "info", text);
        if (!ReferenceEquals(hq, GameManager.GetLocalHQ(out FactionHQ localHq) ? localHq : null))
        {
            return;
        }

        if (fail)
        {
            CommanderNotice.Fail(text);
        }
        else
        {
            CommanderNotice.Info(text);
            CommanderAlertService.Instance?.NotifyCommander(text);
        }
    }

    private bool Hire(FactionHQ hq, Airbase airbase, string name, HiredTrait trait)
    {
        if (hiredCommanders.ContainsKey(airbase)
            || airbase.CurrentHQ != hq
            || !(CommanderGameAccess.IsLandBase(airbase) || IsCarrierDeck(airbase, out _))
            || !CommanderGameAccess.TrySpend(hq, HireCost))
        {
            return false;
        }

        HiredCommander hired = new()
        {
            Hq = hq,
            Name = name,
            Trait = trait,
            Budget = HireCost,
        };
        hired.Levels[(int)trait] = 1;
        hired.NextRankAt = Time.time + hired.RankSeconds;
        AdoptBaseVehicles(hq, airbase, hired);
        hiredCommanders[airbase] = hired;
        CommanderPlugin.Log.LogInfo($"Hired a commander for {CommanderCaptureService.GetAirbaseLabel(airbase)} ({hq.faction?.name}).");
        return true;
    }

    /// <summary>
    /// Host side, every frame from <see cref="TickPersistentAsHost"/>: every hired commander is paid,
    /// and gets its turn of the AI commander when one is due.
    /// </summary>
    private void TickHiredCommanders()
    {
        if (hiredCommanders.Count == 0 || CommanderNetwork.IsGuest || Time.timeScale <= 0f)
        {
            return;
        }

        hiredScratch.Clear();
        hiredScratch.AddRange(hiredCommanders.Keys);
        for (int i = 0; i < hiredScratch.Count; i++)
        {
            Airbase airbase = hiredScratch[i];
            HiredCommander hired = hiredCommanders[airbase];
            FactionHQ? hq = hired.Hq;
            if (hq == null || airbase == null || airbase.center == null || airbase.CurrentHQ != hq)
            {
                hiredCommanders.Remove(airbase!);
                TellOwner(hq, $"BASE COMMANDER AT {CommanderCaptureService.GetAirbaseLabel(airbase).ToUpperInvariant()} LOST WITH THE BASE", fail: true);
                continue;
            }

            // A carrier commander goes down with the carrier.
            if (airbase.TryGetAttachedUnit(out Unit deck) && !IsCarrierDeck(airbase, out _))
            {
                hiredCommanders.Remove(airbase);
                TellOwner(hq, $"{hired.Name.ToUpperInvariant()} WENT DOWN WITH {CommanderGameAccess.GetUnitLabel(deck).ToUpperInvariant()}", fail: true);
                continue;
            }

            // As the owning faction, so its research (max rank, Succession Plan) is the one read.
            CommanderNetwork.RunAs(hq, () => TickHiredCommander(hq, airbase, hired));
        }
    }

    private void TickHiredCommander(FactionHQ hq, Airbase airbase, HiredCommander hired)
    {
        if (hired.Earned < HiredMaxRank && Time.time >= hired.NextRankAt)
        {
            hired.Earned++;
            hired.NextRankAt = Time.time + hired.RankSeconds;
            TellOwner(hq, $"{hired.Name} at {CommanderCaptureService.GetAirbaseLabel(airbase)} can rank up: pick an upgrade under MANAGE > BASE COMMANDERS", fail: false);
        }

        // A carrier commander's only risk is its carrier, checked by the caller.
        bool carrier = IsCarrierDeck(airbase, out Ship deck);
        if ((carrier || !RollHiredDeath(hq, airbase, hired))
            && hq.factionUnits != null
            && !CommanderCaptureService.IsBeingCaptured(airbase))
        {
            CommanderEnemyCommanderService.Instance?.TickHired(hq, airbase, hired);
            if (carrier)
            {
                TickFleet(hq, deck, hired);
            }
        }
    }

    /// <summary>
    /// Every <see cref="HiredRiskCheckSeconds"/> while its base is under attack (enemy ground draining
    /// the capture ring, or a building there hit lately), the commander may be killed: one roll of
    /// <see cref="HiredDeathChance"/> per threat. True when it is gone and its base has no commander.
    /// With Succession Plan its deputy steps up a rank lower and the base keeps everything.
    /// </summary>
    private bool RollHiredDeath(FactionHQ hq, Airbase airbase, HiredCommander hired)
    {
        if (Time.time < hired.NextRiskCheckAt)
        {
            return false;
        }

        hired.NextRiskCheckAt = Time.time + HiredRiskCheckSeconds;
        int threats = (CommanderCaptureService.IsBeingCaptured(airbase) ? 1 : 0) + (Time.time < hired.UnderFireUntil ? 1 : 0);
        if (threats == 0 || Random.value >= threats * HiredDeathChance)
        {
            return false;
        }

        string label = CommanderCaptureService.GetAirbaseLabel(airbase);
        if (!HasTech(hq, CommanderTech.SuccessionPlan))
        {
            hiredCommanders.Remove(airbase);
            TellOwner(hq, $"{hired.Name.ToUpperInvariant()} KILLED AT {label.ToUpperInvariant()}", fail: true);
            return true;
        }

        // The deputy: a rank lower, one claimed level gone from the trait it was least put into, never the last one.
        string fallen = hired.Name;
        hired.Name = $"{CandidateRanks[Random.Range(0, CandidateRanks.Length)]} {CandidateNames[Random.Range(0, CandidateNames.Length)]}";
        hired.Earned = Mathf.Max(1, hired.Earned - 1);
        while (hired.Rank > hired.Earned)
        {
            int drop = -1;
            for (int t = 0; t < hired.Levels.Length; t++)
            {
                int floor = t == (int)hired.Trait ? 1 : 0;
                if (hired.Levels[t] > floor && (drop < 0 || hired.Levels[t] < hired.Levels[drop]))
                {
                    drop = t;
                }
            }

            hired.Levels[drop]--;
        }

        hired.NextRankAt = Time.time + hired.RankSeconds;
        hired.Status = $"Took over after {fallen} was killed.";
        TellOwner(hq, $"{fallen.ToUpperInvariant()} KILLED AT {label.ToUpperInvariant()}: DEPUTY {hired.Name.ToUpperInvariant()} TAKES COMMAND", fail: true);
        return false;
    }

    /// <summary>On the economy tick, with the treasury: each commander draws its wage, then gets its share of one tick's net income.</summary>
    private void PayHiredCommanders()
    {
        FactionHQ? localHq = GameManager.GetLocalHQ(out FactionHQ found) ? found : null;
        foreach (HiredCommander hired in hiredCommanders.Values)
        {
            if (hired.Hq is not FactionHQ hq)
            {
                continue;
            }

            // Like upkeep, a faction that cannot pay pays what it has.
            float wage = Mathf.Min(HiredWagePerMinute * IncomeIntervalSeconds / 60f, Mathf.Max(0f, hq.factionFunds));
            if (wage > 0f)
            {
                hq.AddFunds(-wage);
            }

            float net = Mathf.Max(0f, ReferenceEquals(hq, localHq) ? FriendlyNetIncomePerMinute : GetEnemyNetIncomePerMinute(hq));
            CommanderNetwork.RunAs(hq, () =>
            {
                int bonus = hired.Bonus(HiredTrait.Quartermaster) + ((hired.Rank - 1) * HiredRankPayPercent);
                hired.AllowancePerMinute = net * hired.IncomePercent / 100f * (1f + (bonus / 100f));
                hired.Budget += hired.AllowancePerMinute * IncomeIntervalSeconds / 60f;
            });
        }
    }

    /// <summary>
    /// On hire the commander takes over the ground vehicles already at its base (its AA ring, guard
    /// and army count them, so it does not buy them again). Not a SAM site the player built, which
    /// is laid out where it stands, and not another commander's units. Vehicles fielded later stay the player's.
    /// </summary>
    private void AdoptBaseVehicles(FactionHQ hq, Airbase airbase, HiredCommander hired)
    {
        if (hq.factionUnits == null || airbase.center == null)
        {
            return;
        }

        GlobalPosition centre = airbase.center.GlobalPosition();
        foreach (PersistentID id in hq.factionUnits)
        {
            if (id.TryGetUnit(out Unit unit)
                && unit is GroundVehicle
                && !unit.disabled
                && !CommanderSamSiteCoreRegistry.IsTrackedSiteUnit(unit)
                && FastMath.InRange(unit.GlobalPosition(), centre, CommanderBaseScope.BaseRadiusMeters)
                && !IsHiredUnit(id))
            {
                hired.Units.Add(id);
            }
        }

        if (hired.Units.Count > 0)
        {
            CommanderPlugin.Log.LogInfo($"Base commander at {CommanderCaptureService.GetAirbaseLabel(airbase)} takes over {hired.Units.Count} vehicles.");
        }
    }

    private bool IsHiredUnit(PersistentID id)
    {
        foreach (HiredCommander other in hiredCommanders.Values)
        {
            if (other.Units.Contains(id))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A guest's BASE COMMANDERS window: its clicks are carried out here, its rows copied back.</summary>
    private void RegisterHiredRemote()
    {
        CommanderNetwork.OnHost("hire", (hq, args) =>
        {
            int trait = CommanderNetwork.Int(args, 3);
            string name = CommanderNetwork.Arg(args, 2);
            if (CommanderNetwork.TryAirbase(args, 1, out Airbase airbase) && trait >= 0 && trait < AllTraits.Length && name.Length is > 0 and <= 40)
            {
                Hire(hq, airbase, name, (HiredTrait)trait);
            }
        });
        CommanderNetwork.OnHost("hired.rank", (hq, args) => HostHired(hq, args, airbase =>
        {
            int trait = CommanderNetwork.Int(args, 2);
            if (trait >= 0 && trait < AllTraits.Length)
            {
                ClaimRankUp(airbase, (HiredTrait)trait);
            }
        }));
        CommanderNetwork.OnHost("hired.pay", (hq, args) => HostHired(hq, args, airbase => AdjustHiredShare(airbase, CommanderNetwork.Int(args, 2))));
        CommanderNetwork.OnHost("hired.cap", (hq, args) => HostHired(hq, args, airbase => AdjustHiredUnitCap(airbase, CommanderNetwork.Int(args, 2))));
        CommanderNetwork.OnHost("hired.focus", (hq, args) => HostHired(hq, args, airbase => SetHiredFocus(airbase, CommanderNetwork.Float(args, 2))));
        CommanderNetwork.OnHost("hired.dismiss", (hq, args) => HostHired(hq, args, DismissCommander));
        CommanderNetwork.OnHost("hired.fleet", (hq, args) => HostHired(hq, args, airbase =>
        {
            if (CommanderNetwork.Arg(args, 2) == "clear")
            {
                ReleaseFleet(airbase);
            }
            else
            {
                AddFleet(hq, airbase, args, 3);
            }
        }));

        // hired, then per commander: base, name, trait, focus, pay %, earned, levels "a b c d", budget, allowance, status, unit cap, fleet size.
        CommanderNetwork.OnSync((hq, messages) =>
        {
            List<string> message = new() { "hired" };
            foreach (KeyValuePair<Airbase, HiredCommander> entry in hiredCommanders)
            {
                HiredCommander hired = entry.Value;
                if (!ReferenceEquals(hired.Hq, hq))
                {
                    continue;
                }

                message.Add(CommanderNetwork.Key(entry.Key));
                message.Add(hired.Name);
                message.Add(CommanderNetwork.Num((int)hired.Trait));
                message.Add(CommanderNetwork.Num(hired.Focus));
                message.Add(CommanderNetwork.Num(hired.IncomePercent));
                message.Add(CommanderNetwork.Num(hired.Earned));
                message.Add(string.Join(" ", hired.Levels));
                message.Add(CommanderNetwork.Num(hired.Budget));
                message.Add(CommanderNetwork.Num(hired.AllowancePerMinute));
                message.Add(hired.Status);
                message.Add(CommanderNetwork.Num(hired.UnitCap));
                message.Add(CommanderNetwork.Num(hired.FleetSize));
            }

            messages.Add(message.ToArray());
        });
        CommanderNetwork.OnGuest("hired", args =>
        {
            hiredCommanders.Clear();
            for (int i = 1; i + 11 < args.Length; i += 12)
            {
                if (!CommanderNetwork.TryAirbase(args, i, out Airbase airbase))
                {
                    continue;
                }

                HiredCommander hired = new()
                {
                    Name = args[i + 1],
                    Trait = (HiredTrait)Mathf.Clamp(CommanderNetwork.Int(args, i + 2), 0, AllTraits.Length - 1),
                    Focus = CommanderNetwork.Float(args, i + 3),
                    IncomePercent = CommanderNetwork.Int(args, i + 4),
                    Earned = CommanderNetwork.Int(args, i + 5),
                    Budget = CommanderNetwork.Float(args, i + 7),
                    AllowancePerMinute = CommanderNetwork.Float(args, i + 8),
                    Status = args[i + 9],
                    UnitCap = CommanderNetwork.Int(args, i + 10),
                    FleetSize = CommanderNetwork.Int(args, i + 11),
                };
                string[] levels = args[i + 6].Split(' ');
                for (int t = 0; t < hired.Levels.Length; t++)
                {
                    hired.Levels[t] = CommanderNetwork.Int(levels, t);
                }

                hiredCommanders[airbase] = hired;
            }
        });
    }

    /// <summary>A guest's order for one of its own commanders.</summary>
    private void HostHired(FactionHQ hq, string[] args, System.Action<Airbase> action)
    {
        if (CommanderNetwork.TryAirbase(args, 1, out Airbase airbase)
            && hiredCommanders.TryGetValue(airbase, out HiredCommander hired)
            && ReferenceEquals(hired.Hq, hq))
        {
            action(airbase);
        }
    }

    internal sealed class HiredCandidate
    {
        internal HiredCandidate(string name, HiredTrait trait)
        {
            Name = name;
            Trait = trait;
        }

        internal string Name { get; }

        internal HiredTrait Trait { get; }
    }

    internal sealed class HiredCommander
    {
        /// <summary>The faction that hired it, host or guest.</summary>
        internal FactionHQ? Hq { get; set; }

        internal string Name { get; set; } = string.Empty;

        internal HiredTrait Trait { get; set; }

        /// <summary>0 all defence, 0.5 balanced, 1 all attack.</summary>
        internal float Focus { get; set; } = HiredBalancedFocus;

        internal string Status { get; set; } = "Reporting for duty.";

        /// <summary>What it may still spend. Never taken out of the treasury until it buys something.</summary>
        internal float Budget { get; set; }

        internal float AllowancePerMinute { get; set; }

        /// <summary>The share of the faction's net income it is paid, set by the player on its row.</summary>
        internal int IncomePercent { get; set; } = HiredDefaultShare;

        /// <summary>Most vehicles, ships and aircraft it may field at once, set on its row; 0 is no cap.</summary>
        internal int UnitCap { get; set; } = HiredDefaultUnitCap;

        /// <summary>Levels picked per trait, indexed by <see cref="HiredTrait"/>. Their sum is the rank.</summary>
        internal int[] Levels { get; } = new int[AllTraits.Length];

        /// <summary>Ranks earned by service, claimed or not.</summary>
        internal int Earned { get; set; } = 1;

        internal float NextRankAt { get; set; }

        /// <summary>Everything it bought or launched, and the base's vehicles on hire: the only mobile units its AI turns see or order.</summary>
        internal HashSet<PersistentID> Units { get; } = new();

        /// <summary>Bought and not yet out of its depots. Never the faction's reserve, which is the player's.</summary>
        internal Dictionary<UnitDefinition, int> Reserve { get; } = new();

        /// <summary>The AI commander's own memory for this base: plan, guard posts, funds, launchers.</summary>
        internal object? AiState { get; set; }

        internal float NextGuardAt { get; set; }

        internal float NextReviewAt { get; set; }

        internal float NextRolloutAt { get; set; }

        internal float NextRiskCheckAt { get; set; }

        /// <summary>A carrier commander's assigned ships, the carrier itself not among them.</summary>
        internal HashSet<PersistentID> Fleet { get; } = new();

        /// <summary>Where each fleet ship was last sent, so a post is not re-sent every tick.</summary>
        internal Dictionary<PersistentID, GlobalPosition> FleetPosts { get; } = new();

        /// <summary>Ships in <see cref="Fleet"/>, also on a guest, which has no fleet list.</summary>
        internal int FleetSize { get; set; }

        /// <summary>The fleet's line, appended to the status the AI turn writes.</summary>
        internal string FleetStatus { get; set; } = string.Empty;

        internal float NextFleetAt { get; set; }

        internal float NextVolleyAt { get; set; }

        /// <summary>Until when a building at its base counts as recently hit.</summary>
        internal float UnderFireUntil { get; set; }

        /// <summary>The ranks the player has claimed: 1 when hired.</summary>
        internal int Rank
        {
            get
            {
                int rank = 0;
                for (int i = 0; i < Levels.Length; i++)
                {
                    rank += Levels[i];
                }

                return rank;
            }
        }

        /// <summary>Earned and waiting for the player to pick an upgrade.</summary>
        internal int PendingRanks => Earned - Rank;

        /// <summary>Service until the next rank, shorter for a fast learner.</summary>
        internal float RankSeconds => HiredRankMinutes * 60f * (1f - (Bonus(HiredTrait.FastLearner) / 100f));

        /// <summary>How big <paramref name="trait"/> is on this commander, in percent.</summary>
        internal int Bonus(HiredTrait trait)
        {
            return Levels[(int)trait] * GetTraitStep(trait, trait == Trait, Hq);
        }
    }
}
