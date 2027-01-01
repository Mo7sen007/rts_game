using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>One slot of the bottom toolbar, built from balance data.</summary>
public sealed record ToolbarItemSpec(
    string Key, string Hotkey, string Name, string CostText, string Group = "Supply");

/// <summary>Content of the selection card when a building is selected.</summary>
public sealed record BuildingCardModel(
    string Title,
    string Subtitle,
    float StockFraction,
    string? ProgressLabel,
    float ProgressFraction,
    Color ProgressColor,
    string Notes,
    string? ActionText,
    bool ActionEnabled,
    string? ActionReason);

/// <summary>One recruiting button on the town card.</summary>
public sealed record RecruitButtonModel(
    SquadType Type,
    string Text,
    bool Enabled,
    string Reason);

/// <summary>Content of the town card: recruiting, queue, rally point and army cap.</summary>
public sealed record TownCardModel(
    string Title,
    string Subtitle,
    string ArmyText,
    string? ProgressLabel,
    float ProgressFraction,
    IReadOnlyList<RecruitButtonModel> Buttons,
    string QueueText,
    bool CanCancel,
    string RallyText,
    bool HasRally);

/// <summary>Content of the route draft panel (new shipment or waypoint edit).</summary>
public sealed record RouteDraftModel(
    string Title,
    string RouteText,
    string StatsText,
    int Wagons,
    bool CanDecreaseWagons,
    bool CanIncreaseWagons,
    string PriorityText,
    string CutPolicyText,
    string Hint,
    string? Error,
    string ConfirmText,
    bool CanConfirm);

/// <summary>Content of the shipment card shown when a route is selected.</summary>
public sealed record ShipmentCardModel(
    string Title,
    string Name,
    string RouteText,
    string StatusText,
    Color StatusColor,
    bool Editable,
    int WagonCount,
    bool CanDecreaseWagons,
    bool CanIncreaseWagons,
    string PriorityText,
    string CutPolicyText,
    string PauseText);

/// <summary>
/// Code-built HUD. A slim top bar (timber, food, wagons, pause, speed), a hover
/// tooltip near the cursor, a bottom toolbar, a selection card (squad/building),
/// a shipment card and route draft panel, an alert banner, a notice pill, and
/// H / F3 overlays. No imported assets.
/// </summary>
public sealed partial class Hud : CanvasLayer
{
    private static readonly Color Parchment = Color.FromHtml("e7d9b7");
    private static readonly Color Muted = Color.FromHtml("8b978f");
    private static readonly Color Body = Color.FromHtml("cbd2c9");
    private static readonly Color Dim = Color.FromHtml("6d7a76");
    private static readonly Color NoticeColor = Color.FromHtml("e3b0a4");
    private static readonly Color WarningText = Color.FromHtml("e0a35e");
    private static readonly Color PanelBg = new(0.050f, 0.066f, 0.073f, 0.93f);
    private static readonly Color PanelBorder = new(0.42f, 0.50f, 0.52f, 0.55f);
    private static readonly Color Accent = Color.FromHtml("f2cf6b");
    private static readonly Color AccentInk = Color.FromHtml("12181b");
    private static readonly Color KeyColor = Color.FromHtml("f2cf6b");

    public event Action? PausePressed;
    public event Action<int>? SpeedSelected;
    public event Action<int>? ToolbarSelected;
    public event Action? SelectionActionPressed;
    public event Action? RetreatPressed;
    public event Action<SquadType>? RecruitPressed;
    public event Action? RallyPressed;
    public event Action? CancelRecruitPressed;
    public event Action? RestartPressed;
    public event Action? BuyWagonPressed;
    public event Action<string>? DraftAction;
    public event Action<string>? ShipmentAction;

    // ---- top bar
    private CenterContainer _topBarWrap = null!;
    private PanelContainer _topBar = null!;
    private Label _timberValue = null!;
    private Label _foodValue = null!;
    private Label _ironValue = null!;
    private Label _wagonValue = null!;
    private Label _squadValue = null!;
    private Button _buyWagonButton = null!;
    private bool? _buyWagonAffordable;
    private Button _pauseButton = null!;
    private Label _netLabel = null!;
    private HBoxContainer _speedGroup = null!;
    private ButtonGroup _speedButtonGroup = new();
    private readonly List<Button> _speedButtons = new();

    // ---- alert banner
    private PanelContainer _alertPill = null!;
    private PanelContainer _capturePanel = null!;
    private Label _captureLabel = null!;
    private ProgressBar _captureBar = null!;
    private PanelContainer _victoryPanel = null!;
    private Label _victoryLabel = null!;
    private Label _alertKindLabel = null!;
    private Label _alertLabel = null!;
    private int _lastAlertId = -1;

    // ---- route draft panel
    private PanelContainer _draftPanel = null!;
    private Label _draftTitle = null!;
    private Label _draftRoute = null!;
    private Label _draftStats = null!;
    private Button _draftMinusButton = null!;
    private Button _draftPlusButton = null!;
    private Label _draftWagonValue = null!;
    private Button _draftPriorityButton = null!;
    private Button _draftPolicyButton = null!;
    private Label _draftHint = null!;
    private Label _draftError = null!;
    private Button _draftConfirmButton = null!;
    private bool? _draftConfirmEnabled;

    // ---- shipment card
    private PanelContainer _shipmentCard = null!;
    private Label _shipTitle = null!;
    private Label _shipName = null!;
    private Label _shipRoute = null!;
    private Label _shipStatus = null!;
    private VBoxContainer _shipControls = null!;
    private Label _shipReadOnlyHint = null!;
    private Button _shipMinusButton = null!;
    private Button _shipPlusButton = null!;
    private Label _shipWagonValue = null!;
    private Button _shipPriorityButton = null!;
    private Button _shipPolicyButton = null!;
    private Button _shipPauseButton = null!;
    private Button _shipEditButton = null!;
    private Button _shipDeleteButton = null!;

    // ---- toolbar
    private CenterContainer _toolbarWrap = null!;
    private PanelContainer _toolbar = null!;
    private HBoxContainer _toolbarRow = null!;
    private readonly List<ToolbarItem> _toolbarItems = new();
    private string? _activeToolKey;

    // ---- tooltip
    private PanelContainer _tooltip = null!;
    private Label _tooltipTitle = null!;
    private Label _tooltipBody = null!;
    private ColorRect _tooltipSwatch = null!;

    // ---- selection card
    private PanelContainer _selectionCard = null!;    private Label _selectionTitle = null!;
    private Label _selectionBody = null!;
    private ProgressBar _cardStockBar = null!;
    private Label _cardProgressLabel = null!;
    private ProgressBar _cardProgressBar = null!;
    private Label _cardNotes = null!;
    private Button _cardActionButton = null!;
    private Button? _cardRetreatButton;
    private Label _cardActionNote = null!;
    private Color _stockBarColor;
    private Color _progressBarColor;
    private bool? _cardActionEnabled;

    // ---- town card
    private PanelContainer _townCard = null!;
    private Label _townTitle = null!;
    private Label _townBody = null!;
    private Label _townArmy = null!;
    private Label _townProgressLabel = null!;
    private ProgressBar _townProgressBar = null!;
    private Label _townQueue = null!;
    private Label _townRallyText = null!;
    private Button _townRallyButton = null!;
    private Button _townCancelButton = null!;
    private readonly Dictionary<SquadType, Button> _recruitButtons = new();
    private Color _townBarColor;

    // ---- notice + overlays
    private PanelContainer _noticePill = null!;
    private Label _noticeLabel = null!;
    private PanelContainer _helpPanel = null!;
    private PanelContainer _debugPanel = null!;
    private Label _debugLabel = null!;
    private Control _fatalOverlay = null!;
    private Label _fatalLabel = null!;

    private bool _helpVisible;
    private bool _debugVisible;
    private bool _hasClockState;
    private bool _lastPaused;
    private int _lastSpeedIndex = -1;
    private string _lastDebugText = string.Empty;

    public bool HelpVisible => _helpVisible;
    public bool DebugVisible => _debugVisible;

    private sealed class ToolbarItem
    {
        public string Key = string.Empty;
        public string Name = string.Empty;
        public string HotkeyText = string.Empty;
        public string CostText = string.Empty;
        public Button Button = null!;
        public ToolIcon Icon = null!;
        public Label Hotkey = null!;
        public StyleBoxFlat NormalStyle = null!;
        public StyleBoxFlat HoverStyle = null!;
        public StyleBoxFlat ActiveStyle = null!;
        public bool Initialized;
        public bool Enabled;
        public bool Active;
        public string ReasonText = string.Empty;
        public bool ReasonIsWarning;
        public string TooltipCache = string.Empty;
    }

    public override void _Ready()
    {
        Layer = 10;
        BuildTopBar();
        BuildAlertPill();
        BuildCapturePanel();
        BuildVictoryPanel();
        BuildTooltip();
        BuildSelectionCard();
        BuildTownCard();
        BuildDraftPanel();
        BuildShipmentCard();
        BuildToolbar();
        BuildNotice();
        BuildHelpPanel();
        BuildDebugPanel();
        BuildFatalOverlay();
    }

    private void BuildCapturePanel()
    {
        _capturePanel = new PanelContainer
        {
            Name = "CapturePanel",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _capturePanel.AddThemeStyleboxOverride("panel", Box(PanelBg, PanelBorder, 1, 8, 14, 8));
        AddChild(_capturePanel);
        _capturePanel.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        _capturePanel.OffsetTop = 58;
        _capturePanel.OffsetBottom = 112;
        _capturePanel.GrowVertical = Control.GrowDirection.End;

        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 4);
        _capturePanel.AddChild(box);
        _captureLabel = MakeLabel("", 15, Parchment);
        _captureLabel.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(_captureLabel);
        _captureBar = MakeBar(TokenArt.Gold);
        _captureBar.CustomMinimumSize = new Vector2(280f, 8f);
        box.AddChild(_captureBar);
    }

    public void SetCapture(string label, float fraction, Color color)
    {
        _capturePanel.Visible = label.Length > 0;
        if (label.Length == 0) return;
        _captureLabel.Text = label;
        _captureBar.Value = Mathf.Clamp(fraction, 0f, 1f);
        SetBarColor(_captureBar, color, ref _progressBarColor);
    }

    private void BuildVictoryPanel()
    {
        _victoryPanel = new PanelContainer
        {
            Name = "VictoryPanel",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _victoryPanel.AddThemeStyleboxOverride("panel", Box(PanelBg, Accent, 1, 12, 30, 22));
        AddChild(_victoryPanel);
        _victoryPanel.SetAnchorsPreset(Control.LayoutPreset.Center);
        _victoryPanel.GrowHorizontal = Control.GrowDirection.Both;
        _victoryPanel.GrowVertical = Control.GrowDirection.Both;

        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 10);
        _victoryPanel.AddChild(box);
        _victoryLabel = MakeLabel("", 26, Parchment);
        _victoryLabel.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(_victoryLabel);
        Button restart = MakeButton("Restart", 120f);
        restart.Pressed += () => RestartPressed?.Invoke();
        box.AddChild(restart);
    }

    public void SetVictory(string text)
    {
        _victoryPanel.Visible = text.Length > 0;
        _victoryLabel.Text = text;
    }


    private void BuildTopBar()
    {
        _topBarWrap = new CenterContainer
        {
            Name = "TopBarWrap",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        AddChild(_topBarWrap);
        _topBarWrap.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        _topBarWrap.OffsetTop = 10;
        _topBarWrap.OffsetBottom = 10;
        _topBarWrap.GrowVertical = Control.GrowDirection.End;

        _topBar = new PanelContainer
        {
            Name = "TopBar",
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _topBar.AddThemeStyleboxOverride("panel", Box(PanelBg, PanelBorder, 1, 9, 12, 5));
        _topBarWrap.AddChild(_topBar);

        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 8);
        _topBar.AddChild(row);

        row.AddChild(new HudIcon { Resource = ResourceType.Timber });
        _timberValue = MakeLabel("0", 15, Parchment);
        _timberValue.CustomMinimumSize = new Vector2(36, 0);
        row.AddChild(_timberValue);

        row.AddChild(MakeSeparator());

        row.AddChild(new HudIcon { Resource = ResourceType.Food });
        _foodValue = MakeLabel("0", 15, Parchment);
        _foodValue.CustomMinimumSize = new Vector2(42, 0);
        row.AddChild(_foodValue);

        row.AddChild(MakeSeparator());

        row.AddChild(new HudIcon { Resource = ResourceType.Iron });
        _ironValue = MakeLabel("0", 15, Parchment);
        _ironValue.CustomMinimumSize = new Vector2(36, 0);
        row.AddChild(_ironValue);

        row.AddChild(MakeSeparator());

        _wagonValue = MakeLabel("wagons 0/0", 13, Body);
        row.AddChild(_wagonValue);

        row.AddChild(MakeSeparator());

        _squadValue = MakeLabel("squads 0/8", 13, Body);
        row.AddChild(_squadValue);

        _buyWagonButton = MakeButton("+ Wagon \u00b7 40", 118);
        _buyWagonButton.Pressed += () => BuyWagonPressed?.Invoke();
        row.AddChild(_buyWagonButton);

        row.AddChild(MakeSeparator());

        _pauseButton = MakeButton("Pause", 66);
        _pauseButton.ToggleMode = true;
        _pauseButton.Pressed += () => PausePressed?.Invoke();
        row.AddChild(_pauseButton);

        _speedGroup = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _speedGroup.AddThemeConstantOverride("separation", 4);
        row.AddChild(_speedGroup);

        _netLabel = MakeLabel(string.Empty, 12, Body);
        _netLabel.Visible = false;
        row.AddChild(_netLabel);
    }

    /// <summary>Online lockstep status (ping / tick), hidden in single player.</summary>
    public void SetNetText(string text)
    {
        if (_netLabel is null) return;
        _netLabel.Visible = text.Length > 0;
        if (_netLabel.Text != text)
            _netLabel.Text = text;
    }

    public void SetSquadCount(int current, int limit)
    {
        string text = $"squads {current}/{limit}";
        if (_squadValue.Text != text)
            _squadValue.Text = text;
    }

    public void SetWagonPool(int used, int capacity, bool canBuy)
    {
        string text = $"wagons {used}/{capacity}";
        if (_wagonValue.Text != text)
            _wagonValue.Text = text;

        if (_buyWagonAffordable == canBuy) return;
        _buyWagonAffordable = canBuy;
        _buyWagonButton.AddThemeColorOverride("font_color", canBuy ? Parchment : Dim);
        _buyWagonButton.AddThemeColorOverride("font_hover_color", canBuy ? Parchment : Dim);
        _buyWagonButton.AddThemeStyleboxOverride("normal",
            Box(new Color(1f, 1f, 1f, canBuy ? 0.07f : 0.025f), new Color(1f, 1f, 1f, canBuy ? 0.24f : 0.09f), 1, 5, 8, 2));
        _buyWagonButton.AddThemeStyleboxOverride("hover",
            Box(new Color(1f, 1f, 1f, canBuy ? 0.14f : 0.04f), new Color(1f, 1f, 1f, canBuy ? 0.36f : 0.12f), 1, 5, 8, 2));
    }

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

    // -------------------------------------------------------- selection card

    private void BuildSelectionCard()
    {
        _selectionCard = new PanelContainer
        {
            Name = "SelectionCard",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _selectionCard.AddThemeStyleboxOverride("panel", Box(PanelBg, PanelBorder, 1, 8, 13, 10));
        AddChild(_selectionCard);
        // Sits bottom-left, above the toolbar, so the two never overlap.
        _selectionCard.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        _selectionCard.OffsetLeft = 14;
        _selectionCard.OffsetRight = 14;
        _selectionCard.OffsetTop = -98;
        _selectionCard.OffsetBottom = -98;
        _selectionCard.GrowHorizontal = Control.GrowDirection.End;
        _selectionCard.GrowVertical = Control.GrowDirection.Begin;

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 5);
        _selectionCard.AddChild(vbox);

        _selectionTitle = MakeLabel(string.Empty, 10, Color.FromHtml("d8c58f"));
        vbox.AddChild(_selectionTitle);

        _selectionBody = MakeLabel(string.Empty, 13, Body);
        vbox.AddChild(_selectionBody);

        _cardStockBar = MakeBar(TokenArt.FoodColor);
        _cardStockBar.Visible = false;
        vbox.AddChild(_cardStockBar);

        _cardProgressLabel = MakeLabel(string.Empty, 11, Body);
        _cardProgressLabel.Visible = false;
        vbox.AddChild(_cardProgressLabel);

        _cardProgressBar = MakeBar(TokenArt.Gold);
        _cardProgressBar.Visible = false;
        vbox.AddChild(_cardProgressBar);

        _cardNotes = MakeLabel(string.Empty, 12, Muted);
        _cardNotes.Visible = false;
        vbox.AddChild(_cardNotes);

        _cardActionButton = new Button
        {
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false,
            CustomMinimumSize = new Vector2(0, 30),
        };
        _cardActionButton.AddThemeFontSizeOverride("font_size", 13);
        _cardActionButton.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        _cardActionButton.Pressed += () => SelectionActionPressed?.Invoke();
        vbox.AddChild(_cardActionButton);

        _cardRetreatButton = MakeButton("Retreat (R)", 0f);
        _cardRetreatButton.Visible = false;
        _cardRetreatButton.Pressed += () => RetreatPressed?.Invoke();
        vbox.AddChild(_cardRetreatButton);

        _cardActionNote = MakeLabel(string.Empty, 11, WarningText);
        _cardActionNote.Visible = false;
        vbox.AddChild(_cardActionNote);
    }

    /// <summary>
    /// Squad selection card (no bars). An optional action button (for example
    /// "Guard road") is shown with a short hint under it. Empty title hides it.
    /// </summary>
    public void SetSelection(string title, string body, string? actionText = null, string? actionHint = null)
    {
        HideTownCard();
        if (string.IsNullOrEmpty(title))
        {
            _selectionCard.Visible = false;
            return;
        }

        _selectionTitle.Text = title;
        _selectionBody.Text = body;
        _selectionBody.Visible = true;
        _cardStockBar.Visible = false;
        _cardProgressLabel.Visible = false;
        _cardProgressBar.Visible = false;
        _cardNotes.Visible = false;
        if (_cardRetreatButton is not null) _cardRetreatButton.Visible = false;

        if (actionText is not null)
        {
            _cardActionButton.Visible = true;
            if (_cardActionButton.Text != actionText)
                _cardActionButton.Text = actionText;
            if (_cardActionEnabled != true)
            {
                _cardActionEnabled = true;
                ApplyActionButtonStyle(_cardActionButton, true);
            }
            _cardActionButton.Disabled = false;
            bool showHint = !string.IsNullOrEmpty(actionHint);
            _cardActionNote.Visible = showHint;
            _cardActionNote.Text = actionHint ?? string.Empty;
            _cardActionNote.AddThemeColorOverride("font_color", Muted);
        }
        else
        {
            _cardActionButton.Visible = false;
            _cardActionNote.Visible = false;
        }

        _selectionCard.Visible = true;
    }

    public void SetRetreatAvailable(bool available)
    {
        if (_cardRetreatButton is null) return;
        _cardRetreatButton.Visible = available;
    }

    // ------------------------------------------------------------ town card

    private void BuildTownCard()
    {
        _townCard = new PanelContainer
        {
            Name = "TownCard",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _townCard.AddThemeStyleboxOverride("panel", Box(PanelBg, PanelBorder, 1, 8, 13, 10));
        AddChild(_townCard);
        _townCard.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        _townCard.OffsetLeft = 14;
        _townCard.OffsetRight = 14;
        _townCard.OffsetTop = -98;
        _townCard.OffsetBottom = -98;
        _townCard.GrowHorizontal = Control.GrowDirection.End;
        _townCard.GrowVertical = Control.GrowDirection.Begin;

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 5);
        _townCard.AddChild(vbox);

        _townTitle = MakeLabel("YOUR CAPITAL", 10, Color.FromHtml("d8c58f"));
        vbox.AddChild(_townTitle);

        _townBody = MakeLabel(string.Empty, 12, Body);
        vbox.AddChild(_townBody);

        _townArmy = MakeLabel(string.Empty, 12, Parchment);
        vbox.AddChild(_townArmy);

        _townProgressLabel = MakeLabel(string.Empty, 11, Muted);
        vbox.AddChild(_townProgressLabel);

        _townProgressBar = MakeBar(TokenArt.Gold);
        vbox.AddChild(_townProgressBar);

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 4);
        vbox.AddChild(grid);

        foreach (SquadType type in new[]
                 {
                     SquadType.Pikeman, SquadType.Cavalry,
                     SquadType.Archer, SquadType.Catapult,
                 })
        {
            Button button = MakeButton(string.Empty, 0f);
            button.CustomMinimumSize = new Vector2(0f, 28f);
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            SquadType captured = type;
            button.Pressed += () => RecruitPressed?.Invoke(captured);
            grid.AddChild(button);
            _recruitButtons[type] = button;
        }

        _townQueue = MakeLabel(string.Empty, 11, Muted);
        _townQueue.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _townQueue.CustomMinimumSize = new Vector2(330f, 0f);
        vbox.AddChild(_townQueue);

        _townRallyText = MakeLabel(string.Empty, 11, Body);
        vbox.AddChild(_townRallyText);

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(actions);

        _townRallyButton = MakeButton("Set rally point", 0f);
        _townRallyButton.CustomMinimumSize = new Vector2(150f, 28f);
        _townRallyButton.Pressed += () => RallyPressed?.Invoke();
        actions.AddChild(_townRallyButton);

        _townCancelButton = MakeButton("Cancel last", 0f);
        _townCancelButton.CustomMinimumSize = new Vector2(110f, 28f);
        _townCancelButton.Pressed += () => CancelRecruitPressed?.Invoke();
        actions.AddChild(_townCancelButton);
    }

    public void SetTownCard(TownCardModel model)
    {
        _townTitle.Text = model.Title;
        _townBody.Text = model.Subtitle;
        _townArmy.Text = model.ArmyText;

        bool hasProgress = model.ProgressLabel is not null;
        _townProgressLabel.Visible = hasProgress;
        _townProgressBar.Visible = hasProgress;
        if (hasProgress)
        {
            _townProgressLabel.Text = model.ProgressLabel!;
            _townProgressBar.Value = Mathf.Clamp(model.ProgressFraction, 0f, 1f);
        }

        foreach (RecruitButtonModel button in model.Buttons)
        {
            if (!_recruitButtons.TryGetValue(button.Type, out Button? widget)) continue;
            if (widget.Text != button.Text)
                widget.Text = button.Text;
            widget.Disabled = !button.Enabled;
            widget.TooltipText = button.Enabled ? string.Empty : button.Reason;
        }

        _townQueue.Text = model.QueueText;
        _townRallyText.Text = model.RallyText;
        _townRallyButton.Text = model.HasRally ? "Change rally point" : "Set rally point";
        _townCancelButton.Disabled = !model.CanCancel;
        _townCard.Visible = true;
        _selectionCard.Visible = false;
    }

    public void HideTownCard()
    {
        if (_townCard is not null) _townCard.Visible = false;
    }

    /// <summary>Building selection card: stock, construction/upgrade progress and an upgrade button.</summary>
    public void SetBuildingCard(BuildingCardModel model)
    {
        HideTownCard();
        if (_cardRetreatButton is not null) _cardRetreatButton.Visible = false;
        _selectionTitle.Text = model.Title;
        _selectionBody.Text = model.Subtitle;
        _selectionBody.Visible = true;

        _cardStockBar.Visible = true;
        SetBarColor(_cardStockBar, TokenArt.FoodColor, ref _stockBarColor);
        _cardStockBar.Value = Mathf.Clamp(model.StockFraction, 0f, 1f);

        if (model.ProgressLabel is not null)
        {
            _cardProgressLabel.Visible = true;
            _cardProgressLabel.Text = model.ProgressLabel;
            _cardProgressBar.Visible = true;
            SetBarColor(_cardProgressBar, model.ProgressColor, ref _progressBarColor);
            _cardProgressBar.Value = Mathf.Clamp(model.ProgressFraction, 0f, 1f);
        }
        else
        {
            _cardProgressLabel.Visible = false;
            _cardProgressBar.Visible = false;
        }

        _cardNotes.Visible = model.Notes.Length > 0;
        _cardNotes.Text = model.Notes;

        if (model.ActionText is not null)
        {
            _cardActionButton.Visible = true;
            if (_cardActionButton.Text != model.ActionText)
                _cardActionButton.Text = model.ActionText;
            if (_cardActionEnabled != model.ActionEnabled)
            {
                _cardActionEnabled = model.ActionEnabled;
                ApplyActionButtonStyle(_cardActionButton, model.ActionEnabled);
            }
            _cardActionButton.Disabled = !model.ActionEnabled;

            bool showNote = !model.ActionEnabled && !string.IsNullOrEmpty(model.ActionReason);
            _cardActionNote.Visible = showNote;
            _cardActionNote.Text = model.ActionReason ?? string.Empty;
            _cardActionNote.AddThemeColorOverride("font_color", WarningText);
        }
        else
        {
            _cardActionButton.Visible = false;
            _cardActionNote.Visible = false;
        }

        _selectionCard.Visible = true;
    }

    // ------------------------------------------------------------ route draft panel

    private void BuildDraftPanel()
    {
        _draftPanel = new PanelContainer
        {
            Name = "DraftPanel",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _draftPanel.AddThemeStyleboxOverride("panel", Box(PanelBg, new Color(0.95f, 0.81f, 0.42f, 0.55f), 1, 8, 13, 10));
        AddChild(_draftPanel);
        _draftPanel.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        _draftPanel.OffsetLeft = 14;
        _draftPanel.OffsetRight = 14;
        _draftPanel.OffsetTop = -98;
        _draftPanel.OffsetBottom = -98;
        _draftPanel.GrowHorizontal = Control.GrowDirection.End;
        _draftPanel.GrowVertical = Control.GrowDirection.Begin;

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 5);
        _draftPanel.AddChild(vbox);

        _draftTitle = MakeLabel("NEW SHIPMENT", 10, Color.FromHtml("d8c58f"));
        vbox.AddChild(_draftTitle);

        _draftRoute = MakeLabel(string.Empty, 14, Parchment);
        vbox.AddChild(_draftRoute);

        _draftStats = MakeLabel(string.Empty, 11, Muted);
        vbox.AddChild(_draftStats);

        var wagonRow = new HBoxContainer();
        wagonRow.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(wagonRow);

        var wagonLabel = MakeLabel("Wagons", 12, Body);
        wagonLabel.CustomMinimumSize = new Vector2(52, 0);
        wagonRow.AddChild(wagonLabel);

        _draftMinusButton = MakeSmallButton("\u2212", () => DraftAction?.Invoke("wagons-"));
        wagonRow.AddChild(_draftMinusButton);

        _draftWagonValue = MakeLabel("1", 13, Parchment);
        _draftWagonValue.CustomMinimumSize = new Vector2(18, 0);
        _draftWagonValue.HorizontalAlignment = HorizontalAlignment.Center;
        wagonRow.AddChild(_draftWagonValue);

        _draftPlusButton = MakeSmallButton("+", () => DraftAction?.Invoke("wagons+"));
        wagonRow.AddChild(_draftPlusButton);

        _draftPriorityButton = MakeSmallButton("Priority: Normal", () => DraftAction?.Invoke("priority"), 138);
        wagonRow.AddChild(_draftPriorityButton);

        var policyRow = new HBoxContainer();
        policyRow.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(policyRow);

        _draftPolicyButton = MakeSmallButton("If road cut: Detour", () => DraftAction?.Invoke("policy"), 176);
        policyRow.AddChild(_draftPolicyButton);

        _draftHint = MakeLabel(string.Empty, 11, Muted);
        _draftHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _draftHint.CustomMinimumSize = new Vector2(330, 0);
        vbox.AddChild(_draftHint);

        _draftError = MakeLabel(string.Empty, 11, TokenArt.Danger);
        _draftError.Visible = false;
        vbox.AddChild(_draftError);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(buttons);

        _draftConfirmButton = new Button
        {
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(0, 30),
        };
        _draftConfirmButton.AddThemeFontSizeOverride("font_size", 13);
        _draftConfirmButton.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        _draftConfirmButton.Pressed += () => DraftAction?.Invoke("confirm");
        buttons.AddChild(_draftConfirmButton);

        Button cancel = MakeSmallButton("Cancel", () => DraftAction?.Invoke("cancel"), 76);
        cancel.CustomMinimumSize = new Vector2(76, 30);
        buttons.AddChild(cancel);
    }

    public void SetDraft(RouteDraftModel model)
    {
        HideTownCard();
        _draftTitle.Text = model.Title;
        _draftRoute.Text = model.RouteText;
        _draftStats.Text = model.StatsText;
        _draftWagonValue.Text = model.Wagons.ToString();
        _draftMinusButton.Disabled = !model.CanDecreaseWagons;
        _draftPlusButton.Disabled = !model.CanIncreaseWagons;
        if (_draftPriorityButton.Text != model.PriorityText)
            _draftPriorityButton.Text = model.PriorityText;
        if (_draftPolicyButton.Text != model.CutPolicyText)
            _draftPolicyButton.Text = model.CutPolicyText;
        _draftHint.Text = model.Hint;

        bool hasError = !string.IsNullOrEmpty(model.Error);
        _draftError.Visible = hasError;
        _draftError.Text = model.Error ?? string.Empty;

        if (_draftConfirmButton.Text != model.ConfirmText)
            _draftConfirmButton.Text = model.ConfirmText;
        if (_draftConfirmEnabled != model.CanConfirm)
        {
            _draftConfirmEnabled = model.CanConfirm;
            ApplyActionButtonStyle(_draftConfirmButton, model.CanConfirm);
        }
        _draftConfirmButton.Disabled = !model.CanConfirm;
        _draftPanel.Visible = true;
    }

    public void HideDraft()
    {
        _draftPanel.Visible = false;
    }

    // ------------------------------------------------------------ shipment card

    private void BuildShipmentCard()
    {
        _shipmentCard = new PanelContainer
        {
            Name = "ShipmentCard",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _shipmentCard.AddThemeStyleboxOverride("panel", Box(PanelBg, PanelBorder, 1, 8, 13, 10));
        AddChild(_shipmentCard);
        _shipmentCard.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        _shipmentCard.OffsetLeft = 14;
        _shipmentCard.OffsetRight = 14;
        _shipmentCard.OffsetTop = -98;
        _shipmentCard.OffsetBottom = -98;
        _shipmentCard.GrowHorizontal = Control.GrowDirection.End;
        _shipmentCard.GrowVertical = Control.GrowDirection.Begin;

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 5);
        _shipmentCard.AddChild(vbox);

        _shipTitle = MakeLabel("YOUR SHIPMENT", 10, Color.FromHtml("d8c58f"));
        vbox.AddChild(_shipTitle);

        _shipName = MakeLabel(string.Empty, 15, Parchment);
        vbox.AddChild(_shipName);

        _shipRoute = MakeLabel(string.Empty, 12, Body);
        vbox.AddChild(_shipRoute);

        _shipStatus = MakeLabel(string.Empty, 12, Body);
        vbox.AddChild(_shipStatus);

        _shipControls = new VBoxContainer();
        _shipControls.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(_shipControls);

        var wagonRow = new HBoxContainer();
        wagonRow.AddThemeConstantOverride("separation", 6);
        _shipControls.AddChild(wagonRow);

        var wagonLabel = MakeLabel("Wagons", 12, Body);
        wagonLabel.CustomMinimumSize = new Vector2(52, 0);
        wagonRow.AddChild(wagonLabel);

        _shipMinusButton = MakeSmallButton("\u2212", () => ShipmentAction?.Invoke("wagons-"));
        wagonRow.AddChild(_shipMinusButton);

        _shipWagonValue = MakeLabel("1", 13, Parchment);
        _shipWagonValue.CustomMinimumSize = new Vector2(18, 0);
        _shipWagonValue.HorizontalAlignment = HorizontalAlignment.Center;
        wagonRow.AddChild(_shipWagonValue);

        _shipPlusButton = MakeSmallButton("+", () => ShipmentAction?.Invoke("wagons+"));
        wagonRow.AddChild(_shipPlusButton);

        _shipPriorityButton = MakeSmallButton("Priority: Normal", () => ShipmentAction?.Invoke("priority"), 138);
        wagonRow.AddChild(_shipPriorityButton);

        _shipPolicyButton = MakeSmallButton("If road cut: Detour", () => ShipmentAction?.Invoke("policy"), 176);
        _shipControls.AddChild(_shipPolicyButton);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 6);
        _shipControls.AddChild(buttons);

        _shipPauseButton = MakeSmallButton("Pause", () => ShipmentAction?.Invoke("pause"), 72);
        buttons.AddChild(_shipPauseButton);

        _shipEditButton = MakeSmallButton("Edit waypoints", () => ShipmentAction?.Invoke("edit"), 118);
        buttons.AddChild(_shipEditButton);

        _shipDeleteButton = MakeSmallButton("Delete", () => ShipmentAction?.Invoke("delete"), 66);
        _shipDeleteButton.AddThemeColorOverride("font_color", NoticeColor);
        _shipDeleteButton.AddThemeColorOverride("font_hover_color", Color.FromHtml("ffd0c4"));
        buttons.AddChild(_shipDeleteButton);

        _shipReadOnlyHint = MakeLabel("Enemy route \u2014 read-only.", 11, Muted);
        _shipReadOnlyHint.Visible = false;
        vbox.AddChild(_shipReadOnlyHint);
    }

    public void SetShipmentCard(ShipmentCardModel model)
    {
        HideTownCard();
        _shipTitle.Text = model.Title;
        _shipName.Text = model.Name;
        _shipRoute.Text = model.RouteText;
        _shipStatus.Text = model.StatusText;
        _shipStatus.AddThemeColorOverride("font_color", model.StatusColor);

        _shipControls.Visible = model.Editable;
        _shipReadOnlyHint.Visible = !model.Editable;

        _shipWagonValue.Text = model.WagonCount.ToString();
        _shipMinusButton.Disabled = !model.CanDecreaseWagons;
        _shipPlusButton.Disabled = !model.CanIncreaseWagons;
        if (_shipPriorityButton.Text != model.PriorityText)
            _shipPriorityButton.Text = model.PriorityText;
        if (_shipPolicyButton.Text != model.CutPolicyText)
            _shipPolicyButton.Text = model.CutPolicyText;
        if (_shipPauseButton.Text != model.PauseText)
            _shipPauseButton.Text = model.PauseText;

        _shipmentCard.Visible = true;
    }

    public void HideShipmentCard()
    {
        _shipmentCard.Visible = false;
    }

    private static ProgressBar MakeBar(Color fill)
    {
        var bar = new ProgressBar
        {
            MinValue = 0,
            MaxValue = 1,
            Step = 0,
            Value = 0,
            ShowPercentage = false,
            CustomMinimumSize = new Vector2(236, 7),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        bar.AddThemeStyleboxOverride(
            "background",
            Box(new Color(0.02f, 0.025f, 0.03f, 0.92f), new Color(1f, 1f, 1f, 0.12f), 1, 3, 0, 0));
        bar.AddThemeStyleboxOverride("fill", Box(fill, new Color(0, 0, 0, 0), 0, 3, 0, 0));
        return bar;
    }

    private static void SetBarColor(ProgressBar bar, Color fill, ref Color cached)
    {
        if (cached == fill) return;
        cached = fill;
        bar.AddThemeStyleboxOverride("fill", Box(fill, new Color(0, 0, 0, 0), 0, 3, 0, 0));
    }

    private static void ApplyActionButtonStyle(Button button, bool enabled)
    {
        if (enabled)
        {
            button.AddThemeStyleboxOverride("normal", Box(Accent, Accent.Lightened(0.15f), 1, 6, 10, 4));
            button.AddThemeStyleboxOverride("hover", Box(Accent.Lightened(0.12f), Accent.Lightened(0.32f), 1, 6, 10, 4));
            button.AddThemeStyleboxOverride("pressed", Box(Accent.Darkened(0.12f), Accent, 1, 6, 10, 4));
            button.AddThemeColorOverride("font_color", AccentInk);
            button.AddThemeColorOverride("font_hover_color", AccentInk);
            button.AddThemeColorOverride("font_pressed_color", AccentInk);
            button.AddThemeColorOverride("font_hover_pressed_color", AccentInk);
            button.AddThemeColorOverride("font_focus_color", AccentInk);
        }
        else
        {
            StyleBoxFlat off = Box(new Color(1f, 1f, 1f, 0.045f), new Color(1f, 1f, 1f, 0.14f), 1, 6, 10, 4);
            button.AddThemeStyleboxOverride("normal", off);
            button.AddThemeStyleboxOverride("hover", off);
            button.AddThemeStyleboxOverride("pressed", off);
            button.AddThemeStyleboxOverride("disabled", off);
            button.AddThemeColorOverride("font_color", Dim);
            button.AddThemeColorOverride("font_hover_color", Dim);
            button.AddThemeColorOverride("font_pressed_color", Dim);
            button.AddThemeColorOverride("font_disabled_color", Dim);
        }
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
            ("Guard road", "Select squads, click the card button, then click a road segment"),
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
