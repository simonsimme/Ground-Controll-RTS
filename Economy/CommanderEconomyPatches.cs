using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

[HarmonyPatch]
internal static class CommanderEconomyPatches
{
    private static readonly AccessTools.FieldRef<FactionHQ, float> BonusIncome =
        AccessTools.FieldRefAccess<FactionHQ, float>("bonusIncome");

    private static readonly AccessTools.FieldRef<Factory, float> FactoryProgress =
        AccessTools.FieldRefAccess<Factory, float>("cumulatedProduction");

    private static readonly AccessTools.FieldRef<Factory, bool> FactoryProducing =
        AccessTools.FieldRefAccess<Factory, bool>("isProducing");

    private static readonly AccessTools.FieldRef<Building, List<GameObject>?> WreckageSpawn =
        AccessTools.FieldRefAccess<Building, List<GameObject>?>("wreckageSpawn");

    private static readonly AccessTools.FieldRef<Building, GameObject?> WreckagePrefab =
        AccessTools.FieldRefAccess<Building, GameObject?>("wreckage");

    /// <summary>When each building on this peer was destroyed, so its wreck lives its full time.</summary>
    private static readonly Dictionary<Building, float> DisabledAt = new();

    /// <summary>Wrecks whose building the game removed early, cleared once their time is up.</summary>
    private static readonly List<(List<GameObject> Wreck, float ClearAt)> ParkedWrecks = new();

    /// <summary>Set while a guest handles the host's despawn message, not its own teardown.</summary>
    private static bool inDestroyMessage;

    /// <summary>Set while a per-base count is wanted: the faction's own sums and splits.</summary>
    private static int rawWarheadCount;

    /// <summary>
    /// <c>Factory.Produce</c> runs once a second and counts seconds up to <c>productionInterval</c>;
    /// the prefix works out whether this tick is the one that delivers, so the postfix can add an
    /// upgraded factory's extra units on top of the base game's single one.
    /// Ground Control Draft has no production: what a side drafted is everything it gets. A mission
    /// factory (or one a map update adds) keeps its schedule and simply produces nothing.
    /// </summary>
    /// <remarks>
    /// A ship plant's hull goes to the NAVAL window's reserve instead: <c>FactionHQ.AddSupplyUnit</c>
    /// throws for a <c>ShipDefinition</c>, and the base game never sets a factory type for one, so it
    /// would never count at all.
    /// </remarks>
    [HarmonyPatch(typeof(Factory), "Produce")]
    [HarmonyPrefix]
    internal static bool ProducePrefix(Factory __instance, out bool __state)
    {
        __state = false;
        if (CommanderDraftService.IsDraftMission)
        {
            return false;
        }

        FactionHQ? hq = __instance.attachedUnit != null ? __instance.attachedUnit.NetworkHQ : null;
        bool delivers = hq != null
            && FactoryProducing(__instance)
            && FactoryProgress(__instance) + 1f >= __instance.ProductionInterval;
        if (__instance.ProductionUnit is not ShipDefinition ship)
        {
            __state = delivers && __instance.factoryType != Factory.FactoryType.None;
            return true;
        }

        MissionManager? mission = NetworkSceneSingleton<MissionManager>.i;
        if (hq == null || !hq.IsServer || mission == null || !FactoryProducing(__instance))
        {
            return false;
        }

        if (!delivers)
        {
            FactoryProgress(__instance) += 1f;
            return false;
        }

        FactoryProgress(__instance) = 0f;
        CommanderNavalPurchaseService.AddReserve(hq, ship, CommanderEconomyService.GetFactoryOutput(__instance.attachedUnit));
        __instance.NetworklastProductionTime = mission.MissionTime;
        return false;
    }

    /// <summary>
    /// Keeps a pilot's donation in the treasury the commander spends from.
    /// </summary>
    /// <remarks>
    /// <c>Player.CmdDonateFactionFunds</c> pays through <c>FactionHQ.AddBonusFunds</c>, which adds to
    /// <c>factionFunds</c> and to the private <c>bonusIncome</c>, and the next <c>DistributeFunds</c>
    /// (every 30 s) hands the whole of <c>bonusIncome</c> back out to the faction's players. A solo
    /// commander got their donation straight back in their own wallet: "it was there, then gone".
    /// A donation is the only thing that ever feeds <c>bonusIncome</c>, so clearing it touches nothing else.
    /// </remarks>
    [HarmonyPatch(typeof(FactionHQ), "DistributeFunds")]
    [HarmonyPrefix]
    internal static void DistributeFundsPrefix(FactionHQ __instance)
    {
        if (CommanderFeatureGate.AdvancedFeaturesEnabled)
        {
            BonusIncome(__instance) = 0f;
        }
    }

    /// <summary>
    /// Enriched uranium is one faction-wide pool: every depot, airbase, carrier and rearm point sees
    /// all of it. The base game keeps it per base (a launcher or a jet could only use the bunker it
    /// stood beside), so a base's count reads as the faction's, except inside the faction's own sum
    /// and its split of new warheads between bunkers, which need the real per-base figure.
    /// </summary>
    [HarmonyPatch(typeof(Airbase), nameof(Airbase.GetWarheads))]
    [HarmonyPostfix]
    internal static void GetWarheadsPostfix(Airbase __instance, ref int __result)
    {
        if (rawWarheadCount > 0 || __instance.CurrentHQ == null)
        {
            return;
        }

        __result = __instance.CurrentHQ.GetWarheadStockpile();
    }

    /// <summary>
    /// A destroyed munitions bunker never leaves <c>Airbase.stores</c> (nothing calls
    /// <c>RemoveStorage</c>) and never comes back (<c>WarheadStorage.selfDisabled</c> is sticky, even
    /// through <c>Repair</c>). <c>AddWarheadStockpile</c> still counts it as storage, so a base whose
    /// bunkers are all dead scores lowest and wins every split, and <c>Airbase.AddWarheads</c> then
    /// falls back to <c>stores[0]</c> - the dead bunker - where <c>GetWarheads</c> never counts it.
    /// Every warhead after the first bunker kill vanished. Dropping dead stores first fixes both.
    /// </summary>
    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.AddWarheadStockpile))]
    [HarmonyPrefix]
    internal static void PruneDeadWarheadStoresPrefix(FactionHQ __instance)
    {
        foreach (Airbase airbase in __instance.GetAirbases())
        {
            if (airbase != null)
            {
                airbase.stores.RemoveAll(store => store == null || store.Disabled);
            }
        }
    }

    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.GetWarheadStockpile))]
    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.AddWarheadStockpile))]
    [HarmonyPrefix]
    internal static void RawWarheadCountPrefix()
    {
        rawWarheadCount++;
    }

    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.GetWarheadStockpile))]
    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.AddWarheadStockpile))]
    [HarmonyFinalizer]
    internal static void RawWarheadCountFinalizer()
    {
        rawWarheadCount--;
    }

    /// <summary>
    /// The rearm half of the shared pool: a nuclear round is loaded from any rearmer, a munitions
    /// truck in the field included. <c>Rearmer.ProcessRearmRequest</c> only counted warheads when the
    /// rearmer stood inside its nearest base, so a ballistic launcher that had fired never reloaded.
    /// That range test is the method's only <c>FastMath.InRange</c>.
    /// </summary>
    [HarmonyPatch(typeof(Rearmer), nameof(Rearmer.ProcessRearmRequest))]
    [HarmonyTranspiler]
    internal static IEnumerable<CodeInstruction> AnyRearmerLoadsWarheads(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo inRange = AccessTools.Method(typeof(FastMath), nameof(FastMath.InRange), new[] { typeof(GlobalPosition), typeof(GlobalPosition), typeof(float) });
        MethodInfo always = AccessTools.Method(typeof(CommanderEconomyPatches), nameof(WarheadsInReach));
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(inRange))
            {
                instruction.operand = always;
            }

            yield return instruction;
        }
    }

    /// <summary>
    /// The spending half of the shared pool: what this base's bunkers cannot cover is taken from
    /// the faction's other bases.
    /// </summary>
    [HarmonyPatch(typeof(Airbase), nameof(Airbase.RemoveWarheads))]
    [HarmonyPrefix]
    internal static bool RemoveWarheadsPrefix(Airbase __instance, int number)
    {
        FactionHQ? hq = __instance.CurrentHQ;
        if (rawWarheadCount > 0 || hq == null || number <= 0)
        {
            return true;
        }

        rawWarheadCount++;
        try
        {
            number -= TakeWarheads(__instance, number);
            foreach (Airbase airbase in hq.GetAirbases())
            {
                if (number <= 0)
                {
                    break;
                }

                if (airbase != null && !ReferenceEquals(airbase, __instance))
                {
                    number -= TakeWarheads(airbase, number);
                }
            }
        }
        finally
        {
            rawWarheadCount--;
        }

        return false;
    }

    /// <summary>
    /// The naval dock is built from the <c>VehicleDepot1</c> prefab, so its depot registers itself
    /// on spawn and again on repair or capture. On the faction's depot list it rolled ground reserve
    /// out onto the pier and answered every "is there a depot at this base" with yes.
    /// <c>CommanderEconomyService.SpawnNavalDock</c> takes back the first registration.
    /// </summary>
    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.AddDepot))]
    [HarmonyPrefix]
    internal static bool AddDepotPrefix(VehicleDepot depot)
    {
        return CommanderEconomyService.Instance?.IsBuiltNavalDock(CommanderGameAccess.GetDepotOwner(depot)) != true;
    }

    /// <summary>
    /// <c>Unit.unitName</c> is an initialOnly SyncVar: it travels in the spawn message and never
    /// again, so a rename after <c>Spawn</c> stays on the host and a guest's map hover reads the
    /// prefab. This is the last point before that message, and a guest needs no mod code for it.
    /// </summary>
    [HarmonyPatch(typeof(Building), "OnStartServer")]
    [HarmonyPrefix]
    internal static void BuildingStartServerPrefix(Building __instance)
    {
        string? name = CommanderEconomyService.GetSpawnName(__instance);
        if (name != null)
        {
            __instance.unitName = name;
        }
    }

    [HarmonyPatch(typeof(Factory), "Produce")]
    [HarmonyPostfix]
    internal static void ProducePostfix(Factory __instance, bool __state)
    {
        // Harmony runs a postfix even when a prefix skipped the original; __state is only set
        // when the original ran and delivered this tick.
        Unit attached = __instance.attachedUnit;
        if (!__state
            || attached == null
            || __instance.ProductionUnit == null
            || __instance.ProductionUnit is ShipDefinition
            || CommanderDraftService.IsDraftMission)
        {
            return;
        }

        int bonus = CommanderEconomyService.GetFactoryOutput(attached) - 1;
        FactionHQ hq = attached.NetworkHQ;

        // AddSupplyUnit is [Server]: it throws rather than no-ops on a pure client.
        if (bonus > 0 && hq != null && hq.IsServer)
        {
            hq.AddSupplyUnit(__instance.ProductionUnit, bonus);
        }
    }

    /// <summary>
    /// Only mission buildings can be repaired; a commander-built one is lost when it is destroyed
    /// and its wreck is cleared (<c>RemoveBuiltWrecks</c>). <c>Repairer</c> asks
    /// <c>NeedsRepair</c> before every <c>Repair</c> call and the mod's own target searches read
    /// it too; <c>FactionHQ.TryGetUnitNeedingRepair</c> reads <c>GetRepairPriority</c>, which
    /// checks the private field, so both are answered or a crew still drives there.
    /// </summary>
    [HarmonyPatch(typeof(Building), nameof(Building.NeedsRepair))]
    [HarmonyPostfix]
    internal static void NeedsRepairPostfix(Building __instance, ref bool __result)
    {
        if (__result && IsUnrepairable(__instance))
        {
            __result = false;
        }
    }

    [HarmonyPatch(typeof(Building), nameof(Building.GetRepairPriority))]
    [HarmonyPostfix]
    internal static void GetRepairPriorityPostfix(Building __instance, ref float __result)
    {
        if (__result > 0f && IsUnrepairable(__instance))
        {
            __result = 0f;
        }
    }

    /// <summary>
    /// A destroyed building drops its wreck (and fragments) under <c>Datum.origin</c>, not under
    /// itself, so a despawned building left the wreck behind forever. Every peer spawned its own,
    /// so every peer clears its own: on unspawn (scene objects are only reset) and on destroy.
    /// </summary>
    [HarmonyPatch(typeof(Building), "OnStopClient")]
    [HarmonyPrefix]
    internal static void OnStopClientPrefix(Building __instance)
    {
        ClearWreckage(__instance);
    }

    [HarmonyPatch(typeof(Unit), "OnDestroy")]
    [HarmonyPrefix]
    internal static void OnDestroyPrefix(Unit __instance)
    {
        if (__instance is Building building)
        {
            ClearWreckage(building);
        }
    }

    [HarmonyPatch(typeof(Building), nameof(Building.UnitDisabled))]
    [HarmonyPostfix]
    internal static void UnitDisabledPostfix(Building __instance, bool newState)
    {
        if (newState)
        {
            DisabledAt[__instance] = Time.time;
            SpawnSkippedWreck(__instance);
        }
        else
        {
            DisabledAt.Remove(__instance);
        }
    }

    /// <summary>Every peer, on the income tick.</summary>
    internal static void ClearParkedWrecks()
    {
        for (int i = ParkedWrecks.Count - 1; i >= 0; i--)
        {
            if (Time.time >= ParkedWrecks[i].ClearAt)
            {
                DestroyAll(ParkedWrecks[i].Wreck);
                ParkedWrecks.RemoveAt(i);
            }
        }
    }

    /// <summary>Commander-built ones never; a mission wreck neither, except the starting depot.</summary>
    private static bool IsUnrepairable(Building building)
    {
        return CommanderEconomyService.IsCommanderBuilt(building)
            || (building.disabled && CommanderEconomyService.DespawnsWhenWrecked(building));
    }

    /// <summary>
    /// The game drops no wreck in the first 10 s after a scene load (joining counts), so a building
    /// destroyed then sank whole and vanished. A commander-built one gets its wreck anyway, the same
    /// way <c>Building.UnitDisabled</c> makes it.
    /// </summary>
    private static void SpawnSkippedWreck(Building building)
    {
        GameObject? prefab = WreckagePrefab(building);
        List<GameObject>? spawned = WreckageSpawn(building);
        if (prefab == null
            || (spawned != null && spawned.Count > 0)
            || GameManager.gameState == GameState.Editor
            || !CommanderEconomyService.IsCommanderBuilt(building))
        {
            return;
        }

        spawned ??= WreckageSpawn(building) = new List<GameObject>();
        Transform transform = building.transform;
        GameObject wreck = Object.Instantiate(prefab, transform.position, transform.rotation, Datum.origin);
        spawned.Add(wreck);
        foreach (MeshRenderer renderer in building.GetComponentsInChildren<MeshRenderer>())
        {
            renderer.enabled = false;
        }

        foreach (Collider collider in building.GetComponentsInChildren<Collider>())
        {
            collider.enabled = false;
        }

        FragmentManager? fragments = wreck.GetComponent<FragmentManager>();
        if (fragments != null)
        {
            spawned.AddRange(fragments.GetWreckageObjects());
        }
    }

    private static void ClearWreckage(Building building)
    {
        List<GameObject>? wreckage = WreckageSpawn(building);
        if (DisabledAt.TryGetValue(building, out float since))
        {
            DisabledAt.Remove(building);

            // The game deletes some destroyed buildings right after they collapse; their wreck
            // still stands for the full time, as a commander-built one swept by the economy does.
            float clearAt = since + CommanderEconomyService.BuiltWreckSeconds;
            if (wreckage != null && wreckage.Count > 0 && Time.time < clearAt)
            {
                ParkedWrecks.Add((new List<GameObject>(wreckage), clearAt));
                wreckage.Clear();
                return;
            }
        }

        if (wreckage != null)
        {
            DestroyAll(wreckage);
        }
    }

    private static void DestroyAll(List<GameObject> wreckage)
    {
        for (int i = 0; i < wreckage.Count; i++)
        {
            if (wreckage[i] != null)
            {
                Object.Destroy(wreckage[i]);
            }
        }

        wreckage.Clear();
    }

    private static int TakeWarheads(Airbase airbase, int wanted)
    {
        int taken = UnityEngine.Mathf.Min(airbase.GetWarheads(), wanted);
        if (taken > 0)
        {
            airbase.RemoveWarheads(taken);
        }

        return taken;
    }

    private static bool WarheadsInReach(GlobalPosition _, GlobalPosition __, float ___)
    {
        return true;
    }

    /// <summary>
    /// A guest's copy of a despawned scene unit (the map depot the duel removes) is only deactivated,
    /// like the host's: forget it, or it stays a selectable, invisible unit on the guest. Only inside
    /// the host's despawn message: a guest leaving the match unspawns every scene object the same way.
    /// </summary>
    [HarmonyPatch(typeof(Mirage.ClientObjectManager), "OnObjectDestroy")]
    private static class SceneUnitDestroyMessage
    {
        internal static void Prefix()
        {
            inDestroyMessage = true;
        }

        internal static void Finalizer()
        {
            inDestroyMessage = false;
        }
    }

    [HarmonyPatch(typeof(Mirage.ClientObjectManager), "UnSpawn")]
    private static class SceneUnitUnspawn
    {
        internal static void Postfix(Mirage.NetworkIdentity identity)
        {
            if (inDestroyMessage && identity != null && identity.IsSceneObject && identity.TryGetComponent(out Unit unit))
            {
                CommanderGameAccess.ForgetDeactivatedUnit(unit);
            }
        }
    }
}
