using HarmonyLib;
using Mirage;
using UnityEngine;

namespace GroundControlRts;

[HarmonyPatch]
internal static class CommanderForwardBasePatches
{
    // True while the game announces another team's new forward base, which only that team should hear.
    private static bool muteAirbaseAdded;

    [HarmonyPatch(typeof(Airbase), "OnStartClientOnly")]
    [HarmonyPrefix]
    internal static void OnStartClientOnlyPrefix(Airbase __instance)
    {
        CommanderForwardBase.RestoreOnGuest(__instance);
    }

    // The game tells every client "<base> has been captured by <faction>" when a faction gains an airbase.
    [HarmonyPatch(typeof(FactionHQ), "OnAirbaseAdded")]
    [HarmonyPrefix]
    internal static void OnAirbaseAddedPrefix(FactionHQ __instance, NetworkBehaviorSyncvar<Airbase> value)
    {
        muteAirbaseAdded = !GameManager.IsLocalHQ(__instance) && CommanderForwardBase.IsForwardBase(value.Value);
    }

    [HarmonyPatch(typeof(FactionHQ), "OnAirbaseAdded")]
    [HarmonyFinalizer]
    internal static void OnAirbaseAddedFinalizer()
    {
        muteAirbaseAdded = false;
    }

    [HarmonyPatch(typeof(GameplayUI), nameof(GameplayUI.GameMessage), typeof(string))]
    [HarmonyPrefix]
    internal static bool GameMessagePrefix()
    {
        return !muteAirbaseAdded;
    }

    [HarmonyPatch(typeof(SoundManager), nameof(SoundManager.PlayInterfaceOneShot), typeof(AudioClip))]
    [HarmonyPrefix]
    internal static bool PlayInterfaceOneShotPrefix()
    {
        return !muteAirbaseAdded;
    }
}
