using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using UnityEngine;
using Random = UnityEngine.Random;

namespace GroundControlRts;

/// <summary>
/// The interface's sounds, quietest claim first: when one press earns several (a buy button clicks,
/// then the purchase goes through), only the last of them in this order is heard.
/// </summary>
internal enum CommanderUiSound
{
    None,
    Hover,
    Slider,
    Click,
    ToggleOff,
    ToggleOn,
    Close,
    Open,
    Confirm,
    Cancel,
    Danger,
    Place,
    Produce,
    Buy,
    Ready,
    Denied,
}

/// <summary>
/// Plays the interface sounds, cut from the game's own recordings by <see cref="CommanderUiSoundRecipes"/>.
/// Buttons, check boxes and sliders are heard by <see cref="CommanderUiSoundPatches"/> and windows by
/// <see cref="CommanderWindowScale"/>, so a new window needs no wiring. Code that knows better than
/// "a button was pressed" calls <see cref="Say"/>.
/// </summary>
internal static class CommanderUiSounds
{
    private const float RepeatSeconds = 0.05f;

    /// <summary>A refusal can repeat every tick while its cause lasts.</summary>
    private const float DeniedRepeatSeconds = 0.4f;

    /// <summary>Looking through every clip the game has loaded is slow, so a missing one is looked for this often.</summary>
    private const float FindSeconds = 5f;

    private static readonly int Count = Enum.GetValues(typeof(CommanderUiSound)).Length;
    private static readonly AudioClip[]?[] Clips = new AudioClip[]?[Count];
    private static readonly int[] LastVariant = new int[Count];
    private static readonly float[] LastPlayed = new float[Count];
    private static readonly Dictionary<string, AudioClip> Recordings = new();

    // What a scroll view shows: a card scrolled out of it still draws, under whatever is there.
    // Null if a Unity update renames it: then such a card may tick, and nothing else breaks.
    private static readonly Func<Rect>? VisibleRect =
        AccessTools.Property(typeof(GUI).Assembly.GetType("UnityEngine.GUIClip"), "visibleRect")?.GetGetMethod(true) is System.Reflection.MethodInfo getter
            ? AccessTools.MethodDelegate<Func<Rect>>(getter)
            : null;

    private static HashSet<int> windows = new();
    private static HashSet<int> windowsBefore = new();
    private static float nextFind;
    private static bool warned;
    private static AudioSource? source;
    private static CommanderUiSound pending;
    private static bool repainted;
    private static int under;
    private static int hovered;
    private static Vector3 hoverMouse;

    /// <summary>Asks for a sound. The strongest one asked for before the next GUI pass plays.</summary>
    internal static void Say(CommanderUiSound sound)
    {
        if (sound > pending)
        {
            pending = sound;
        }
    }

    /// <summary>
    /// Start of every OnGUI call. A Layout call opens each pass, the one after a click included, so
    /// sounds asked for in the last pass play here with no frame of delay.
    /// </summary>
    internal static void BeginPass()
    {
        if (Event.current.type == EventType.Repaint)
        {
            repainted = true;
            under = 0;
            return;
        }

        if (Event.current.type != EventType.Layout)
        {
            return;
        }

        CompareWindows();
        if (repainted)
        {
            repainted = false;
            CompareHover();
        }

        if (pending != CommanderUiSound.None)
        {
            Play(pending);
            pending = CommanderUiSound.None;
        }
    }

    /// <summary>A window is on screen this pass: one that was not there before has opened.</summary>
    internal static void NoteWindow(int id)
    {
        windows.Add(id);
    }

    /// <summary>
    /// A window is about to repaint its contents, in its own coordinates. Windows repaint back to
    /// front, so whatever was under the cursor before is behind this one and cannot be hovered.
    /// </summary>
    internal static void CoverHover(Vector2 size)
    {
        if (Event.current.type == EventType.Repaint && new Rect(Vector2.zero, size).Contains(Event.current.mousePosition))
        {
            under = 0;
        }
    }

    internal static void NoteHover(Rect position)
    {
        Event input = Event.current;
        if (input.type != EventType.Repaint
            || !GUI.enabled
            || !position.Contains(input.mousePosition)
            || VisibleRect?.Invoke().Contains(input.mousePosition) == false)
        {
            return;
        }

        // The screen spot tells one control from the next: every window starts its own rects at zero.
        Vector2 at = GUIUtility.GUIToScreenPoint(position.position);
        under = ((Mathf.RoundToInt(at.x) * 8191) ^ Mathf.RoundToInt(at.y)) | 1;
    }

    /// <summary>Every sound must be in the DLL and readable, or a control goes silent with nothing to say why.</summary>
    internal static void SelfCheck()
    {
        // Three seconds of 400 Hz stands in for every recording: the game's are not loaded this early.
        float[] wave = new float[CommanderUiSoundRecipes.Rate * 3];
        for (int i = 0; i < wave.Length; i++)
        {
            wave[i] = Mathf.Sin(2f * Mathf.PI * 400f * i / CommanderUiSoundRecipes.Rate) * 0.5f;
        }

        CommanderUiSoundRecipes.Recording hum = new(wave, 1, CommanderUiSoundRecipes.Rate);
        for (int i = (int)CommanderUiSound.Hover; i < Count; i++)
        {
            CommanderUiSound sound = (CommanderUiSound)i;
            float peak = 0f;
            foreach (CommanderUiSoundRecipes.Take take in CommanderUiSoundRecipes.TakesOf(sound))
            {
                foreach (float sample in CommanderUiSoundRecipes.Render(take, _ => hum))
                {
                    peak = Mathf.Max(peak, Mathf.Abs(sample));
                }
            }

            if (!(peak is > 0.001f and < 0.95f))
            {
                CommanderPlugin.Log.LogError($"UI sound self-check: {sound} has no recipe, or it is silent or clipping (peak {peak:0.00}).");
            }
        }
    }

    private static void CompareWindows()
    {
        bool opened = false;
        foreach (int id in windows)
        {
            opened |= !windowsBefore.Contains(id);
        }

        bool closed = false;
        foreach (int id in windowsBefore)
        {
            closed |= !windows.Contains(id);
        }

        if (opened || closed)
        {
            Say(opened ? CommanderUiSound.Open : CommanderUiSound.Close);
        }

        (windows, windowsBefore) = (windowsBefore, windows);
        windows.Clear();
    }

    /// <summary>Only the cursor moving onto a control ticks: not a list scrolling or a window opening under it, nor a drag.</summary>
    private static void CompareHover()
    {
        bool moved = Input.mousePosition != hoverMouse;
        hoverMouse = Input.mousePosition;
        if (under != hovered && under != 0 && moved && GUIUtility.hotControl == 0 && !Input.GetMouseButton(0))
        {
            Say(CommanderUiSound.Hover);
        }

        hovered = under;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Sound is cosmetic; whatever it throws must not take the interface down with it.")]
    private static void Play(CommanderUiSound sound)
    {
        int index = (int)sound;
        float now = Time.unscaledTime;
        float volume = CommanderSettings.SfxVolume;
        if (volume <= 0f || now - LastPlayed[index] < (sound == CommanderUiSound.Denied ? DeniedRepeatSeconds : RepeatSeconds))
        {
            return;
        }

        LastPlayed[index] = now;
        try
        {
            AudioClip[]? variants = Clips[index] ??= Make(sound);
            if (variants == null || variants.Length == 0)
            {
                return;
            }

            // Never the same take twice running.
            int pick = variants.Length == 1 ? 0 : (LastVariant[index] + Random.Range(1, variants.Length)) % variants.Length;
            LastVariant[index] = pick;
            Source().PlayOneShot(variants[pick], volume);
        }
        catch (Exception ex)
        {
            CommanderPlugin.Log.LogWarning($"UI sound {sound} failed: {ex.Message}");
        }
    }

    private static AudioSource Source()
    {
        if (source == null)
        {
            GameObject holder = new("GroundControlUiSounds");
            UnityEngine.Object.DontDestroyOnLoad(holder);
            source = holder.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;

            // Heard through a paused game, a full voice pool and the cockpit's muffling.
            source.ignoreListenerPause = true;
            source.priority = 0;
            source.bypassListenerEffects = true;
            source.bypassReverbZones = true;
        }

        // The game's own Interface volume applies on top of ours.
        if (source.outputAudioMixerGroup == null && SoundManager.i != null)
        {
            source.outputAudioMixerGroup = SoundManager.i.InterfaceMixer;
        }

        return source;
    }

    /// <summary>Cuts a sound's takes, or null while the game's recordings for it are still loading.</summary>
    private static AudioClip[]? Make(CommanderUiSound sound)
    {
        CommanderUiSoundRecipes.Take[] takes = CommanderUiSoundRecipes.TakesOf(sound);
        foreach (CommanderUiSoundRecipes.Take take in takes)
        {
            foreach (CommanderUiSoundRecipes.Layer layer in take.Layers)
            {
                if (!Recordings.TryGetValue(layer.Clip, out AudioClip clip) || clip == null || clip.loadState != AudioDataLoadState.Loaded)
                {
                    FindRecordings();
                    return null;
                }
            }
        }

        AudioClip[] made = new AudioClip[takes.Length];
        for (int i = 0; i < takes.Length; i++)
        {
            float[] samples = CommanderUiSoundRecipes.Render(takes[i], Samples);
            AudioClip clip = AudioClip.Create($"GC UI {sound} {i + 1}", samples.Length / 2, 2, CommanderUiSoundRecipes.Rate, false);
            clip.SetData(samples, 0);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            made[i] = clip;
            CommanderPlugin.Log.LogInfo($"UI sound {clip.name} made, peak {Mathf.Max(samples):0.00}.");
        }

        return made;
    }

    private static CommanderUiSoundRecipes.Recording Samples(string name)
    {
        AudioClip clip = Recordings[name];
        float[] samples = new float[clip.samples * clip.channels];
        if (!clip.GetData(samples, 0))
        {
            throw new InvalidOperationException($"the recording {name} gave no samples");
        }

        return new CommanderUiSoundRecipes.Recording(samples, clip.channels, clip.frequency);
    }

    /// <summary>
    /// Finds every recording the sounds need and starts loading it. The game ships its clips with preload
    /// off and loads them in the background, so the first hover asks for all of them and stays silent.
    /// </summary>
    private static void FindRecordings()
    {
        if (!CommanderScheduler.IsDueRealtime(ref nextFind, FindSeconds))
        {
            return;
        }

        HashSet<string> wanted = CommanderUiSoundRecipes.Sources();
        foreach (AudioClip clip in Resources.FindObjectsOfTypeAll<AudioClip>())
        {
            if (clip != null && wanted.Remove(clip.name))
            {
                Recordings[clip.name] = clip;
                if (clip.loadState == AudioDataLoadState.Unloaded)
                {
                    clip.LoadAudioData();
                }
            }
        }

        // The main menu has not loaded them all, so only a match says something is really missing.
        if (wanted.Count > 0 && !warned && GameManager.gameState is GameState.SinglePlayer or GameState.Multiplayer)
        {
            warned = true;
            CommanderPlugin.Log.LogWarning($"UI sounds: the game has no recording {string.Join(", ", wanted)}; sounds made of it are silent.");
        }
    }
}
