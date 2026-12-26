using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Bingo fuel for the AI's airframes: the tank it takes to reach the nearest field it holds, from what
/// the airframe has actually burned per kilometre so far this sortie. The fixed 5 % floor was set on the
/// Duel map; on Team Duel Inverno, bases 40-150 km apart, fighters on the front ran dry on the way home
/// and came down short of the runway.
/// </summary>
internal sealed partial class CommanderAirCommandService
{
    /// <summary>Flown distance before the burn rate is trusted: the climb out drinks far more per
    /// kilometre than the cruise home, so a short sample would send everything home at once.</summary>
    private const float BingoSampleMeters = 20000f;

    /// <summary>Head wind, the circuit and a go-around.</summary>
    private const float BingoMargin = 1.3f;

    /// <summary>
    /// True once this AI airframe's tank is down to what it needs to get home, plus the resupply floor.
    /// Sampled on the 2 s resupply sweep; a tank that has risen (topped up) starts a new sample.
    /// </summary>
    private static bool IsBingo(Aircraft aircraft, AirMission mission)
    {
        float fuel = aircraft.GetFuelLevel();
        GlobalPosition at = aircraft.GlobalPosition();
        if (!mission.BingoSampled || fuel > mission.BingoFuel + 0.01f)
        {
            mission.BingoSampled = true;
            mission.BingoFuel = fuel;
            mission.BingoLast = at;
            mission.BingoMeters = 0f;
            mission.Bingo = false;
            return false;
        }

        Vector3 step = at - mission.BingoLast;
        step.y = 0f;
        mission.BingoMeters += step.magnitude;
        mission.BingoLast = at;
        if (mission.Bingo)
        {
            return false;
        }

        float burn = mission.BingoMeters >= BingoSampleMeters ? (mission.BingoFuel - fuel) / mission.BingoMeters : 0f;
        if (burn <= 0f)
        {
            return false;
        }

        float home = float.MaxValue;
        foreach (Airbase airbase in mission.Hq.GetAirbases())
        {
            if (airbase != null && !airbase.disabled && airbase.center != null)
            {
                Vector3 to = airbase.center.GlobalPosition() - at;
                to.y = 0f;
                home = Mathf.Min(home, to.magnitude);
            }
        }

        if (home == float.MaxValue || fuel >= ResupplyFuelFloor + (burn * home * BingoMargin))
        {
            return false;
        }

        mission.Bingo = true;
        CommanderPlugin.Log.LogInfo(
            $"{CommanderGameAccess.GetUnitLabel(aircraft)} is bingo: {fuel * 100f:0} % left, {home / 1000f:0} km from its nearest field "
                + $"burning {burn * 100000f:0.00} % per km, going home.");
        return true;
    }
}
