using System;
using System.Reflection;
using BepInEx.Bootstrap;

namespace GroundControlRts;

/// <summary>
/// Ground Control's side of Ground Control Factions, the separate up-to-ten-factions plugin (its own repo). Optional at build
/// and at run time: no reference to its DLL, its <c>FactionsApi</c> is found by reflection when it has loaded, and without it
/// every call here is a no-op.
/// </summary>
/// <remarks>
/// With both installed, Ground Control's defeats knock a faction out (<see cref="CommanderVictoryService"/>
/// hands Ground Control Factions the knockout) beside Ground Control Factions's own no-base rule, holds its base deal until the Champions deal is done, and kits
/// out each faction it gives a base with a depot and a munitions bunker.
/// </remarks>
internal static class CommanderFactionsBridge
{
    internal const string PluginId = "com.groundcontrol.factions";

    private static Func<FactionHQ, bool>? isEliminated;
    private static Func<FactionHQ, string, bool>? eliminate;
    private static Func<FactionHQ?, FactionHQ?, bool>? areAllied;
    private static Func<FactionHQ?, FactionHQ?, bool>? areTeammates;
    private static Func<FactionHQ?, FactionHQ?, bool>? hasOffered;
    private static Func<bool>? diplomacyEnabled;
    private static Func<FactionHQ?, FactionHQ?, float>? pactSecondsLeft;
    private static Func<FactionHQ?, FactionHQ?, float>? warSecondsLeft;
    private static Func<int>? diplomacyVersion;
    private static Func<int[]>? treatyIds;
    private static Func<int, string, object?>? treatyField;
    private static Func<int, FactionHQ?, int, int, string?, byte[]?, byte[]?, string?>? sendTreaty;
    private static Func<int, byte[]?, string?>? answerTreaty;
    private static Func<FactionHQ?, int>? overflowOf;

    internal static bool Loaded { get; private set; }

    /// <summary>Ground Control Factions's Diplomacy setting is on this match (the DIPLOMACY window shows).</summary>
    internal static bool DiplomacyEnabled => diplomacyEnabled != null && treatyIds != null && diplomacyEnabled();

    /// <summary>Goes up on every diplomatic change.</summary>
    internal static int DiplomacyVersion => diplomacyVersion != null ? diplomacyVersion() : 0;

    /// <summary>Plugin load. Ground Control Factions is a soft dependency, so it has loaded first if present.</summary>
    internal static void Hook()
    {
        if (!Chainloader.PluginInfos.TryGetValue(PluginId, out BepInEx.PluginInfo info) || info.Instance == null)
        {
            return;
        }

        Type? api = info.Instance.GetType().Assembly.GetType("GroundControlFactions.FactionsApi");
        if (api == null)
        {
            CommanderPlugin.Log.LogWarning("Ground Control Factions found but it has no FactionsApi: running without it.");
            return;
        }

        try
        {
            // ExternalVictory stays off: Ground Control Factions's own "no base for 30 s" rule runs beside Ground
            // Control's, which knocks a duel's faction out sooner (its starting base). In the first
            // 8-faction soak a faction sat at no bases for 8 game minutes and Ground Control's check
            // never reached it.
            SetHook(api, "HoldDeal", new Func<bool>(() => CommanderEnemyCommanderService.IsChampionsMission
                && CommanderEconomyService.Instance != null
                && !CommanderEconomyService.Instance.ChampionsDealt));
            SetHook(api, "GiveStartingKit", new Action<FactionHQ, Airbase>((hq, airbase) => CommanderEconomyService.Instance?.GiveBaseDepots(hq, airbase)));
            SetHook(api, "IsBystander", new Func<FactionHQ, bool>(CommanderLeviathanDeepService.IsDeep));
            SetHook(api, "Announce", new Action<string>(text => CommanderAlertService.Instance?.NotifyCapture(text)));
            isEliminated = (Func<FactionHQ, bool>)Delegate.CreateDelegate(typeof(Func<FactionHQ, bool>), api.GetMethod("IsEliminated", new[] { typeof(FactionHQ) })!);
            eliminate = (Func<FactionHQ, string, bool>)Delegate.CreateDelegate(typeof(Func<FactionHQ, string, bool>), api.GetMethod("Eliminate", new[] { typeof(FactionHQ), typeof(string) })!);

            // Diplomacy came later: an older Ground Control Factions just has no alliances.
            MethodInfo? allied = api.GetMethod("AreAllied", new[] { typeof(FactionHQ), typeof(FactionHQ) });
            MethodInfo? offered = api.GetMethod("HasOffered", new[] { typeof(FactionHQ), typeof(FactionHQ) });
            MethodInfo? enabled = api.GetProperty("DiplomacyEnabled", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
            if (allied != null && offered != null && enabled != null)
            {
                areAllied = (Func<FactionHQ?, FactionHQ?, bool>)Delegate.CreateDelegate(typeof(Func<FactionHQ?, FactionHQ?, bool>), allied);
                hasOffered = (Func<FactionHQ?, FactionHQ?, bool>)Delegate.CreateDelegate(typeof(Func<FactionHQ?, FactionHQ?, bool>), offered);
                diplomacyEnabled = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), enabled);
            }

            // Treaty documents came later still: without them the DIPLOMACY window stays hidden.
            MethodInfo? pact = api.GetMethod("PactSecondsLeft", new[] { typeof(FactionHQ), typeof(FactionHQ) });
            MethodInfo? version = api.GetMethod("DiplomacyVersion", Type.EmptyTypes);
            MethodInfo? ids = api.GetMethod("TreatyIds", Type.EmptyTypes);
            MethodInfo? field = api.GetMethod("TreatyField", new[] { typeof(int), typeof(string) });
            MethodInfo? send = api.GetMethod("SendTreaty", new[] { typeof(int), typeof(FactionHQ), typeof(int), typeof(int), typeof(string), typeof(byte[]), typeof(byte[]) });
            MethodInfo? answer = api.GetMethod("AnswerTreaty", new[] { typeof(int), typeof(byte[]) });
            if (pact != null && version != null && ids != null && field != null && send != null && answer != null)
            {
                pactSecondsLeft = (Func<FactionHQ?, FactionHQ?, float>)Delegate.CreateDelegate(typeof(Func<FactionHQ?, FactionHQ?, float>), pact);
                diplomacyVersion = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), version);
                treatyIds = (Func<int[]>)Delegate.CreateDelegate(typeof(Func<int[]>), ids);
                treatyField = (Func<int, string, object?>)Delegate.CreateDelegate(typeof(Func<int, string, object?>), field);
                sendTreaty = (Func<int, FactionHQ?, int, int, string?, byte[]?, byte[]?, string?>)Delegate.CreateDelegate(typeof(Func<int, FactionHQ?, int, int, string?, byte[]?, byte[]?, string?>), send);
                answerTreaty = (Func<int, byte[]?, string?>)Delegate.CreateDelegate(typeof(Func<int, byte[]?, string?>), answer);
            }

            // Starting teams came later again: without them no team shares pings.
            MethodInfo? teammates = api.GetMethod("AreTeammates", new[] { typeof(FactionHQ), typeof(FactionHQ) });
            if (teammates != null)
            {
                areTeammates = (Func<FactionHQ?, FactionHQ?, bool>)Delegate.CreateDelegate(typeof(Func<FactionHQ?, FactionHQ?, bool>), teammates);
            }

            MethodInfo? war = api.GetMethod("WarSecondsLeft", new[] { typeof(FactionHQ), typeof(FactionHQ) });
            if (war != null)
            {
                warSecondsLeft = (Func<FactionHQ?, FactionHQ?, float>)Delegate.CreateDelegate(typeof(Func<FactionHQ?, FactionHQ?, float>), war);
            }

            MethodInfo? overflow = api.GetMethod("OverflowOf", new[] { typeof(FactionHQ) });
            if (overflow != null)
            {
                overflowOf = (Func<FactionHQ?, int>)Delegate.CreateDelegate(typeof(Func<FactionHQ?, int>), overflow);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NullReferenceException or TargetException)
        {
            CommanderPlugin.Log.LogWarning($"Ground Control Factions found but its FactionsApi does not match this version: running without it. {ex.Message}");
            return;
        }

        Loaded = true;
        CommanderPlugin.Log.LogInfo("Ground Control Factions found: Ground Control knocks out its beaten factions and kits out its bases.");
    }

    internal static bool IsEliminated(FactionHQ hq)
    {
        return isEliminated != null && isEliminated(hq);
    }

    /// <summary>Knocks a beaten faction out of a free-for-all. True once the match is decided.</summary>
    internal static bool Eliminate(FactionHQ hq, string reason)
    {
        return eliminate != null && eliminate(hq, reason);
    }

    /// <summary>Two factions are allies: they do not fight, and their AI leaves each other's bases alone.</summary>
    internal static bool AreAllied(FactionHQ? a, FactionHQ? b)
    {
        return areAllied != null && areAllied(a, b);
    }

    /// <summary>Allied since the start (same <c>GC Team</c>): they share pings and airbases.</summary>
    internal static bool AreTeammates(FactionHQ? a, FactionHQ? b)
    {
        return areTeammates != null && areTeammates(a, b);
    }

    /// <summary>Allied or under a pact: neither may be ordered to attack the other.</summary>
    internal static bool AreFriends(FactionHQ? a, FactionHQ? b)
    {
        return a != null && b != null && !ReferenceEquals(a, b) && (AreAllied(a, b) || PactSecondsLeft(a, b) > 0f);
    }

    /// <summary><paramref name="from"/> has an offer of alliance open to <paramref name="to"/>.</summary>
    internal static bool HasOffered(FactionHQ? from, FactionHQ? to)
    {
        return hasOffered != null && hasOffered(from, to);
    }

    /// <summary>Seconds left on the two factions' non-aggression pact, 0 with none.</summary>
    internal static float PactSecondsLeft(FactionHQ? a, FactionHQ? b)
    {
        return pactSecondsLeft != null ? pactSecondsLeft(a, b) : 0f;
    }

    /// <summary>Seconds until a declared war ends the two factions' alliance, 0 with none.</summary>
    internal static float WarSecondsLeft(FactionHQ? a, FactionHQ? b)
    {
        return warSecondsLeft != null ? warSecondsLeft(a, b) : 0f;
    }

    /// <summary>The faction's overflow threshold in thousands (funds over it go to its allies), 0 when off.</summary>
    internal static int OverflowOf(FactionHQ? hq)
    {
        return overflowOf != null ? overflowOf(hq) : 0;
    }

    internal static int[] TreatyIds()
    {
        return treatyIds != null ? treatyIds() : Array.Empty<int>();
    }

    /// <summary>A field of a treaty, as Ground Control Factions's <c>FactionsApi.TreatyField</c> names them.</summary>
    internal static T TreatyField<T>(int id, string field, T fallback)
    {
        return treatyField != null && treatyField(id, field) is T value ? value : fallback;
    }

    /// <summary>The local faction sends a treaty. Null when sent, else why not.</summary>
    internal static string? SendTreaty(int kind, FactionHQ to, int minutes, int tribute, string text, byte[] ink, byte[] signature)
    {
        return sendTreaty != null ? sendTreaty(kind, to, minutes, tribute, text, ink, signature) : "Ground Control Factions is too old for treaties.";
    }

    /// <summary>The local faction signs a treaty, tears it up (null signature) or withdraws its own.</summary>
    internal static string? AnswerTreaty(int id, byte[]? signature)
    {
        return answerTreaty != null ? answerTreaty(id, signature) : "Ground Control Factions is too old for treaties.";
    }

    private static void SetHook(Type api, string name, Delegate hook)
    {
        api.GetProperty(name, BindingFlags.Public | BindingFlags.Static)!.SetValue(null, hook);
    }
}
