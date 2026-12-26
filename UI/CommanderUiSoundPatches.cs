using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Hears every button, check box and slider of the mod for <see cref="CommanderUiSounds"/>. Other
/// mods' IMGUI runs through the same methods, so only controls drawn in our skin count.
/// </summary>
[HarmonyPatch(typeof(GUI))]
internal static class CommanderUiSoundPatches
{
    [HarmonyPatch("DoButton", typeof(Rect), typeof(int), typeof(GUIContent), typeof(GUIStyle))]
    [HarmonyPostfix]
    internal static void DoButtonPostfix(Rect position, GUIStyle style, bool __result)
    {
        if (!ReferenceEquals(GUI.skin, CommanderUiTheme.Skin))
        {
            return;
        }

        if (__result)
        {
            CommanderUiSounds.Say(ReferenceEquals(style, CommanderUiTheme.PrimaryButton) ? CommanderUiSound.Confirm
                : ReferenceEquals(style, CommanderUiTheme.DangerButton) ? CommanderUiSound.Danger
                : CommanderUiSound.Click);
        }

        CommanderUiSounds.NoteHover(position);
    }

    [HarmonyPatch("DoToggle", typeof(Rect), typeof(int), typeof(bool), typeof(GUIContent), typeof(GUIStyle))]
    [HarmonyPostfix]
    internal static void DoTogglePostfix(Rect position, bool value, bool __result)
    {
        if (!ReferenceEquals(GUI.skin, CommanderUiTheme.Skin))
        {
            return;
        }

        if (__result != value)
        {
            CommanderUiSounds.Say(__result ? CommanderUiSound.ToggleOn : CommanderUiSound.ToggleOff);
        }

        CommanderUiSounds.NoteHover(position);
    }

    // Scroll bars are sliders too, in their own style: they stay silent.
    [HarmonyPatch(
        nameof(GUI.Slider),
        typeof(Rect),
        typeof(float),
        typeof(float),
        typeof(float),
        typeof(float),
        typeof(GUIStyle),
        typeof(GUIStyle),
        typeof(bool),
        typeof(int),
        typeof(GUIStyle))]
    [HarmonyPostfix]
    internal static void SliderPostfix(float value, GUIStyle slider, float __result)
    {
        if (__result != value
            && ReferenceEquals(GUI.skin, CommanderUiTheme.Skin)
            && ReferenceEquals(slider, GUI.skin.horizontalSlider))
        {
            CommanderUiSounds.Say(CommanderUiSound.Slider);
        }
    }
}
