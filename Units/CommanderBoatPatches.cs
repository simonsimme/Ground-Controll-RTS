using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The infantry mod's SF-08 RHIB runs on the game's landing craft AI, which parks any ship within its
/// radius + 100 m of the point and forgets a point behind it within 270 m. An 8 m boat sent across a short
/// stretch of water therefore never moved. This drives the last stretch right up to the point.
/// </summary>
[HarmonyPatch]
internal static class CommanderBoatPatches
{
    /// <summary>Past the 270 m inside which the game drops a point that is behind the boat.</summary>
    private const float TakeOverMeters = 300f;
    private const float StopMeters = 5f;

    /// <summary>The mod's own full throttle (60 knots); it brakes at 6 m/s2.</summary>
    private const float FullSpeed = 30.866667f;

    internal static bool IsBoat(Unit? unit)
    {
        return unit is Ship && unit.definition != null && unit.definition.jsonKey == "LEO_RHIB_SF08";
    }

    /// <summary>Sailing only: a point on land puts the boat in the landing state, which the mod steers itself.</summary>
    [HarmonyPatch(typeof(LandingCraftAI), "Steer")]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.Last)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051:Remove unused private members", Justification = "Harmony calls it.")]
    private static bool SteerPrefix(LandingCraftAI __instance, Ship ___ship, GlobalPosition ___destination, bool __runOriginal)
    {
        if (!__runOriginal || __instance.state != ShipAI.ShipAIState.navigating || !IsBoat(___ship) || ___ship.disabled)
        {
            return __runOriginal;
        }

        Transform hull = ___ship.transform;
        Vector3 toPoint = ___destination.ToLocalPosition() - hull.position;
        toPoint.y = 0f;
        float distance = toPoint.magnitude;
        if (distance > TakeOverMeters)
        {
            return true;
        }

        ShipInputs inputs = ___ship.GetInputs();
        if (distance <= StopMeters)
        {
            inputs.throttle = 0f;
            inputs.steering = 0f;
            __instance.ArriveAtCommandedDestination();
            return false;
        }

        // Land in between: the game's own steering knows the shore, this does not.
        Vector3 from = new(hull.position.x, Datum.LocalSeaY - 0.5f, hull.position.z);
        if (Physics.Linecast(from, from + toPoint, PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore))
        {
            return true;
        }

        float angle = Vector3.SignedAngle(hull.forward, toPoint, Vector3.up);
        inputs.steering = Mathf.Clamp(angle * -0.1f, -1f, 1f);
        inputs.throttle = Mathf.Min(1f, Mathf.Sqrt(9f * distance) / FullSpeed) * Mathf.Clamp01(1f - (Mathf.Abs(angle) / 65f));
        return false;
    }
}
