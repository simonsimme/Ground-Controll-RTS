using System;
using System.Collections.Generic;

namespace GroundControlRts;

/// <summary>
/// What each interface sound is made of: pieces of the game's own recordings, trimmed, muffled and laid
/// over each other. Every one is the noise of the thing it stands for (a winch for a production line, a
/// ramp and falling dirt for a building). No tones: synthesised ones were rejected as "too AI".
/// Plain arithmetic with no Unity in it, so the same file can be run outside the game to listen to.
/// </summary>
internal static class CommanderUiSoundRecipes
{
    internal const int Rate = 48000;

    private const string Switch = "buttonClick";
    private const string Clamp = "winchrelease";
    private const string Hook = "winchconnect";
    private const string Ramp = "RampSmallCloseStop";

    private static readonly Dictionary<CommanderUiSound, Take[]> Recipes = new()
    {
        // A dull switch, barely there: it is heard hundreds of times a match.
        [CommanderUiSound.Hover] = new[] { Tick(0.72f), Tick(0.78f), Tick(0.68f), Tick(0.83f) },
        [CommanderUiSound.Slider] = new[] { Notch(0.95f), Notch(1.05f) },

        // A panel switch with some weight behind it.
        [CommanderUiSound.Click] = new[] { Press(0.90f), Press(0.96f), Press(0.85f) },
        [CommanderUiSound.ToggleOn] = new[] { new Take(0.653f, new Layer(Switch, 0f, 0.066f, 0.80f, 0.6f, 0f, 0.03f, 4000f), new Layer(Switch, 0f, 0.06f, 1.05f, 1f, 0.06f, 0.03f, 5500f)) },
        [CommanderUiSound.ToggleOff] = new[] { new Take(0.596f, new Layer(Switch, 0f, 0.066f, 0.95f, 0.6f, 0f, 0.03f, 4500f), new Layer(Switch, 0f, 0.06f, 0.70f, 1f, 0.06f, 0.03f, 3000f)) },

        // A hatch: its latch lets go, and it shuts with a clunk.
        [CommanderUiSound.Open] = new[] { new Take(0.380f, new Layer(Clamp, 0.050f, 0.10f, 1.05f, 0.7f, 0f, 0.05f, 3800f), new Layer("DoorSmallOpen", 0.09f, 0.26f, 1.15f, 0.5f, 0.03f, 0.18f, 2200f)) },
        [CommanderUiSound.Close] = new[] { new Take(0.251f, new Layer("DoorSmallClose", 0.965f, 0.30f, 1.0f, 1f, 0f, 0.20f, 2600f)) },

        // A bolt sliding home, the clamp letting go again, and a heavy lever thrown.
        [CommanderUiSound.Confirm] = new[] { new Take(0.331f, new Layer("latch1", 0.040f, 0.26f, 1.0f, 1f, 0f, 0.18f, 3800f)) },
        [CommanderUiSound.Cancel] = new[] { new Take(0.422f, new Layer(Clamp, 0.050f, 0.36f, 0.88f, 1f, 0f, 0.20f, 3600f)) },
        [CommanderUiSound.Danger] = new[] { new Take(0.288f, new Layer(Ramp, 0f, 0.50f, 0.82f, 1f, 0f, 0.25f, 2200f)) },

        // The load is hooked on and takes up the slack: bought, and on its way.
        [CommanderUiSound.Buy] = new[] { new Take(0.437f, new Layer(Hook, 0f, 0.60f, 1.0f, 1f, 0f, 0.35f, 4500f), new Layer("RampSmallOpenStop", 0f, 0.45f, 0.95f, 0.5f, 0.17f, 0.30f, 1200f)) },

        // A machine starts, runs up and drops into gear.
        [CommanderUiSound.Produce] = new[] { new Take(0.324f, new Layer("winchstart", 0f, 0.60f, 1.0f, 0.75f, 0f, 0.25f, 3500f), new Layer("winchstop", 0f, 0.82f, 1.0f, 1f, 0.30f, 0.20f, 5000f)) },

        // Tonnes set down on the ground, and the dirt settling after it.
        [CommanderUiSound.Place] = new[] { new Take(0.479f, new Layer("RampBigCloseStop", 0.195f, 0.60f, 1.0f, 1f, 0f, 0.35f, 1800f), new Layer("debrisSmall_dirt2", 0.28f, 1.10f, 1.0f, 1.2f, 0.06f, 0.60f, 5000f)) },

        // The radio comes on, and the caller signs off.
        [CommanderUiSound.Ready] = new[] { new Take(0.562f, new Layer("radioStatic1", 0.08f, 0.32f, 1.0f, 1.4f, 0f, 0.03f, 4000f), new Layer("radioStatic1", 0.80f, 0.42f, 1.0f, 0.35f, 0.29f, 0.10f, 3200f)) },

        // A lever that will not go: two dull stops.
        [CommanderUiSound.Denied] = new[] { new Take(0.700f, new Layer("RampSmallOpenStop", 0f, 0.26f, 1.30f, 0.9f, 0f, 0.16f, 1500f), new Layer("RampSmallOpenStop", 0f, 0.26f, 1.12f, 1f, 0.13f, 0.18f, 1300f)) },
    };

    internal static Take[] TakesOf(CommanderUiSound sound)
    {
        return Recipes.TryGetValue(sound, out Take[] takes) ? takes : Array.Empty<Take>();
    }

    /// <summary>The names of every recording the sounds are cut from.</summary>
    internal static HashSet<string> Sources()
    {
        HashSet<string> names = new();
        foreach (Take[] takes in Recipes.Values)
        {
            foreach (Take take in takes)
            {
                foreach (Layer layer in take.Layers)
                {
                    names.Add(layer.Clip);
                }
            }
        }

        return names;
    }

    /// <summary>Lays a take's pieces over each other: interleaved stereo at <see cref="Rate"/>.</summary>
    internal static float[] Render(Take take, Func<string, Recording> find)
    {
        float seconds = 0f;
        foreach (Layer layer in take.Layers)
        {
            seconds = Math.Max(seconds, layer.At + (layer.Seconds / layer.Speed));
        }

        float[] mix = new float[((int)(seconds * Rate) + 1) * 2];
        foreach (Layer layer in take.Layers)
        {
            AddLayer(mix, layer, find(layer.Clip), take.Volume * layer.Volume);
        }

        return mix;
    }

    private static void AddLayer(float[] mix, Layer layer, Recording from, float volume)
    {
        int count = (int)(layer.Seconds / layer.Speed * Rate);
        int start = (int)(layer.At * Rate);
        int frames = from.Samples.Length / from.Channels;
        double step = (double)from.Rate / Rate * layer.Speed;
        float fadeOut = layer.Fade * Rate;

        // Two 12 dB per octave stages of a Butterworth low-pass. The recordings are bright, and an
        // interface sound with an open top end is tiring by the hundredth time.
        double w = 2.0 * Math.PI * layer.Muffle / Rate;
        double cos = Math.Cos(w);
        double alpha = Math.Sin(w) / Math.Sqrt(2.0);
        double a0 = 1.0 + alpha;
        double b0 = (1.0 - cos) / 2.0 / a0;
        double a1 = -2.0 * cos / a0;
        double a2 = (1.0 - alpha) / a0;

        // The big doors rumble at 20 Hz. No speaker plays it, but it would eat the headroom.
        double keep = 1.0 / (1.0 + (2.0 * Math.PI * 60.0 / Rate));
        for (int channel = 0; channel < 2; channel++)
        {
            int side = Math.Min(channel, from.Channels - 1);
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0, z1 = 0, z2 = 0, h = 0, g = 0, hx = 0;
            for (int i = 0; i < count; i++)
            {
                double at = (layer.From * from.Rate) + (i * step);
                int frame = (int)at;
                double x = 0.0;
                if (frame + 1 < frames)
                {
                    double part = at - frame;
                    x = (from.Samples[(frame * from.Channels) + side] * (1.0 - part)) + (from.Samples[((frame + 1) * from.Channels) + side] * part);
                }

                // A cut into the middle of a recording starts with a step, which is a click: 1.5 ms in.
                x *= Math.Min(1.0, i / (0.0015 * Rate));
                double before = h;
                h = keep * (h + x - hx);
                hx = x;
                g = keep * (g + h - before);
                x = g;
                double y = (b0 * (x + (2.0 * x1) + x2)) - (a1 * y1) - (a2 * y2);
                double z = (b0 * (y + (2.0 * y1) + y2)) - (a1 * z1) - (a2 * z2);
                x2 = x1;
                x1 = x;
                y2 = y1;
                y1 = y;
                z2 = z1;
                z1 = z;
                double left = Math.Min(1.0, (count - 1 - i) / fadeOut);
                mix[((start + i) * 2) + channel] += (float)(z * volume * (0.5 - (0.5 * Math.Cos(Math.PI * left))));
            }
        }
    }

    private static Take Tick(float speed)
    {
        return new Take(0.209f, new Layer(Switch, 0f, 0.030f, speed, 1f, 0f, 0.020f, 2600f));
    }

    private static Take Notch(float speed)
    {
        return new Take(0.389f, new Layer(Switch, 0f, 0.020f, speed, 1f, 0f, 0.015f, 3200f));
    }

    private static Take Press(float speed)
    {
        return new Take(0.638f, new Layer(Switch, 0f, 0.060f, speed, 1f, 0f, 0.035f, 4200f), new Layer(Ramp, 0f, 0.070f, speed * 1.3f, 0.30f, 0f, 0.050f, 900f));
    }

    /// <summary>A recording's samples, interleaved.</summary>
    internal sealed class Recording
    {
        internal Recording(float[] samples, int channels, int rate)
        {
            Samples = samples;
            Channels = channels;
            Rate = rate;
        }

        internal float[] Samples { get; }

        internal int Channels { get; }

        internal int Rate { get; }
    }

    /// <summary>One version of a sound. <see cref="Volume"/> sets it against the other sounds.</summary>
    internal sealed class Take
    {
        internal Take(float volume, params Layer[] layers)
        {
            Volume = volume;
            Layers = layers;
        }

        internal float Volume { get; }

        internal Layer[] Layers { get; }
    }

    /// <summary>
    /// A piece of a recording: <see cref="Seconds"/> of it starting at <see cref="From"/>, played at
    /// <see cref="Speed"/>, <see cref="At"/> seconds into the sound, fading over its last
    /// <see cref="Fade"/> seconds, with everything above <see cref="Muffle"/> Hz taken off.
    /// </summary>
    internal sealed class Layer
    {
        internal Layer(string clip, float from, float seconds, float speed, float volume, float at, float fade, float muffle)
        {
            Clip = clip;
            From = from;
            Seconds = seconds;
            Speed = speed;
            Volume = volume;
            At = at;
            Fade = fade;
            Muffle = muffle;
        }

        internal string Clip { get; }

        internal float From { get; }

        internal float Seconds { get; }

        internal float Speed { get; }

        internal float Volume { get; }

        internal float At { get; }

        internal float Fade { get; }

        internal float Muffle { get; }
    }
}
