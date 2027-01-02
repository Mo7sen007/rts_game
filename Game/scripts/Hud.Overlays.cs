using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

public sealed partial class Hud
{
    // ---------------------------------------------------------------- alerts

    private void BuildAlertPill()
    {
        _alertPill = new PanelContainer
        {
            Name = "AlertPill",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        AddChild(_alertPill);
        _alertPill.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        _alertPill.OffsetLeft = -14;
        _alertPill.OffsetRight = -14;
        _alertPill.OffsetTop = 54;
        _alertPill.OffsetBottom = 54;
        _alertPill.GrowHorizontal = Control.GrowDirection.Begin;
        _alertPill.GrowVertical = Control.GrowDirection.End;
        _alertPill.AddThemeStyleboxOverride(
            "panel",
            Box(new Color(0.07f, 0.055f, 0.05f, 0.94f), new Color(TokenArt.Danger.R, TokenArt.Danger.G, TokenArt.Danger.B, 0.65f), 1, 8, 10, 5));
        IgnoreMouse(_alertPill);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        _alertPill.AddChild(row);

        _alertKindLabel = MakeLabel("ALERT", 11, TokenArt.Danger);
        row.AddChild(_alertKindLabel);

        _alertLabel = MakeLabel(string.Empty, 12, Parchment);
        row.AddChild(_alertLabel);

        row.AddChild(MakeLabel("[G] jump", 11, Muted));
    }

    public void SetAlert(Alert? alert)
    {
        int id = alert?.Id ?? 0;
        if (id == _lastAlertId) return;
        _lastAlertId = id;

        if (alert is null)
        {
            _alertPill.Visible = false;
            return;
        }

        Color color = AlertColor(alert.Kind);
        _alertKindLabel.Text = alert.Kind switch
        {
            AlertKind.RoadDestroyed => "ROAD",
            AlertKind.RoadCaptured => "ROAD",
            AlertKind.BuildingCaptured => "CAPTURE",
            AlertKind.ShipmentBlocked => "SHIPMENT",
            AlertKind.StockLow => "STOCK",
            AlertKind.ArmyHungry => "HUNGER",
            _ => "ALERT",
        };
        _alertKindLabel.AddThemeColorOverride("font_color", color);
        _alertLabel.Text = alert.Text;
        _alertPill.AddThemeStyleboxOverride(
            "panel",
            Box(new Color(0.07f, 0.055f, 0.05f, 0.94f), new Color(color.R, color.G, color.B, 0.65f), 1, 8, 10, 5));
        _alertPill.Visible = true;
    }

    private static Color AlertColor(AlertKind kind) => kind switch
    {
        AlertKind.RoadDestroyed => TokenArt.Danger,
        AlertKind.RoadCaptured => TokenArt.Danger,
        AlertKind.BuildingCaptured => TokenArt.Danger,
        AlertKind.ShipmentBlocked => TokenArt.Warning,
        AlertKind.StockLow => TokenArt.Gold,
        AlertKind.ArmyHungry => TokenArt.Danger,
        _ => Parchment,
    };

    /// <summary>Builds the 1x/2x/3x buttons from balance-driven multipliers.</summary>
    public void ConfigureClock(IReadOnlyList<int> speedMultipliers)
    {
        foreach (Button old in _speedButtons)
            old.QueueFree();
        _speedButtons.Clear();
        _speedButtonGroup = new ButtonGroup();

        for (int i = 0; i < speedMultipliers.Count; i++)
        {
            int index = i;
            Button button = MakeButton($"{speedMultipliers[i]}\u00d7", 40);
            button.ToggleMode = true;
            button.ButtonGroup = _speedButtonGroup;
            button.Pressed += () => SpeedSelected?.Invoke(index);
            _speedGroup.AddChild(button);
            _speedButtons.Add(button);
        }

        _hasClockState = false;
    }

    public void SetClockState(bool paused, int speedIndex)
    {
        if (_hasClockState && paused == _lastPaused && speedIndex == _lastSpeedIndex) return;
        _hasClockState = true;
        _lastPaused = paused;
        _lastSpeedIndex = speedIndex;

        _pauseButton.Text = paused ? "Resume" : "Pause";
        if (_pauseButton.ButtonPressed != paused)
            _pauseButton.ButtonPressed = paused;
        for (int i = 0; i < _speedButtons.Count; i++)
        {
            bool active = i == speedIndex;
            if (_speedButtons[i].ButtonPressed != active)
                _speedButtons[i].ButtonPressed = active;
        }
    }

    public void SetResources(int timber, int food, int iron)
    {
        string timberText = timber.ToString();
        if (_timberValue.Text != timberText)
            _timberValue.Text = timberText;

        string foodText = food.ToString();
        if (_foodValue.Text != foodText)
            _foodValue.Text = foodText;

        string ironText = iron.ToString();
        if (_ironValue.Text != ironText)
            _ironValue.Text = ironText;
    }

    // ---------------------------------------------------------------- toolbar

    private void BuildToolbar()
    {
        _toolbarWrap = new CenterContainer
        {
            Name = "ToolbarWrap",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        AddChild(_toolbarWrap);
        _toolbarWrap.SetAnchorsPreset(Control.LayoutPreset.BottomWide);
        _toolbarWrap.OffsetTop = -14;
        _toolbarWrap.OffsetBottom = -14;
        _toolbarWrap.GrowVertical = Control.GrowDirection.Begin;

        _toolbar = new PanelContainer
        {
            Name = "Toolbar",
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _toolbar.AddThemeStyleboxOverride("panel", Box(PanelBg, PanelBorder, 1, 10, 8, 7));
        _toolbarWrap.AddChild(_toolbar);

        _toolbarRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _toolbarRow.AddThemeConstantOverride("separation", 6);
        _toolbar.AddChild(_toolbarRow);
    }

    public void ConfigureToolbar(IReadOnlyList<ToolbarItemSpec> specs)
    {
        foreach (Node child in _toolbarRow.GetChildren())
        {
            _toolbarRow.RemoveChild(child);
            child.QueueFree();
        }
        _toolbarItems.Clear();

        // Compact icon buttons grouped into Supply / Economy / Military.
        string[] groupOrder = { "Supply", "Economy", "Military" };
        var groupRows = new Dictionary<string, HBoxContainer>();
        bool firstGroup = true;
        foreach (string group in groupOrder)
        {
            bool hasAny = false;
            foreach (ToolbarItemSpec spec in specs)
                if (spec.Group == group) { hasAny = true; break; }
            if (!hasAny) continue;

            if (!firstGroup)
            {
                var separator = new ColorRect
                {
                    Color = new Color(1f, 1f, 1f, 0.14f),
                    CustomMinimumSize = new Vector2(1f, 38f),
                    SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                };
                _toolbarRow.AddChild(separator);
            }
            firstGroup = false;

            var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            column.AddThemeConstantOverride("separation", 1);
            _toolbarRow.AddChild(column);

            Label caption = MakeLabel(group.ToUpperInvariant(), 9, Muted);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            column.AddChild(caption);

            var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            row.AddThemeConstantOverride("separation", 4);
            column.AddChild(row);
            groupRows[group] = row;
        }

        for (int i = 0; i < specs.Count; i++)
        {
            ToolbarItemSpec spec = specs[i];
            ToolbarItem item = MakeToolbarItem(i, spec);
            _toolbarItems.Add(item);
            if (groupRows.TryGetValue(spec.Group, out HBoxContainer? row))
                row.AddChild(item.Button);
            else
                _toolbarRow.AddChild(item.Button);
        }
    }

    private ToolbarItem MakeToolbarItem(int index, ToolbarItemSpec spec)
    {
        var item = new ToolbarItem
        {
            Key = spec.Key,
            Name = spec.Name,
            HotkeyText = spec.Hotkey,
            CostText = spec.CostText,
        };

        var button = new Button
        {
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(46, 38),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        item.Button = button;
        item.NormalStyle = Box(new Color(1f, 1f, 1f, 0.035f), new Color(1f, 1f, 1f, 0.13f), 1, 7, 0, 0);
        item.HoverStyle = Box(new Color(1f, 1f, 1f, 0.10f), new Color(1f, 1f, 1f, 0.30f), 1, 7, 0, 0);
        item.ActiveStyle = Box(new Color(0.95f, 0.81f, 0.42f, 0.16f), Accent, 2, 7, 0, 0);
        button.AddThemeStyleboxOverride("normal", item.NormalStyle);
        button.AddThemeStyleboxOverride("hover", item.HoverStyle);
        button.AddThemeStyleboxOverride("pressed", item.HoverStyle);
        button.AddThemeStyleboxOverride("hover_pressed", item.HoverStyle);
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        button.Pressed += () => ToolbarSelected?.Invoke(index);

        item.Icon = new ToolIcon { ToolKey = spec.Key };
        item.Icon.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        item.Icon.OffsetLeft = 4;
        item.Icon.OffsetRight = -4;
        item.Icon.OffsetTop = 3;
        item.Icon.OffsetBottom = -2;
        button.AddChild(item.Icon);

        item.Hotkey = MakeLabel(spec.Hotkey, 9, Accent);
        item.Hotkey.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        item.Hotkey.OffsetLeft = 5;
        item.Hotkey.OffsetTop = 1;
        item.Hotkey.OffsetRight = 16;
        item.Hotkey.OffsetBottom = 14;
        button.AddChild(item.Hotkey);

        UpdateToolbarTooltip(item);
        return item;
    }

    private static void UpdateToolbarTooltip(ToolbarItem item)
    {
        string text = $"{item.Name}  [{item.HotkeyText}]\n{item.CostText}";
        if (!string.IsNullOrEmpty(item.ReasonText))
            text += "\n" + item.ReasonText;
        if (item.TooltipCache == text) return;
        item.TooltipCache = text;
        item.Button.TooltipText = text;
    }

    public void SetActiveTool(string? key)
    {
        _activeToolKey = key;
    }

    /// <summary>
    /// Updates one toolbar slot. Greyed slots show the reason they cannot be
    /// used; active slots get the accent border.
    /// </summary>
    public void SetToolbarItem(int index, bool enabled, string reasonText, bool reasonIsWarning)
    {
        if (index < 0 || index >= _toolbarItems.Count) return;
        ToolbarItem item = _toolbarItems[index];
        bool active = _activeToolKey == item.Key;

        if (item.Initialized &&
            item.Enabled == enabled &&
            item.Active == active &&
            item.ReasonText == reasonText &&
            item.ReasonIsWarning == reasonIsWarning)
            return;

        item.Initialized = true;
        item.Enabled = enabled;
        item.Active = active;
        item.ReasonText = reasonText;
        item.ReasonIsWarning = reasonIsWarning;

        StyleBoxFlat resting = active ? item.ActiveStyle : item.NormalStyle;
        StyleBoxFlat hovered = active ? item.ActiveStyle : item.HoverStyle;
        item.Button.AddThemeStyleboxOverride("normal", resting);
        item.Button.AddThemeStyleboxOverride("hover", hovered);
        item.Button.AddThemeStyleboxOverride("pressed", hovered);
        item.Button.AddThemeStyleboxOverride("hover_pressed", hovered);

        item.Icon.Enabled = enabled;
        item.Icon.Active = active;
        item.Hotkey.AddThemeColorOverride("font_color", enabled || active ? Accent : Dim);
        UpdateToolbarTooltip(item);
    }

    // ---------------------------------------------------------------- tooltip

    private void BuildTooltip()
    {
        _tooltip = new PanelContainer
        {
            Name = "Tooltip",
            Visible = false,
        };
        _tooltip.AddThemeStyleboxOverride(
            "panel",
            Box(new Color(0.045f, 0.058f, 0.065f, 0.95f), new Color(0.60f, 0.62f, 0.54f, 0.55f), 1, 6, 10, 8));
        AddChild(_tooltip);
        _tooltip.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        IgnoreMouse(_tooltip);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 3);
        _tooltip.AddChild(vbox);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 7);
        vbox.AddChild(header);

        _tooltipSwatch = new ColorRect
        {
            Color = Color.FromHtml("444444"),
            CustomMinimumSize = new Vector2(12, 12),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        header.AddChild(_tooltipSwatch);

        _tooltipTitle = MakeLabel(string.Empty, 15, Parchment);
        header.AddChild(_tooltipTitle);

        _tooltipBody = MakeLabel(string.Empty, 12, Body);
        _tooltipBody.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _tooltipBody.CustomMinimumSize = new Vector2(300, 0);
        vbox.AddChild(_tooltipBody);
    }

    public void SetTooltip(string title, string body, Color swatch)
    {
        _tooltipTitle.Text = title;
        _tooltipBody.Text = body;
        _tooltipSwatch.Color = swatch;
        _tooltip.Visible = true;
        _tooltip.ResetSize();
    }

    public void HideTooltip()
    {
        _tooltip.Visible = false;
    }

    /// <summary>Keeps the tooltip near the cursor and inside the window.</summary>
    public void MoveTooltip(Vector2 mousePosition)
    {
        if (!_tooltip.Visible) return;

        Vector2 viewport = GetViewport().GetVisibleRect().Size;
        Vector2 size = _tooltip.Size;
        if (size.X <= 0f || size.Y <= 0f) size = _tooltip.GetCombinedMinimumSize();

        float x = mousePosition.X + 18f;
        float y = mousePosition.Y + 22f;
        if (x + size.X > viewport.X - 8f) x = mousePosition.X - size.X - 14f;
        if (y + size.Y > viewport.Y - 8f) y = mousePosition.Y - size.Y - 14f;
        x = Mathf.Clamp(x, 8f, Mathf.Max(8f, viewport.X - size.X - 8f));
        y = Mathf.Clamp(y, 8f, Mathf.Max(8f, viewport.Y - size.Y - 8f));
        _tooltip.Position = new Vector2(x, y);
    }


    // ----------------------------------------------------------- notice pill

    private void BuildNotice()
    {
        var wrap = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        AddChild(wrap);
        wrap.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        wrap.OffsetTop = 54;
        wrap.OffsetBottom = 54;
        wrap.GrowVertical = Control.GrowDirection.End;

        _noticePill = new PanelContainer { Visible = false };
        _noticePill.AddThemeStyleboxOverride(
            "panel",
            Box(new Color(0.050f, 0.066f, 0.073f, 0.90f), new Color(1f, 1f, 1f, 0.12f), 1, 12, 14, 5));
        wrap.AddChild(_noticePill);
        IgnoreMouse(wrap);

        _noticeLabel = MakeLabel(string.Empty, 13, Parchment);
        _noticePill.AddChild(_noticeLabel);
    }

    public void SetNotice(string text, Color color)
    {
        _noticeLabel.Text = text;
        _noticePill.Visible = text.Length > 0;
        if (text.Length > 0)
            _noticeLabel.AddThemeColorOverride("font_color", color);
    }

    // ------------------------------------------------------------- overlays

    private void BuildHelpPanel()
    {
        _helpPanel = new PanelContainer
        {
            Name = "HelpPanel",
            Visible = false,
        };
        _helpPanel.AddThemeStyleboxOverride(
            "panel",
            Box(new Color(0.040f, 0.052f, 0.060f, 0.94f), new Color(0.62f, 0.55f, 0.34f, 0.65f), 1, 10, 24, 18));
        AddChild(_helpPanel);
        _helpPanel.SetAnchorsPreset(Control.LayoutPreset.Center);
        _helpPanel.GrowHorizontal = Control.GrowDirection.Both;
        _helpPanel.GrowVertical = Control.GrowDirection.Both;
        IgnoreMouse(_helpPanel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);
        _helpPanel.AddChild(vbox);

        vbox.AddChild(MakeLabel("CONTROLS", 20, Parchment));
        vbox.AddChild(MakeLabel("Press H to close this overlay", 11, Muted));
        vbox.AddChild(new HSeparator());

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 22);
        grid.AddThemeConstantOverride("v_separation", 5);
        vbox.AddChild(grid);

        (string Key, string Action)[] rows =
        {
            ("WASD / arrows", "Pan the camera"),
            ("Middle-drag", "Pan the camera"),
            ("Mouse wheel", "Zoom toward the cursor"),
            ("Home", "Fit the whole map on screen"),
            ("Left-click / drag", "Select squads or buildings (Shift adds or toggles)"),
            ("Right-click", "Move selected squads (hold fire); right-click an enemy squad to focus, an enemy building to attack"),
            ("Ctrl + right-click", "Attack-move: stop and fight enemies on the way, then continue"),
            ("F6", "Option: slow the game to 1\u00d7 for a few seconds when a battle starts"),
            ("F7", "Show or hide attack range rings for selected and hovered squads"),
            ("Click building / route", "Inspect it; towns open the recruit/rally card"),
            ("Capital / Town card", "Recruit pikemen, cavalry, archers and catapults; cancel the last order"),
            ("Set rally point", "Capital/Town card button, then click a passable hex"),
            ("R", "Retreat selected squads to the nearest friendly building"),
            ("Battle banner", "Hover it to see why one side is winning"),
            ("1 \u2013 9", "Toolbar: Supply (Warehouse, Depot, Drop point, Road, Route), Economy (Farm, Logging post, Iron Mine), Military (Siege Workshop)"),
            ("Farm (7)", "Place on grass with a hex between farms/logging posts; needs a shipment route"),
            ("Logging post (8)", "Place in forest with a hex between farms/logging posts; needs a shipment route"),
            ("Iron Mine (9)", "Build on a neutral iron vein in a contested region; iron is hauled by wagons"),
            ("Road tool (4)", "Drag along hex edges to build or repair roads"),
            ("Route tool (5)", "Click a source, then a destination; drag on the map for waypoints"),
            ("Siege Workshop (6)", "Unlocks catapult recruiting; requires a completed Warehouse"),
            ("Right-click (draft)", "Remove the last waypoint; with none, cancel the draft"),
            ("Enter (draft)", "Confirm the shipment"),
            ("Shift + drag / click", "Build several roads or buildings in a row"),
            ("B / Esc", "Toggle the last building tool / cancel the current mode"),
            ("U", "Upgrade the hovered camp, depot or warehouse (warehouse → town)"),
            ("G", "Jump the camera to the latest alert"),
            ("Space", "Pause or resume (orders work while paused)"),
            ("- / =", "Speed down / up (1\u00d7 2\u00d7 3\u00d7, resumes if paused)"),
            ("Tab", "Show or hide the supply fields"),
            ("C / V", "Combine selected squads into one moving group / split them apart"),
            ("X", "Destroy the hovered road while a selected squad stands on it"),
            ("Occupy a building", "Stand on an enemy building for 60 s to capture it; capturing a capital wins"),
            ("Occupy a road", "Standing on an enemy road captures it instead of destroying it"),
            ("H / F3", "Toggle this help / the debug overlay"),
        };

        foreach ((string key, string action) in rows)
        {
            Label keyLabel = MakeLabel(key, 13, KeyColor);
            keyLabel.CustomMinimumSize = new Vector2(150, 0);
            grid.AddChild(keyLabel);
            grid.AddChild(MakeLabel(action, 13, Body));
        }

        vbox.AddChild(new HSeparator());
        vbox.AddChild(MakeLabel(
            "Hover a bottom-toolbar icon for its cost and hotkey; greyed icons explain why\n" +
            "they cannot be used. Shipments link buildings only while an incoming route from a town\n" +
            "or warehouse is unblocked. Your own unconnected buildings show a small route icon.\n" +
            "C combines selected squads into one moving group, V splits them apart.\n" +
            "Press G to jump to the latest alert.",
            11, Muted));
    }

    private void BuildDebugPanel()
    {
        _debugPanel = new PanelContainer
        {
            Name = "DebugPanel",
            Visible = false,
        };
        _debugPanel.AddThemeStyleboxOverride(
            "panel",
            Box(new Color(0.030f, 0.040f, 0.046f, 0.88f), new Color(1f, 1f, 1f, 0.10f), 1, 5, 10, 6));
        AddChild(_debugPanel);
        _debugPanel.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        _debugPanel.OffsetLeft = 12;
        _debugPanel.OffsetTop = 12;
        IgnoreMouse(_debugPanel);

        _debugLabel = MakeLabel(string.Empty, 12, Color.FromHtml("a9c0b4"));
        _debugPanel.AddChild(_debugLabel);
    }

    public bool ToggleHelp()
    {
        _helpVisible = !_helpVisible;
        _helpPanel.Visible = _helpVisible;
        return _helpVisible;
    }

    public void SetHelpVisible(bool visible)
    {
        _helpVisible = visible;
        _helpPanel.Visible = visible;
    }

    public bool ToggleDebug()
    {
        _debugVisible = !_debugVisible;
        _debugPanel.Visible = _debugVisible;
        return _debugVisible;
    }

    public void SetDebugVisible(bool visible)
    {
        _debugVisible = visible;
        _debugPanel.Visible = visible;
    }

    public void SetDebugText(string text)
    {
        if (!_debugVisible || text == _lastDebugText) return;
        _lastDebugText = text;
        _debugLabel.Text = text;
    }

    // ------------------------------------------------------------- fatal

    private void BuildFatalOverlay()
    {
        _fatalOverlay = new Control
        {
            Name = "FatalOverlay",
            Visible = false,
        };
        AddChild(_fatalOverlay);
        _fatalOverlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var background = new ColorRect
        {
            Color = new Color(0.035f, 0.043f, 0.047f, 1f),
        };
        _fatalOverlay.AddChild(background);
        background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var center = new CenterContainer();
        _fatalOverlay.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        _fatalLabel = MakeLabel(string.Empty, 17, Color.FromHtml("e3b0a4"));
        _fatalLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _fatalLabel.CustomMinimumSize = new Vector2(900, 0);
        _fatalLabel.HorizontalAlignment = HorizontalAlignment.Center;
        center.AddChild(_fatalLabel);
    }

    public void ShowFatal(string message)
    {
        _fatalLabel.Text = message;
        _fatalOverlay.Visible = true;
    }

    // ------------------------------------------------------------- helpers

    /// <summary>True when the pointer is over a HUD element that takes clicks.</summary>
    public bool IsPointerOverHud(Vector2 screenPosition)
    {
        if (_topBar.Visible && _topBar.GetGlobalRect().HasPoint(screenPosition)) return true;
        if (_toolbar.Visible && _toolbar.GetGlobalRect().HasPoint(screenPosition)) return true;
        if (_selectionCard.Visible && _selectionCard.GetGlobalRect().HasPoint(screenPosition)) return true;
        if (_townCard.Visible && _townCard.GetGlobalRect().HasPoint(screenPosition)) return true;
        if (_draftPanel.Visible && _draftPanel.GetGlobalRect().HasPoint(screenPosition)) return true;
        if (_shipmentCard.Visible && _shipmentCard.GetGlobalRect().HasPoint(screenPosition)) return true;
        return false;
    }

    private Button MakeSmallButton(string text, Action onPressed, float minWidth = 30)
    {
        Button button = MakeButton(text, minWidth);
        button.CustomMinimumSize = new Vector2(minWidth, 28);
        button.Pressed += onPressed;
        return button;
    }

    private static ColorRect MakeSeparator() => new()
    {
        Color = new Color(1f, 1f, 1f, 0.14f),
        CustomMinimumSize = new Vector2(1, 18),
        SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    private Button MakeButton(string text, float minWidth)
    {
        var button = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(minWidth, 26),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        button.AddThemeFontSizeOverride("font_size", 13);
        button.AddThemeColorOverride("font_color", Body);
        button.AddThemeColorOverride("font_hover_color", Parchment);
        button.AddThemeColorOverride("font_pressed_color", AccentInk);
        button.AddThemeColorOverride("font_hover_pressed_color", AccentInk);
        button.AddThemeColorOverride("font_focus_color", Body);
        button.AddThemeColorOverride("font_disabled_color", Dim);
        button.AddThemeStyleboxOverride("normal", Box(new Color(1f, 1f, 1f, 0.04f), new Color(1f, 1f, 1f, 0.16f), 1, 5, 8, 2));
        button.AddThemeStyleboxOverride("hover", Box(new Color(1f, 1f, 1f, 0.13f), new Color(1f, 1f, 1f, 0.34f), 1, 5, 8, 2));
        button.AddThemeStyleboxOverride("pressed", Box(Accent, Accent.Lightened(0.2f), 1, 5, 8, 2));
        button.AddThemeStyleboxOverride("hover_pressed", Box(Accent.Lightened(0.08f), Accent, 1, 5, 8, 2));
        button.AddThemeStyleboxOverride("disabled", Box(new Color(1f, 1f, 1f, 0.02f), new Color(1f, 1f, 1f, 0.07f), 1, 5, 8, 2));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        return button;
    }

    private static StyleBoxFlat Box(
        Color bg,
        Color border,
        int borderWidth,
        int radius,
        int marginH,
        int marginV)
    {
        return new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            ContentMarginLeft = marginH,
            ContentMarginTop = marginV,
            ContentMarginRight = marginH,
            ContentMarginBottom = marginV,
        };
    }

    private static Label MakeLabel(string text, int fontSize, Color color)
    {
        var label = new Label
        {
            Text = text,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static void IgnoreMouse(Node node)
    {
        if (node is Control control)
            control.MouseFilter = Control.MouseFilterEnum.Ignore;

        foreach (Node child in node.GetChildren())
            IgnoreMouse(child);
    }
}
