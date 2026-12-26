using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Puts a new ship's rigidbody where its hull is. Since the Unity 6 update the base game moves the body
/// itself in <c>SpawnVehicle</c> but not in <c>SpawnShip</c>, and an interpolated body left at the
/// prefab's pose (local zero, which the floating origin keeps under the camera) dragged every new hull
/// there. On the spawner and not on our own purchases, because the infantry mod calls it for its boat. A
/// ship part only gets a body of its own when it breaks off, so the root body is all there is to move.
/// </summary>
[HarmonyPatch]
internal static class CommanderShipSpawnPatches
{
    [HarmonyPatch(
        typeof(Spawner),
        nameof(Spawner.SpawnShip),
        new[] { typeof(GameObject), typeof(GlobalPosition), typeof(Quaternion), typeof(FactionHQ), typeof(string), typeof(float), typeof(bool) })]
    [HarmonyPostfix]
    private static void SpawnShipPostfix(Ship __result, GlobalPosition globalPosition, Quaternion rotation)
    {
        if (__result == null || __result.rb == null)
        {
            return;
        }

        Vector3 local = globalPosition.ToLocalPosition();
        if (CommanderBoatPatches.IsBoat(__result))
        {
            CommanderPlugin.Log.LogInfo($"Boat spawned; its body was {Vector3.Distance(__result.rb.position, local):0} m from its hull and is put back.");
        }

        __result.rb.position = local;
        __result.rb.rotation = rotation;
        __result.rb.MovePosition(local);
        __result.rb.MoveRotation(rotation);
    }
}
