using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Flies a transport helicopter from where it is to a point: one speed and one height, both set by
/// the ground ahead, from the takeoff hand-over to the touchdown. Used by cargo runs and sling lifts.</summary>
/// <remarks>
/// <c>AutopilotHelo.AutoAim</c> cannot hold a height on a slope: it trades collective for forward
/// speed, so once it slows on a hillside it sinks into it,
/// and the game's auto-hover, on for the last
/// 500 m, brakes against the way in and holds climb and sink to 4 m/s. Here the attitude is still
/// the game's (<c>Autopilot.Hover</c> with auto-hover off, given a velocity to hold instead of a
/// place), and the collective and the pusher propeller are set after it.
/// </remarks>
internal static class CommanderHeloFlight
{
    /// <summary>Metres a hill or roof must stay under the helicopter whatever its cruise height.</summary>
    private const float HardClearanceMeters = 14f;

    /// <summary>Extra over anything static that is not terrain: a wind turbine's blades turn through
    /// the gaps of any probe, and a Tarantula cruising 112 m up flew into one.</summary>
    private const float StructureMarginMeters = 30f;

    private const float ScanSeconds = 0.2f;
    private const float ScanStepMeters = 25f;

    /// <summary>Rotor, the arms of a power pylon and some drift: at 10 m a pylon just off the line was
    /// not seen until it was 40 m away.</summary>
    private const float ScanRadiusMeters = 20f;
    private const float MinScanMeters = 200f;

    /// <summary>The height target covers this many seconds of travel ahead.</summary>
    private const float ClimbLookSeconds = 8f;

    /// <summary>The last metres to a landing point are flown over the point's own ground, not cleared.</summary>
    private const float ColumnMeters = 25f;

    /// <summary>The cruise height is given up for a glide over this distance to a landing point.</summary>
    private const float GlideMeters = 700f;

    private const float TouchdownRadiusMeters = 6f;
    private const float MinSpeed = 6f;

    /// <summary>Forward lean kept at speed, as a speed error: a tenth of it is the tilt.</summary>
    private const float LevelLean = 0.7f;

    /// <summary>Slower than this a fast sink drops into the rotor's own wash (vortex ring).</summary>
    private const float VortexSpeed = 15f;

    private static readonly AccessTools.FieldRef<Autopilot, GlobalPosition> HoverPreviousRef =
        AccessTools.FieldRefAccess<Autopilot, GlobalPosition>("destinationPrev");

    private static readonly AccessTools.FieldRef<AutopilotHelo, bool> CompoundRef =
        AccessTools.FieldRefAccess<AutopilotHelo, bool>("compoundHelo");

    // Weak keys, so a lost helicopter needs no clean-up.
    private static readonly ConditionalWeakTable<Aircraft, State> States = new();

    /// <summary>True inside this class's own call to <c>Autopilot.Hover</c>: the hover guards
    /// that raise or stop the game's landing hover must leave that call alone.</summary>
    internal static bool Steering { get; private set; }

    /// <summary>One physics tick toward <paramref name="target"/>.</summary>
    internal static void Fly(AutopilotHelo autopilot, GlobalPosition target, in Leg leg)
    {
        Aircraft aircraft = autopilot.aircraft;
        State state = States.GetValue(aircraft, static _ => new State());
        GlobalPosition at = aircraft.GlobalPosition();
        Vector3 offset = target - at;
        offset.y = 0f;
        float distance = offset.magnitude;
        Vector3 direction = distance > 0.5f ? offset / distance : Vector3.zero;
        Vector3 velocity = aircraft.rb.linearVelocity;
        float sinkRate = velocity.y;
        velocity.y = 0f;

        if (Time.time >= state.NextScanAt || (target - state.ScannedTarget).sqrMagnitude > 10000f)
        {
            state.NextScanAt = Time.time + ScanSeconds;
            state.ScannedTarget = target;
            Scan(aircraft, state, at, direction, distance, velocity, leg);

            // AI aircraft get discrete collision, and at 100 m/s a body steps clean through the terrain.
            if (!aircraft.rb.isKinematic && aircraft.rb.collisionDetectionMode != CollisionDetectionMode.Continuous)
            {
                aircraft.rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
            }
        }

        float remaining = Mathf.Max(0f, distance - (leg.Land ? 0f : leg.ArriveMeters));
        float speed = Mathf.Min(
            leg.MaxSpeed,
            Mathf.Sqrt(2f * leg.Braking * remaining),
            Mathf.Max(remaining * 0.35f, leg.Land ? 0f : MinSpeed),
            state.SpeedCap);

        bool overPoint = leg.Land && leg.HoverMeters <= 0f && distance < TouchdownRadiusMeters && velocity.magnitude < 4f;
        state.WantedSpeed = speed;
        state.TouchingDown = overPoint || (state.TouchingDown && leg.Land && leg.HoverMeters <= 0f && distance < TouchdownRadiusMeters * 2f);

        float wantedClimb;
        if (state.TouchingDown)
        {
            wantedClimb = -Mathf.Clamp(aircraft.radarAlt * 0.4f, 1f, 5f);
        }
        else
        {
            float error = state.HeightTarget - at.y;
            float maxSink = velocity.magnitude < VortexSpeed ? 4f : 10f;
            wantedClimb = Mathf.Clamp(error * 0.4f, -Mathf.Min(maxSink, leg.MaxClimb * 2f), leg.MaxClimb);
        }

        // Hover adds up its position term, its own speed and how fast its target moves. With the last
        // two targets made equal the last is nothing, and a position term worth exactly the wanted
        // speed leaves "wanted minus actual": a speed hold.
        Vector3 change = Vector3.ClampMagnitude((direction * speed) - velocity, leg.MaxSpeedError);
        float climbError = wantedClimb - sinkRate;
        Vector3 forward = aircraft.transform.forward;
        forward.y = 0f;
        forward.Normalize();
        float fast = Mathf.InverseLerp(12f, 35f, velocity.magnitude);
        if (fast > 0f && !state.TouchingDown)
        {
            // At speed a nose-down lean pushes the whole airframe into the ground, more than the
            // rotor can lift: the pusher does the accelerating, and the nose comes up to climb.
            float along = Vector3.Dot(change, forward);
            float lean = Mathf.Min(along, Mathf.Lerp(leg.MaxSpeedError, LevelLean, fast))
                - (Mathf.Clamp(climbError * 0.5f, -1f, 3f) * fast);
            change += forward * (lean - along);
        }

        Vector3 wanted = velocity + change;
        GlobalPosition point = new(at.x + SpeedAsOffset(wanted.x), at.y, at.z + SpeedAsOffset(wanted.z));
        if (aircraft.IsAutoHoverEnabled())
        {
            aircraft.GetControlsFilter().SetAutoHover(false);
        }

        if (aircraft.flightAssist)
        {
            // The flight assist's own pusher logic (CompoundHeloController) would fight the axis below.
            aircraft.SetFlightAssist(false);
        }

        Vector3 nose = distance > 15f ? direction : aircraft.transform.forward;
        nose.y = 0f;
        HoverPreviousRef(autopilot) = point;
        Steering = true;
        try
        {
            autopilot.Hover(point, 0f, nose);
        }
        finally
        {
            Steering = false;
        }

        ControlInputs inputs = aircraft.GetInputs();
        inputs.throttle = Collective(autopilot, state, climbError);
        if (CompoundRef(autopilot))
        {
            float along = Vector3.Dot(aircraft.transform.forward, (direction * speed) - velocity);
            float axis = velocity.magnitude > 8f ? 0.5f + Mathf.Clamp(along * 0.08f, -0.5f, 0.5f) : 0.5f;

            // One gearbox: thrust taken while the rotor is slow is lift lost.
            axis = Mathf.Lerp(axis, 0.5f, state.Droop * 0.1f);
            inputs.customAxis1 = Mathf.MoveTowards(inputs.customAxis1, axis, 0.6f * Time.fixedDeltaTime);
        }
    }

    /// <summary>The offset <c>Autopilot.Hover</c> turns into this speed: it asks for 1.5 x sqrt(offset).</summary>
    internal static float SpeedAsOffset(float speed)
    {
        float root = speed / 1.5f;
        return Mathf.Sign(root) * root * root;
    }

    /// <summary>
    /// The fastest approach to a rise that still clears it: the climb takes <c>rise / climb</c>
    /// seconds, so the helicopter may not get there sooner.</summary>
    internal static float SpeedToClear(float rise, float distance, float climb)
    {
        return rise <= 0f ? float.MaxValue : distance * climb / rise;
    }

    /// <summary>Clearance held over a point this far short of the landing point: the full cruise
    /// height far out, down to <paramref name="low"/> beside it.</summary>
    internal static float GlideClearance(float metersToGo, float cruise, float low)
    {
        return Mathf.Lerp(Mathf.Min(low, cruise), cruise, metersToGo / GlideMeters);
    }

    /// <summary>What the controller is doing, for the supply test's track lines.</summary>
    internal static string Describe(Aircraft aircraft)
    {
        if (!States.TryGetValue(aircraft, out State state))
        {
            return string.Empty;
        }

        ControlInputs inputs = aircraft.GetInputs();
        float pitch = Mathf.Asin(Mathf.Clamp(aircraft.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
        return $", fly want {state.WantedSpeed:0} m/s cap {Mathf.Min(state.SpeedCap, 999f):0} height {state.HeightTarget - aircraft.GlobalPosition().y:0} up, coll {inputs.throttle:0.00} trim {state.Trim:0.00} droop {state.Droop:0} push {inputs.customAxis1:0.00} nose {pitch:0}";
    }

    internal static void SelfCheck()
    {
        float asked = 1.5f * TargetCalc.SignedSqrt(SpeedAsOffset(-30f));
        if (Mathf.Abs(asked + 30f) > 0.01f
            || SpeedToClear(-5f, 100f, 6f) < 1000f
            || !Mathf.Approximately(SpeedToClear(60f, 300f, 6f), 30f)
            || !Mathf.Approximately(GlideClearance(0f, 60f, 10f), 10f)
            || !Mathf.Approximately(GlideClearance(5000f, 60f, 10f), 60f))
        {
            CommanderPlugin.Log.LogError("Helicopter flight self-check FAILED: transports may fly into hills or miss their landing height.");
        }
    }

    /// <summary>A climb-rate hold with a trim, since the collective that holds a height differs with
    /// load and speed. Eased off as the rotor slows, which full collective for long does.</summary>
    private static float Collective(AutopilotHelo autopilot, State state, float climbError)
    {
        state.Trim = Mathf.Clamp(state.Trim + (climbError * 0.03f * Time.fixedDeltaTime), 0.15f, 0.85f);
        float collective = state.Trim + (climbError * 0.12f);
        float droop = 0f;
        RotorShaft[] shafts = autopilot.rotorShafts;
        for (int i = 0; i < shafts.Length; i++)
        {
            droop = Mathf.Max(droop, (shafts[i].GetMaxRPM() * 0.88f) - shafts[i].GetRPM());
        }

        state.Droop = droop;

        // Far under speed the blades are stalled, and only a low pitch lets them spin up again.
        return Mathf.Clamp01(Mathf.Min(collective, 1f - Mathf.Min(droop * 0.03f, 0.85f)));
    }

    /// <summary>
    /// Probes the ground from under the helicopter to where it could stop, and sets the height to
    /// hold and the fastest speed that still clears every rise. From below the terrain, which reads as
    /// a hill right here, that is straight up.</summary>
    private static void Scan(Aircraft aircraft, State state, GlobalPosition at, Vector3 direction, float distance, Vector3 velocity, in Leg leg)
    {
        float speed = velocity.magnitude;
        float reach = Mathf.Max(MinScanMeters, (speed * speed / (2f * leg.Braking)) + (speed * 3f));
        float end = leg.Land ? distance - ColumnMeters : distance;
        reach = Mathf.Min(reach, end);
        float climbLook = Mathf.Max(MinScanMeters * 0.5f, speed * ClimbLookSeconds);
        float height = leg.Land ? leg.GroundY + Mathf.Max(10f, leg.HoverMeters) : float.MinValue;
        float cap = float.MaxValue;
        Vector3 from = aircraft.transform.position;

        // Under the helicopter always, except in the last metres to a landing.
        for (float d = 0f; d <= reach || (d == 0f && !leg.Land); d += ScanStepMeters)
        {
            float top = ProbeTop(from + (direction * d), out float margin);
            float toGo = leg.Land ? distance - d : float.MaxValue;
            float low = Mathf.Min(HardClearanceMeters, leg.Clearance);
            margin = Mathf.Min(margin, toGo * 0.1f);
            if (d <= climbLook)
            {
                height = Mathf.Max(height, top + margin + GlideClearance(toGo, leg.Clearance, low));
            }

            // Climbing clear of what is under it already is the height's job, unless it is in it.
            float rise = top + margin + (d < ScanStepMeters ? low * 0.3f : low * 0.8f) - at.y;
            cap = Mathf.Min(cap, SpeedToClear(rise, Mathf.Max(d - ScanRadiusMeters, 0f), leg.MaxClimb * 0.7f));
        }

        // Still turning onto its line, it is flying over other ground than the line's.
        if (speed > 15f && Vector3.Dot(velocity, direction) < speed * 0.99f)
        {
            Vector3 track = velocity / speed;
            for (float d = ScanStepMeters; d <= Mathf.Min(speed * 6f, end); d += ScanStepMeters)
            {
                float top = ProbeTop(from + (track * d), out float margin);
                height = Mathf.Max(height, top + margin + HardClearanceMeters);
                cap = Mathf.Min(cap, SpeedToClear(top + margin + (HardClearanceMeters * 0.8f) - at.y, Mathf.Max(d - ScanRadiusMeters, 0f), leg.MaxClimb * 0.7f));
            }
        }

        state.HeightTarget = height == float.MinValue ? leg.GroundY + leg.Clearance : height;
        state.SpeedCap = cap;
    }

    /// <summary>Height above the sea of the highest static thing at a spot, and the extra a building
    /// or mast gets on top of it.</summary>
    private static float ProbeTop(Vector3 origin, out float margin)
    {
        origin.y = Datum.LocalSeaY + 5000f;
        margin = 0f;

        // Ships too: off a carrier the way out is past its island.
        if (!Physics.SphereCast(origin, ScanRadiusMeters, Vector3.down, out RaycastHit hit, 10000f, PhysicsLayers.StaticsMask | PhysicsLayers.ShipsMask, QueryTriggerInteraction.Ignore))
        {
            return 0f;
        }

        bool terrain = GameAssets.i != null && hit.collider.sharedMaterial == GameAssets.i.terrainMaterial;
        margin = terrain ? 0f : StructureMarginMeters;
        return Mathf.Max(0f, hit.point.ToGlobalPosition().y);
    }

    /// <summary>What a leg asks for; everything else follows from the ground.</summary>
    internal readonly struct Leg
    {
        internal Leg(float clearance, float maxSpeed, float maxClimb, float braking, float maxSpeedError, float groundY, bool land, float arriveMeters = 0f, float hoverMeters = 0f)
        {
            Clearance = clearance;
            MaxSpeed = maxSpeed;
            MaxClimb = maxClimb;
            Braking = braking;
            MaxSpeedError = maxSpeedError;
            GroundY = groundY;
            Land = land;
            ArriveMeters = arriveMeters;
            HoverMeters = hoverMeters;
        }

        /// <summary>Height held over the ground and roofs, metres.</summary>
        internal float Clearance { get; }

        internal float MaxSpeed { get; }

        internal float MaxClimb { get; }

        /// <summary>Deceleration it plans its stop on, m/s2.</summary>
        internal float Braking { get; }

        /// <summary>Caps the lean: a tenth of this is the tilt, which the game limits to 0.5.</summary>
        internal float MaxSpeedError { get; }

        /// <summary>Height of the target's own ground, above sea level.</summary>
        internal float GroundY { get; }

        /// <summary>Touch down on the target rather than arrive over it.</summary>
        internal bool Land { get; }

        /// <summary>Where the slowing down ends when it is not landing.</summary>
        internal float ArriveMeters { get; }

        /// <summary>Stop this high over a landing point instead of touching down; 0 lands.</summary>
        internal float HoverMeters { get; }

        /// <summary>An empty or bay-loaded helicopter, as fast as its airframe goes.</summary>
        internal static Leg Transit(Aircraft aircraft, float clearance, float groundY, bool land, float arriveMeters = 0f, float hoverMeters = 0f)
        {
            return new Leg(clearance, aircraft.GetAircraftParameters().maxSpeed, 9f, 3.2f, 6f, groundY, land, arriveMeters, hoverMeters);
        }
    }

    private sealed class State
    {
        internal float NextScanAt { get; set; }

        internal GlobalPosition ScannedTarget { get; set; }

        internal float HeightTarget { get; set; }

        internal float SpeedCap { get; set; } = float.MaxValue;

        internal float WantedSpeed { get; set; }

        internal float Droop { get; set; }

        internal bool TouchingDown { get; set; }

        internal float Trim { get; set; } = 0.5f;
    }
}
