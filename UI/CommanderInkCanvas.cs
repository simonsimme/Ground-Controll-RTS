using System;
using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// Pen strokes drawn with the mouse, for the treaty documents: kept as the bytes Ground Control
/// Factions carries (each stroke 0xFF, a colour index, then x,y pairs 0-254 across the canvas) and
/// drawn into a transparent texture laid over the paper.
/// </summary>
/// <remarks>The overlay keeps its three canvases for the session, so their textures are never freed.</remarks>
internal sealed class CommanderInkCanvas
{
    /// <summary>Iron-gall black, royal blue, sealing-wax red.</summary>
    internal static readonly Color32[] Inks = { new(28, 24, 34, 255), new(30, 58, 160, 255), new(170, 24, 24, 255) };

    private const byte StrokeMark = 255;
    private const float MinStep = 2.5f;

    private readonly List<byte> ink = new();
    private readonly int maxBytes;
    private readonly int width;
    private readonly int height;
    private readonly float brush;
    private readonly Color32[] pixels;
    private Texture2D? texture;
    private bool dirty;
    private Vector2 last;
    private bool drawing;

    internal CommanderInkCanvas(int width, int height, float brush, int maxBytes)
    {
        this.width = width;
        this.height = height;
        this.brush = brush;
        this.maxBytes = maxBytes;
        pixels = new Color32[width * height];
    }

    internal bool IsEmpty => ink.Count == 0;

    internal bool IsFull => ink.Count >= maxBytes - 4;

    internal byte[] ToBytes()
    {
        return ink.ToArray();
    }

    internal void Load(byte[]? bytes)
    {
        Clear();
        if (bytes == null)
        {
            return;
        }

        ink.AddRange(bytes);
        Redraw();
    }

    internal void Clear()
    {
        ink.Clear();
        Array.Clear(pixels, 0, pixels.Length);
        dirty = true;
        drawing = false;
    }

    /// <summary>Takes the last stroke off.</summary>
    internal void Undo()
    {
        int start = ink.LastIndexOf(StrokeMark);
        if (start >= 0)
        {
            ink.RemoveRange(start, ink.Count - start);
            Redraw();
        }
    }

    /// <summary>Drawn in <paramref name="rect"/>; a left drag inside it inks when <paramref name="editable"/>.</summary>
    /// <param name="rect">Where the canvas lies on screen.</param>
    /// <param name="editable">Whether the mouse may ink.</param>
    /// <param name="color">The ink's index in <see cref="Inks"/>.</param>
    /// <param name="startIn">Where a stroke may begin (default the whole rect); once begun it goes anywhere in the rect.</param>
    /// <returns>Whether a stroke was started here this event.</returns>
    internal bool Draw(Rect rect, bool editable, int color, Rect? startIn = null)
    {
        bool started = false;
        Event current = Event.current;
        if (editable)
        {
            Vector2 at = new((current.mousePosition.x - rect.x) / rect.width, (current.mousePosition.y - rect.y) / rect.height);
            if (current.type == EventType.MouseDown && current.button == 0 && (startIn ?? rect).Contains(current.mousePosition) && !IsFull)
            {
                ink.Add(StrokeMark);
                ink.Add((byte)Mathf.Clamp(color, 0, Inks.Length - 1));
                drawing = true;
                last = new Vector2(-1f, -1f);
                AddPoint(at, rect);
                current.Use();
                started = true;
            }
            else if (current.type == EventType.MouseDrag && drawing)
            {
                AddPoint(at, rect);
                current.Use();
            }
            else if (current.rawType == EventType.MouseUp && drawing)
            {
                drawing = false;
                current.Use();
            }
        }

        if (current.type != EventType.Repaint)
        {
            return started;
        }

        if (texture == null)
        {
            texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            dirty = true;
        }

        if (dirty)
        {
            texture.SetPixels32(pixels);
            texture.Apply(false);
            dirty = false;
        }

        GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true);
        return started;
    }

    private void AddPoint(Vector2 at, Rect rect)
    {
        Vector2 on = new(at.x * rect.width, at.y * rect.height);
        if ((last.x >= 0f && Vector2.Distance(on, last) < MinStep) || IsFull)
        {
            return;
        }

        last = on;
        byte x = (byte)Mathf.Clamp(Mathf.RoundToInt(at.x * 254f), 0, 254);
        byte y = (byte)Mathf.Clamp(Mathf.RoundToInt(at.y * 254f), 0, 254);
        ink.Add(x);
        ink.Add(y);
        int count = ink.Count;
        Color32 colour = Inks[0];
        int start = ink.LastIndexOf(StrokeMark);
        if (start >= 0 && start + 1 < count)
        {
            colour = Inks[Mathf.Min(ink[start + 1], Inks.Length - 1)];
        }

        bool first = count - start <= 4;
        Vector2 point = ToPixels(x, y);
        Vector2 previous = first ? point : ToPixels(ink[count - 4], ink[count - 3]);
        Stroke(previous, point, colour);
    }

    private void Redraw()
    {
        Array.Clear(pixels, 0, pixels.Length);
        Color32 colour = Inks[0];
        Vector2? previous = null;
        for (int i = 0; i < ink.Count;)
        {
            if (ink[i] == StrokeMark)
            {
                colour = i + 1 < ink.Count ? Inks[Mathf.Min(ink[i + 1], Inks.Length - 1)] : colour;
                previous = null;
                i += 2;
                continue;
            }

            if (i + 1 >= ink.Count)
            {
                break;
            }

            Vector2 point = ToPixels(ink[i], ink[i + 1]);
            Stroke(previous ?? point, point, colour);
            previous = point;
            i += 2;
        }

        dirty = true;
    }

    private Vector2 ToPixels(byte x, byte y)
    {
        // Texture rows count up from the bottom; the canvas's y runs down.
        return new Vector2(x / 254f * (width - 1), (1f - (y / 254f)) * (height - 1));
    }

    private void Stroke(Vector2 from, Vector2 to, Color32 colour)
    {
        int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(from, to) / Mathf.Max(0.5f, brush * 0.5f)));
        int reach = Mathf.CeilToInt(brush);
        for (int step = 0; step <= steps; step++)
        {
            Vector2 centre = Vector2.Lerp(from, to, step / (float)steps);
            int cx = Mathf.RoundToInt(centre.x);
            int cy = Mathf.RoundToInt(centre.y);
            for (int dy = -reach; dy <= reach; dy++)
            {
                for (int dx = -reach; dx <= reach; dx++)
                {
                    int px = cx + dx;
                    int py = cy + dy;
                    float distance = Mathf.Sqrt((dx * dx) + (dy * dy));
                    if (px < 0 || py < 0 || px >= width || py >= height || distance > brush)
                    {
                        continue;
                    }

                    byte alpha = (byte)(255f * Mathf.Clamp01(brush - distance + 0.5f));
                    int index = (py * width) + px;
                    if (alpha > pixels[index].a)
                    {
                        pixels[index] = new Color32(colour.r, colour.g, colour.b, alpha);
                    }
                }
            }
        }

        dirty = true;
    }
}
