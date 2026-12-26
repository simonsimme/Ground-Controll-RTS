using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// DIPLOMACY: Ground Control Factions's treaties as paper. The list window shows where each faction
/// stands and the treaties on the desk; the document window drafts one (a Treaty of Alliance, a
/// Non-Aggression Pact for some minutes, a tribute, or a Declaration of War on an ally), with the
/// player's own words, a pen that writes anywhere on the page, and a signature drawn with the mouse.
/// The other side reads it as sent and signs it with its own hand, or tears it up.
/// </summary>
/// <remarks>
/// Ground Control Factions keeps the treaties and carries them between players; this only draws
/// them, through <see cref="CommanderFactionsBridge"/>.
/// </remarks>
internal sealed partial class CommanderOverlayUi
{
    private const int DiplomacyWindowId = 0x47434450;
    private const int TreatyWindowId = 0x47435444;
    private const float DiplomacyRowHeight = 40f;
    private const float PaperWidth = 560f;
    private const float PaperHeight = 620f;
    private const float SignatureWidth = 230f;

    // The box runs 24 px under the line too, so a signature started below the line still lands on it.
    private const float SignatureHeight = 88f;
    private const float SignatureBelowLine = 24f;
    private const string PenModePref = "GroundControlTreatyPen";
    private const string PenColourPref = "GroundControlTreatyInk";
    private const string TreatyTextControl = "GroundControlTreatyText";
    private const string TributeControl = "GroundControlTreatyTribute";
    private const string GiveControl = "GroundControlDiplomacyGive";
    private const string OverflowControl = "GroundControlDiplomacyOverflow";

    // The typed words sit in a box just big enough for them, which the writer moves, sizes and turns;
    // its corner, size and angle ride in front of the text as \u0001x,y,percent,degrees\u0001, so
    // Ground Control Factions carries them without fields of its own.
    private const char TextPlace = '\u0001';
    private const int MaxTypedText = 578;
    private const float TextWrapWidth = 480f;
    private const float TextMinWidth = 110f;
    private const float TextMinScale = 0.5f;
    private const float TextMaxScale = 3f;
    private const float PageMargin = 22f;
    private const float HandleRadius = 9f;
    private const string TextHint = "Drag the + to move the text, the corner dot to size it, the ring to turn it (Shift snaps, double-click resets). Mouse wheel sizes, Shift+wheel turns.";

    private static readonly int[] PactMinutes = { 5, 10, 20, 30 };
    private static readonly Color PaperEdge = new(0.42f, 0.30f, 0.17f);
    private static readonly Color PaperRule = new(0.45f, 0.32f, 0.18f, 0.55f);
    private static readonly Color InkColour = new(0.17f, 0.11f, 0.07f);
    private static readonly Color StampRed = new(0.70f, 0.10f, 0.10f, 0.8f);
    private static readonly Dictionary<Sprite, Texture2D> SealEmblems = new();
    private static readonly Vector2 DefaultTextAt = new(36f, 236f);

    /// <summary>The treaty window's corner, where Unity puts its clip: what the page's matrices pivot on.</summary>
    private static Vector2 pageClip;
    private static GUIStyle? paperTitle;
    private static GUIStyle? paperText;
    private static GUIStyle? paperTextLine;
    private static GUIStyle? paperSmall;
    private static GUIStyle? hintStyle;
    private static Texture2D? handleDisc;
    private static GUIStyle? paperStamp;
    private static GUIStyle? sealLetter;
    private static Texture2D? agedPaper;
    private static Texture2D? sealRings;
    private static Texture2D? sealWear;

    private readonly CommanderInkCanvas paperInk = new((int)PaperWidth, (int)PaperHeight, 1.6f, 16000);

    // Signatures start on their line but span the whole paper, so the pen is never boxed in.
    private readonly CommanderInkCanvas fromSignature = new((int)PaperWidth, (int)PaperHeight, 1.4f, 3000);
    private readonly CommanderInkCanvas toSignature = new((int)PaperWidth, (int)PaperHeight, 1.4f, 3000);
    private readonly List<TreatyView> treaties = new();

    /// <summary>The canvas each stroke went to, in order, so UNDO takes back the last one wherever it is.</summary>
    private readonly List<CommanderInkCanvas> strokeOrder = new();

    private bool diplomacyVisible;
    private Rect diplomacyWindowRect = new(0f, 0f, 500f, 200f);
    private bool diplomacyPlaced;
    private int treatyVersionSeen = -1;

    /// <summary>The document on the desk: null for none, 0 a draft, else a treaty's id.</summary>
    private int? deskTreaty;
    private Rect treatyWindowRect;

    /// <summary>The treaty window's height above and below the paper, measured last frame: what this view needs round the page.</summary>
    private float treatyAbove = 62f;
    private float treatyBelow = 60f;
    private FactionHQ? draftTo;
    private int draftKind;
    private int draftMinutes = 10;
    private int draftTribute;
    private string draftTributeText = string.Empty;
    private string draftText = string.Empty;
    private Vector2 draftTextAt = DefaultTextAt;
    private float draftTextScale = 1f;
    private float draftTextAngle;

    /// <summary>The text handle being dragged: 0 none, 1 move, 2 size, 3 turn.</summary>
    private int textDrag;
    private Vector2 textGrab;
    private Vector2 textPivot;
    private float textGrabAngle;
    private bool penMode = PlayerPrefs.GetInt(PenModePref, 0) == 1;
    private int penColour = PlayerPrefs.GetInt(PenColourPref, 0);
    private bool treatyTyping;

    /// <summary>The faction the GIVE line under its row is open for, and the millions typed there.</summary>
    private FactionHQ? giveTo;
    private string giveText = string.Empty;
    private string giveNote = string.Empty;
    private bool giveTyping;

    /// <summary>The OVERFLOW line's millions, as typed.</summary>
    private string overflowText = "50";
    private string overflowNote = string.Empty;
    private string deskNote = string.Empty;

    private static bool DiplomacyShown => CommanderFactionsBridge.DiplomacyEnabled && FactionRegistry.HQLookup.Count > 2;

    private static string KindTitle(int kind)
    {
        return kind switch
        {
            0 => "TREATY OF ALLIANCE",
            1 => "NON-AGGRESSION PACT",
            _ => "DECLARATION OF WAR",
        };
    }

    private static string KindName(int kind)
    {
        return kind switch
        {
            0 => "treaty of alliance",
            1 => "non-aggression pact",
            _ => "declaration of war",
        };
    }

    private static string Clock(float seconds)
    {
        int whole = Mathf.CeilToInt(seconds);
        return $"{whole / 60}:{whole % 60:00}";
    }

    private static string LongName(string faction)
    {
        FactionHQ? hq = FactionRegistry.HqFromName(faction);
        return hq != null && hq.faction != null && !string.IsNullOrEmpty(hq.faction.factionExtendedName) ? hq.faction.factionExtendedName : faction;
    }

    private static string PlaceText(Vector2 at, float scale, float angle, string text)
    {
        return $"{TextPlace}{Mathf.RoundToInt(at.x)},{Mathf.RoundToInt(at.y)},{Mathf.RoundToInt(scale * 100f)},{Mathf.RoundToInt(angle)}{TextPlace}{text}";
    }

    /// <summary>A treaty's words and how they sit; text with no place (older treaties, the AI's) sits
    /// level under the clauses.</summary>
    private static string SplitText(string text, out Vector2 at, out float scale, out float angle)
    {
        at = DefaultTextAt;
        scale = 1f;
        angle = 0f;
        int end = text.Length > 0 && text[0] == TextPlace ? text.IndexOf(TextPlace, 1) : -1;
        if (end < 0)
        {
            return text;
        }

        int[] parts = text.Substring(1, end - 1).Split(',')
            .Select(s => int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : int.MinValue)
            .ToArray();
        if (parts.Length >= 2 && parts.All(n => n != int.MinValue))
        {
            at = new Vector2(parts[0], parts[1]);
            if (parts.Length == 4)
            {
                scale = parts[2] / 100f;
                angle = parts[3];
            }
        }

        return text.Substring(end + 1);
    }

    /// <summary>The box the words need at scale 1: as wide as the longest line, wrapping at <see cref="TextWrapWidth"/>.</summary>
    private static Vector2 TextSize(string text)
    {
        GUIContent content = new(text.Length == 0 ? " " : text);
        float width = Mathf.Clamp(paperTextLine!.CalcSize(content).x + 8f, TextMinWidth, TextWrapWidth);
        return new Vector2(width, paperText!.CalcHeight(content, width));
    }

    private static Vector2 Turn(Vector2 v, float degrees)
    {
        float r = degrees * Mathf.Deg2Rad;
        float c = Mathf.Cos(r);
        float s = Mathf.Sin(r);
        return new Vector2((v.x * c) - (v.y * s), (v.x * s) + (v.y * c));
    }

    private static float AngleOf(Vector2 v)
    {
        return Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;
    }

    /// <summary>A point of the text box (in its own units) on the page.</summary>
    private static Vector2 OnPage(Vector2 at, float scale, float angle, Vector2 local)
    {
        return at + Turn(local * scale, angle);
    }

    /// <summary>The page area the turned, sized box covers.</summary>
    private static Rect TextBounds(Vector2 at, Vector2 size, float scale, float angle)
    {
        Vector2 min = at;
        Vector2 max = at;
        foreach (Vector2 corner in new[] { new Vector2(size.x, 0f), size, new Vector2(0f, size.y) })
        {
            Vector2 p = OnPage(at, scale, angle, corner);
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }

        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    private static Rect PageInner()
    {
        return new(PageMargin, PageMargin, PaperWidth - (2f * PageMargin), PaperHeight - (2f * PageMargin));
    }

    private static bool TextFits(Vector2 size, float scale, float angle)
    {
        Rect bounds = TextBounds(Vector2.zero, size, scale, angle);
        return bounds.width <= PageInner().width && bounds.height <= PageInner().height;
    }

    /// <summary>Shrinks the text until it fits the page and slides it back inside the frame: no word is ever off the paper.</summary>
    private static void FitText(ref Vector2 at, Vector2 size, ref float scale, float angle)
    {
        Rect inner = PageInner();
        Rect unit = TextBounds(Vector2.zero, size, 1f, angle);
        float most = Mathf.Min(inner.width / Mathf.Max(1f, unit.width), inner.height / Mathf.Max(1f, unit.height));
        scale = Mathf.Clamp(scale, TextMinScale, Mathf.Max(TextMinScale, Mathf.Min(TextMaxScale, most)));
        Rect bounds = TextBounds(at, size, scale, angle);
        at.x += Mathf.Max(0f, inner.xMin - bounds.xMin) - Mathf.Max(0f, bounds.xMax - inner.xMax);
        at.y += Mathf.Max(0f, inner.yMin - bounds.yMin) - Mathf.Max(0f, bounds.yMax - inner.yMax);
    }

    /// <summary>Where the three handles sit on the page: move at the top-left corner, size at the
    /// bottom-right, turn on a stalk over the top (under the bottom when the top is near the page's edge).</summary>
    private static void TextHandles(Vector2 at, Vector2 size, float scale, float angle, out Vector2 move, out Vector2 grow, out Vector2 spin, out Vector2 stalk)
    {
        move = OnPage(at, scale, angle, Vector2.zero) + Turn(new Vector2(-12f, -12f), angle);
        grow = OnPage(at, scale, angle, size) + Turn(new Vector2(10f, 10f), angle);
        stalk = OnPage(at, scale, angle, new Vector2(size.x / 2f, 0f));
        spin = stalk + Turn(new Vector2(0f, -30f), angle);
        if (!new Rect(HandleRadius, HandleRadius, PaperWidth - (2f * HandleRadius), PaperHeight - (2f * HandleRadius)).Contains(spin))
        {
            stalk = OnPage(at, scale, angle, new Vector2(size.x / 2f, size.y));
            spin = stalk + Turn(new Vector2(0f, 30f), angle);
        }
    }

    private static Texture2D HandleDisc()
    {
        if (handleDisc != null)
        {
            return handleDisc;
        }

        const int s = 32;
        Color[] pixels = new Color[s * s];
        for (int y = 0; y < s; y++)
        {
            for (int x = 0; x < s; x++)
            {
                float r = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(s / 2f, s / 2f));
                pixels[(y * s) + x] = new Color(1f, 1f, 1f, Mathf.Clamp01((s / 2f) - r));
            }
        }

        handleDisc = new Texture2D(s, s, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
        handleDisc.SetPixels(pixels);
        handleDisc.Apply();
        return handleDisc;
    }

    private static void DrawDisc(Vector2 centre, float radius, Color colour)
    {
        GUI.color = colour;
        GUI.DrawTexture(new Rect(centre.x - radius, centre.y - radius, radius * 2f, radius * 2f), HandleDisc());
    }

    /// <summary>A short line from a to b, drawn as a turned bar.</summary>
    private static void DrawBar(Vector2 a, Vector2 b, float thickness)
    {
        Matrix4x4 matrix = GUI.matrix;
        RotateOnPage(AngleOf(b - a), a);
        GUI.DrawTexture(new Rect(a.x, a.y - (thickness / 2f), Vector2.Distance(a, b), thickness), Texture2D.whiteTexture);
        GUI.matrix = matrix;
    }

    private static void EnsurePaperStyles()
    {
        if (paperTitle != null && paperTitle.font == CommanderUiTheme.Header.font)
        {
            return;
        }

        paperTitle = new GUIStyle(CommanderUiTheme.Header) { fontSize = 30, alignment = TextAnchor.MiddleCenter, wordWrap = false };
        paperText = new GUIStyle(CommanderUiTheme.Label) { fontSize = 17, wordWrap = true, alignment = TextAnchor.UpperLeft };
        paperSmall = new GUIStyle(paperText) { fontSize = 14, alignment = TextAnchor.UpperCenter };
        paperStamp = new GUIStyle(CommanderUiTheme.Header) { fontSize = 64, alignment = TextAnchor.MiddleCenter, wordWrap = false };
        foreach (GUIStyle style in new[] { paperTitle, paperText, paperSmall })
        {
            foreach (GUIStyleState state in new[] { style.normal, style.hover, style.active, style.focused, style.onNormal, style.onFocused })
            {
                state.background = null;
                state.textColor = InkColour;
            }
        }

        paperTextLine = new GUIStyle(paperText) { wordWrap = false };
        hintStyle = new GUIStyle(CommanderUiTheme.MutedLabel) { wordWrap = true };
        paperStamp.normal.background = null;
        paperStamp.normal.textColor = StampRed;
        sealLetter = new GUIStyle(CommanderUiTheme.Header) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false, padding = new RectOffset(0, 0, 0, 0) };
        sealLetter.normal.background = null;
        sealLetter.normal.textColor = Color.white;
    }

    private static void DrawFrame(Rect r, float t)
    {
        GUI.DrawTexture(new Rect(r.x, r.y, r.width, t), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(r.x, r.yMax - t, r.width, t), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(r.x, r.y, t, r.height), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(r.xMax - t, r.y, t, r.height), Texture2D.whiteTexture);
    }

    /// <summary>Old parchment, made once: blotchy and fibrous, browned towards the edges, with a
    /// faint ring where a cup once stood.</summary>
    private static Texture2D AgedPaper()
    {
        if (agedPaper != null)
        {
            return agedPaper;
        }

        const int w = 280;
        const int h = 310;
        System.Random random = new(7);
        Color baseColour = new(0.91f, 0.84f, 0.67f);
        Color brown = new(0.55f, 0.38f, 0.18f);
        Vector2 ring = new(w * 0.78f, h * 0.2f);
        Color[] pixels = new Color[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float u = x / (float)w;
                float v = y / (float)h;
                float blotch = (Mathf.PerlinNoise((x * 0.025f) + 11f, (y * 0.025f) + 3f) - 0.5f) * 0.10f;
                float fibre = (Mathf.PerlinNoise(x * 0.35f, y * 0.04f) - 0.5f) * 0.04f;
                float grain = ((float)random.NextDouble() - 0.5f) * 0.03f;
                float edge = 1f - Mathf.Clamp01(Mathf.Min(Mathf.Min(u, 1f - u), Mathf.Min(v, 1f - v)) * 7f);
                edge *= edge * (0.75f + Mathf.PerlinNoise(x * 0.06f, y * 0.06f));
                float cup = Mathf.Exp(-Mathf.Pow((Vector2.Distance(new Vector2(x, y), ring) - 34f) / 1.8f, 2f)) * 0.22f;
                Color c = Color.Lerp(baseColour, brown, Mathf.Clamp01((edge * 0.55f) + cup));
                float shade = 1f + blotch + fibre + grain;
                pixels[(y * w) + x] = new Color(c.r * shade, c.g * shade, c.b * shade, 1f);
            }
        }

        agedPaper = new Texture2D(w, h, TextureFormat.RGB24, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
        agedPaper.SetPixels(pixels);
        agedPaper.Apply();
        return agedPaper;
    }

    /// <summary>The seal's two rings in white, with gaps where the ink did not take; the colour comes from GUI.color.</summary>
    private static Texture2D SealRings()
    {
        if (sealRings != null)
        {
            return sealRings;
        }

        const int s = 128;
        Color[] pixels = new Color[s * s];
        for (int y = 0; y < s; y++)
        {
            for (int x = 0; x < s; x++)
            {
                float r = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(s / 2f, s / 2f)) / (s / 2f);
                float band = Mathf.Max(Band(r, 0.89f, 0.98f), Band(r, 0.66f, 0.69f));
                float ink = Mathf.PerlinNoise((x * 0.09f) + 40f, (y * 0.09f) + 9f) > 0.3f ? 0.95f : 0.4f;
                pixels[(y * s) + x] = new Color(1f, 1f, 1f, band * ink);
            }
        }

        sealRings = new Texture2D(s, s, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
        sealRings.SetPixels(pixels);
        sealRings.Apply();
        return sealRings;
    }

    /// <summary>Paper-coloured specks laid over the whole seal, so it reads as pressed ink and not a printed logo.</summary>
    private static Texture2D SealWear()
    {
        if (sealWear != null)
        {
            return sealWear;
        }

        const int s = 128;
        System.Random random = new(3);
        Color paper = new(0.90f, 0.83f, 0.66f);
        Color[] pixels = new Color[s * s];
        for (int y = 0; y < s; y++)
        {
            for (int x = 0; x < s; x++)
            {
                float r = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(s / 2f, s / 2f)) / (s / 2f);
                bool speck = Mathf.PerlinNoise((x * 0.3f) + 5f, (y * 0.3f) + 70f) > 0.7f || random.NextDouble() < 0.06;
                float faded = Mathf.PerlinNoise((x * 0.03f) + 2f, (y * 0.03f) + 2f) > 0.62f ? 0.35f : 0f;
                pixels[(y * s) + x] = new Color(paper.r, paper.g, paper.b, r > 1f ? 0f : speck ? 0.85f : faded);
            }
        }

        sealWear = new Texture2D(s, s, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
        sealWear.SetPixels(pixels);
        sealWear.Apply();
        return sealWear;
    }

    /// <summary>A faction's emblem as a flat white shape (dark parts solid, light parts thin) to be
    /// inked in its colour. Made in a Layout event, when nothing is being drawn: the logo's texture is
    /// not readable, so it goes through a render texture.</summary>
    private static Texture2D? SealEmblem(Sprite logo)
    {
        if (SealEmblems.TryGetValue(logo, out Texture2D? made) && made != null)
        {
            return made;
        }

        if (Event.current == null || Event.current.type != EventType.Layout)
        {
            return null;
        }

        const int s = 96;
        Texture source = logo.texture;
        Rect r = logo.textureRect;
        RenderTexture target = RenderTexture.GetTemporary(s, s, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(source, target, new Vector2(r.width / source.width, r.height / source.height), new Vector2(r.x / source.width, r.y / source.height));
        RenderTexture active = RenderTexture.active;
        RenderTexture.active = target;
        made = new Texture2D(s, s, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
        made.ReadPixels(new Rect(0f, 0f, s, s), 0, 0);
        RenderTexture.active = active;
        RenderTexture.ReleaseTemporary(target);

        // Shade relative to the logo's own darkest and lightest: a one-tone emblem inks solid.
        Color[] pixels = made.GetPixels();
        float dark = 1f;
        float light = 0f;
        foreach (Color c in pixels.Where(c => c.a > 0.5f))
        {
            dark = Mathf.Min(dark, c.grayscale);
            light = Mathf.Max(light, c.grayscale);
        }

        for (int i = 0; i < pixels.Length; i++)
        {
            float tone = light - dark > 0.1f ? (pixels[i].grayscale - dark) / (light - dark) : 0f;
            pixels[i] = new Color(1f, 1f, 1f, pixels[i].a * Mathf.Lerp(1f, 0.2f, tone));
        }

        made.SetPixels(pixels);
        made.Apply();
        SealEmblems[logo] = made;
        return made;
    }

    /// <summary>1 inside [inner, outer], fading over a texel at each edge.</summary>
    private static float Band(float r, float inner, float outer)
    {
        const float soft = 0.016f;
        return Mathf.Clamp01((r - inner + soft) / soft) * Mathf.Clamp01((outer - r + soft) / soft);
    }

    /// <summary>The sending faction's seal pressed on the page: two rings, its name around them and
    /// its emblem inside, in its own colour, tilted and worn.</summary>
    private static void DrawSeal(Vector2 centre, string faction)
    {
        FactionHQ? hq = FactionRegistry.HqFromName(faction);
        Faction? data = hq != null ? hq.faction : null;
        Color ink = data != null ? Color.Lerp(data.color, Color.black, 0.45f) : StampRed;
        if (ink.grayscale > 0.3f)
        {
            // Pale colours (grey, pink) darkened until they show on the paper.
            ink = Color.Lerp(ink, Color.black, 1f - (0.3f / ink.grayscale));
        }

        ink.a = 0.9f;
        const float size = 140f;
        const float tilt = -14f;
        Rect disc = new(centre.x - (size / 2f), centre.y - (size / 2f), size, size);
        Color previous = GUI.color;
        Matrix4x4 matrix = GUI.matrix;
        GUI.color = ink;
        GUI.DrawTexture(disc, SealRings());

        // The name round the band, centred on the top, letter by letter.
        string text = $"\u2605 {LongName(faction).ToUpperInvariant()} \u2605";
        float radius = size * 0.5f * 0.795f;
        float[] widths = text.Select(c => sealLetter!.CalcSize(new GUIContent(c.ToString())).x * 0.9f).ToArray();
        float scale = Mathf.Min(1f, 2f * Mathf.PI * radius * 0.92f / widths.Sum());
        float angle = tilt - (widths.Sum() * scale / radius * Mathf.Rad2Deg / 2f);
        for (int i = 0; i < text.Length; i++)
        {
            float step = widths[i] * scale / radius * Mathf.Rad2Deg;
            float at = (angle + (step / 2f)) * Mathf.Deg2Rad;
            Vector2 p = centre + (new Vector2(Mathf.Sin(at), -Mathf.Cos(at)) * radius);
            RotateOnPage(at * Mathf.Rad2Deg, p);
            GUI.Label(new Rect(p.x - 10f, p.y - 9f, 20f, 18f), text[i].ToString(), sealLetter);
            GUI.matrix = matrix;
            angle += step;
        }

        Sprite? logo = data == null ? null : data.factionGrayscaleLogo != null ? data.factionGrayscaleLogo : data.factionColorLogo;
        Texture2D? emblem = logo != null ? SealEmblem(logo) : null;
        if (emblem != null)
        {
            RotateOnPage(tilt, centre);
            GUI.DrawTexture(new Rect(centre.x - 34f, centre.y - 34f, 68f, 68f), emblem);
            GUI.matrix = matrix;
        }

        GUI.color = Color.white;
        GUI.DrawTexture(disc, SealWear());
        GUI.color = previous;
    }

    /// <summary>
    /// Rotates about a point on the page. Inside a window Unity applies GUI.matrix outside the
    /// window's clip offset, so <c>GUIUtility.RotateAroundPivot</c> swung round the wrong point
    /// once the page was scaled: the pivot has to be the window's corner plus the point.
    /// </summary>
    private static void RotateOnPage(float angle, Vector2 pivot)
    {
        Vector3 at = pageClip + pivot;
        GUI.matrix *= Matrix4x4.TRS(at, Quaternion.Euler(0f, 0f, angle), Vector3.one) * Matrix4x4.TRS(-at, Quaternion.identity, Vector3.one);
    }

    private static void DrawSignatureLine(Rect box, string caption)
    {
        Color previous = GUI.color;
        GUI.color = InkColour;
        float line = box.yMax - SignatureBelowLine;
        GUI.DrawTexture(new Rect(box.x, line, box.width, 1.5f), Texture2D.whiteTexture);
        GUI.color = previous;
        GUI.Label(new Rect(box.x, line + 4f, box.width, 20f), caption, paperSmall);
    }

    private static string Clauses(int kind, string from, string to, int minutes, int tribute)
    {
        string pay = tribute > 0 ? $"\n{(kind == 0 ? "IV" : "III")}. The {from} pays the {to} a tribute of {CommanderEconomyService.FundsLabel(tribute / 1000f)} upon signing." : string.Empty;
        return kind switch
        {
            0 => "I. The signatories shall not take up arms against one another.\nII. Neither shall seize the other's bases.\nIII. They shall share in victory." + pay,
            1 => $"I. Neither party shall attack the other for {minutes} minutes from signing.\nII. This pact cannot be broken before it runs out; it may then be renewed." + pay,
            _ => $"Let it be known that the {from} renounces its alliance with the {to} and declares war upon it, effective at once.",
        };
    }

    private static void SetTyping(bool typing)
    {
        CommanderShortcutInput.ModTextFieldOpen = typing;
        NuclearOption.MissionEditorScripts.InputFieldChecker.InsideInputField = typing;
    }

    private bool DiplomacyContains(Vector2 guiPoint)
    {
        return DiplomacyShown
            && ((diplomacyVisible && CommanderWindowScale.Visual(DiplomacyWindowId, diplomacyWindowRect).Contains(guiPoint))
                || (deskTreaty != null && CommanderWindowScale.Visual(TreatyWindowId, treatyWindowRect).Contains(guiPoint)));
    }

    /// <summary>The bar's DIPLOMACY button, right of the "?" (and the casino's); green with a count
    /// while treaties wait for this faction's signature.</summary>
    private void DrawDiplomacyButton(float x, float y, float height)
    {
        if (!DiplomacyShown)
        {
            return;
        }

        RefreshTreaties();
        int waiting = Inbox(CommanderGameAccess.GetLocalHq());
        string label = waiting > 0 ? $"DIPLOMACY ({waiting})" : "DIPLOMACY";
        GUIStyle style = diplomacyVisible ? CommanderUiTheme.SelectedButton : waiting > 0 ? CommanderUiTheme.PrimaryButton : CommanderUiTheme.Button;
        if (GUI.Button(new Rect(x, y, 140f, height), new GUIContent(label, "Treaties with the other factions: alliances, non-aggression pacts, declarations of war."), style))
        {
            diplomacyVisible = !diplomacyVisible;
        }
    }

    private void DrawDiplomacyWindowIfVisible()
    {
        if (giveTyping && (!diplomacyVisible || !DiplomacyShown))
        {
            giveTyping = false;
            SetTyping(false);
        }

        if (!DiplomacyShown)
        {
            CloseDesk();
            return;
        }

        RefreshTreaties();
        if (diplomacyVisible)
        {
            float height = 202f + (DiplomacyRowHeight * (FactionRegistry.HQLookup.Count - (giveTo != null ? 0 : 1))) + (24f * Mathf.Min(6, History(CommanderGameAccess.GetLocalHq()).Count));
            if (!diplomacyPlaced)
            {
                diplomacyWindowRect = new Rect(12f, TopBarHeight + 60f, 500f, height);
                diplomacyPlaced = true;
            }

            diplomacyWindowRect.size = CommanderWindowScale.Size(DiplomacyWindowId, new Vector2(500f, height), new Vector2(420f, 160f));
            diplomacyWindowRect = CommanderWindowScale.Clamp(DiplomacyWindowId, diplomacyWindowRect);
            diplomacyWindowRect = CommanderWindowScale.Window(DiplomacyWindowId, diplomacyWindowRect, DrawDiplomacyWindow, "DIPLOMACY");
        }

        if (deskTreaty != null)
        {
            // Fits this view's page and controls; dragged bigger or smaller, the page scales with it.
            Vector2 size = new(PaperWidth + 24f, treatyAbove + PaperHeight + treatyBelow);
            treatyWindowRect.size = CommanderWindowScale.Size(TreatyWindowId, size, size * 0.5f);
            treatyWindowRect = CommanderWindowScale.Clamp(TreatyWindowId, treatyWindowRect);
            treatyWindowRect = CommanderWindowScale.Window(TreatyWindowId, treatyWindowRect, DrawTreatyWindow, deskTreaty == 0 ? "DRAFT A TREATY" : "TREATY");
        }
    }

    private void DrawDiplomacyWindow(int windowId)
    {
        float width = diplomacyWindowRect.width;
        if (GUI.Button(new Rect(width - 36f, 4f, 30f, 22f), "X", CommanderUiTheme.Button))
        {
            diplomacyVisible = false;
        }

        FactionHQ? mine = CommanderGameAccess.GetLocalHq();
        float y = CommanderUiTheme.DrawSection(new Rect(12f, 36f, width - 24f, 18f), mine == null ? "JOIN A FACTION TO MAKE TREATIES" : $"{mine.faction.factionName.ToUpperInvariant()}'S RELATIONS");
        bool oldEnabled = GUI.enabled;
        foreach (FactionHQ other in FactionRegistry.GetSortedHQs())
        {
            if (other == null || other == mine || other.faction == null || CommanderFactionsBridge.IsEliminated(other))
            {
                continue;
            }

            string name = other.faction.factionName;
            Color previous = GUI.color;
            GUI.color = other.faction.color;
            GUI.DrawTexture(new Rect(12f, y + 8f, 6f, DiplomacyRowHeight - 16f), Texture2D.whiteTexture);
            GUI.color = previous;
            GUI.Label(new Rect(26f, y, 130f, DiplomacyRowHeight - 4f), name.ToUpperInvariant(), CommanderUiTheme.Header);

            bool allied = CommanderFactionsBridge.AreAllied(mine, other);
            float pact = CommanderFactionsBridge.PactSecondsLeft(mine, other);
            TreatyView? incoming = mine == null ? null : treaties.Find(t => t.Status == 0 && t.From == name && t.To == mine.faction.factionName);
            TreatyView? outgoing = mine == null ? null : treaties.Find(t => t.Status == 0 && t.To == name && t.From == mine.faction.factionName);
            string status = allied ? "ALLIED" : pact > 0f ? $"PACT  {Clock(pact)}" : "AT WAR";
            if (allied && pact > 0f)
            {
                status = $"ALLIED, PACT {Clock(pact)}";
            }

            GUI.Label(new Rect(156f, y, 150f, DiplomacyRowHeight - 4f), status, allied || pact > 0f ? CommanderUiTheme.Label : CommanderUiTheme.MutedLabel);

            GUI.enabled = oldEnabled && mine != null;
            Rect button = new(width - 160f, y + 4f, 148f, DiplomacyRowHeight - 10f);
            if (incoming != null)
            {
                if (GUI.Button(button, new GUIContent("READ THEIR OFFER", $"{name} has sent you a {KindName(incoming.Kind)} to sign."), CommanderUiTheme.PrimaryButton))
                {
                    OpenTreaty(incoming.Id);
                }
            }
            else if (outgoing != null)
            {
                if (GUI.Button(button, new GUIContent($"SENT  {Clock(outgoing.SecondsLeft)}", "Waiting for their signature. Click to look at it or withdraw it."), CommanderUiTheme.Button))
                {
                    OpenTreaty(outgoing.Id);
                }
            }
            else if (allied)
            {
                float war = CommanderFactionsBridge.WarSecondsLeft(mine, other);
                GUI.enabled = oldEnabled && mine != null && pact <= 0f && war <= 0f;
                GUIContent content = war > 0f
                    ? new GUIContent($"WAR IN {Clock(war)}", $"War on {name} is declared: the alliance ends when this runs out.")
                    : new GUIContent("DECLARE WAR", pact > 0f ? "A non-aggression pact binds you: it cannot be broken before it runs out." : $"Draft a declaration of war on {name}: the alliance ends the moment you send it.");
                if (GUI.Button(button, content, CommanderUiTheme.DangerButton))
                {
                    OpenDraft(other, 2);
                }
            }
            else if (GUI.Button(button, new GUIContent("DRAFT TREATY", $"Write {name} a treaty: an alliance or a non-aggression pact, a tribute, your own words, and your signature."), CommanderUiTheme.PrimaryButton))
            {
                OpenDraft(other, 0);
            }

            GUI.enabled = oldEnabled && mine != null;
            bool giving = giveTo == other;
            if (GUI.Button(new Rect(width - 196f, y + 4f, 32f, DiplomacyRowHeight - 10f), new GUIContent("$", $"Give {name} some of your funds, at once."), giving ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
            {
                giveTo = giving ? null : other;
                giveText = string.Empty;
                giveNote = string.Empty;
            }

            GUI.enabled = oldEnabled;
            y += DiplomacyRowHeight;
            if (giveTo == other && mine != null)
            {
                y = DrawGiveLine(y, width, mine, other);
            }
        }

        if (mine != null)
        {
            y = DrawOverflowLine(y, width, mine);
        }

        string focus = GUI.GetNameOfFocusedControl();
        bool typing = focus == GiveControl || focus == OverflowControl;
        if (typing != giveTyping)
        {
            giveTyping = typing;
            SetTyping(giveTyping);
        }

        List<TreatyView> history = History(mine);
        if (history.Count > 0)
        {
            y = CommanderUiTheme.DrawSection(new Rect(12f, y + 6f, width - 24f, 18f), "THE ARCHIVE");
            for (int i = 0; i < history.Count && i < 6; i++)
            {
                TreatyView treaty = history[i];
                string outcome = treaty.Status switch
                {
                    1 => "signed",
                    2 => "torn up",
                    3 => "lapsed",
                    _ => "withdrawn",
                };
                if (GUI.Button(new Rect(12f, y, width - 24f, 22f), $"{KindTitle(treaty.Kind)}  {treaty.From} to {treaty.To}: {outcome}", CommanderUiTheme.Button))
                {
                    OpenTreaty(treaty.Id);
                }

                y += 24f;
            }
        }

        GUI.Label(new Rect(12f, y + 6f, width - 24f, 40f), "Chat works too: !ally, !pact, !decline, !war, !give <faction>, !overflow, !diplo", CommanderUiTheme.MutedLabel);
        CommanderUiTheme.DrawTooltip(new Rect(0f, 0f, width, diplomacyWindowRect.height));
        GUI.DragWindow(new Rect(0f, 0f, width - 44f, 28f));
    }

    /// <summary>Under the rows: the local faction's overflow, switched on or off. While on, the host
    /// hands its allies, the poorest first, whatever the faction holds over the figure.</summary>
    private float DrawOverflowLine(float y, float width, FactionHQ mine)
    {
        int current = CommanderFactionsBridge.OverflowOf(mine);
        bool on = current > 0;
        GUI.Label(new Rect(12f, y + 4f, 110f, 28f), "OVERFLOW  $", CommanderUiTheme.MutedLabel);
        bool oldEnabled = GUI.enabled;
        GUI.enabled = oldEnabled && !on;
        GUI.SetNextControlName(OverflowControl);
        string typed = GUI.TextField(new Rect(122f, y + 6f, 70f, 24f), on ? (current / 1000f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : overflowText, 8);
        if (!on)
        {
            overflowText = new string(typed.Where(c => char.IsDigit(c) || c == '.').ToArray());
        }

        float millions = float.TryParse(overflowText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float m) ? m : 0f;
        int thousands = Mathf.RoundToInt(millions * 1000f);
        string note = overflowNote.Length > 0 ? overflowNote : on ? "million: the rest goes to your allies" : "million, then to allies";
        GUI.enabled = oldEnabled;
        GUI.Label(new Rect(200f, y + 4f, width - 368f, 28f), note, overflowNote.Length > 0 ? CommanderUiTheme.WarningLabel : CommanderUiTheme.MutedLabel);
        GUI.enabled = oldEnabled && (on || thousands > 0);
        string tip = on ? "Click to keep all your funds again." : $"Click to hand your allies, the poorest first, whatever you hold over {CommanderEconomyService.FundsLabel(thousands / 1000f)}, every few seconds.";
        GUIContent content = new(on ? "OVERFLOW ON" : "OVERFLOW OFF", tip);
        if (GUI.Button(new Rect(width - 160f, y + 6f, 148f, 26f), content, on ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            overflowNote = CommanderFactionsBridge.SendTreaty(4, mine, 0, on ? 0 : thousands, string.Empty, Array.Empty<byte>(), Array.Empty<byte>()) ?? string.Empty;
            GUI.FocusControl(null);
        }

        GUI.enabled = oldEnabled;
        return y + 34f;
    }

    /// <summary>Under a faction's row: millions to give, and GIVE. Paid the moment it is clicked.</summary>
    private float DrawGiveLine(float y, float width, FactionHQ mine, FactionHQ other)
    {
        int most = Mathf.FloorToInt(mine.factionFunds * 1000f);
        GUI.Label(new Rect(26f, y, 70f, 28f), "GIVE  $", CommanderUiTheme.MutedLabel);
        GUI.SetNextControlName(GiveControl);
        string typed = GUI.TextField(new Rect(96f, y + 2f, 90f, 24f), giveText, 8);
        giveText = new string(typed.Where(c => char.IsDigit(c) || c == '.').ToArray());
        float millions = float.TryParse(giveText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float m) ? m : 0f;
        int thousands = Mathf.RoundToInt(millions * 1000f);
        bool tooMuch = thousands > most;
        string note = giveNote.Length > 0 ? giveNote : tooMuch ? $"you hold only {CommanderEconomyService.FundsLabel(most / 1000f)}" : "million";
        GUI.Label(new Rect(194f, y, width - 362f, 28f), note, tooMuch || giveNote.Length > 0 ? CommanderUiTheme.WarningLabel : CommanderUiTheme.MutedLabel);
        bool oldEnabled = GUI.enabled;
        GUI.enabled = oldEnabled && thousands > 0 && !tooMuch;
        if (GUI.Button(new Rect(width - 160f, y + 2f, 148f, 26f), new GUIContent("GIVE", $"Hand {other.faction.factionName} {CommanderEconomyService.FundsLabel(thousands / 1000f)} now. There is no taking it back."), CommanderUiTheme.PrimaryButton))
        {
            giveNote = CommanderFactionsBridge.SendTreaty(3, other, 0, thousands, string.Empty, Array.Empty<byte>(), Array.Empty<byte>()) ?? string.Empty;
            if (giveNote.Length == 0)
            {
                giveTo = null;
                GUI.FocusControl(null);
            }
        }

        GUI.enabled = oldEnabled;
        return y + 32f;
    }

    private void DrawTreatyWindow(int windowId)
    {
        EnsurePaperStyles();
        float width = treatyWindowRect.width;
        if (GUI.Button(new Rect(width - 36f, 4f, 30f, 22f), "X", CommanderUiTheme.Button))
        {
            CloseDesk();
            return;
        }

        FactionHQ? mine = CommanderGameAccess.GetLocalHq();
        TreatyView? treaty = deskTreaty > 0 ? treaties.Find(t => t.Id == deskTreaty) : null;
        bool drafting = deskTreaty == 0;
        if (!drafting && treaty == null)
        {
            CloseDesk();
            return;
        }

        int kind = drafting ? draftKind : treaty!.Kind;
        string from = drafting ? mine?.faction.factionName ?? "?" : treaty!.From;
        string to = drafting ? draftTo?.faction.factionName ?? "?" : treaty!.To;
        int minutes = drafting ? draftMinutes : treaty!.Minutes;
        int tribute = drafting ? draftTribute : treaty!.Tribute;
        bool signing = !drafting && treaty!.Status == 0 && mine != null && treaty.To == mine.faction.factionName;
        bool sender = !drafting && treaty!.Status == 0 && mine != null && treaty.From == mine.faction.factionName;

        float y = 34f;
        if (drafting)
        {
            y = DrawDraftClauses(y, width);
        }
        else if (treaty!.Status == 0)
        {
            GUI.Label(new Rect(12f, y, width - 24f, 24f), $"On the table for {Clock(treaty.SecondsLeft)} more.", CommanderUiTheme.MutedLabel);
            y += 28f;
        }

        // The paper, drawn in its own units and scaled to the room the window leaves it.
        treatyAbove = y;
        float fit = Mathf.Clamp(Mathf.Min((width - 24f) / PaperWidth, (treatyWindowRect.height - y - treatyBelow) / PaperHeight), 0.3f, 3f);
        Matrix4x4 windowMatrix = GUI.matrix;
        pageClip = treatyWindowRect.position;
        GUI.matrix = windowMatrix
            * Matrix4x4.TRS((Vector3)pageClip + new Vector3((width - (PaperWidth * fit)) / 2f, y, 0f), Quaternion.identity, new Vector3(fit, fit, 1f))
            * Matrix4x4.TRS(-(Vector3)pageClip, Quaternion.identity, Vector3.one);
        Rect paper = new(0f, 0f, PaperWidth, PaperHeight);
        Color previous = GUI.color;
        GUI.color = PaperEdge;
        GUI.DrawTexture(new Rect(paper.x - 1f, paper.y - 1f, paper.width + 2f, paper.height + 2f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        GUI.DrawTexture(paper, AgedPaper());
        GUI.color = PaperRule;
        DrawFrame(new Rect(paper.x + 12f, paper.y + 12f, paper.width - 24f, paper.height - 24f), 2f);
        DrawFrame(new Rect(paper.x + 17f, paper.y + 17f, paper.width - 34f, paper.height - 34f), 1f);
        GUI.DrawTexture(new Rect(paper.center.x - 90f, paper.y + 88f, 180f, 1f), Texture2D.whiteTexture);
        GUI.color = previous;

        GUI.Label(new Rect(paper.x, paper.y + 18f, paper.width, 40f), KindTitle(kind), paperTitle);
        GUI.Label(new Rect(paper.x + 30f, paper.y + 62f, paper.width - 60f, 22f), $"between the {LongName(from)} and the {LongName(to)}", paperSmall);
        Rect clauses = new(paper.x + 36f, paper.y + 98f, paper.width - 72f, 130f);
        GUI.Label(clauses, Clauses(kind, from, to, minutes, tribute), paperText);

        // The typed words: moved, sized and turned about their corner, never past the page's frame.
        bool typing = drafting && !penMode;
        Vector2 textAt = draftTextAt;
        float textScale = draftTextScale;
        float textAngle = draftTextAngle;
        string shownText = drafting ? draftText : SplitText(treaty!.Text, out textAt, out textScale, out textAngle);
        Vector2 textSize = TextSize(shownText);
        if (typing)
        {
            HandleTextHandles(textSize);
            textAt = draftTextAt;
            textScale = draftTextScale;
            textAngle = draftTextAngle;
        }
        else
        {
            FitText(ref textAt, textSize, ref textScale, textAngle);
        }

        Matrix4x4 pageMatrix = GUI.matrix;
        Vector3 pivot = pageClip + textAt;
        GUI.matrix *= Matrix4x4.TRS(pivot, Quaternion.Euler(0f, 0f, textAngle), new Vector3(textScale, textScale, 1f)) * Matrix4x4.TRS(-pivot, Quaternion.identity, Vector3.one);
        Rect words = new(textAt, textSize);
        if (typing)
        {
            previous = GUI.color;
            GUI.color = PaperRule;
            DrawFrame(words, 1f / textScale);
            GUI.color = previous;
            Color cursor = GUI.skin.settings.cursorColor;
            GUI.skin.settings.cursorColor = InkColour;
            GUI.SetNextControlName(TreatyTextControl);
            string typed = GUI.TextArea(words, draftText, MaxTypedText, paperText);

            // The box grows with the words; a word that would push it off the page is not taken.
            if (typed != draftText && TextFits(TextSize(typed), draftTextScale, draftTextAngle))
            {
                draftText = typed;
                FitText(ref draftTextAt, TextSize(typed), ref draftTextScale, draftTextAngle);
            }

            GUI.skin.settings.cursorColor = cursor;
            if (draftText.Length == 0 && GUI.GetNameOfFocusedControl() != TreatyTextControl)
            {
                GUI.Label(words, "Type here", paperSmall);
            }
        }
        else
        {
            GUI.Label(words, shownText, paperText);
        }

        GUI.matrix = pageMatrix;

        // Signature lines.
        Rect fromBox = new(paper.x + 30f, paper.yMax - 110f, SignatureWidth, SignatureHeight);
        Rect toBox = new(paper.xMax - 30f - SignatureWidth, paper.yMax - 110f, SignatureWidth, SignatureHeight);
        DrawSignatureLine(fromBox, $"for the {from}");
        DrawSignatureLine(toBox, kind == 2 ? "(no answer is needed)" : $"for the {to}");
        if (!drafting && treaty!.Status == 1 && treaty.ToSignature.Length == 0 && kind != 2)
        {
            GUI.Label(toBox, "signed by word of chat", paperSmall);
        }

        // The sender's seal, on every view of the page, the draft included; signatures go over it.
        DrawSeal(new Vector2(paper.x + 437f, paper.yMax - 124f), from);

        // Ink on top of everything on the page; the signature boxes take the pen first.
        if (fromSignature.Draw(paper, drafting, penColour, fromBox))
        {
            strokeOrder.Add(fromSignature);
        }

        if (toSignature.Draw(paper, signing, penColour))
        {
            strokeOrder.Add(toSignature);
        }

        if (paperInk.Draw(paper, drafting && penMode, penColour))
        {
            strokeOrder.Add(paperInk);
        }

        if (typing)
        {
            DrawTextHandles(textSize);

            // A click on the page outside the box (and off the signature line) puts the text there.
            Event click = Event.current;
            if (click.type == EventType.MouseDown && click.button == 0 && paper.Contains(click.mousePosition))
            {
                draftTextAt = click.mousePosition;
                FitText(ref draftTextAt, textSize, ref draftTextScale, draftTextAngle);
                GUI.FocusControl(TreatyTextControl);
                click.Use();
            }
        }

        if (!drafting && treaty!.Status != 0 && treaty.Kind != 2)
        {
            string stamp = treaty.Status switch
            {
                1 => "SIGNED",
                2 => "TORN UP",
                3 => "LAPSED",
                _ => "WITHDRAWN",
            };
            Matrix4x4 matrix = GUI.matrix;
            RotateOnPage(-18f, paper.center);
            GUI.Label(new Rect(paper.x, paper.center.y - 50f, paper.width, 100f), stamp, paperStamp);
            GUI.matrix = matrix;
        }

        GUI.matrix = windowMatrix;
        float paperBottom = y + (PaperHeight * fit);
        y = paperBottom + 12f;
        if (typing)
        {
            float hintHeight = hintStyle!.CalcHeight(new GUIContent(TextHint), width - 24f);
            GUI.Label(new Rect(12f, y - 6f, width - 24f, hintHeight), TextHint, hintStyle);
            y += hintHeight;
        }

        bool oldEnabled = GUI.enabled;
        if (drafting || signing)
        {
            y = DrawPenTools(y, drafting);
        }

        Rect right = new(width - 212f, y, 200f, 36f);
        Rect left = new(12f, y, 160f, 36f);
        if (drafting)
        {
            bool inked = !fromSignature.IsEmpty || !paperInk.IsEmpty;
            GUI.enabled = oldEnabled && inked && draftTo != null;
            bool war = draftKind == 2;
            if (GUI.Button(right, new GUIContent(war ? "DECLARE WAR" : "SEAL AND SEND", !inked ? "Sign it first: draw anywhere on the page." : "Send it to them to sign."), war ? CommanderUiTheme.DangerButton : CommanderUiTheme.PrimaryButton))
            {
                Finish(CommanderFactionsBridge.SendTreaty(draftKind, draftTo!, draftMinutes, draftTribute, PlaceText(draftTextAt, draftTextScale, draftTextAngle, draftText), paperInk.ToBytes(), fromSignature.ToBytes()));
            }

            GUI.enabled = oldEnabled;
            if (GUI.Button(left, "DISCARD", CommanderUiTheme.Button))
            {
                CloseDesk();
            }
        }
        else if (signing)
        {
            GUI.enabled = oldEnabled && !toSignature.IsEmpty;
            if (GUI.Button(right, new GUIContent("SIGN", toSignature.IsEmpty ? "Sign it first: draw anywhere on the page." : "Sign it: it takes effect at once."), CommanderUiTheme.PrimaryButton))
            {
                Finish(CommanderFactionsBridge.AnswerTreaty(treaty!.Id, toSignature.ToBytes()));
            }

            GUI.enabled = oldEnabled;
            if (GUI.Button(left, new GUIContent("TEAR IT UP", "Refuse it."), CommanderUiTheme.DangerButton))
            {
                Finish(CommanderFactionsBridge.AnswerTreaty(treaty!.Id, null));
            }
        }
        else if (sender && GUI.Button(left, new GUIContent("WITHDRAW", "Take it back before they sign."), CommanderUiTheme.Button))
        {
            Finish(CommanderFactionsBridge.AnswerTreaty(treaty!.Id, null));
        }

        GUI.enabled = oldEnabled;
        if (deskNote.Length > 0)
        {
            GUI.Label(new Rect(180f, y + 6f, width - 400f, 24f), deskNote, CommanderUiTheme.WarningLabel);
        }

        // A signed or closed treaty has no buttons under it: the window ends at the page.
        treatyBelow = (drafting || signing || sender || deskNote.Length > 0 ? y + 36f + 12f : y) - paperBottom;

        string focus = GUI.GetNameOfFocusedControl();
        bool focused = drafting && (focus == TreatyTextControl || focus == TributeControl);
        if (focused != treatyTyping)
        {
            treatyTyping = focused;
            SetTyping(focused);
        }

        CommanderUiTheme.DrawTooltip(new Rect(0f, 0f, width, treatyWindowRect.height));
        GUI.DragWindow(new Rect(0f, 0f, width - 44f, 28f));
    }

    /// <summary>Mouse on the text's handles, in page units, before the text box takes the click:
    /// drag the + to move, the corner dot to size, the ring to turn (about the box's centre). Shift
    /// snaps the turn to 15 degrees, and it clicks level near every quarter turn anyway; a
    /// double-click sets size or angle back. The wheel over the text sizes it, Shift+wheel turns it.</summary>
    private void HandleTextHandles(Vector2 size)
    {
        Event e = Event.current;
        Vector2 m = e.mousePosition;
        TextHandles(draftTextAt, size, draftTextScale, draftTextAngle, out Vector2 move, out Vector2 grow, out Vector2 spin, out _);
        Vector2 centre = OnPage(draftTextAt, draftTextScale, draftTextAngle, size / 2f);
        float reach = HandleRadius + 3f;
        if (e.type == EventType.MouseDown && e.button == 0)
        {
            textDrag = Vector2.Distance(m, move) <= reach ? 1 : Vector2.Distance(m, grow) <= reach ? 2 : Vector2.Distance(m, spin) <= reach ? 3 : 0;
            if (textDrag == 0)
            {
                return;
            }

            if (e.clickCount == 2 && textDrag != 1)
            {
                // Back to level or full size, turning about the centre so the text stays put.
                if (textDrag == 2)
                {
                    draftTextScale = 1f;
                }
                else
                {
                    draftTextAngle = 0f;
                    draftTextAt = centre - Turn(size * draftTextScale / 2f, 0f);
                }

                textDrag = 0;
            }

            textGrab = m - draftTextAt;
            textPivot = centre;
            textGrabAngle = draftTextAngle - AngleOf(m - centre);
            e.Use();
        }
        else if (e.type == EventType.MouseDrag && textDrag != 0)
        {
            if (textDrag == 1)
            {
                draftTextAt = m - textGrab;
            }
            else if (textDrag == 2)
            {
                Vector2 diagonal = Turn(size, draftTextAngle);
                Vector2 handleOffset = Turn(new Vector2(10f, 10f), draftTextAngle);
                draftTextScale = Vector2.Dot(m - handleOffset - draftTextAt, diagonal.normalized) / diagonal.magnitude;
            }
            else
            {
                float angle = Mathf.DeltaAngle(0f, AngleOf(m - textPivot) + textGrabAngle);
                float quarter = Mathf.Round(angle / 90f) * 90f;
                angle = e.shift ? Mathf.Round(angle / 15f) * 15f : Mathf.Abs(angle - quarter) < 4f ? quarter : angle;
                draftTextAngle = angle;
                draftTextAt = textPivot - Turn(size * draftTextScale / 2f, angle);
            }

            e.Use();
        }
        else if (e.rawType == EventType.MouseUp && textDrag != 0)
        {
            textDrag = 0;
            e.Use();
        }
        else if (e.type == EventType.ScrollWheel)
        {
            Vector2 local = Turn(m - draftTextAt, -draftTextAngle) / draftTextScale;
            if (local.x < 0f || local.y < 0f || local.x > size.x || local.y > size.y)
            {
                return;
            }

            float notches = Mathf.Clamp(e.delta.y != 0f ? e.delta.y : e.delta.x, -3f, 3f);
            if (e.shift)
            {
                draftTextAngle = Mathf.DeltaAngle(0f, draftTextAngle + (notches * 2f));
                draftTextAt = centre - Turn(size * draftTextScale / 2f, draftTextAngle);
            }
            else
            {
                draftTextScale *= 1f - (notches * 0.04f);
            }

            e.Use();
        }

        FitText(ref draftTextAt, size, ref draftTextScale, draftTextAngle);
    }

    /// <summary>The handles round the text, upright whatever its angle, each named when the mouse is over it.</summary>
    private void DrawTextHandles(Vector2 size)
    {
        if (Event.current.type != EventType.Repaint)
        {
            return;
        }

        TextHandles(draftTextAt, size, draftTextScale, draftTextAngle, out Vector2 move, out Vector2 grow, out Vector2 spin, out Vector2 stalk);
        Color previous = GUI.color;
        Color paperColour = new(0.91f, 0.84f, 0.67f);
        Vector2 m = Event.current.mousePosition;
        string? name = null;
        Vector2 named = Vector2.zero;

        GUI.color = PaperRule;
        DrawBar(stalk, spin, 1.5f);

        // Move: a disc with a cross.
        bool over = textDrag == 1 || Vector2.Distance(m, move) <= HandleRadius + 3f;
        DrawDisc(move, HandleRadius + (over ? 2f : 0f), over ? StampRed : InkColour);
        GUI.color = paperColour;
        GUI.DrawTexture(new Rect(move.x - 5f, move.y - 1f, 10f, 2f), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(move.x - 1f, move.y - 5f, 2f, 10f), Texture2D.whiteTexture);
        if (over)
        {
            name = "move";
            named = move;
        }

        // Size: a disc with a bar along the box's diagonal.
        over = textDrag == 2 || Vector2.Distance(m, grow) <= HandleRadius + 3f;
        DrawDisc(grow, HandleRadius + (over ? 2f : 0f), over ? StampRed : InkColour);
        GUI.color = paperColour;
        Vector2 along = Turn(new Vector2(4f, 4f), draftTextAngle);
        DrawBar(grow - along, grow + along, 2f);
        if (over)
        {
            name = $"size {Mathf.RoundToInt(draftTextScale * 100f)}%  (double-click: 100%)";
            named = grow;
        }

        // Turn: a ring.
        over = textDrag == 3 || Vector2.Distance(m, spin) <= HandleRadius + 3f;
        DrawDisc(spin, HandleRadius + (over ? 2f : 0f), over ? StampRed : InkColour);
        DrawDisc(spin, HandleRadius - 3.5f, paperColour);
        if (over)
        {
            name = $"turn {Mathf.RoundToInt(draftTextAngle)}°  (Shift: 15° steps, double-click: level)";
            named = spin;
        }

        GUI.color = previous;
        if (name != null)
        {
            Vector2 label = paperSmall!.CalcSize(new GUIContent(name));
            Rect r = new(Mathf.Clamp(named.x + 14f, 4f, PaperWidth - label.x - 8f), Mathf.Clamp(named.y - 26f, 4f, PaperHeight - 24f), label.x + 4f, 20f);
            GUI.color = new Color(0.97f, 0.93f, 0.82f, 0.95f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = previous;
            GUI.Label(r, name, paperSmall);
        }
    }

    /// <summary>The draft's kind, pact length and tribute, as buttons above the page.</summary>
    private float DrawDraftClauses(float y, float width)
    {
        FactionHQ? mine = CommanderGameAccess.GetLocalHq();
        bool allied = CommanderFactionsBridge.AreAllied(mine, draftTo);
        bool pact = CommanderFactionsBridge.PactSecondsLeft(mine, draftTo) > 0f;
        float x = 12f;
        if (allied)
        {
            GUI.Label(new Rect(x, y, width - 24f, 28f), "You are allied: the only paper left to send them is a declaration of war.", CommanderUiTheme.MutedLabel);
            draftKind = 2;
            return y + 34f;
        }

        if (draftKind == 2 || (draftKind == 1 && pact))
        {
            draftKind = 0;
        }

        if (GUI.Button(new Rect(x, y, 120f, 28f), "ALLIANCE", draftKind == 0 ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            draftKind = 0;
        }

        bool oldEnabled = GUI.enabled;
        GUI.enabled = oldEnabled && !pact;
        if (GUI.Button(new Rect(x + 124f, y, 150f, 28f), new GUIContent("NON-AGGRESSION", pact ? "A pact already runs." : "No fighting for a set time. It cannot be broken."), draftKind == 1 ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            draftKind = 1;
        }

        GUI.enabled = oldEnabled;
        y += 32f;
        if (draftKind == 1)
        {
            GUI.Label(new Rect(x, y, 80f, 28f), "LASTS", CommanderUiTheme.MutedLabel);
            for (int i = 0; i < PactMinutes.Length; i++)
            {
                if (GUI.Button(new Rect(x + 80f + (i * 74f), y, 70f, 28f), $"{PactMinutes[i]} MIN", draftMinutes == PactMinutes[i] ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
                {
                    draftMinutes = PactMinutes[i];
                }
            }

            y += 32f;
        }

        // Typed in millions; kept in thousands of dollars, never more than this faction holds.
        FactionHQ? payer = CommanderGameAccess.GetLocalHq();
        int most = payer == null ? 0 : Mathf.FloorToInt(payer.factionFunds * 1000f);
        GUI.Label(new Rect(x, y, 80f, 28f), new GUIContent("TRIBUTE", "You pay it to them the moment they sign."), CommanderUiTheme.MutedLabel);
        GUI.Label(new Rect(x + 80f, y, 16f, 28f), "$", CommanderUiTheme.Label);
        GUI.SetNextControlName(TributeControl);
        string typed = GUI.TextField(new Rect(x + 96f, y + 2f, 110f, 24f), draftTributeText, 8);
        draftTributeText = new string(typed.Where(c => char.IsDigit(c) || c == '.').ToArray());
        float millions = float.TryParse(draftTributeText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float m) ? m : 0f;
        draftTribute = Mathf.Clamp(Mathf.RoundToInt(millions * 1000f), 0, most);
        string note = millions * 1000f > most ? $"you hold only {CommanderEconomyService.FundsLabel(most / 1000f)}" : draftTribute == 0 ? "million (none)" : "million";
        GUI.Label(new Rect(x + 214f, y, 300f, 28f), note, millions * 1000f > most ? CommanderUiTheme.WarningLabel : CommanderUiTheme.MutedLabel);

        return y + 34f;
    }

    /// <summary>TYPE / PEN, the three inks, undo and clear.</summary>
    private float DrawPenTools(float y, bool drafting)
    {
        float x = 12f;
        if (drafting)
        {
            if (GUI.Button(new Rect(x, y, 70f, 28f), new GUIContent("TYPE", "Type your own words. Click anywhere on the page to put them there; drag the handles to move, size and turn them."), !penMode ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
            {
                penMode = false;
                PlayerPrefs.SetInt(PenModePref, 0);
            }

            if (GUI.Button(new Rect(x + 74f, y, 70f, 28f), new GUIContent("PEN", "Draw anywhere on the page with the mouse."), penMode ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
            {
                penMode = true;
                PlayerPrefs.SetInt(PenModePref, 1);
                GUI.FocusControl(null);
            }

            x += 160f;
        }

        string[] names = { "BLACK", "BLUE", "RED" };
        for (int i = 0; i < CommanderInkCanvas.Inks.Length; i++)
        {
            Rect swatch = new(x + (i * 74f), y, 70f, 28f);
            if (GUI.Button(swatch, names[i], penColour == i ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
            {
                penColour = i;
                PlayerPrefs.SetInt(PenColourPref, i);
            }

            Color previous = GUI.color;
            GUI.color = CommanderInkCanvas.Inks[i];
            GUI.DrawTexture(new Rect(swatch.x + 4f, swatch.yMax - 5f, swatch.width - 8f, 3f), Texture2D.whiteTexture);
            GUI.color = previous;
        }

        x += 230f;
        if (GUI.Button(new Rect(x, y, 70f, 28f), new GUIContent("UNDO", "Take back the last stroke, on the page or your signature."), CommanderUiTheme.Button) && strokeOrder.Count > 0)
        {
            strokeOrder[strokeOrder.Count - 1].Undo();
            strokeOrder.RemoveAt(strokeOrder.Count - 1);
        }

        if (GUI.Button(new Rect(x + 74f, y, 70f, 28f), new GUIContent("CLEAR", "Wipe all your ink off: the page and your signature."), CommanderUiTheme.Button))
        {
            if (drafting)
            {
                paperInk.Clear();
                fromSignature.Clear();
            }
            else
            {
                toSignature.Clear();
            }

            strokeOrder.Clear();
        }

        return y + 36f;
    }

    private void OpenDraft(FactionHQ to, int kind)
    {
        draftTo = to;
        draftKind = kind;
        draftText = string.Empty;
        draftTextAt = DefaultTextAt;
        draftTextScale = 1f;
        draftTextAngle = 0f;
        draftTribute = 0;
        draftTributeText = string.Empty;
        strokeOrder.Clear();
        paperInk.Clear();
        fromSignature.Clear();
        toSignature.Clear();
        OpenDesk(0);
    }

    private void OpenTreaty(int id)
    {
        TreatyView? treaty = treaties.Find(t => t.Id == id);
        if (treaty == null)
        {
            return;
        }

        strokeOrder.Clear();
        paperInk.Load(treaty.Ink);
        fromSignature.Load(treaty.FromSignature);
        toSignature.Load(treaty.ToSignature);
        OpenDesk(id);
    }

    private void OpenDesk(int id)
    {
        if (deskTreaty == null)
        {
            treatyWindowRect = new Rect(Mathf.Max(12f, (CommanderUiScale.Width - PaperWidth - 24f) * 0.5f), TopBarHeight + 20f, PaperWidth + 24f, PaperHeight + 222f);
        }

        deskTreaty = id;
        deskNote = string.Empty;
    }

    private void CloseDesk()
    {
        if (treatyTyping)
        {
            treatyTyping = false;
            SetTyping(false);
        }

        deskTreaty = null;
    }

    private void Finish(string? refusal)
    {
        GUI.FocusControl(null);
        if (refusal != null)
        {
            deskNote = refusal;
            return;
        }

        CloseDesk();
    }

    /// <summary>Treaties waiting for this faction's signature.</summary>
    private int Inbox(FactionHQ? mine)
    {
        return mine == null ? 0 : treaties.FindAll(t => t.Status == 0 && t.To == mine.faction.factionName).Count;
    }

    /// <summary>This faction's settled treaties, newest first.</summary>
    private List<TreatyView> History(FactionHQ? mine)
    {
        List<TreatyView> list = mine == null ? new List<TreatyView>() : treaties.FindAll(t => t.Status != 0 && (t.From == mine.faction.factionName || t.To == mine.faction.factionName));
        list.Reverse();
        return list;
    }

    private void RefreshTreaties()
    {
        int version = CommanderFactionsBridge.DiplomacyVersion;
        if (version == treatyVersionSeen)
        {
            return;
        }

        treatyVersionSeen = version;
        treaties.Clear();
        foreach (int id in CommanderFactionsBridge.TreatyIds())
        {
            treaties.Add(new TreatyView(id));
        }

        // A treaty on the desk that changed under the reader (signed, torn up, lapsed) shows as it is now.
        if (deskTreaty > 0 && treaties.Find(t => t.Id == deskTreaty) is TreatyView open && open.Status != 0)
        {
            toSignature.Load(open.ToSignature);
        }
    }

    /// <summary>A treaty as read from Ground Control Factions.</summary>
    private sealed class TreatyView
    {
        private readonly float lapsesAt;

        internal TreatyView(int id)
        {
            Id = id;
            Kind = CommanderFactionsBridge.TreatyField(id, "Kind", 0);
            From = CommanderFactionsBridge.TreatyField(id, "From", string.Empty);
            To = CommanderFactionsBridge.TreatyField(id, "To", string.Empty);
            Minutes = CommanderFactionsBridge.TreatyField(id, "Minutes", 0);
            Tribute = CommanderFactionsBridge.TreatyField(id, "Tribute", 0);
            Text = CommanderFactionsBridge.TreatyField(id, "Text", string.Empty);
            Ink = CommanderFactionsBridge.TreatyField(id, "Ink", Array.Empty<byte>());
            FromSignature = CommanderFactionsBridge.TreatyField(id, "FromSignature", Array.Empty<byte>());
            ToSignature = CommanderFactionsBridge.TreatyField(id, "ToSignature", Array.Empty<byte>());
            Status = CommanderFactionsBridge.TreatyField(id, "Status", 0);
            lapsesAt = Time.realtimeSinceStartup + CommanderFactionsBridge.TreatyField(id, "SecondsLeft", 0f);
        }

        internal int Id { get; }

        internal int Kind { get; }

        internal string From { get; }

        internal string To { get; }

        internal int Minutes { get; }

        internal int Tribute { get; }

        internal string Text { get; }

        internal byte[] Ink { get; }

        internal byte[] FromSignature { get; }

        internal byte[] ToSignature { get; }

        internal int Status { get; }

        internal float SecondsLeft => Mathf.Max(0f, lapsesAt - Time.realtimeSinceStartup);
    }
}
