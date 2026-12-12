using HarmonyLib;
using TMPro;

namespace GroundControlRts;

/// <summary>
/// The loadout screen's RCS and T/W read a preview aircraft the AIR techs never touch, as it is
/// no registered unit: they are rewritten with the faction's coatings and turbines on top.
/// </summary>
[HarmonyPatch(typeof(AircraftSelectionMenu), "UpdateReadouts")]
internal static class CommanderLoadoutStatsPatches
{
    private static readonly AccessTools.FieldRef<AircraftSelectionMenu, Aircraft> PreviewRef = AccessTools.FieldRefAccess<AircraftSelectionMenu, Aircraft>("previewAircraft");
    private static readonly AccessTools.FieldRef<AircraftSelectionMenu, TMP_Text> RcsRef = AccessTools.FieldRefAccess<AircraftSelectionMenu, TMP_Text>("RCS");
    private static readonly AccessTools.FieldRef<AircraftSelectionMenu, float> GrossWeightRef = AccessTools.FieldRefAccess<AircraftSelectionMenu, float>("cachedGrossWeight");
    private static readonly System.Action<AircraftSelectionMenu, float, float> ShowTwr = AccessTools.MethodDelegate<System.Action<AircraftSelectionMenu, float, float>>(AccessTools.Method(typeof(AircraftSelectionMenu), "ShowTWR"));
    private static readonly System.Action<AircraftSelectionMenu, float, float> ShowPwr = AccessTools.MethodDelegate<System.Action<AircraftSelectionMenu, float, float>>(AccessTools.Method(typeof(AircraftSelectionMenu), "ShowPWR"));

    [HarmonyPostfix]
    internal static void Postfix(AircraftSelectionMenu __instance)
    {
        Aircraft preview = PreviewRef(__instance);
        if (preview == null || preview.definition == null || CameraStateManager.cameraMode != CameraMode.selection)
        {
            return;
        }

        FactionHQ? hq = preview.NetworkHQ;
        float rcs = preview.RCS + (preview.definition.radarSize * (CommanderEconomyService.RcsFactor(hq) - 1f));
        RcsRef(__instance).text = $"{rcs:F4}";

        float weight = GrossWeightRef(__instance);
        if (weight <= 0f)
        {
            return;
        }

        if (preview.GetMaxPower(out float power))
        {
            ShowPwr(__instance, power * CommanderEconomyService.GetResearchFactor(hq, CommanderTech.UpratedTurbines), weight);
        }
        else if (preview.GetMaxThrust(out float thrust))
        {
            ShowTwr(__instance, thrust * CommanderEconomyService.ThrustFactor(hq), weight);
        }
    }
}
