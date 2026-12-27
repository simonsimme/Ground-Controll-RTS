using System;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

[HarmonyPatch]
internal static class CommanderSupplyHeliPatches
{
    [HarmonyPatch(typeof(CameraStateManager), "LateUpdate")]
    [HarmonyPostfix]
    private static void CameraLateUpdatePostfix(CameraStateManager __instance)
    {
        CommanderCameraFollowService.ApplyCommanderLatePose(__instance);
    }

    [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.RegisterFactionUnit))]
    [HarmonyPostfix]
    private static void RegisterFactionUnitPostfix(FactionHQ __instance, Unit unit)
    {
        CommanderSupplyHeliService.NotifyFactionUnitRegistered(__instance, unit);
    }

    // A cargo run flies its own delivery (CommanderSupplyHeliMission.OverrideTransportTarget), so
    // the state's mode choice, its 1 s mode check and its per-tick mode work stand aside while the
    // run steers. Each of those writes `destination` and `targetAlt`, and the check takes off as
    // soon as the bay reads empty, with the last vehicle still on the ramp.
    [HarmonyPatch(typeof(AIHeloTransportState), "ChooseMission")]
    [HarmonyPrefix]
    private static bool ChooseMissionPrefix(AIHeloTransportState __instance)
    {
        return !CommanderSupplyHeliService.TryChooseAssignedMission(__instance);
    }

    [HarmonyPatch(typeof(AIHeloTransportState), "ChooseTransportMode")]
    [HarmonyPrefix]
    private static bool ChooseTransportModePrefix(AIHeloTransportState __instance)
    {
        return !CommanderSupplyHeliService.IsSteeringTransport(__instance);
    }

    [HarmonyPatch(typeof(AIHeloTransportState), "RunTransportMode")]
    [HarmonyPrefix]
    private static bool RunTransportModePrefix(AIHeloTransportState __instance)
    {
        return !CommanderSupplyHeliService.IsSteeringTransport(__instance);
    }

    [HarmonyPatch(typeof(AIHeloTransportState), nameof(AIHeloTransportState.FixedUpdateState))]
    [HarmonyPrefix]
    private static bool TransportFixedUpdatePrefix(AIHeloTransportState __instance)
    {
        CommanderSupplyHeliService.TryOverrideTransportTarget(__instance);
        CommanderSupplyHeliService.TickHoverUnload(__instance);

        // A flight member holding at the rally was flown by the hook just now (a hover the state's
        // own flying would turn into a landing).
        return !CommanderSupplyHeliService.IsFlyingOwnHold(__instance);
    }

    [HarmonyPatch(typeof(AIHeloTransportState), "EjectionCheck")]
    [HarmonyPrefix]
    private static bool EjectionCheckPrefix(AIHeloTransportState __instance)
    {
        return !CommanderSupplyHeliService.ShouldSuppressAssignedEjection(__instance);
    }

    [HarmonyPatch(typeof(AIHeloTransportState), nameof(AIHeloTransportState.LeaveState))]
    [HarmonyPostfix]
    private static void LeaveStatePostfix(AIHeloTransportState __instance)
    {
        CommanderSupplyHeliService.NotifyTransportStateLeft(__instance);
    }

    [HarmonyPatch(typeof(AIHeloTransportState), "DeployCargo")]
    [HarmonyPrefix]
    private static bool DeployCargoPrefix(AIHeloTransportState __instance)
    {
        return !CommanderSupplyHeliService.TryDeployAssignedCargo(__instance);
    }

    // First, so it judges the state the game asked for and not one another mod put in its place.
    [HarmonyPatch(typeof(Pilot), nameof(Pilot.SwitchState))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    private static bool SwitchStatePrefix(Pilot __instance, PilotBaseState state, out PilotBaseState __state)
    {
        __state = state;
        return !CommanderSupplyHeliService.ShouldDelayCargoTakeoff(__instance, state);
    }

    // Last: another mod's prefix can swap the state for a pilot of its own (the infantry mod does,
    // for any transport with soldiers aboard), which then flies its own errand and drops the load
    // there. An aircraft the player gave an order to keeps the state that carries the order out.
    [HarmonyPatch(typeof(Pilot), nameof(Pilot.SwitchState))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.Last)]
    private static void KeepOrderedStatePrefix(Pilot __instance, ref PilotBaseState state, PilotBaseState __state)
    {
        if (!ReferenceEquals(state, __state) && CommanderSupplyHeliService.IsUnderOrders(__instance.aircraft))
        {
            state = __state;
        }
    }

    // The game only sends a helicopter to deliver for a cargo bay or troops. A run whose load hangs
    // on other pylons (soldiers in seats, drones) stayed in the combat state and never flew to its LZ.
    [HarmonyPatch(typeof(AIHeloCombatState), "AssessHQTargets")]
    [HarmonyPrefix]
    private static bool AssessHQTargetsPrefix(AIHeloCombatState __instance)
    {
        return !CommanderSupplyHeliService.TryStartAssignedDelivery(__instance);
    }

    [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.ReturnToInventory))]
    [HarmonyPostfix]
    private static void ReturnToInventoryPostfix(Aircraft __instance)
    {
        CommanderSupplyHeliService.NotifyAircraftReturned(__instance);
    }

    [HarmonyPatch(typeof(AIHeloLandingState), nameof(AIHeloLandingState.EnterState))]
    [HarmonyPostfix]
    private static void HeloLandingEnterStatePostfix(AIHeloLandingState __instance)
    {
        CommanderSupplyHeliService.TryOverrideAssignedReturnAirbase(__instance);
    }

    [HarmonyPatch(typeof(AIHeloCombatState), nameof(AIHeloCombatState.EnterState))]
    [HarmonyPostfix]
    private static void HeloCombatEnterStatePostfix(AIHeloCombatState __instance)
    {
        CommanderSupplyHeliService.TryOverrideAssignedNearestAirbase(__instance);
    }

    [HarmonyPatch(typeof(PilotBaseState), "FindNearestAirbase")]
    [HarmonyPostfix]
    private static void FindNearestAirbasePostfix(PilotBaseState __instance)
    {
        CommanderSupplyHeliService.TryOverrideAssignedNearestAirbase(__instance);
    }

    // A carried unit is spawned as it leaves the bay (CarriedUnit.Deploy) and handed to one of
    // these four with the aircraft it came out of. Postfixes, so the hold the game sets on it comes
    // first and the run's own orders win.
    [HarmonyPatch(typeof(GroundVehicle), nameof(GroundVehicle.DeployFromRamp))]
    [HarmonyPrefix]
    private static void VehicleRampPrefix(Collider[] ___colliders, out Collider? __state)
    {
        __state = CommanderSupplyHeliService.FindRampCollider(___colliders);
    }

    [HarmonyPatch(typeof(GroundVehicle), nameof(GroundVehicle.DeployFromRamp))]
    [HarmonyPostfix]
    private static void VehicleRampPostfix(GroundVehicle __instance, Unit ownerUnit, Collider? __state)
    {
        CommanderSupplyHeliService.WakeVehicleClearOfRamp(__instance, ownerUnit, __state);
        NotifyDeployed(ownerUnit, __instance);
    }

    [HarmonyPatch(typeof(GroundVehicle), nameof(GroundVehicle.RpcAirdrop))]
    [HarmonyPostfix]
    private static void VehicleAirdropPostfix(GroundVehicle __instance, Unit ownerUnit)
    {
        NotifyDeployed(ownerUnit, __instance);
    }

    [HarmonyPatch(typeof(Container), nameof(Container.DeployFromRamp))]
    [HarmonyPostfix]
    private static void ContainerRampPostfix(Container __instance, Unit parentUnit)
    {
        NotifyDeployed(parentUnit, __instance);
    }

    [HarmonyPatch(typeof(Container), nameof(Container.RpcAirdrop))]
    [HarmonyPostfix]
    private static void ContainerAirdropPostfix(Container __instance, Unit parentUnit)
    {
        NotifyDeployed(parentUnit, __instance);
    }

    private static void NotifyDeployed(Unit carrier, Unit cargoUnit)
    {
        if (carrier is Aircraft aircraft && cargoUnit != null && cargoUnit.IsServer)
        {
            CommanderSupplyHeliService.NotifyCargoActivated(aircraft, cargoUnit);
        }
    }

    [HarmonyPatch(
        typeof(AutopilotHelo),
        nameof(AutopilotHelo.AutoAim),
        new Type[] { typeof(GlobalPosition), typeof(float), typeof(Vector3), typeof(Vector3), typeof(bool) })]
    [HarmonyPrefix]
    private static void HeloAutoAimPrefix(
        AutopilotHelo __instance,
        GlobalPosition toDestination,
        ref float altitudeHold,
        bool followTerrain)
    {
        CommanderSupplyHeliService.PrepareAssignedTerrainFlight(
            __instance,
            toDestination,
            ref altitudeHold,
            followTerrain);
    }

    [HarmonyPatch(
        typeof(AutopilotTiltwing),
        nameof(AutopilotTiltwing.AutoAim),
        new Type[] { typeof(GlobalPosition), typeof(float), typeof(Vector3), typeof(Vector3), typeof(bool) })]
    [HarmonyPrefix]
    private static void TiltwingAutoAimPrefix(
        AutopilotTiltwing __instance,
        GlobalPosition toDestination,
        ref float altitudeHold,
        bool followTerrain)
    {
        CommanderSupplyHeliService.PrepareAssignedTerrainFlight(
            __instance,
            toDestination,
            ref altitudeHold,
            followTerrain);
    }

    [HarmonyPatch(typeof(Autopilot), nameof(Autopilot.Hover))]
    [HarmonyPrefix]
    private static void HoverPrefix(Autopilot __instance, GlobalPosition destination, ref float altitudeHold)
    {
        CommanderSupplyHeliService.HoldCargoRunHoverClearance(__instance, destination, ref altitudeHold);
    }

    [HarmonyPatch(typeof(SwivelDuctSystem), "FixedUpdate")]
    [HarmonyPrefix]
    private static void SwivelDuctFixedUpdatePrefix(SwivelDuctSystem __instance)
    {
        CommanderSupplyHeliService.ForceAssignedVerticalTakeoff(__instance);
    }
}
