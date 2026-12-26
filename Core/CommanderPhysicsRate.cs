using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Steps the physics 40 times a second instead of 60 while a big battle runs slowly.
/// </summary>
/// <remarks>
/// A slow frame has to run every physics step it missed, and the steps then make the next frame slower
/// still: at 12 fps five steps were 40 of the 69 ms. Fewer steps break that circle. The game scales its
/// flight, missile and vehicle maths by <c>Time.fixedDeltaTime</c>; only a vehicle's steering is counted
/// in steps, so it thinks every 0.3 s instead of 0.2 s. A player who sits in an aircraft always has the
/// full rate, flight feel is the game.
/// </remarks>
internal sealed class CommanderPhysicsRate : ICommanderTickPersistent, ICommanderResetSession
{
    private const float SlowStep = 1f / 40f;
    private const float SlowFrameSeconds = 1f / 30f;

    /// <summary>Well above the slow limit: the rate itself wins frames, and it must not flip back on those.</summary>
    private const float FastFrameSeconds = 1f / 55f;

    /// <summary>A freeze counts as this much, so one alone never looks like five slow seconds.</summary>
    private const float LongestFrameSeconds = 0.1f;

    private const float HoldSeconds = 5f;
    private const float SmoothingSeconds = 1f;

    private static float gameStep;

    private float averageFrame;
    private float crossedAt = -1f;

    private static bool IsSlow => gameStep > 0f;

    public void TickPersistent()
    {
        float frame = Mathf.Min(Time.unscaledDeltaTime, LongestFrameSeconds);
        averageFrame = Mathf.Lerp(averageFrame, frame, Mathf.Clamp01(frame / SmoothingSeconds));

        if (GameManager.GetLocalAircraft(out _))
        {
            crossedAt = -1f;
            Restore();
            return;
        }

        if (!WantsChange(averageFrame, IsSlow))
        {
            crossedAt = -1f;
            return;
        }

        if (crossedAt < 0f)
        {
            crossedAt = Time.unscaledTime;
        }
        else if (Time.unscaledTime - crossedAt >= HoldSeconds)
        {
            crossedAt = -1f;
            if (IsSlow)
            {
                Restore();
            }
            else if (Time.fixedDeltaTime < SlowStep)
            {
                gameStep = Time.fixedDeltaTime;
                Time.fixedDeltaTime = SlowStep;
                CommanderPlugin.Log.LogInfo($"Physics rate: 40 steps a second at {1f / averageFrame:0} fps.");
            }
        }
    }

    public void ResetSession()
    {
        averageFrame = 0f;
        crossedAt = -1f;
        Restore();
    }

    internal static void SelfCheck()
    {
        if (!WantsChange(0.05f, slow: false) || WantsChange(0.025f, slow: false) || WantsChange(0.025f, slow: true) || !WantsChange(0.01f, slow: true))
        {
            CommanderPlugin.Log.LogError("Physics rate self-check failed: it changes at the wrong frame rate.");
        }
    }

    private static bool WantsChange(float averageFrame, bool slow)
    {
        return slow ? averageFrame < FastFrameSeconds : averageFrame > SlowFrameSeconds;
    }

    private static void Restore()
    {
        if (!IsSlow)
        {
            return;
        }

        Time.fixedDeltaTime = gameStep;
        gameStep = 0f;
        CommanderPlugin.Log.LogInfo("Physics rate: back to the game's own.");
    }
}
