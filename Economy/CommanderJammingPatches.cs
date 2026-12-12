using System.Collections.Generic;
using HarmonyLib;

namespace GroundControlRts;

/// <summary>
/// The host's <c>Unit.Jam</c>, where every jamming pod's hit lands before it goes out to the peers.
/// Jamming Arrays makes the hit harder; Wideband Jamming spreads it onto the nearest other enemy
/// radars no farther from the jammer than its own target, one more a level.
/// </summary>
[HarmonyPatch(typeof(Unit), nameof(Unit.Jam))]
internal static class CommanderJammingPatches
{
    private static readonly List<Unit> Nearby = new();

    /// <summary>True while the extra targets are being jammed, so they are not boosted or spread again.</summary>
    private static bool spreading;

    [HarmonyPrefix]
    internal static void Prefix(Unit __instance, ref Unit.JamEventArgs args)
    {
        if (spreading)
        {
            return;
        }

        args.jamAmount *= CommanderEconomyService.JamFactor(args.jammingUnit);
        Unit jammer = args.jammingUnit;
        int extra = jammer == null ? 0 : CommanderEconomyService.GetTechLevel(jammer.NetworkHQ, CommanderTech.WidebandJamming);
        if (extra <= 0 || jammer!.NetworkHQ is not FactionHQ hq)
        {
            return;
        }

        GlobalPosition from = jammer.GlobalPosition();
        float reach = FastMath.Distance(from, __instance.GlobalPosition());
        BattlefieldGrid.GetUnitsInRangeNonAlloc(from, reach, Nearby);
        Nearby.RemoveAll(unit => unit == null
            || unit == __instance
            || unit.disabled
            || unit.NetworkHQ == null
            || unit.NetworkHQ == hq
            || !unit.HasRadarEmission()
            || !hq.IsTargetBeingTracked(unit));
        Nearby.Sort((a, b) => FastMath.Distance(from, a.GlobalPosition()).CompareTo(FastMath.Distance(from, b.GlobalPosition())));
        spreading = true;
        try
        {
            for (int i = 0; i < extra && i < Nearby.Count; i++)
            {
                Nearby[i].Jam(args);
            }
        }
        finally
        {
            spreading = false;
            Nearby.Clear();
        }
    }
}
