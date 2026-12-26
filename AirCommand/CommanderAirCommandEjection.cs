namespace GroundControlRts;

/// <summary>
/// The base game's combat-state ejection check (<c>AIPilotCombatModes.EjectionCheck</c>) bails out of any
/// aircraft over 40 m whose nose points against its velocity: a tail slide. An AI fighter that pulls a
/// hard evasive climb stalls into exactly that and is abandoned whole. On Team Duel Inverno
/// four Q-4D Hammerheads went this way at 2.8 km on full tanks with no part off and no hit taken.
/// </summary>
internal sealed partial class CommanderAirCommandService
{
    /// <summary>Above this the stall is left to recover; below it the stock check runs, so an airframe
    /// that never recovers still bails out before it hits the ground.</summary>
    private const float StallRecoveryFloorMeters = 600f;

    /// <summary>The stock check's own "badly damaged" share of parts off.</summary>
    private const float EjectDetachedRatio = 0.12f;

    /// <summary>True for an intact AI airframe high enough to fly out of a tail slide.</summary>
    internal static bool IsRecoverableStall(Aircraft? aircraft)
    {
        return aircraft != null
            && aircraft.radarAlt > StallRecoveryFloorMeters
            && (aircraft.partDamageTracker == null || aircraft.partDamageTracker.GetDetachedRatio() <= EjectDetachedRatio);
    }
}
