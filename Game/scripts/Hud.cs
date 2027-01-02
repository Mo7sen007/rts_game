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

}
