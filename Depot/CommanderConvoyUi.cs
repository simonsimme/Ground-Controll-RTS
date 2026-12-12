using System.Collections.Generic;
using NuclearOption.MissionEditorScripts;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The GROUP PRESETS window, opened from the vehicle depot: saved presets on the left, the builder on
/// the right. The builder is a top-down board, front up, of where each vehicle stands at its
/// destination. Pick a vehicle from the strip under it, click the board to place it, drag to move
/// it, right-click to remove.
/// </summary>
internal sealed class CommanderConvoyUi
{
    private const int WindowId = 0x434F4E56;
    private const string NameField = "ConvoyNameField";

    /// <summary>The board shows this many metres either side of the convoy's centre.</summary>
    private const float BoardMeters = 100f;
    private const float SnapMeters = 5f;
    private const float FineSnapMeters = 1f;
    private const float GridMeters = 5f;
    private const float MajorGridMeters = 25f;
    private const float ArrangeSpacingMeters = 20f;
    private const float ListWidth = 230f;
    private const float PaletteHeight = 74f;

    private static readonly Vector2 MinSize = new(700f, 520f);

    private readonly CommanderSpawnService spawnService;
    private readonly List<VehicleDefinition> catalog = new();
    private CommanderConvoyService.ConvoyPreset editing = new();
    private int editingIndex = -1;
    private VehicleDefinition? brush;
    private int dragIndex = -1;
    private Rect windowRect;
    private bool positionInitialized;
    private Vector2 listScroll;
    private Vector2 paletteScroll;
    private bool helpVisible;
    private bool typing;
    private string status = string.Empty;

    internal CommanderConvoyUi(CommanderSpawnService spawnService)
    {
        this.spawnService = spawnService;
    }

    internal bool Visible { get; private set; }

    internal void Toggle()
    {
        if (Visible)
        {
            Hide();
        }
        else
        {
            Visible = true;
        }
    }

    internal void Hide()
    {
        Visible = false;
        dragIndex = -1;
        if (typing)
        {
            typing = false;
            CommanderShortcutInput.ModTextFieldOpen = false;
            InputFieldChecker.InsideInputField = false;
        }
    }

    internal bool ContainsScreenPoint(Vector2 screenPoint)
    {
        return Visible && CommanderWindowScale.Visual(WindowId, windowRect).Contains(CommanderUiScale.ScreenToGui(screenPoint));
    }

    internal void Draw()
    {
        if (!Visible)
        {
            return;
        }

        Vector2 size = CommanderWindowScale.Size(
            WindowId,
            new Vector2(Mathf.Min(860f, CommanderUiScale.Width - 24f), Mathf.Min(640f, CommanderUiScale.Height - 64f)),
            MinSize);
        if (!positionInitialized)
        {
            windowRect = new Rect(Mathf.Max(12f, CommanderUiScale.Width - size.x - 12f), 52f, size.x, size.y);
            positionInitialized = true;
        }
        else
        {
            windowRect.size = size;
        }

        catalog.Clear();
        catalog.AddRange(spawnService.GetFilteredVehicleDefinitions("All"));
        windowRect = CommanderWindowScale.Window(WindowId, windowRect, DrawWindow, "GROUP PRESETS");
        windowRect = CommanderWindowScale.Clamp(WindowId, windowRect);
    }

    /// <summary>5 m steps; with Shift held, 1 m.</summary>
    private static Vector2 Snap(Vector2 meters)
    {
        float step = Event.current != null && Event.current.shift ? FineSnapMeters : SnapMeters;
        return new Vector2(
            Mathf.Clamp(Mathf.Round(meters.x / step) * step, -BoardMeters, BoardMeters),
            Mathf.Clamp(Mathf.Round(meters.y / step) * step, -BoardMeters, BoardMeters));
    }

    private static CommanderConvoyService.ConvoyPreset Copy(CommanderConvoyService.ConvoyPreset source)
    {
        CommanderConvoyService.ConvoyPreset copy = new()
        {
            Name = source.Name,
            WaitForAll = source.WaitForAll,
        };
        copy.Slots.AddRange(source.Slots);
        return copy;
    }

    private static Vector2 ToBoard(Rect board, float pixelsPerMeter, Vector2 offset)
    {
        return new Vector2(board.center.x + (offset.x * pixelsPerMeter), board.center.y - (offset.y * pixelsPerMeter));
    }

    private static Rect MarkerRect(Rect board, float pixelsPerMeter, Vector2 offset, Vector2 size)
    {
        return new Rect(ToBoard(board, pixelsPerMeter, offset) - (size * 0.5f), size);
    }

    private static void DrawCircle(Vector2 centre, float radius, Color color, Rect clip)
    {
        const int segments = 64;
        Vector2 last = centre + new Vector2(radius, 0f);
        for (int i = 1; i <= segments; i++)
        {
            float angle = i * Mathf.PI * 2f / segments;
            Vector2 next = centre + new Vector2(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius);
            if ((i & 1) == 0 && clip.Contains(last) && clip.Contains(next))
            {
                CommanderUiTheme.DrawLine(last, next, color, 1f);
            }

            last = next;
        }
    }

    private static bool SideButton(Rect rect, ref float y, string label, string tip)
    {
        bool clicked = GUI.Button(new Rect(rect.x, y, rect.width, 26f), new GUIContent(label, tip), CommanderUiTheme.Button);
        y += 30f;
        return clicked;
    }

    private void DrawWindow(int windowId)
    {
        float y = 36f;
        if (CommanderUiTheme.DrawHelpButton(windowRect.width, ref helpVisible))
        {
            const string help = "Build a group once, spawn it from any depot with one click. Pick a vehicle in the strip under the board, click the board to place it (front is up), drag to move (Shift for 1 m steps), right-click to remove. The board is where each vehicle stands when the group arrives. Order two or more of the group's vehicles with the PRESET formation and they end on these spots again; pick another formation to move them like any group. Each vehicle drives to the rally point as soon as it is built.";
            y = 36f + CommanderUiTheme.DrawHelpOverlay(new Rect(12f, 36f, windowRect.width - 24f, 92f), help) + 10f;
        }

        if (GUI.Button(new Rect(windowRect.width - 34f, 3f, 26f, 22f), "X", CommanderUiTheme.ChromeButton))
        {
            Hide();
            return;
        }

        float bottom = windowRect.height - 34f;
        DrawSavedList(new Rect(12f, y, ListWidth, bottom - y));
        DrawEditor(new Rect(20f + ListWidth, y, windowRect.width - ListWidth - 32f, bottom - y));

        string footer = status.Length > 0 ? status : spawnService.SelectedDepot == null ? "Select a depot to spawn from." : $"Spawning from {spawnService.GetSelectedDepotLabel()}. Rally: {spawnService.GetRallyLabel()}";
        CommanderUiTheme.FitLineLabel(new Rect(12f, bottom + 6f, windowRect.width - 24f, 22f), footer, CommanderUiTheme.MutedLabel);

        // Keeps the game's keys and the mod's hotkeys out of the name field while it has focus.
        // Only on a change, so another window's text field keeps the flag it set.
        bool focused = GUI.GetNameOfFocusedControl() == NameField;
        if (focused != typing)
        {
            typing = focused;
            CommanderShortcutInput.ModTextFieldOpen = focused;
            InputFieldChecker.InsideInputField = focused;
        }

        CommanderUiTheme.DrawTooltip(new Rect(0f, 0f, windowRect.width, windowRect.height));
        GUI.DragWindow(new Rect(0f, 0f, windowRect.width - 128f, 28f));
    }

    private void DrawSavedList(Rect rect)
    {
        GUI.Box(rect, string.Empty, CommanderUiTheme.Inset);
        float y = CommanderUiTheme.DrawSection(new Rect(rect.x + 10f, rect.y + 6f, rect.width - 20f, 18f), "SAVED PRESETS");
        if (GUI.Button(new Rect(rect.x + 8f, y, rect.width - 16f, 28f), new GUIContent("+ NEW PRESET", "Clears the builder for a new group."), CommanderUiTheme.Button))
        {
            editing = new CommanderConvoyService.ConvoyPreset();
            editingIndex = -1;
            status = string.Empty;
        }

        y += 34f;
        List<CommanderConvoyService.ConvoyPreset> presets = CommanderConvoyService.Presets;
        const float rowHeight = 78f;
        Rect view = new(rect.x + 4f, y, rect.width - 8f, rect.yMax - y - 4f);
        Rect inner = new(0f, 0f, view.width - 14f, Mathf.Max(view.height, presets.Count * (rowHeight + 4f)));
        listScroll = GUI.BeginScrollView(view, listScroll, inner);
        if (presets.Count == 0)
        {
            GUI.Label(new Rect(6f, 4f, inner.width - 12f, 60f), "Nothing saved yet. Build a group on the right and press SAVE.", CommanderUiTheme.MutedLabel);
        }

        for (int i = 0; i < presets.Count; i++)
        {
            CommanderConvoyService.ConvoyPreset preset = presets[i];
            Rect row = new(0f, i * (rowHeight + 4f), inner.width, rowHeight);
            GUI.Box(row, string.Empty, i == editingIndex ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Panel);
            CommanderUiTheme.FitLineLabel(new Rect(row.x + 8f, row.y + 4f, row.width - 16f, 22f), preset.Name, CommanderUiTheme.Label);
            string detail = $"{preset.Slots.Count} VEHICLES  {CommanderEconomyService.FundsLabel(Cost(preset, out _))}";
            CommanderUiTheme.FitLineLabel(new Rect(row.x + 8f, row.y + 24f, row.width - 16f, 18f), detail, CommanderUiTheme.Caption);

            float third = (row.width - 16f - 8f) / 3f;
            float buttonY = row.y + 46f;
            bool locked = CommanderConvoyService.IsLocked(spawnService, preset, catalog, out int level);
            GUI.enabled = spawnService.SelectedDepot != null && preset.Slots.Count > 0 && !locked;
            GUIContent spawn = locked
                ? new GUIContent($"LEVEL {level}", $"Needs a level {level} depot.")
                : new GUIContent("SPAWN", "Buys and queues this group at the selected depot.");
            if (CommanderUiTheme.FitWordButton(new Rect(row.x + 8f, buttonY, third, 26f), spawn, CommanderUiTheme.PrimaryButton))
            {
                Spawn(preset);
            }

            GUI.enabled = true;
            if (CommanderUiTheme.FitWordButton(new Rect(row.x + 12f + third, buttonY, third, 26f), new GUIContent("EDIT", "Opens this preset in the builder."), CommanderUiTheme.Button))
            {
                editing = Copy(preset);
                editingIndex = i;
                status = string.Empty;
            }

            if (CommanderUiTheme.FitWordButton(new Rect(row.x + 16f + (third * 2f), buttonY, third, 26f), new GUIContent("DELETE", "Deletes this saved preset."), CommanderUiTheme.DangerButton))
            {
                presets.RemoveAt(i);
                CommanderConvoyService.SavePresets();
                editingIndex = editingIndex == i ? -1 : editingIndex > i ? editingIndex - 1 : editingIndex;
                status = $"Deleted {preset.Name}.";
                break;
            }
        }

        GUI.EndScrollView();
    }

    private void DrawEditor(Rect rect)
    {
        float x = rect.x;
        float y = rect.y;

        GUI.Label(new Rect(x, y + 4f, 46f, 22f), "NAME", CommanderUiTheme.Caption);
        GUI.SetNextControlName(NameField);
        editing.Name = GUI.TextField(new Rect(x + 48f, y, rect.width - 48f, 28f), editing.Name, 32);

        y += 36f;
        float boardHeight = rect.yMax - y - PaletteHeight - 8f - 34f;
        float side = Mathf.Min(boardHeight, rect.width - 130f);
        Rect board = new(x, y, side, side);
        DrawBoard(board);
        DrawBoardSide(new Rect(board.xMax + 8f, y, rect.xMax - board.xMax - 8f, side));

        y = rect.yMax - PaletteHeight - 34f;
        DrawPalette(new Rect(x, y, rect.width, PaletteHeight));

        y += PaletteHeight + 6f;
        float half = (rect.width - 6f) / 2f;
        if (GUI.Button(new Rect(x, y, half, 28f), new GUIContent(editingIndex >= 0 ? "SAVE CHANGES" : "SAVE AS NEW", "Keeps this group in your saved list, across matches."), CommanderUiTheme.PrimaryButton))
        {
            Save();
        }

        bool locked = CommanderConvoyService.IsLocked(spawnService, editing, catalog, out int level);
        GUI.enabled = spawnService.SelectedDepot != null && editing.Slots.Count > 0 && !locked;
        GUIContent spawn = locked
            ? new GUIContent($"NEEDS LEVEL {level} DEPOT", "This depot is too low a level for some of these vehicles.")
            : new GUIContent("SPAWN THIS", "Buys and queues the group on the board at the selected depot, saved or not.");
        if (GUI.Button(new Rect(x + half + 6f, y, half, 28f), spawn, CommanderUiTheme.Button))
        {
            Spawn(editing);
        }

        GUI.enabled = true;
    }

    private void DrawBoard(Rect board)
    {
        GUI.Box(board, string.Empty, CommanderUiTheme.Inset);
        float pixelsPerMeter = board.width / (BoardMeters * 2f);
        Vector2 centre = board.center;
        Color accent = CommanderUiTheme.Accent;
        Color minor = new(accent.r, accent.g, accent.b, 0.05f);
        Color major = new(accent.r, accent.g, accent.b, 0.16f);
        Color axis = new(accent.r, accent.g, accent.b, 0.35f);

        for (float m = -BoardMeters; m <= BoardMeters + 0.01f; m += GridMeters)
        {
            float p = (m + BoardMeters) * pixelsPerMeter;
            Color color = Mathf.Approximately(m, 0f) ? axis : Mathf.Approximately(m % MajorGridMeters, 0f) ? major : minor;
            CommanderUiTheme.DrawLine(new Vector2(board.x + p, board.y), new Vector2(board.x + p, board.yMax), color, 1f);
            CommanderUiTheme.DrawLine(new Vector2(board.x, board.y + p), new Vector2(board.xMax, board.y + p), color, 1f);
        }

        GUIStyle tick = new(CommanderUiTheme.Caption) { fontSize = Mathf.Max(9, CommanderUiTheme.Caption.fontSize - 2) };
        for (float m = -BoardMeters + MajorGridMeters; m < BoardMeters; m += MajorGridMeters)
        {
            if (Mathf.Approximately(m, 0f))
            {
                continue;
            }

            float p = m * pixelsPerMeter;
            GUI.Label(new Rect(centre.x + p + 2f, centre.y + 1f, 40f, 14f), $"{m:0}", tick);
            GUI.Label(new Rect(centre.x + 2f, centre.y - p - 14f, 40f, 14f), $"{m:0}", tick);
        }

        Color ring = new(accent.r, accent.g, accent.b, 0.22f);
        for (float r = MajorGridMeters * 2f; r <= BoardMeters; r += MajorGridMeters * 2f)
        {
            DrawCircle(centre, r * pixelsPerMeter, ring, board);
        }

        GUI.Label(new Rect(board.x, board.y + 4f, board.width, 18f), "^  FRONT  ^", new GUIStyle(CommanderUiTheme.Caption) { alignment = TextAnchor.MiddleCenter });
        GUI.Label(new Rect(board.x + 6f, board.yMax - 20f, 200f, 18f), $"GRID {GridMeters:0} m / {MajorGridMeters:0} m", CommanderUiTheme.Caption);

        Event current = Event.current;
        Vector2 mouseMeters = new((current.mousePosition.x - centre.x) / pixelsPerMeter, (centre.y - current.mousePosition.y) / pixelsPerMeter);
        bool inBoard = board.Contains(current.mousePosition);
        int hit = -1;
        Vector2 marker = new(44f, 30f);
        for (int i = 0; i < editing.Slots.Count; i++)
        {
            Rect r = MarkerRect(board, pixelsPerMeter, editing.Slots[i].Deploy, marker);
            if (r.Contains(current.mousePosition))
            {
                hit = i;
            }
        }

        if (inBoard && current.type == EventType.MouseDown)
        {
            if (current.button == 1 && hit >= 0)
            {
                editing.Slots.RemoveAt(hit);
                current.Use();
            }
            else if (current.button == 0 && hit >= 0)
            {
                dragIndex = hit;
                current.Use();
            }
            else if (current.button == 0 && brush != null)
            {
                editing.Slots.Add(new CommanderConvoyService.ConvoySlot(brush.jsonKey, Snap(mouseMeters)));
                current.Use();
            }
            else if (current.button == 0)
            {
                status = "Pick a vehicle in the strip below first.";
            }
        }
        else if (dragIndex >= 0 && dragIndex < editing.Slots.Count && current.type == EventType.MouseDrag)
        {
            editing.Slots[dragIndex] = new CommanderConvoyService.ConvoySlot(editing.Slots[dragIndex].Key, Snap(mouseMeters));
            current.Use();
        }
        else if (dragIndex >= 0 && (current.type == EventType.MouseUp || current.rawType == EventType.MouseUp))
        {
            dragIndex = -1;
        }

        for (int i = 0; i < editing.Slots.Count; i++)
        {
            CommanderConvoyService.ConvoySlot slot = editing.Slots[i];
            Rect r = MarkerRect(board, pixelsPerMeter, slot.Deploy, marker);
            VehicleDefinition? definition = CommanderConvoyService.Find(catalog, slot.Key);
            GUI.Box(r, string.Empty, i == dragIndex || i == hit ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Panel);
            if (definition != null)
            {
                CommanderUnitPreview.DrawStill(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height - 2f), definition);
            }
            else
            {
                GUI.Label(r, "?", new GUIStyle(CommanderUiTheme.WarningLabel) { alignment = TextAnchor.MiddleCenter });
            }

            GUI.Label(new Rect(r.x - 2f, r.y + 1f, 18f, 14f), (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), CommanderUiTheme.Caption);
            string tip = definition != null ? CommanderGameAccess.GetVehicleLabel(definition) : $"{slot.Key} (not available here)";
            GUI.Label(r, new GUIContent(string.Empty, $"{tip}\n#{i + 1} in roll-out order. Drag to move, right-click to remove."));
        }

        if (inBoard && brush != null && hit < 0 && dragIndex < 0)
        {
            Rect ghost = MarkerRect(board, pixelsPerMeter, Snap(mouseMeters), marker);
            Color previous = GUI.color;
            GUI.color = new Color(previous.r, previous.g, previous.b, 0.35f);
            CommanderUnitPreview.DrawStill(ghost, brush);
            GUI.color = previous;
            CommanderUiTheme.DrawOutline(ghost);
        }

        if (inBoard)
        {
            Vector2 snapped = Snap(mouseMeters);
            string readout = $"X {snapped.x:+0;-0;0} m   Y {snapped.y:+0;-0;0} m";
            GUI.Label(new Rect(board.xMax - 186f, board.yMax - 20f, 180f, 18f), readout, new GUIStyle(CommanderUiTheme.Caption) { alignment = TextAnchor.MiddleRight });
        }
    }

    private void DrawBoardSide(Rect rect)
    {
        float y = CommanderUiTheme.DrawSection(new Rect(rect.x, rect.y, rect.width, 18f), "ARRANGE");
        const float spacing = ArrangeSpacingMeters;
        if (SideButton(rect, ref y, "COLUMN", "One behind the other, in roll-out order."))
        {
            Arrange(i => new Vector2(0f, (((editing.Slots.Count - 1) * 0.5f) - i) * spacing));
        }

        if (SideButton(rect, ref y, "STAGGERED", "Two files, each vehicle offset from the one ahead."))
        {
            const float lane = SnapMeters;
            Arrange(i => new Vector2((i & 1) == 0 ? -lane : lane, (((editing.Slots.Count - 1) * 0.5f) - i) * spacing * 0.6f));
        }

        if (SideButton(rect, ref y, "LINE", "Side by side, facing the front."))
        {
            Arrange(i => new Vector2((i - ((editing.Slots.Count - 1) * 0.5f)) * spacing, 0f));
        }

        if (SideButton(rect, ref y, "WEDGE", "The first vehicle leads, the rest fan out behind it."))
        {
            Arrange(i =>
            {
                int rank = (i + 1) / 2;
                float sideSign = (i & 1) == 1 ? -1f : 1f;
                return new Vector2(sideSign * rank * spacing, (editing.Slots.Count / 4f * spacing) - (rank * spacing));
            });
        }

        GUI.enabled = editing.Slots.Count > 0;
        if (GUI.Button(new Rect(rect.x, y, rect.width, 26f), new GUIContent("CLEAR", "Takes every vehicle off the board."), CommanderUiTheme.DangerButton))
        {
            editing.Slots.Clear();
        }

        GUI.enabled = true;
        y += 34f;
        y = CommanderUiTheme.DrawSection(new Rect(rect.x, y, rect.width, 18f), "TOTAL");
        float cost = Cost(editing, out int missing);
        GUI.Label(new Rect(rect.x, y, rect.width, 22f), $"{editing.Slots.Count} vehicles", CommanderUiTheme.Label);
        y += 22f;
        GUI.Label(new Rect(rect.x, y, rect.width, 22f), CommanderEconomyService.FundsLabel(cost), CommanderUiTheme.Money);
        y += 26f;
        if (missing > 0)
        {
            GUI.Label(new Rect(rect.x, y, rect.width, 60f), $"{missing} not available to this faction; skipped on spawn.", CommanderUiTheme.WarningLabel);
        }
    }

    private void DrawPalette(Rect rect)
    {
        GUI.Box(rect, string.Empty, CommanderUiTheme.Inset);
        float tileWidth = 84f;
        float tileHeight = rect.height - 18f;
        Rect view = new(rect.x + 2f, rect.y + 2f, rect.width - 4f, rect.height - 4f);
        Rect inner = new(0f, 0f, Mathf.Max(view.width, catalog.Count * (tileWidth + 4f)), view.height - 16f);
        paletteScroll = GUI.BeginScrollView(view, paletteScroll, inner);
        for (int i = 0; i < catalog.Count; i++)
        {
            VehicleDefinition definition = catalog[i];
            Rect tile = new(i * (tileWidth + 4f), 0f, tileWidth, tileHeight);
            GUI.Box(tile, string.Empty, ReferenceEquals(definition, brush) ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Panel);
            CommanderUnitPreview.DrawStill(new Rect(tile.x + 1f, tile.y + 1f, tile.width - 2f, tile.height - 18f), definition);
            CommanderUiTheme.FitLineLabel(new Rect(tile.x + 3f, tile.yMax - 17f, tile.width - 6f, 16f), CommanderGameAccess.GetVehicleLabel(definition), CommanderUiTheme.Caption);
            string tip = $"{CommanderGameAccess.GetVehicleLabel(definition)}  {CommanderEconomyService.FundsLabel(CommanderFactionVehicleService.GetPurchaseCost(definition))}\nClick, then click the board to place it.";
            if (GUI.Button(tile, new GUIContent(string.Empty, tip), GUIStyle.none))
            {
                brush = ReferenceEquals(definition, brush) ? null : definition;
            }
        }

        GUI.EndScrollView();
    }

    private void Arrange(System.Func<int, Vector2> place)
    {
        for (int i = 0; i < editing.Slots.Count; i++)
        {
            editing.Slots[i] = new CommanderConvoyService.ConvoySlot(editing.Slots[i].Key, Snap(place(i)));
        }
    }

    private float Cost(CommanderConvoyService.ConvoyPreset preset, out int missing)
    {
        float total = 0f;
        missing = 0;
        for (int i = 0; i < preset.Slots.Count; i++)
        {
            VehicleDefinition? definition = CommanderConvoyService.Find(catalog, preset.Slots[i].Key);
            if (definition == null)
            {
                missing++;
            }
            else
            {
                total += CommanderFactionVehicleService.GetPurchaseCost(definition);
            }
        }

        return total;
    }

    private void Save()
    {
        if (editing.Slots.Count == 0)
        {
            status = "Place at least one vehicle before saving.";
            return;
        }

        List<CommanderConvoyService.ConvoyPreset> presets = CommanderConvoyService.Presets;
        int moved = CommanderConvoyService.Separate(editing.Slots);
        editing.Name = CommanderConvoyService.CleanName(editing.Name);
        if (editing.Name.Length == 0)
        {
            editing.Name = $"PRESET {presets.Count + 1}";
        }

        if (editingIndex >= 0 && editingIndex < presets.Count)
        {
            presets[editingIndex] = Copy(editing);
        }
        else
        {
            presets.Add(Copy(editing));
            editingIndex = presets.Count - 1;
        }

        CommanderConvoyService.SavePresets();
        status = moved > 0 ? $"Saved {editing.Name}. Moved {moved} spots that sat on another vehicle's." : $"Saved {editing.Name}.";
    }

    private void Spawn(CommanderConvoyService.ConvoyPreset preset)
    {
        int queued = CommanderConvoyService.Spawn(spawnService, preset, catalog);
        status = queued == 0
            ? $"Could not queue {preset.Name}: {spawnService.StatusText}"
            : queued < preset.Slots.Count
                ? $"Queued {queued} of {preset.Slots.Count} for {preset.Name}. {spawnService.StatusText}"
                : $"{preset.Name} queued: {queued} vehicles, sent as built.";
    }
}
