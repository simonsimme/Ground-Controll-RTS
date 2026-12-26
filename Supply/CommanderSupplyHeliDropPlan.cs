using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Where a fixed-wing transport drops its load: all on one point, so many here and the rest there,
/// or spread along a line. The plan is edited in the TRANSPORT window and beside SET LZ in the
/// selection bar (the same state, so the last plan used is the next one offered), and the points are
/// clicked one after another once LAUNCH or SET LZ is armed.
/// </summary>
/// <remarks>
/// A plan travels as a short code (empty: one point, "line": the first two points are the line's
/// ends, otherwise a count per point with 0 for "the rest"), because that is what fits on the
/// <c>cargo</c> and <c>cargo.lz</c> network verbs beside the points a run already carried.
/// </remarks>
internal sealed partial class CommanderSupplyHeliService
{
    internal const int MaxSplitDrops = 8;

    /// <summary>How far before the start of a line the transport is lined up on it.</summary>
    private const float LineLeadInMeters = 3000f;

    /// <summary>How far past the end of a line it is steered, so it does not turn before the last load.</summary>
    private const float LineRunOutMeters = 2000f;

    /// <summary>How far to the side of a line's lead-in a transport coming from its far end is sent
    /// first, so it goes round the zone instead of over it (a drop zone is a hot zone).</summary>
    private const float LineDoglegMeters = 4000f;

    /// <summary>A line is only started flying along it, within 60 degrees of its axis.</summary>
    private const float LineHeadingDot = 0.5f;

    private const string LinePlanCode = "line";

    /// <summary>The plan code of an aeroplane that lands at a field instead of dropping.</summary>
    private const string LandPlanCode = "land";

    /// <summary>How long a landed transport waits after its last load before it goes to reserve.</summary>
    private const float LandUnloadClearSeconds = 15f;

    /// <summary>Scratch for <see cref="GetFixedWingGoal"/>: the run-in points before the goal.</summary>
    private static readonly List<GlobalPosition> RunInPoints = new();

    /// <summary>Drops per point for a SPLIT plan, in click order. The last is always "the rest".</summary>
    private readonly List<int> splitCounts = new() { 0, 0 };

    /// <summary>Points clicked so far for an armed launch or SET LZ that wants several.</summary>
    private readonly List<GlobalPosition> planClicks = new();

    internal enum DropPlanMode
    {
        OnePoint,
        Split,
        Line,
    }

    internal DropPlanMode PlanMode { get; set; }

    internal IReadOnlyList<int> SplitCounts => splitCounts;

    /// <summary>World clicks the current plan takes.</summary>
    internal int PlanClicksNeeded => PlanMode switch
    {
        DropPlanMode.Split => splitCounts.Count,
        DropPlanMode.Line => 2,
        _ => 1,
    };

    internal string PlanCode => PlanMode switch
    {
        DropPlanMode.Line => LinePlanCode,
        DropPlanMode.Split => string.Join(",", BuildSplitCodeCounts()),
        _ => string.Empty,
    };

    /// <summary>Points the armed click has collected, for the 3D markers.</summary>
    internal IReadOnlyList<GlobalPosition> PlanClicks => planClicks;

    /// <summary>A short line for the selection bar and the log: what the run will do.</summary>
    internal static string DescribePlanCode(string code)
    {
        if (code.Length == 0)
        {
            return "one point";
        }

        return code == LinePlanCode ? "along a line" : $"split {code.Replace(",0", ", rest").Replace(",", " / ")}";
    }

    /// <summary>The drop count shown for one SPLIT point; the last reads what is left.</summary>
    internal int GetSplitShown(int index, int totalLoads)
    {
        if (index < splitCounts.Count - 1)
        {
            return splitCounts[index];
        }

        int used = 0;
        for (int i = 0; i < splitCounts.Count - 1; i++)
        {
            used += splitCounts[i];
        }

        return Mathf.Max(0, totalLoads - used);
    }

    /// <summary>Changes the number of SPLIT points and shares the loads out evenly again.</summary>
    internal void SetSplitDrops(int drops, int totalLoads)
    {
        drops = Mathf.Clamp(drops, 2, MaxSplitDrops);
        splitCounts.Clear();
        int share = Mathf.Max(1, totalLoads / drops);
        for (int i = 0; i < drops; i++)
        {
            splitCounts.Add(i < drops - 1 ? share : 0);
        }
    }

    /// <summary>+/- on one SPLIT point. The last point takes whatever the others leave, so it has none.</summary>
    internal void StepSplitCount(int index, int delta, int totalLoads)
    {
        if (index < 0 || index >= splitCounts.Count - 1)
        {
            return;
        }

        int others = 0;
        for (int i = 0; i < splitCounts.Count - 1; i++)
        {
            others += i == index ? 0 : splitCounts[i];
        }

        // Keep one load for the last point, so no point is clicked for nothing.
        int most = Mathf.Max(1, totalLoads - others - 1);
        splitCounts[index] = Mathf.Clamp(splitCounts[index] + delta, 1, most);
    }

    internal string GetPlanClickPrompt()
    {
        int next = planClicks.Count + 1;
        return PlanMode switch
        {
            DropPlanMode.Line => next == 1 ? "Click where the drop line starts." : "Click where the drop line ends.",
            DropPlanMode.Split => $"Click drop point {next} of {splitCounts.Count}.",
            _ => "Click the drop point.",
        };
    }

    /// <summary>
    /// Writes a plan onto a run: the points become its delivery targets and the code says how the
    /// loads are shared between them. Anything the code does not describe is a one-point drop.
    /// </summary>
    private static void ApplyDropPlan(CargoMission mission, IReadOnlyList<GlobalPosition> points, string code)
    {
        mission.DeliveryTargets.Clear();
        mission.DeliveryTargets.AddRange(points);
        mission.DropCounts.Clear();
        mission.DropLine = false;
        mission.DropLegIndex = 0;
        mission.DropLegStartLoads = -1;
        mission.LandingField = null;
        if (code == LinePlanCode)
        {
            mission.DropLine = points.Count >= 2;
            return;
        }

        string[] parts = code.Length == 0 ? System.Array.Empty<string>() : code.Split(',');
        for (int i = 0; i < parts.Length && i < points.Count; i++)
        {
            mission.DropCounts.Add(int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ? Mathf.Max(0, count) : 0);
        }

        // A plan always ends on "the rest", so nothing stays aboard when the last point is passed.
        if (mission.DropCounts.Count > 0)
        {
            mission.DropCounts[mission.DropCounts.Count - 1] = 0;
        }
    }

    /// <summary>The plan code a run is flying, for its selection bar line.</summary>
    private static string DescribeMissionPlan(CargoMission mission)
    {
        if (mission.DropLine)
        {
            return LinePlanCode;
        }

        return mission.DropCounts.Count > 1 ? string.Join(",", mission.DropCounts) : string.Empty;
    }

    /// <summary>Points the transport drops on: one for a line (its start), one per count otherwise.</summary>
    private static int GetDropLegCount(CargoMission mission)
    {
        return mission.DropLine || mission.DropCounts.Count == 0
            ? 1
            : Mathf.Min(mission.DropCounts.Count, mission.DeliveryTargets.Count);
    }

    /// <summary>
    /// Where Air Command should fly a fixed-wing run next. One point at a time: Air Command counts a
    /// travel point reached 1.5 km out and turns for the next, which would skip every drop but the last.
    /// A line is flown from a lead-in on its own axis and, once the first load is out, past its end.
    /// <paramref name="runIn"/> gets the points to fly before the goal, in order.
    /// </summary>
    private static GlobalPosition GetFixedWingGoal(CargoMission mission, GlobalPosition from, List<GlobalPosition> runIn)
    {
        runIn.Clear();
        if (!mission.DropLine || mission.DeliveryTargets.Count < 2)
        {
            // An airdrop is steered past its point, not at it: Air Command counts a travel point
            // reached 1.5 km out and then loiters round it, so a run aimed at the point itself could
            // turn away before it was ever overhead. A landing run still flies to the point.
            if (!mission.Airdrop)
            {
                return mission.Target;
            }

            Vector3 heading = mission.Target - from;
            heading.y = 0f;
            return heading.sqrMagnitude > 1f
                ? mission.Target + (heading.normalized * LineRunOutMeters)
                : mission.Target;
        }

        GlobalPosition start = mission.DeliveryTargets[0];
        GlobalPosition end = mission.DeliveryTargets[1];
        Vector3 along = end - start;
        along.y = 0f;
        along = along.sqrMagnitude > 1f ? along.normalized : Vector3.forward;
        if (mission.DropLegStartLoads >= 0)
        {
            return end + (along * LineRunOutMeters);
        }

        // Coming from the far side of the start, the way to the lead-in crossed the line, and the
        // drop armed on the start as it flew over it backwards: the loads went out last point first
        // and it turned round in the zone. Go round the side it is on instead.
        GlobalPosition leadIn = start - (along * LineLeadInMeters);
        Vector3 fromStart = from - start;
        fromStart.y = 0f;
        if (Vector3.Dot(fromStart, along) > -LineLeadInMeters * 0.5f)
        {
            Vector3 side = Vector3.Cross(Vector3.up, along);
            runIn.Add(leadIn + (side * (Vector3.Dot(fromStart, side) < 0f ? -LineDoglegMeters : LineDoglegMeters)));
        }

        runIn.Add(leadIn);
        return start;
    }

    /// <summary>True while a line run is heading from its first point towards its last.</summary>
    private static bool IsFlyingAlongLine(Aircraft aircraft, CargoMission mission)
    {
        Vector3 along = mission.DeliveryTargets[1] - mission.DeliveryTargets[0];
        Vector3 velocity = aircraft.rb.linearVelocity;
        along.y = 0f;
        velocity.y = 0f;
        return along.sqrMagnitude < 1f || velocity.sqrMagnitude < 1f
            || Vector3.Dot(along.normalized, velocity.normalized) > LineHeadingDot;
    }

    /// <summary>
    /// Seconds between loads on the current point: a line spreads them evenly over its length at the
    /// speed flown, anything else keeps the plain stick interval. The cargo bay sets its own pace as
    /// well (a load still rolling out refuses the next), so a very short line comes out longer.
    /// </summary>
    private static float GetDropInterval(Aircraft aircraft, CargoMission mission)
    {
        if (!mission.DropLine || mission.DeliveryTargets.Count < 2)
        {
            return FixedWingDropIntervalSeconds;
        }

        float length = CommanderGameAccess.HorizontalDistance(
            mission.DeliveryTargets[0].ToLocalPosition(), mission.DeliveryTargets[1].ToLocalPosition());
        int gaps = Mathf.Max(1, mission.ExpectedCargoLoads - 1);
        return Mathf.Clamp(length / Mathf.Max(aircraft.speed, 30f) / gaps, 0.25f, 10f);
    }

    /// <summary>
    /// The field a fixed-wing land delivery puts down on: the faction's own field nearest the clicked
    /// point with a runway this airframe can land on. Only a held field, because a landing on anyone
    /// else's is a capture, and a capture order ends the cargo run.
    /// </summary>
    private static Airbase? FindLandingField(Aircraft aircraft, FactionHQ hq, GlobalPosition point)
    {
        Airbase? best = null;
        float bestDistance = float.MaxValue;
        foreach (Airbase airbase in hq.GetAirbases())
        {
            if (airbase == null || airbase.center == null || !CommanderAirCommandService.CanLandOn(aircraft, airbase))
            {
                continue;
            }

            float distance = CommanderGameAccess.HorizontalDistance(airbase.center.position, point.ToLocalPosition());
            if (distance < bestDistance)
            {
                best = airbase;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>
    /// Takes one armed click towards the plan. True once every point the plan needs is in, with them
    /// in <paramref name="points"/>; the clicks are reset either way once complete.
    /// </summary>
    private bool TryCollectPlanClick(GlobalPosition point, int clicksNeeded, List<GlobalPosition> points)
    {
        planClicks.Add(point);
        if (planClicks.Count < clicksNeeded)
        {
            SetStatus(GetPlanClickPrompt());
            return false;
        }

        points.Clear();
        points.AddRange(planClicks);
        planClicks.Clear();
        return true;
    }

    private List<int> BuildSplitCodeCounts()
    {
        List<int> counts = new(splitCounts);
        counts[counts.Count - 1] = 0;
        return counts;
    }
}
