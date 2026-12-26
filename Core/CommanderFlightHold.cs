using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Flies the player's own aircraft while the Commander view is open from the cockpit.
/// <c>PilotPlayerState</c> reads the same keys and mouse the RTS camera uses (WASD is pitch and
/// roll, the left button is Fire), so both of its ticks are skipped and the game's own autopilot
/// holds the course and height above ground the aircraft had when the view opened, with
/// <c>AutoAim</c> (the aeroplane overload, or the helicopter one for helicopters and tiltwings),
/// auto-hover off. On the ground it just sits on its brakes.
/// </summary>
[HarmonyPatch(typeof(PilotPlayerState))]
internal static class CommanderFlightHold
{
    private const float HoldLookAheadMeters = 5000f;
    private const float HoldBankDegrees = 45f;

    /// <summary>Floor on the terrain-follow height, so a low entry is not flown at treetop level.</summary>
    private const float MinHoldHeightAboveGround = 150f;

    /// <summary>LOW LEVEL on the selection bar's slider, as a height above ground.</summary>
    private const float LowLevelHeightAboveGround = 60f;

    private static GlobalPosition holdPoint;
    private static Vector3 holdHeading;
    private static float holdHeightAboveGround;

    /// <summary>The local aircraft while the autopilot is flying it for the Commander view, else null.</summary>
    internal static Aircraft? HeldAircraft { get; private set; }

    /// <summary>
    /// The selection bar's ALTITUDE for the held aircraft, on the Air Command slider's scale: 0 is
    /// AUTO (the height it had when the view opened), below 0 LOW LEVEL, else metres above ground.
    /// Local only: the player's own aircraft is flown by this client, so nothing goes on the wire.
    /// </summary>
    internal static float OrderedAltitude { get; set; }

    [HarmonyPrefix]
    [HarmonyPatch(nameof(PilotPlayerState.UpdateState))]
    private static bool UpdatePrefix(Pilot pilot)
    {
        return !IsHolding(pilot);
    }

    [HarmonyPrefix]
    [HarmonyPatch(nameof(PilotPlayerState.FixedUpdateState))]
    private static bool FixedUpdatePrefix(Pilot pilot)
    {
        if (!IsHolding(pilot))
        {
            return true;
        }

        Hold(pilot.aircraft);
        return false;
    }

    private static bool IsHolding(Pilot pilot)
    {
        if (CommanderPlugin.Instance?.IsCommanderModeActive != true
            || pilot.aircraft == null
            || !GameManager.GetLocalAircraft(out Aircraft local)
            || local != pilot.aircraft)
        {
            HeldAircraft = null;
            return false;
        }

        return true;
    }

    private static void Hold(Aircraft aircraft)
    {
        if (HeldAircraft != aircraft)
        {
            HeldAircraft = aircraft;
            OrderedAltitude = 0f;
            holdPoint = aircraft.GlobalPosition();
            holdHeightAboveGround = Mathf.Max(aircraft.radarAlt, MinHoldHeightAboveGround);
            Vector3 forward = aircraft.cockpit.xform.forward;
            holdHeading = new Vector3(forward.x, 0f, forward.z).normalized;
            if (holdHeading == Vector3.zero)
            {
                holdHeading = Vector3.forward;
            }
        }

        ControlInputs inputs = aircraft.GetInputs();
        if (aircraft.radarAlt < aircraft.definition.spawnOffset.y + 1f)
        {
            inputs.pitch = 0f;
            inputs.roll = 0f;
            inputs.yaw = 0f;
            inputs.throttle = 0f;
            inputs.brake = 1f;
            aircraft.FilterInputs();
            return;
        }

        // Auto-hover (helicopters, tiltwings, the Vagrant) brakes the aircraft to a stop on top of
        // whatever the autopilot asks for, so it is switched off for the cruise.
        if (aircraft.IsAutoHoverEnabled())
        {
            aircraft.GetControlsFilter().SetAutoHover(false);
        }

        float height = OrderedAltitude > 0f ? OrderedAltitude
            : OrderedAltitude < 0f ? LowLevelHeightAboveGround
            : holdHeightAboveGround;

        // The point slides ahead with the aircraft, so it never arrives and never turns round. It
        // carries the wanted height too, so a slider change climbs or descends rather than relying
        // on the terrain-follow alone.
        GlobalPosition here = aircraft.GlobalPosition();
        GlobalPosition ahead = new(
            here.x + (holdHeading.x * HoldLookAheadMeters),
            OrderedAltitude == 0f ? holdPoint.y : here.y + (height - aircraft.radarAlt),
            here.z + (holdHeading.z * HoldLookAheadMeters));

        // Helicopters and tiltwings only override the five-argument AutoAim, so the aeroplane
        // overload below would do nothing for them. This is how the AI transport helicopters
        // cruise: flight assist on, terrain followed with the autopilot's own obstacle avoidance.
        if (aircraft.autopilot is not AutopilotPlane)
        {
            aircraft.SetFlightAssist(enabled: true);
            aircraft.autopilot.AutoAim(ahead, height, Vector3.zero, Vector3.zero, true);
            return;
        }

        inputs.throttle = Mathf.Max(inputs.throttle, aircraft.GetAircraftParameters().cruiseThrottle);

        // Without followTerrain AutoAim flies dead level and only nudges up at the last moment, so
        // rising ground took the aircraft. Following terrain holds the height above ground it opened at.
        aircraft.autopilot.AutoAim(ahead, true, false, false, 1f, HoldBankDegrees, true, height, Vector3.zero);
    }
}
