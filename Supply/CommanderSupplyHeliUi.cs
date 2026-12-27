using System.Collections.Generic;
using UnityEngine;

namespace GroundControlRts;

/// <summary>
/// The TRANSPORT window: one page, read top to bottom in the same order as AIR COMMAND — the
/// aircraft, what it carries, how it delivers, where it leaves from, then the button. It was a
/// three-page wizard (aircraft, loadout, deployment), and every change of mind meant paging back.
/// </summary>
internal sealed class CommanderSupplyHeliUi
{
    internal const int WindowId = 0x434F4D48;
    private const float BayHeight = 46f;

    /// <summary>Fewer numbered pylons than this are real wing pylons, where which one matters.</summary>
    private const int MinBankSlots = 6;
    private const string HelpText = "Pick the aircraft, fill its bays, choose how it delivers and where it leaves from, then press "
        + "LAUNCH and click the point in the 3D world. A combined bay clears the front and rear bays it "
        + "overlaps. Only cargo marked [Airdrop] has a parachute; [LAND] cargo is landed. Squads marked [ALL] can land, rope down or airdrop; a [WATER] boat is launched on the sea. An aeroplane lands at the held airfield nearest the click, or drops on one point, several points (SPLIT) or along a LINE. READY fields have a "
        + "free hangar; WAIT queues the run. Hold Shift on the click to send the same run again. RESCUE TEAM and "
        + "RESCUE ENEMY launch a sling hook helicopter that picks up downed pilots instead; turn both on for anyone's.";

    private static readonly char[] SlotNumberCharacters = " #-0123456789".ToCharArray();

    private readonly CommanderSupplyHeliService service;

    /// <summary>Per airframe, whether a pylon offers the sling hook: the rescue list is drawn every
    /// frame and the answer walks the prefab's hardpoints.</summary>
    private readonly Dictionary<AircraftDefinition, bool> carriesHook = new();
    private readonly List<SlotBank> slotBanks = new();
    private readonly List<CommanderAirCommandService.AirHardpointGroup> singlePylons = new();
    private List<CommanderAirCommandService.AirHardpointGroup>? splitEquipment;
    private Rect windowRect = new(0f, 0f, 760f, 760f);
    private Vector2 aircraftScroll;
    private Vector2 airbaseScroll;
    private Vector2 dropdownScroll;
    private Vector2 windowScroll;
    private bool positionInitialized;
    private bool helpVisible;
    private int openCargoSlot = -1;
    private bool rescueTeam;
    private bool rescueEnemy;

    /// <summary>Where the content ended last frame; the window grows to it, as AIR COMMAND does.</summary>
    private float requiredHeight = 760f;

    internal CommanderSupplyHeliUi(CommanderSupplyHeliService service)
    {
        this.service = service;
    }

    internal bool Visible { get; private set; }

    internal bool ShowLz { get; private set; } = true;

    /// <summary>The title bar's way back to AIR COMMAND, which is where this window is opened from.</summary>
    internal System.Action? OpenAirCommand { get; set; }

    /// <summary>RESCUE TEAM and RESCUE ENEMY are toggles; both on is BOTH, neither is a cargo run.</summary>
    private bool RescueMode => rescueTeam || rescueEnemy;

    private CommanderRecoveryService.RecoveryMode RescueRecovery => rescueTeam && rescueEnemy
        ? CommanderRecoveryService.RecoveryMode.Both
        : rescueTeam ? CommanderRecoveryService.RecoveryMode.Team : CommanderRecoveryService.RecoveryMode.Enemy;

    /// <summary>Height <see cref="DrawDropPlan"/> takes at this width.</summary>
    internal static float GetDropPlanHeight(CommanderSupplyHeliService service, float width)
    {
        if (service.PlanMode != CommanderSupplyHeliService.DropPlanMode.Split)
        {
            return 32f;
        }

        int columns = GetSplitColumns(width);
        return 32f + (((service.SplitCounts.Count + columns - 1) / columns) * 30f);
    }

    /// <summary>One height slider of the TRANSPORT window, on the AIR MISSIONS slider's curve up to
    /// 12 km (most of the travel goes to the low heights); 0 reads <paramref name="zeroLabel"/>.</summary>
    internal static float DrawHeightSlider(Rect panel, GUIContent label, float meters, string zeroLabel)
    {
        GUI.Box(panel, string.Empty, CommanderUiTheme.Panel);
        GUI.Label(new Rect(panel.x + 12f, panel.y + 8f, 180f, 24f), label, CommanderUiTheme.Header);
        float sliderWidth = Mathf.Max(60f, panel.width - 480f);

        // LOW LEVEL has no meaning here, so the band below AUTO reads as 0 too.
        float picked = Mathf.Max(0f, CommanderAirCommandService.AltitudeAt(GUI.HorizontalSlider(
            new Rect(panel.x + 200f, panel.y + 14f, sliderWidth, 12f),
            CommanderAirCommandService.AltitudeSliderPosition(meters),
            0f,
            1f)));
        CommanderUiTheme.FitLabel(
            new Rect(panel.x + 210f + sliderWidth, panel.y + 8f, 100f, 24f),
            picked <= 0f ? zeroLabel : $"{picked:0} m",
            CommanderUiTheme.Header);
        return picked;
    }

    /// <summary>
    /// ONE POINT / SPLIT / LINE, and for SPLIT a cell per point with its count. Shared by the
    /// TRANSPORT window and SET LZ in the selection bar: one plan, so the last one used is offered next.
    /// </summary>
    internal static float DrawDropPlan(float x, float y, float width, CommanderSupplyHeliService service, int totalLoads)
    {
        bool enabled = GUI.enabled;
        bool split = service.PlanMode == CommanderSupplyHeliService.DropPlanMode.Split;
        float buttons = width - 92f;
        float third = (buttons - 12f) / 3f;
        DrawPlanModeButton(new Rect(x, y, third, 26f), service, CommanderSupplyHeliService.DropPlanMode.OnePoint, new GUIContent("ONE POINT", "Every load on one point."), totalLoads);
        GUI.enabled = enabled && totalLoads >= 2;
        DrawPlanModeButton(new Rect(x + third + 6f, y, third, 26f), service, CommanderSupplyHeliService.DropPlanMode.Split, new GUIContent("SPLIT", "So many loads on each point, the last takes the rest. A click per point."), totalLoads);
        DrawPlanModeButton(new Rect(x + ((third + 6f) * 2f), y, third, 26f), service, CommanderSupplyHeliService.DropPlanMode.Line, new GUIContent("LINE", "The loads spread evenly from a start point to an end point: two clicks."), totalLoads);
        if (split)
        {
            int drops = service.SplitCounts.Count;
            GUI.enabled = enabled && drops > 2;
            if (GUI.Button(new Rect(x + buttons + 6f, y, 40f, 26f), new GUIContent("-", "One drop point fewer."), CommanderUiTheme.Button))
            {
                service.SetSplitDrops(drops - 1, totalLoads);
            }

            GUI.enabled = enabled && drops < Mathf.Min(CommanderSupplyHeliService.MaxSplitDrops, totalLoads);
            if (GUI.Button(new Rect(x + buttons + 52f, y, 40f, 26f), new GUIContent("+", "One drop point more."), CommanderUiTheme.Button))
            {
                service.SetSplitDrops(drops + 1, totalLoads);
            }
        }

        GUI.enabled = enabled;
        y += 32f;
        if (!split)
        {
            return y;
        }

        int columns = GetSplitColumns(width);
        float cellWidth = (width - (6f * (columns - 1))) / columns;
        int count = service.SplitCounts.Count;
        for (int i = 0; i < count; i++)
        {
            Rect cell = new(x + ((i % columns) * (cellWidth + 6f)), y + ((i / columns) * 30f), cellWidth, 26f);
            GUI.Box(cell, string.Empty, CommanderUiTheme.Panel);
            GUI.Label(new Rect(cell.x + 8f, cell.y + 4f, 40f, 18f), $"#{i + 1}", CommanderUiTheme.Caption);
            int shown = service.GetSplitShown(i, totalLoads);
            if (i == count - 1)
            {
                CommanderUiTheme.FitLabel(new Rect(cell.x + 40f, cell.y + 3f, cell.width - 48f, 20f), $"REST  {shown}", CommanderUiTheme.Label);
                continue;
            }

            if (GUI.Button(new Rect(cell.x + 40f, cell.y + 2f, 26f, 22f), "-", CommanderUiTheme.Button))
            {
                service.StepSplitCount(i, -1, totalLoads);
            }

            GUI.Label(new Rect(cell.x + 70f, cell.y + 3f, cell.width - 104f, 20f), shown.ToString(System.Globalization.CultureInfo.InvariantCulture), CommanderUiTheme.Label);
            if (GUI.Button(new Rect(cell.xMax - 30f, cell.y + 2f, 26f, 22f), "+", CommanderUiTheme.Button))
            {
                service.StepSplitCount(i, 1, totalLoads);
            }
        }

        return y + (((count + columns - 1) / columns) * 30f);
    }

    internal void ResetPosition()
    {
        positionInitialized = false;
    }

    /// <summary>Opens with this airframe picked when it carries cargo, the first one otherwise.</summary>
    internal void ShowFor(AircraftDefinition? definition)
    {
        Visible = true;
        service.SetUiVisible(true);
        service.RefreshOptions();
        helpVisible = false;
        openCargoSlot = -1;
        for (int i = 0; i < service.AircraftOptions.Count; i++)
        {
            if (ReferenceEquals(service.AircraftOptions[i].Definition, definition))
            {
                service.SelectAircraft(i);
                break;
            }
        }

        SelectFirstAirbaseIfNone();
    }

    internal void Hide()
    {
        Visible = false;
        service.SetUiVisible(false);
        openCargoSlot = -1;
    }

    internal void Tick()
    {
        Vector2 size = CommanderWindowScale.Size(
            WindowId,
            new Vector2(Mathf.Min(760f, CommanderUiScale.Width - 32f), Mathf.Min(requiredHeight, (CommanderUiScale.Height - 60f) / CommanderWindowScale.Get(WindowId))),
            new Vector2(480f, 300f));
        float width = size.x;
        float height = size.y;
        if (!positionInitialized)
        {
            windowRect = new Rect(12f, 52f, width, height);
            positionInitialized = true;
        }
        else
        {
            windowRect.width = width;
            windowRect.height = height;
        }

        windowRect = CommanderWindowScale.Clamp(WindowId, windowRect);
    }

    internal bool ContainsScreenPoint(Vector2 screenPoint)
    {
        Vector2 guiPoint = CommanderUiScale.ScreenToGui(screenPoint);
        return Visible && CommanderWindowScale.Visual(WindowId, windowRect).Contains(guiPoint);
    }

    internal void Draw()
    {
        if (!Visible)
        {
            return;
        }

        CommanderUiTheme.Ensure();
        windowRect = CommanderWindowScale.Window(WindowId, windowRect, DrawWindow, "TRANSPORT");
    }

    private static int GetSplitColumns(float width)
    {
        return Mathf.Max(1, Mathf.FloorToInt((width + 6f) / 156f));
    }

    private static void DrawPlanModeButton(
        Rect rect,
        CommanderSupplyHeliService service,
        CommanderSupplyHeliService.DropPlanMode mode,
        GUIContent content,
        int totalLoads)
    {
        if (GUI.Button(rect, content, service.PlanMode == mode ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button)
            && service.PlanMode != mode)
        {
            service.PlanMode = mode;
            if (mode == CommanderSupplyHeliService.DropPlanMode.Split)
            {
                service.SetSplitDrops(service.SplitCounts.Count, totalLoads);
            }
        }
    }

    private static string GetCostLabel(CommanderSupplyHeliService.CargoAircraftOption option)
    {
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        int supply = hq?.GetUnitSupply(option.Definition) ?? 0;
        return supply > 0
            ? $"FROM STOCK  |  {supply} {option.Label} IN STOCK"
            : $"COST  {CommanderEconomyService.FundsLabel(CommanderEconomyService.PriceOf(option.Definition) * CommanderEconomyService.TransportCostFactor(hq))}";
    }

    private static string GetAircraftCaption(CommanderSupplyHeliService.CargoAircraftOption option)
    {
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        int supply = hq?.GetUnitSupply(option.Definition) ?? 0;
        string cost = supply > 0 ? $"IN STOCK x{supply}" : CommanderEconomyService.FundsLabel(CommanderEconomyService.PriceOf(option.Definition) * CommanderEconomyService.TransportCostFactor(hq));
        string kind = option.Rotary ? "HELICOPTER" : "AIRDROP ONLY";
        int bays = option.CargoSlots.Count;
        return $"{kind}  |  {bays} {(bays == 1 ? "BAY" : "BAYS")}  |  {cost}";
    }

    private static string GetAirbaseLabel(CommanderSupplyHeliService.AirbaseOption option)
    {
        string distance = UnitConverter.DistanceReading(option.Distance) ?? $"{option.Distance:F0} m";
        return $"{(option.Ready ? "READY" : "WAIT")}  |  {option.Label}  |  {distance}";
    }

    /// <summary>
    /// A row of numbered slots that all take the same stores ("Infantry Cargo 01" to "45", which a
    /// mod adds one per seat) is one list with counts: 45 buttons of 25 choices each could not be used.
    /// </summary>
    private static float DrawSlotBank(float y, float width, CommanderSupplyHeliService service, SlotBank bank)
    {
        int used = bank.Slots.FindAll(slot => slot.SelectedMount != null).Count;
        int taken = 0;
        int seats = 0;
        bool seated = bank.Stores.Exists(store => CommanderInfantryService.GetSquadSeats(store) > 0)
            && service.SelectedAircraft is CommanderSupplyHeliService.CargoAircraftOption aircraft
            && CommanderSupplyHeliService.TryGetSelectedSeats(aircraft, out taken, out seats);
        int seatsLeft = seated ? seats - taken : int.MaxValue;
        string usage = seated ? $"{taken} OF {seats} SEATS TAKEN" : $"{used} OF {bank.Slots.Count} SLOTS USED";
        GUI.Label(new Rect(12f, y, width, 18f), $"{bank.Label}  {usage}  (hold shift for 5 at a time)", CommanderUiTheme.Caption);
        y += 20f;
        float half = (width - 6f) * 0.5f;
        bool enabled = GUI.enabled;
        for (int i = 0; i < bank.Stores.Count; i++)
        {
            WeaponMount store = bank.Stores[i];
            int count = bank.Slots.FindAll(slot => slot.SelectedMount == store).Count;
            float x = i % 2 == 0 ? 12f : 18f + half;
            int step = Event.current.shift ? 5 : 1;
            GUI.enabled = enabled && count > 0;
            if (GUI.Button(new Rect(x, y, 28f, 26f), new GUIContent("-", "One fewer."), CommanderUiTheme.Button))
            {
                for (int n = 0; n < step; n++)
                {
                    int last = bank.Slots.FindLastIndex(slot => slot.SelectedMount == store);
                    if (last >= 0)
                    {
                        service.SelectEquipment(bank.Slots[last], -1);
                    }
                }
            }

            int size = CommanderInfantryService.GetSquadSeats(store);
            GUI.enabled = enabled && used < bank.Slots.Count && size <= seatsLeft;
            if (GUI.Button(new Rect(x + 58f, y, 28f, 26f), new GUIContent("+", "One more, in the next free slot."), CommanderUiTheme.Button))
            {
                for (int n = 0; n < step && size <= seatsLeft; n++)
                {
                    int free = bank.Slots.FindIndex(slot => slot.SelectedMount == null && slot.Mounts.Contains(store));
                    if (free >= 0)
                    {
                        service.SelectEquipment(bank.Slots[free], bank.Slots[free].Mounts.IndexOf(store));
                        seatsLeft -= size;
                    }
                }
            }

            GUI.enabled = enabled;
            GUI.Label(new Rect(x + 34f, y + 3f, 22f, 22f), count.ToString(System.Globalization.CultureInfo.InvariantCulture), count > 0 ? CommanderUiTheme.Header : CommanderUiTheme.MutedLabel);
            CommanderUiTheme.FitLabel(
                new Rect(x + 94f, y + 3f, half - 98f, 22f),
                bank.StoreLabels[i],
                count > 0 ? CommanderUiTheme.Label : CommanderUiTheme.MutedLabel);
            if (i % 2 == 1 || i == bank.Stores.Count - 1)
            {
                y += 30f;
            }
        }

        return y + 6f;
    }

    private static void ClearBoat(CommanderSupplyHeliService.CargoAircraftOption aircraft, CommanderSupplyHeliService.CargoSlotOption slot)
    {
        CommanderSupplyHeliService.FindBoatOption(aircraft, slot)?.Clear();
    }

    private static void DrawOutline(Rect rect, float thickness)
    {
        GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, thickness), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(rect.x, rect.y, thickness, rect.height), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), Texture2D.whiteTexture);
    }

    /// <summary>Sorts the pylons into numbered banks and single ones, once per aircraft.</summary>
    private void SplitEquipment(CommanderSupplyHeliService.CargoAircraftOption aircraft, List<CommanderAirCommandService.AirHardpointGroup> equipment)
    {
        if (ReferenceEquals(splitEquipment, equipment))
        {
            return;
        }

        splitEquipment = equipment;
        slotBanks.Clear();
        singlePylons.Clear();
        foreach (CommanderAirCommandService.AirHardpointGroup group in equipment)
        {
            // Offered in its cargo bay's own list, see DrawCargoDropdown.
            if (CommanderSupplyHeliService.IsBoatOption(group))
            {
                continue;
            }

            string label = group.Label.TrimEnd(SlotNumberCharacters).ToUpperInvariant();
            SlotBank? bank = slotBanks.Find(known => known.Label == label);
            if (bank == null)
            {
                bank = new SlotBank(label);
                slotBanks.Add(bank);
            }

            bank.Slots.Add(group);
        }

        for (int i = slotBanks.Count - 1; i >= 0; i--)
        {
            if (slotBanks[i].Slots.Count < MinBankSlots || slotBanks[i].Label.Length == 0)
            {
                slotBanks.RemoveAt(i);
            }
        }

        foreach (CommanderAirCommandService.AirHardpointGroup group in equipment)
        {
            if (CommanderSupplyHeliService.IsBoatOption(group))
            {
                continue;
            }

            SlotBank? bank = slotBanks.Find(known => known.Slots.Contains(group));
            if (bank == null)
            {
                singlePylons.Add(group);
                continue;
            }

            foreach (WeaponMount mount in group.Mounts)
            {
                if (!bank.Stores.Contains(mount))
                {
                    bank.Stores.Add(mount);
                    int size = CommanderInfantryService.GetSquadSeats(mount);
                    bank.StoreLabels.Add(CommanderAirCommandService.GetHardpointMountLabel(mount)
                        + (size > 0 ? $"  {size} seats" : string.Empty)
                        + CommanderSupplyHeliService.DescribeSquadExit(aircraft, mount));
                }
            }
        }
    }

    /// <summary>
    /// Every pylon that is not a cargo bay, two to a row: radar, nose laser, takeoff boosters and the
    /// like. A click steps through EMPTY and each store the pylon takes.
    /// </summary>
    private float DrawEquipmentRows(float y, float width, CommanderSupplyHeliService service, CommanderSupplyHeliService.CargoAircraftOption aircraft)
    {
        FactionHQ? hq = CommanderGameAccess.GetLocalHq();
        if (hq == null)
        {
            return y;
        }

        SplitEquipment(aircraft, aircraft.GetEquipment(hq));
        for (int i = 0; i < slotBanks.Count; i++)
        {
            y = DrawSlotBank(y, width, service, slotBanks[i]);
        }

        List<CommanderAirCommandService.AirHardpointGroup> groups = singlePylons;
        if (groups.Count == 0)
        {
            return y;
        }

        GUI.Label(new Rect(12f, y, width, 18f), "LOADOUT  (left click a pylon for the next store, right click for the one before)", CommanderUiTheme.Caption);
        y += 20f;
        float half = (width - 6f) * 0.5f;
        for (int i = 0; i < groups.Count; i++)
        {
            CommanderAirCommandService.AirHardpointGroup group = groups[i];
            Rect rect = new(i % 2 == 0 ? 12f : 18f + half, y, half, BayHeight);
            WeaponMount? mount = group.SelectedMount;
            int current = mount != null ? group.Mounts.IndexOf(mount) : -1;

            // Right-click steps back. Taken before the button so it never also counts as a left click.
            Event input = Event.current;
            if (GUI.enabled && input.type == EventType.MouseDown && input.button == 1 && rect.Contains(input.mousePosition))
            {
                int previous = current < 0 ? group.Mounts.Count - 1 : current - 1;
                service.SelectEquipment(group, previous);
                input.Use();
            }

            if (GUI.Button(
                rect,
                new GUIContent(string.Empty, "Left click for the next store this pylon takes, right click for the one before. EMPTY included."),
                mount != null ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button)
                && Event.current.button == 0)
            {
                int next = current + 1;
                service.SelectEquipment(group, next < group.Mounts.Count ? next : -1);
            }

            GUI.Label(new Rect(rect.x + 10f, rect.y + 4f, rect.width - 20f, 16f), group.Label.ToUpperInvariant(), CommanderUiTheme.Caption);
            CommanderUiTheme.FitLabel(
                new Rect(rect.x + 10f, rect.y + 20f, rect.width - 20f, 22f),
                mount != null ? CommanderAirCommandService.GetHardpointMountLabel(mount) : "Empty",
                mount != null ? CommanderUiTheme.Label : CommanderUiTheme.MutedLabel);
            if (i % 2 == 1 || i == groups.Count - 1)
            {
                y += BayHeight + 6f;
            }
        }

        return y;
    }

    private void SelectFirstAirbaseIfNone()
    {
        if (service.AirbaseOptions.Count == 0)
        {
            return;
        }

        for (int i = 0; i < service.AirbaseOptions.Count; i++)
        {
            if (ReferenceEquals(service.AirbaseOptions[i].Airbase, service.SelectedAirbase))
            {
                return;
            }
        }

        service.SelectAirbase(0);
    }

    private void DrawWindow(int windowId)
    {
        CommanderUiTheme.DrawHelpButton(windowRect.width, ref helpVisible);
        if (GUI.Button(new Rect(windowRect.width - 34f, 3f, 26f, 22f), "X", CommanderUiTheme.ChromeButton))
        {
            Hide();
            return;
        }

        if (OpenAirCommand != null
            && GUI.Button(new Rect(windowRect.width - 228f, 3f, 104f, 22f), new GUIContent("< AIR COMMAND", "Back to buying combat aircraft."), CommanderUiTheme.ChromeButton))
        {
            OpenAirCommand();
            return;
        }

        CommanderSupplyHeliService.CargoAircraftOption? aircraft = service.SelectedAircraft;
        bool cargoPopupOpen = aircraft != null && openCargoSlot >= 0 && openCargoSlot < aircraft.CargoSlots.Count;
        bool oldEnabled = GUI.enabled;
        bool interactive = !cargoPopupOpen && !service.AwaitingTargetSelection;

        const float viewTop = 28f;
        bool scrolls = requiredHeight > windowRect.height + 1f;
        float innerWidth = windowRect.width - (scrolls ? 16f : 0f);
        windowScroll = GUI.BeginScrollView(
            new Rect(0f, viewTop, windowRect.width, windowRect.height - viewTop - 4f),
            windowScroll,
            new Rect(0f, viewTop, innerWidth, Mathf.Max(requiredHeight, windowRect.height) - viewTop - 4f));
        float width = innerWidth - 24f;
        float y = 34f;

        if (helpVisible)
        {
            y += CommanderUiTheme.DrawHelpOverlay(new Rect(12f, y, width, 104f), HelpText) + 8f;
        }

        GUI.enabled = oldEnabled && interactive;
        y = DrawModeRow(y, width);
        aircraft = service.SelectedAircraft;
        y = DrawAircraftSection(y, width);
        Rect cargoArea = default;
        if (aircraft != null)
        {
            if (!RescueMode)
            {
                y = DrawCargoSection(y, width, aircraft, out cargoArea);
                y = DrawDeliverySection(y, width, aircraft);
            }

            y = DrawAirbaseSection(y, width);
        }

        GUI.enabled = oldEnabled;
        y = RescueMode
            ? DrawRescueFooter(y, width, aircraft, oldEnabled)
            : DrawFooter(y, width, aircraft, oldEnabled, cargoPopupOpen);
        requiredHeight = y + 12f;

        if (aircraft != null && !RescueMode)
        {
            DrawCargoDropdown(aircraft, cargoArea);
        }

        GUI.EndScrollView();
        CommanderUiTheme.DrawTooltip(new Rect(0f, 0f, windowRect.width, windowRect.height));
        GUI.DragWindow(new Rect(0f, 0f, windowRect.width - 236f, 28f));
    }

    /// <summary>
    /// The job: a cargo run, or a rescue helicopter on standing pilot-recovery duty. The two RESCUE
    /// buttons are toggles, so both on picks up anyone's pilots.
    /// </summary>
    private float DrawModeRow(float y, float width)
    {
        float third = (width - 12f) / 3f;
        if (GUI.Button(
            new Rect(12f, y, third, 36f),
            new GUIContent("TRANSPORT", "Cargo and troops, delivered to a point you click."),
            RescueMode ? CommanderUiTheme.Button : CommanderUiTheme.SelectedButton))
        {
            rescueTeam = false;
            rescueEnemy = false;
        }

        bool wasRescue = RescueMode;
        if (GUI.Button(
            new Rect(18f + third, y, third, 36f),
            new GUIContent("RESCUE TEAM", "A sling hook helicopter that picks up your own downed pilots. Each one brought back to a base you hold pays 10 M. Turn RESCUE ENEMY on as well to pick up anyone."),
            rescueTeam ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            rescueTeam = !rescueTeam;
        }

        if (GUI.Button(
            new Rect(24f + (third * 2f), y, third, 36f),
            new GUIContent("RESCUE ENEMY", "A sling hook helicopter that picks up enemy pilots. Each one brought back reveals every enemy unit within 15 km of where he was found. Turn RESCUE TEAM on as well to pick up anyone."),
            rescueEnemy ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            rescueEnemy = !rescueEnemy;
        }

        if (RescueMode && !wasRescue)
        {
            SelectFirstHookAircraftIfNone();
            openCargoSlot = -1;
        }

        return y + 44f;
    }

    private bool CarriesHook(AircraftDefinition definition)
    {
        if (!carriesHook.TryGetValue(definition, out bool hook))
        {
            hook = CommanderAirCommandService.BuildSlingLoadout(definition) != null;
            carriesHook[definition] = hook;
        }

        return hook;
    }

    private bool IsListed(CommanderSupplyHeliService.CargoAircraftOption option)
    {
        return !RescueMode || CarriesHook(option.Definition);
    }

    private void SelectFirstHookAircraftIfNone()
    {
        if (service.SelectedAircraft != null && CarriesHook(service.SelectedAircraft.Definition))
        {
            return;
        }

        for (int i = 0; i < service.AircraftOptions.Count; i++)
        {
            if (CarriesHook(service.AircraftOptions[i].Definition))
            {
                service.SelectAircraft(i);
                SelectFirstAirbaseIfNone();
                airbaseScroll = Vector2.zero;
                return;
            }
        }
    }

    /// <summary>Step one: the list beside a turning model of the pick, as in AIR COMMAND. On rescue it
    /// lists only the airframes that can carry the sling hook.</summary>
    private float DrawAircraftSection(float y, float width)
    {
        y = CommanderUiTheme.DrawSection(new Rect(12f, y, width, 18f), RescueMode ? "1  RESCUE HELICOPTER" : "1  TRANSPORT AIRCRAFT");
        IReadOnlyList<CommanderSupplyHeliService.CargoAircraftOption> aircraft = service.AircraftOptions;
        int listed = 0;
        for (int i = 0; i < aircraft.Count; i++)
        {
            listed += IsListed(aircraft[i]) ? 1 : 0;
        }

        const float rowHeight = 58f;
        const float previewWidth = 230f;
        float height = Mathf.Clamp((listed * rowHeight) + 4f, (3 * rowHeight) + 4f, 240f);
        Rect view = new(12f, y, width - previewWidth - 8f, height);
        GUI.Box(view, string.Empty, CommanderUiTheme.Inset);
        float innerHeight = Mathf.Max(view.height - 4f, (listed * rowHeight) + 4f);
        aircraftScroll = GUI.BeginScrollView(view, aircraftScroll, new Rect(0f, 0f, view.width - 18f, innerHeight));
        int rowIndex = 0;
        for (int i = 0; i < aircraft.Count; i++)
        {
            CommanderSupplyHeliService.CargoAircraftOption option = aircraft[i];
            if (!IsListed(option))
            {
                continue;
            }

            Rect row = new(3f, 3f + (rowIndex++ * rowHeight), view.width - 24f, rowHeight - 4f);
            bool selected = i == service.SelectedAircraftIndex;
            if (GUI.Button(row, GUIContent.none, selected ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
            {
                service.SelectAircraft(i);
                SelectFirstAirbaseIfNone();
                airbaseScroll = Vector2.zero;
                openCargoSlot = -1;
            }

            Rect picture = new(row.x + 2f, row.y + 2f, (row.height - 4f) * 1.5f, row.height - 4f);
            CommanderUnitPreview.DrawStill(picture, option.Definition);
            float textX = picture.xMax + 10f;
            CommanderUiTheme.FitLabel(new Rect(textX, row.y + 6f, row.xMax - textX - 8f, 22f), option.Label, CommanderUiTheme.Label);
            GUI.Label(new Rect(textX, row.y + 27f, row.xMax - textX - 8f, 20f), GetAircraftCaption(option), CommanderUiTheme.Caption);
        }

        GUI.EndScrollView();
        if (listed == 0)
        {
            GUI.Label(
                new Rect(20f, y + 8f, view.width - 32f, 22f),
                RescueMode ? "No helicopter that can carry the sling hook." : "No aircraft that can carry cargo.",
                CommanderUiTheme.MutedLabel);
        }

        Rect preview = new(view.xMax + 8f, y, previewWidth, height);
        GUI.Box(preview, string.Empty, CommanderUiTheme.Inset);
        CommanderSupplyHeliService.CargoAircraftOption? picked = service.SelectedAircraft;
        if (picked != null && IsListed(picked))
        {
            // Slot 2 is AIR COMMAND's, and the two windows are never open together.
            CommanderUnitPreview.DrawLive(new Rect(preview.x + 1f, preview.y + 1f, preview.width - 2f, preview.height - 30f), picked.Definition, 2);
            CommanderUiTheme.FitLabel(new Rect(preview.x + 10f, preview.yMax - 28f, preview.width - 20f, 22f), picked.Label, CommanderUiTheme.Header);
        }

        return y + height + 8f;
    }

    /// <summary>Step two: every bay is on the page at once, each opening its own list of loads.</summary>
    private float DrawCargoSection(float y, float width, CommanderSupplyHeliService.CargoAircraftOption aircraft, out Rect cargoArea)
    {
        y = CommanderUiTheme.DrawSection(new Rect(12f, y, width - 96f, 18f), "2  CARGO");
        if (GUI.Button(new Rect(width - 84f, y - 24f, 96f, 22f), new GUIContent("EMPTY ALL", "Clear every bay and pylon."), CommanderUiTheme.Button))
        {
            service.ClearSelectedCargo();
            openCargoSlot = -1;
        }

        float top = y;
        float half = (width - 6f) * 0.5f;
        for (int i = 0; i < aircraft.CargoSlots.Count; i++)
        {
            if (aircraft.CargoSlots[i].IsCombinedBay)
            {
                DrawCargoButton(new Rect(12f, y, width, BayHeight), i, aircraft.CargoSlots[i], aircraft);
                y += BayHeight + 6f;
            }
        }

        int column = 0;
        for (int i = 0; i < aircraft.CargoSlots.Count; i++)
        {
            if (aircraft.CargoSlots[i].IsCombinedBay)
            {
                continue;
            }

            DrawCargoButton(new Rect(column == 0 ? 12f : 18f + half, y, half, BayHeight), i, aircraft.CargoSlots[i], aircraft);
            if (++column == 2)
            {
                column = 0;
                y += BayHeight + 6f;
            }
        }

        if (column != 0)
        {
            y += BayHeight + 6f;
        }

        cargoArea = new Rect(12f, top, width, Mathf.Max(y - top, BayHeight));
        y = DrawEquipmentRows(y, width, service, aircraft);

        // The defensive stores ride on whatever hardpoints the cargo leaves free.
        float third = (width - 12f) / 3f;
        service.IncludeEcm = CommanderUiTheme.Check(
            new Rect(12f, y, third, 28f),
            service.IncludeEcm,
            new GUIContent("ECM", "Fit a jammer on a free hardpoint if this airframe has one."),
            CommanderUiTheme.Toggle);
        service.IncludeCountermeasures = CommanderUiTheme.Check(
            new Rect(18f + third, y, third, 28f),
            service.IncludeCountermeasures,
            new GUIContent("COUNTERMEASURES", "Flares and chaff."),
            CommanderUiTheme.Toggle);
        service.FillRemainingHardpoints = CommanderUiTheme.Check(
            new Rect(24f + (third * 2f), y, third, 28f),
            service.FillRemainingHardpoints,
            new GUIContent("FILL THE REST", "Arm every hardpoint the cargo leaves free with the game's own loadout for this airframe."),
            CommanderUiTheme.Toggle);
        return y + 36f;
    }

    /// <summary>Step three: land or drop, and how high it flies there.</summary>
    private float DrawDeliverySection(float y, float width, CommanderSupplyHeliService.CargoAircraftOption aircraft)
    {
        y = CommanderUiTheme.DrawSection(new Rect(12f, y, width, 18f), "3  DELIVERY");

        // Roping is only a choice with nothing but soldiers aboard, so the button is only there then.
        bool canRope = service.SelectedCargoCanRope;
        float cell = canRope ? (width - 12f) / 3f : (width - 6f) * 0.5f;
        bool enabled = GUI.enabled;
        bool boat = service.SelectedCarriesBoat;
        string landTip = boat
            ? "Hovers low over the water nearest the point with the ramp down, lets the boat out, then leaves. Order the boat to a shore and its squad gets out."
            : aircraft.Rotary
            ? "Puts down on level ground near the point and unloads there."
            : service.SelectedCarriesDrones
                ? "Drones and demolition bombs in the drop bays can only be released in flight."
                : "Lands at the held airfield nearest the point you click and unloads down the ramp.";
        GUI.enabled = enabled && (aircraft.Rotary || !service.SelectedCarriesDrones);
        if (GUI.Button(
            new Rect(12f, y, cell, 36f),
            new GUIContent(boat ? "LAUNCH BOAT ON WATER" : aircraft.Rotary ? "LAND AND UNLOAD" : "LAND AT AIRFIELD", landTip),
            !service.AirdropDelivery && !service.RopeDelivery ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            service.AirdropDelivery = false;
        }

        GUI.enabled = enabled && service.SelectedCargoSupportsAirdrop;
        if (GUI.Button(
            new Rect(18f + cell, y, cell, 36f),
            new GUIContent("AIRDROP", "Drops the load by parachute as it passes over. Only cargo marked [Airdrop] and squads marked [ALL] or [Airdrop] have one."),
            service.AirdropDelivery ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            service.AirdropDelivery = true;
        }

        GUI.enabled = enabled;
        if (canRope && GUI.Button(
            new Rect(24f + (cell * 2f), y, cell, 36f),
            new GUIContent("ROPE DOWN", "Hovers low over the point while the soldiers slide down ropes, then leaves. Lands instead where ropes cannot be used, such as over trees."),
            service.RopeDelivery ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            // Setting the airdrop first clears the other two.
            service.AirdropDelivery = false;
            service.RopeDelivery = true;
        }

        y += 44f;
        if (!aircraft.Rotary && service.AirdropDelivery)
        {
            y = DrawDropPlan(12f, y, width, service, CommanderSupplyHeliService.GetSelectedCargoLoads(aircraft)) + 4f;
        }

        if (aircraft.Rotary || service.AirdropDelivery)
        {
            y = DrawFlightRow(12f, y);
        }

        // Sliders, as AIR COMMAND's TARGET ALTITUDE: STANDARD (0) leaves the height to the game.
        Rect panel = new(12f, y, width, 38f);
        service.TerrainClearanceMeters = DrawHeightSlider(
            panel,
            new GUIContent("CRUISE ALTITUDE", "The height it holds over the ground all the way there and back."),
            service.TerrainClearanceMeters,
            "STANDARD");
        ShowLz = CommanderUiTheme.Check(
            new Rect(panel.xMax - 160f, panel.y + 5f, 150f, 28f),
            ShowLz,
            new GUIContent("SHOW LZ", "Marks every active drop zone in the 3D view."),
            CommanderUiTheme.Toggle);
        y += 46f;

        if (service.AirdropDelivery)
        {
            service.DropAltitudeMeters = DrawHeightSlider(
                new Rect(12f, y, width, 38f),
                new GUIContent("DROP ALTITUDE", "The height it climbs or descends to on the run in to the drop, then back to cruise. CRUISE: it drops from its cruise height."),
                service.DropAltitudeMeters,
                "CRUISE");
            y += 46f;
        }

        // Only the helicopter autopilot is road-routed; a plane flies its Air Command route.
        if (!aircraft.Rotary)
        {
            return y;
        }

        service.FollowRoads = CommanderUiTheme.Check(
            new Rect(12f, y, width, 28f),
            service.FollowRoads,
            new GUIContent("Follow roads on long legs", "Off: a helicopter flies the straight line to the LZ, over whatever is in the way."),
            CommanderUiTheme.Toggle);
        return y + 36f;
    }

    /// <summary>
    /// FLIGHT: how many transports fly this plan together, aeroplanes (airdrop) and helicopters (land
    /// or airdrop). They form up behind a friendly field, fly in side by side and deliver together.
    /// </summary>
    private float DrawFlightRow(float x, float y)
    {
        bool enabled = GUI.enabled;
        GUI.Label(new Rect(x, y + 3f, 70f, 24f), new GUIContent("FLIGHT", "Transports launched on the same clicks. They form up behind a friendly airfield, fly in side by side and deliver together."), CommanderUiTheme.Header);
        int size = service.FlightSize;
        GUI.enabled = enabled && size > 1;
        if (GUI.Button(new Rect(x + 74f, y, 32f, 26f), new GUIContent("-", "One transport fewer."), CommanderUiTheme.Button))
        {
            service.FlightSize = size - 1;
        }

        GUI.enabled = enabled;
        GUI.Label(new Rect(x + 110f, y + 3f, 40f, 24f), $"x{size}", CommanderUiTheme.Header);
        GUI.enabled = enabled && size < CommanderSupplyHeliService.MaxFlightSize;
        if (GUI.Button(new Rect(x + 146f, y, 32f, 26f), new GUIContent("+", "One transport more, with the same load."), CommanderUiTheme.Button))
        {
            service.FlightSize = size + 1;
        }

        GUI.enabled = enabled;
        return y + 32f;
    }

    /// <summary>Step four. A WAIT field queues the run until a hangar there is free.</summary>
    private float DrawAirbaseSection(float y, float width)
    {
        y = CommanderUiTheme.DrawSection(new Rect(12f, y, width, 18f), "4  DEPARTURE AIRBASE");
        IReadOnlyList<CommanderSupplyHeliService.AirbaseOption> airbases = service.AirbaseOptions;
        Rect view = new(12f, y, width, Mathf.Clamp((airbases.Count * 40f) + 4f, 44f, 124f));
        float innerHeight = Mathf.Max(view.height, (airbases.Count * 40f) + 4f);
        airbaseScroll = GUI.BeginScrollView(view, airbaseScroll, new Rect(0f, 0f, view.width - 18f, innerHeight));
        for (int i = 0; i < airbases.Count; i++)
        {
            CommanderSupplyHeliService.AirbaseOption option = airbases[i];
            if (GUI.Button(
                new Rect(2f, 2f + (i * 40f), view.width - 24f, 34f),
                GetAirbaseLabel(option),
                ReferenceEquals(option.Airbase, service.SelectedAirbase) ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
            {
                service.SelectAirbase(i);
            }
        }

        GUI.EndScrollView();
        if (airbases.Count == 0)
        {
            string reason = service.HangarsBusy
                ? "Its hangars are busy: the last aircraft is still leaving."
                : "No friendly airfield can launch this aircraft.";
            GUI.Label(new Rect(20f, y + 8f, width - 16f, 22f), reason, CommanderUiTheme.MutedLabel);
        }

        return y + view.height + 4f;
    }

    /// <summary>The rescue launch: no point to click, it goes straight onto pilot-recovery duty. Air
    /// Command flies it, because rescue is an Air Command STANDBY sortie with the hook aboard.</summary>
    private float DrawRescueFooter(float y, float width, CommanderSupplyHeliService.CargoAircraftOption? aircraft, bool oldEnabled)
    {
        bool hook = aircraft != null && CarriesHook(aircraft.Definition);
        if (hook)
        {
            GUI.Label(new Rect(12f, y, width, 22f), GetCostLabel(aircraft!), CommanderUiTheme.Header);
            y += 24f;
        }

        CommanderAirCommandService? air = CommanderAirCommandService.Instance;
        string warning = !hook ? "No helicopter that can carry the sling hook."
            : service.SelectedAirbase == null ? "No departure airbase."
            : air == null ? "Air Command is not running on this mission."
            : string.Empty;
        if (warning.Length > 0)
        {
            GUI.Label(new Rect(12f, y, width, 22f), "! " + warning, CommanderUiTheme.WarningLabel);
            y += 24f;
        }

        string who = RescueRecovery switch
        {
            CommanderRecoveryService.RecoveryMode.Both => "ANY PILOT",
            CommanderRecoveryService.RecoveryMode.Team => "YOUR PILOTS",
            _ => "ENEMY PILOTS",
        };
        GUI.enabled = oldEnabled && warning.Length == 0;
        if (GUI.Button(new Rect(12f, y, width, 38f), $"LAUNCH RESCUE HELICOPTER: {who}", CommanderUiTheme.PrimaryButton))
        {
            air!.LaunchRescue(aircraft!.Definition, service.SelectedAirbase!, RescueRecovery);
        }

        GUI.enabled = oldEnabled;
        y += 42f;
        GUI.Label(
            new Rect(12f, y, width, 34f),
            air != null && air.StatusText.Length > 0 ? air.StatusText : "It flies to each downed pilot, winches him aboard and brings him to your nearest base.",
            CommanderUiTheme.MutedLabel);
        return y + 34f;
    }

    private float DrawFooter(float y, float width, CommanderSupplyHeliService.CargoAircraftOption? aircraft, bool oldEnabled, bool cargoPopupOpen)
    {
        if (aircraft != null)
        {
            float cargo = CommanderSupplyHeliService.GetSelectedCargoCost(aircraft) * CommanderEconomyService.TransportCostFactor(CommanderGameAccess.GetLocalHq());
            string cost = cargo > 0f ? $"{GetCostLabel(aircraft)}  |  CARGO  {CommanderEconomyService.FundsLabel(cargo)}" : GetCostLabel(aircraft);
            if ((aircraft.Rotary || service.AirdropDelivery) && service.FlightSize > 1)
            {
                cost += $"  |  EACH, x{service.FlightSize}";
            }

            CommanderUiTheme.FitLabel(new Rect(12f, y, width, 22f), cost, CommanderUiTheme.Header);
            y += 24f;
        }

        string warning = GetWarning(aircraft);
        if (warning.Length > 0)
        {
            GUI.Label(new Rect(12f, y, width, 22f), "! " + warning, CommanderUiTheme.WarningLabel);
            y += 24f;
        }

        bool awaiting = service.AwaitingTargetSelection;
        GUI.enabled = oldEnabled && !cargoPopupOpen && (awaiting || warning.Length == 0);
        string label = awaiting
            ? "CANCEL TARGET SELECTION"
            : aircraft != null && !aircraft.Rotary
                ? service.AirdropDelivery
                    ? (service.FlightSize > 1 ? $"LAUNCH {service.FlightSize}" : "LAUNCH")
                        + (service.PlanClicksNeeded > 1 ? $", THEN CLICK THE {service.PlanClicksNeeded} DROP POINTS" : ", THEN CLICK THE DROP POINT")
                    : "LAUNCH, THEN CLICK NEAR THE AIRFIELD"
                : (service.FlightSize > 1 ? $"LAUNCH {service.FlightSize}" : "LAUNCH")
                    + (service.AirdropDelivery ? ", THEN CLICK THE DROP POINT" : service.RopeDelivery ? ", THEN CLICK WHERE TO ROPE DOWN" : service.SelectedCarriesBoat ? ", THEN CLICK THE WATER" : ", THEN CLICK THE LANDING ZONE");
        if (GUI.Button(new Rect(12f, y, width, 38f), label, awaiting ? CommanderUiTheme.SelectedButton : CommanderUiTheme.PrimaryButton))
        {
            if (awaiting)
            {
                service.CancelTargetSelection();
            }
            else
            {
                service.BeginSelectedCargoRun();
            }
        }

        GUI.enabled = oldEnabled;
        y += 42f;
        GUI.Label(
            new Rect(12f, y, width, 34f),
            $"QUEUED {service.QueuedSpawnCount} | {(service.StatusText.Length > 0 ? service.StatusText : "Shift+click the point to send another run like it.")}",
            CommanderUiTheme.MutedLabel);
        return y + 34f;
    }

    private string GetWarning(CommanderSupplyHeliService.CargoAircraftOption? aircraft)
    {
        if (aircraft == null)
        {
            return "No transport aircraft available.";
        }

        if (!service.HasSelectedCargo)
        {
            return "Pick a load for at least one bay.";
        }

        // Loading a cargo bay after the squads takes cabin room away from them.
        if (CommanderSupplyHeliService.TryGetSelectedSeats(aircraft, out int taken, out int seats) && taken > 0 && taken > seats)
        {
            return $"The squads need {taken} seats and there are {seats}. Take some out.";
        }

        if (service.SelectedAirbase == null)
        {
            return service.HangarsBusy
                ? "Every hangar that takes it is busy. It opens once the last aircraft has taxied clear."
                : "No airfield you hold has a hangar for it.";
        }

        return string.Empty;
    }

    private void DrawCargoButton(Rect rect, int slotIndex, CommanderSupplyHeliService.CargoSlotOption slot, CommanderSupplyHeliService.CargoAircraftOption aircraft)
    {
        WeaponMount? boat = CommanderSupplyHeliService.FindBoatOption(aircraft, slot)?.SelectedMount;
        bool loaded = slot.SelectedChoice != null || boat != null;
        if (GUI.Button(rect, GUIContent.none, loaded ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
        {
            openCargoSlot = openCargoSlot == slotIndex ? -1 : slotIndex;
            dropdownScroll = Vector2.zero;
        }

        GUI.Label(new Rect(rect.x + 10f, rect.y + 4f, rect.width - 40f, 16f), slot.Label.ToUpperInvariant(), CommanderUiTheme.Caption);
        string load = slot.SelectedChoice != null ? CommanderSupplyHeliService.GetCargoChoiceLabel(slot.SelectedChoice)
            : boat != null ? CommanderAirCommandService.GetHardpointMountLabel(boat)
            : "Empty";
        CommanderUiTheme.FitLabel(
            new Rect(rect.x + 10f, rect.y + 20f, rect.width - 40f, 22f),
            load,
            loaded ? CommanderUiTheme.Label : CommanderUiTheme.MutedLabel);
        GUI.Label(new Rect(rect.xMax - 26f, rect.y + 13f, 20f, 20f), "v", CommanderUiTheme.MutedLabel);
    }

    /// <summary>
    /// The bay's cargo manager, drawn last so it sits over the page (everything under it is disabled
    /// while open). Laid out like the game's own: the floor with what is on it and the weight on the
    /// left, every unit the bay takes on the right with ADD (one more; the bracket says how many more
    /// fit) and FILL, and UNDO / CLEAR under the floor. Any mix of units can go in.
    /// </summary>
    private void DrawCargoDropdown(CommanderSupplyHeliService.CargoAircraftOption aircraft, Rect cargoArea)
    {
        if (openCargoSlot < 0 || openCargoSlot >= aircraft.CargoSlots.Count)
        {
            return;
        }

        CommanderSupplyHeliService.CargoSlotOption slot = aircraft.CargoSlots[openCargoSlot];
        Rect popup = new(cargoArea.x + 8f, cargoArea.y + 4f, cargoArea.width - 16f, 380f);
        GUI.Box(popup, string.Empty, CommanderUiTheme.Window);
        GUI.Label(new Rect(popup.x + 12f, popup.y + 8f, popup.width - 52f, 24f), slot.Label.ToUpperInvariant(), CommanderUiTheme.Header);
        if (GUI.Button(new Rect(popup.xMax - 34f, popup.y + 7f, 24f, 24f), "X", CommanderUiTheme.Button))
        {
            openCargoSlot = -1;
            return;
        }

        // Left: the floor, as the game draws it, to scale and as long as the panel allows.
        const float floorColumn = 170f;
        Rect column = new(popup.x + 10f, popup.y + 38f, floorColumn, popup.height - 48f);
        GUI.Box(column, string.Empty, CommanderUiTheme.Inset);
        Vector3 bay = slot.Limits.dimensions;
        float floorHeight = column.height - 112f;
        float scale = Mathf.Min((column.width - 24f) / Mathf.Max(bay.x, 0.1f), floorHeight / Mathf.Max(bay.z, 0.1f));
        Rect floor = new(column.center.x - (bay.x * scale * 0.5f), column.y + 10f, bay.x * scale, bay.z * scale);
        Color old = GUI.color;
        GUI.color = new Color(1f, 1f, 1f, 0.9f);
        DrawOutline(floor, 2f);
        GUI.color = new Color(0.55f, 0.8f, 0.65f, 0.85f);
        for (int i = 0; i < slot.Placed.Count; i++)
        {
            Rect at = slot.Placed[i];
            GUI.DrawTexture(new Rect(floor.x + (at.x * scale) + 1f, floor.y + (at.y * scale) + 1f, (at.width * scale) - 2f, (at.height * scale) - 2f), Texture2D.whiteTexture);
        }

        GUI.color = old;
        float below = column.yMax - 96f;
        CommanderUiTheme.FitLabel(
            new Rect(column.x + 8f, below, column.width - 16f, 20f),
            $"{slot.Mass / 1000f:0.#} t / {slot.Limits.massLimit / 1000f:0.#} t",
            CommanderUiTheme.Header);
        GUI.Label(new Rect(column.x + 8f, below + 20f, column.width - 16f, 18f), $"{slot.Manifest.Count} LOADED", CommanderUiTheme.Caption);
        float halfButton = (column.width - 22f) * 0.5f;
        bool oldEnabled = GUI.enabled;
        GUI.enabled = oldEnabled && (slot.Manifest.Count > 0 || CommanderSupplyHeliService.FindBoatOption(aircraft, slot)?.SelectedMount != null);
        if (GUI.Button(new Rect(column.x + 8f, column.yMax - 66f, halfButton, 26f), new GUIContent("UNDO", "Take the last one added back out."), CommanderUiTheme.Button))
        {
            ClearBoat(aircraft, slot);
            service.RemoveLastCargo(openCargoSlot);
        }

        if (GUI.Button(new Rect(column.x + 14f + halfButton, column.yMax - 66f, halfButton, 26f), new GUIContent("CLEAR", "Empty this bay."), CommanderUiTheme.DangerButton))
        {
            ClearBoat(aircraft, slot);
            service.SelectCargoMount(openCargoSlot, -1);
        }

        GUI.enabled = oldEnabled;
        if (GUI.Button(new Rect(column.x + 8f, column.yMax - 34f, column.width - 16f, 26f), "DONE", CommanderUiTheme.PrimaryButton))
        {
            openCargoSlot = -1;
            return;
        }

        // Right: every unit this bay takes.
        Rect view = new(column.xMax + 8f, column.y, popup.xMax - column.xMax - 18f, column.height);
        const float rowHeight = 34f;
        CommanderAirCommandService.AirHardpointGroup? boats = CommanderSupplyHeliService.FindBoatOption(aircraft, slot);
        int boatRows = boats?.Mounts.Count ?? 0;
        Rect inner = new(0f, 0f, view.width - 20f, Mathf.Max(view.height, ((slot.Choices.Count + boatRows) * rowHeight) + 4f));
        dropdownScroll = GUI.BeginScrollView(view, dropdownScroll, inner);

        // A boat first: it fills the bay by itself, so it is picked or not instead of added.
        for (int i = 0; i < boatRows; i++)
        {
            WeaponMount mount = boats!.Mounts[i];
            bool picked = ReferenceEquals(boats.SelectedMount, mount);
            Rect row = new(4f, 2f + (i * rowHeight), inner.width - 8f, rowHeight - 4f);
            GUI.Box(row, string.Empty, CommanderUiTheme.Panel);
            CommanderUiTheme.FitLabel(
                new Rect(row.x + 8f, row.y + 4f, row.width - 172f, 22f),
                CommanderAirCommandService.GetHardpointMountLabel(mount) + "  [WATER]",
                CommanderUiTheme.Label);
            if (GUI.Button(
                new Rect(row.xMax - 160f, row.y + 2f, 156f, row.height - 4f),
                new GUIContent(picked ? "REMOVE" : "LOAD", "A boat takes the whole aircraft: every other load is cleared. It is launched on the water you click."),
                picked ? CommanderUiTheme.SelectedButton : CommanderUiTheme.Button))
            {
                service.SelectEquipment(boats, picked ? -1 : i);
            }
        }

        for (int i = 0; i < slot.Choices.Count; i++)
        {
            UnitDefinition unit = slot.Choices[i].Unit;
            bool locked = CommanderSupplyHeliService.IsCargoHeld(CommanderGameAccess.GetLocalHq(), unit, out string heldLabel, out string heldReason);
            int more = locked ? 0 : slot.CountMoreFit(unit);
            Rect row = new(4f, 2f + ((i + boatRows) * rowHeight), inner.width - 8f, rowHeight - 4f);
            GUI.Box(row, string.Empty, CommanderUiTheme.Panel);
            CommanderUiTheme.FitLabel(
                new Rect(row.x + 8f, row.y + 4f, row.width - 172f, 22f),
                CommanderSupplyHeliService.GetCargoUnitLabel(unit),
                more > 0 ? CommanderUiTheme.Label : CommanderUiTheme.MutedLabel);
            GUIContent addLabel = locked
                ? new GUIContent(heldLabel, heldReason)
                : new GUIContent($"ADD [{more}]", "Add one. The number is how many more of these still fit.");
            GUI.enabled = oldEnabled && more > 0;
            if (GUI.Button(
                new Rect(row.xMax - 160f, row.y + 2f, 84f, row.height - 4f),
                addLabel,
                CommanderUiTheme.Button))
            {
                service.AddCargo(openCargoSlot, unit, 1);
            }

            if (GUI.Button(
                new Rect(row.xMax - 72f, row.y + 2f, 68f, row.height - 4f),
                new GUIContent("FILL", "Add as many as still fit."),
                CommanderUiTheme.Button))
            {
                service.AddCargo(openCargoSlot, unit, more);
            }

            GUI.enabled = oldEnabled;
        }

        GUI.EndScrollView();
    }

    /// <summary>Numbered slots drawn as one list.</summary>
    private sealed class SlotBank
    {
        internal SlotBank(string label)
        {
            Label = label;
        }

        internal string Label { get; }

        internal List<CommanderAirCommandService.AirHardpointGroup> Slots { get; } = new();

        internal List<WeaponMount> Stores { get; } = new();

        internal List<string> StoreLabels { get; } = new();
    }
}
