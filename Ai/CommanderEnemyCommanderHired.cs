using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Hired base commanders are this AI, run for one of the player's bases (<see cref="CommanderBaseScope"/>):
/// the same buy review, home guard, air wing, capture drives, economy ladder and nuclear launchers
/// an AI faction gets, on the clocks it gets them, fenced to that base and paid from its allowance.
/// </summary>
internal sealed partial class CommanderEnemyCommanderService
{
    private const float HiredRolloutSeconds = 2f;

    private readonly List<VehicleDefinition> hiredRollout = new();

    /// <summary>Host side, every frame for each hired commander, from <c>CommanderEconomyService</c>.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "One hired turn runs the whole AI; whatever it throws is logged and must not take the economy tick down with it.")]
    internal void TickHired(FactionHQ hq, Airbase airbase, CommanderEconomyService.HiredCommander hired)
    {
        float now = Time.time;
        bool guard = now >= hired.NextGuardAt;
        bool review = !guard && now >= hired.NextReviewAt;
        bool rollout = now >= hired.NextRolloutAt;
        if ((guard || review) && !CommanderScheduler.TryClaimHeavyFrame())
        {
            guard = false;
            review = false;
        }

        if (!guard && !review && !rollout)
        {
            return;
        }

        FactionHQ? opponent = CommanderBaseScope.FindOpponent(hq, airbase.center.GlobalPosition());
        if (opponent == null)
        {
            hired.Status = "No enemy on the map.";
            return;
        }

        // Its own state, never the faction's: a both-sides match has an AI state for this faction already.
        CommanderState state = hired.AiState as CommanderState ?? new CommanderState { Prepared = true };
        hired.AiState = state;
        bool hadOwn = states.TryGetValue(hq, out CommanderState own);
        states[hq] = state;
        try
        {
            // A fault in one turn must not take the economy tick after it down with it.
            CommanderBaseScope.Run(hq, airbase, hired, opponent, () =>
            {
                if (guard)
                {
                    hired.NextGuardAt = now + DefenceReviewIntervalSeconds;
                    ReviewDefences(hq, opponent);
                }

                if (review)
                {
                    hired.NextReviewAt = now + ReviewIntervalSeconds;
                    Review(hq, opponent, ReadForce(opponent));

                    // The economy ladder and capture drives are a land base's: a carrier commander
                    // spent its allowance upgrading the player's mines and depots on the coast.
                    if (CommanderGameAccess.IsLandBase(airbase))
                    {
                        CommanderEconomyService.Instance?.ReviewHiredEconomy(hq);
                        CommanderCaptureService.Instance?.ReviewHiredDrives();
                    }
                }

                if (rollout)
                {
                    hired.NextRolloutAt = now + HiredRolloutSeconds;
                    RollOutHired(hq);
                    LaunchHiredAirframe(hq, state);
                }
            });
        }
        catch (System.Exception exception)
        {
            CommanderPlugin.Log.LogError($"Base commander at {CommanderCaptureService.GetAirbaseLabel(airbase)} failed its turn: {exception}");
        }
        finally
        {
            if (hadOwn)
            {
                states[hq] = own;
            }
            else
            {
                states.Remove(hq);
            }
        }

        hired.Status = $"{GetPlanLabel(state.Plan)}{(state.Defending ? ", DEFENDING" : string.Empty)}"
            + $"{(hired.Focus <= CommanderEconomyService.HiredDefenceFocus ? ", holding its army home" : string.Empty)}. "
            + $"{hired.Units.Count}{(hired.UnitCap > 0 ? $"/{hired.UnitCap}" : string.Empty)} units under command,{CountHiredReserve(hired)} waiting at the depot."
            + hired.FleetStatus;
    }

    private static int CountHiredReserve(CommanderEconomyService.HiredCommander hired)
    {
        int count = 0;
        foreach (KeyValuePair<UnitDefinition, int> entry in hired.Reserve)
        {
            count += entry.Key is VehicleDefinition ? Mathf.Max(0, entry.Value) : 0;
        }

        return count;
    }

    /// <summary>
    /// What the review bought rolls out of the base's own depots, not the faction's: the base game
    /// would hand it to whichever depot it liked, and the player's reserve is held for the player.
    /// A depot that cannot take a type (its level, a ban) leaves it for the next one.
    /// </summary>
    private void RollOutHired(FactionHQ hq)
    {
        CommanderEconomyService.HiredCommander? hired = CommanderBaseScope.Hired;
        List<(VehicleDepot Depot, float Distance)>? depots = CommanderBaseScope.DepotsOf(hq);
        if (hired == null || depots == null || depots.Count == 0)
        {
            return;
        }

        hiredRollout.Clear();
        foreach (KeyValuePair<UnitDefinition, int> entry in hired.Reserve)
        {
            if (entry.Key is VehicleDefinition vehicle && entry.Value > 0)
            {
                hiredRollout.Add(vehicle);
            }
        }

        for (int d = 0; d < depots.Count; d++)
        {
            VehicleDepot depot = depots[d].Depot;
            if (depot == null || depot.disabled)
            {
                continue;
            }

            for (int i = 0; i < hiredRollout.Count; i++)
            {
                if (hq.GetUnitSupply(hiredRollout[i]) > 0 && depot.TrySpawnVehicle(hiredRollout[i]))
                {
                    hq.ModifyUnitSupply(hiredRollout[i], -1);
                    break;
                }
            }
        }
    }

    /// <summary><see cref="TickAirBuys"/> for the hired state, which is not in <c>states</c> between turns.</summary>
    private void LaunchHiredAirframe(FactionHQ hq, CommanderState state)
    {
        if (state.PendingAirBuys <= 0)
        {
            return;
        }

        if (state.AirFund <= 0f && !HasAirStock(hq))
        {
            state.PendingAirBuys = 0;
            return;
        }

        float spent = BuyAirframe(hq, state, Mathf.Max(0f, state.AirFund), state.AirBuyForce, state.AirBuyWealth);
        state.PendingAirBuys = spent > 0f ? state.PendingAirBuys - 1 : 0;
        state.AirFund -= Mathf.Max(0f, spent);
    }
}
