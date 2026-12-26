using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;

namespace GroundControlRts;

/// <summary>In a big air battle, AI aircraft fly on the game's simple physics unless the camera is near them.</summary>
/// <remarks>
/// <c>Aircraft.CheckRadarAlt</c> gives every AI aircraft within 15 km of the camera its full physics
/// (a rigidbody and joints per part) and takes it back past 22 km, so in a big battle all of them have it:
/// 84 aircraft made one physics step cost 14 ms against 6 ms for 22, and the game steps 60 times a
/// second. A player's own aircraft never comes here (the caller returns on <c>playerRef</c>). An aircraft
/// with a sling load, and every aircraft in a smaller battle, keeps the game's distances.
/// </remarks>
[HarmonyPatch(typeof(Aircraft), nameof(Aircraft.CheckRadarAlt))]
internal static class CommanderAircraftPhysicsPatches
{
    private const float GameFullMeters = 15000f;
    private const float GameSimpleMeters = 22000f;
    private const float FullMeters = 1500f;
    private const float SimpleMeters = 2500f;

    /// <summary>Aircraft on the map, all sides, before the distances shrink.</summary>
    private const int BigBattleAircraft = 30;

    private const float CountIntervalSeconds = 5f;

    private static readonly AccessTools.FieldRef<Aircraft, Unit> SlungUnitRef =
        AccessTools.FieldRefAccess<Aircraft, Unit>("slungUnit");

    private static float nextCountAt;
    private static bool bigBattle;

    [HarmonyTranspiler]
    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        int swapped = 0;
        foreach (CodeInstruction instruction in instructions)
        {
            yield return instruction;
            if (instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is GameFullMeters or GameSimpleMeters)
            {
                swapped++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return CodeInstruction.Call(typeof(CommanderAircraftPhysicsPatches), nameof(Range));
            }
        }

        if (swapped != 2)
        {
            CommanderPlugin.Log.LogWarning($"Aircraft physics range: found {swapped} of 2 distances, so big air battles run slower.");
        }
    }

    internal static float Range(float gameMeters, Aircraft aircraft)
    {
        if (SlungUnitRef(aircraft) != null || !IsBigBattle())
        {
            return gameMeters;
        }

        return gameMeters < GameSimpleMeters ? FullMeters : SimpleMeters;
    }

    private static bool IsBigBattle()
    {
        if (!CommanderScheduler.IsDueRealtime(ref nextCountAt, CountIntervalSeconds))
        {
            return bigBattle;
        }

        int count = 0;
        foreach (Unit unit in UnitRegistry.allUnits)
        {
            count += unit is Aircraft && !unit.disabled ? 1 : 0;
        }

        bigBattle = count >= BigBattleAircraft;
        return bigBattle;
    }
}
