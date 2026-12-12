using HarmonyLib;
using NuclearOption.Jobs;

namespace GroundControlRts;

/// <summary>
/// The game only counts a vehicle's last stop as reached within 5 m of it. When something keeps it
/// further off (a parked vehicle, a wall, a slope), it pushes, sits stuck for 2 s, reverses for 3 s
/// and tries again, for ever. Our own orders count as done at 45 m, so by then nothing stepped in:
/// the vehicle bumped and backed up at its rally point or formation spot all match.
/// </summary>
internal sealed partial class CommanderMoveService
{
    /// <summary>A vehicle backing off this close to where it was sent has arrived; it stops there.</summary>
    private const float SettleMeters = 30f;

    private static readonly AccessTools.FieldRef<GroundVehicle, PtrAllocation<GroundVehicleFields>> JobFields =
        AccessTools.FieldRefAccess<GroundVehicle, PtrAllocation<GroundVehicleFields>>("JobFields");

    private float nextSettleAt;

    /// <summary>Stops each of our ground vehicles that started the game's back-off near its destination,
    /// by sending it to where it stands. Units on a route of ours are left to the route code.</summary>
    private void SettleBumpingVehicles()
    {
        // The host drives every vehicle; a guest's copy of the driving state is not the real one.
        if (CommanderNetwork.IsGuest || !CommanderScheduler.IsDue(ref nextSettleAt, 0.5f))
        {
            return;
        }

        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        if (hq?.factionUnits == null)
        {
            return;
        }

        foreach (PersistentID id in hq.factionUnits)
        {
            if (!id.TryGetUnit(out Unit unit)
                || unit is not GroundVehicle vehicle
                || vehicle.disabled
                || orders.ContainsKey(vehicle)
                || stoppedUnits.Contains(vehicle)
                || !JobFields(vehicle).IsCreated
                || JobFields(vehicle).Ref().reverseTimer <= 0f)
            {
                continue;
            }

            // Past 6 m only: inside it the game counts it arrived, and a vehicle already settled
            // keeps backing off a moment longer, which must not send it again every tick.
            float meters = CommanderGameAccess.HorizontalDistance(vehicle.transform.position, vehicle.GetDestination().ToLocalPosition());
            if (meters <= 6f || meters > SettleMeters)
            {
                continue;
            }

            CommanderGameAccess.TrySetDestination(vehicle, vehicle.GlobalPosition());
        }
    }
}
