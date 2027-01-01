using Godot;

namespace BreadAndPowder.Game;

/// <summary>
/// Pre-game menu and online lobby, built entirely in code. Shown before any
/// simulation exists; the world is only built once a match Start arrives.
/// </summary>
public sealed partial class MenuView : CanvasLayer
{
    private static readonly Color PanelBg = new(0.055f, 0.065f, 0.075f, 0.96f);
    private static readonly Color PanelBorder = Color.FromHtml("7a6a4a");
    private static readonly Color Parchment = Color.FromHtml("f4ecd8");
    private static readonly Color Muted = Color.FromHtml("b8ab8d");
    private static readonly Color Gold = Color.FromHtml("f2cf6b");

    public System.Action<string>? SinglePlayerRequested { get; set; }
    public System.Action<string, string, string>? HostRequested { get; set; }
    public System.Action<string, string, string, string>? JoinRequested { get; set; }
    public System.Action? ReadyPressed { get; set; }
    public System.Action<int>? SidePressed { get; set; }
    public System.Action<string>? MapChanged { get; set; }
    public System.Action? LeavePressed { get; set; }

    private VBoxContainer _menuForm = null!;
    private VBoxContainer _lobbyForm = null!;
    private Label _statusLabel = null!;
    private LineEdit _nameEdit = null!;
    private LineEdit _serverEdit = null!;
    private LineEdit _codeEdit = null!;
    private OptionButton _mapOption = null!;
    private Label _codeLabel = null!;
    private Label _playersLabel = null!;
    private Label _lobbyMapLabel = null!;
    private Button _westButton = null!;
    private Button _eastButton = null!;
    private Button _readyButton = null!;

    private static readonly string[] MapKeys = { "iron_marches", "two_fords" };
    private static readonly string[] MapNames = { "Iron Marches (60x40)", "Two Fords (30x20)" };

    public string SelectedMapKey => MapKeys[Mathf.Clamp(_mapOption.Selected, 0, MapKeys.Length - 1)];

    public MenuView()
    {
        Layer = 10;

        var dim = new ColorRect
        {
            Color = new Color(0.02f, 0.025f, 0.03f, 0.72f),
            AnchorRight = 1f,
            AnchorBottom = 1f,
        };
        AddChild(dim);

        var center = new CenterContainer
        {
            AnchorRight = 1f,
            AnchorBottom = 1f,
        };
        AddChild(center);

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(460, 0) };
        var style = new StyleBoxFlat
        {
            BgColor = PanelBg,
            BorderColor = PanelBorder,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 10,
            CornerRadiusTopRight = 10,
            CornerRadiusBottomLeft = 10,
            CornerRadiusBottomRight = 10,
            ContentMarginLeft = 22,
            ContentMarginTop = 18,
            ContentMarginRight = 22,
            ContentMarginBottom = 18,
        };
        panel.AddThemeStyleboxOverride("panel", style);
        center.AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        panel.AddChild(vbox);

        vbox.AddChild(MakeLabel("BREAD & POWDER", 26, Parchment));
        vbox.AddChild(MakeLabel("Logistics-first RTS - deterministic lockstep PvP", 12, Muted));

        _statusLabel = MakeLabel(string.Empty, 12, Gold);
        _statusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        vbox.AddChild(_statusLabel);

        BuildMenuForm(vbox);
        BuildLobbyForm(vbox);
        _lobbyForm.Visible = false;
    }

    private void BuildMenuForm(VBoxContainer parent)
    {
        _menuForm = new VBoxContainer();
        _menuForm.AddThemeConstantOverride("separation", 8);
        parent.AddChild(_menuForm);

        _nameEdit = MakeLineEdit("Your name", OS.GetEnvironment("BP_NAME") ?? string.Empty);
        _menuForm.AddChild(_nameEdit);

        string server = OS.GetEnvironment("BP_SERVER") ?? string.Empty;
        _serverEdit = MakeLineEdit("Server host:port", server.Length > 0 ? server : "127.0.0.1:5055");
        _menuForm.AddChild(_serverEdit);

        _menuForm.AddChild(MakeLabel("Map", 12, Muted));
        _mapOption = new OptionButton();
        for (int i = 0; i < MapKeys.Length; i++)
        {
            _mapOption.AddItem(MapNames[i]);
            _mapOption.SetItemMetadata(i, MapKeys[i]);
        }
        _mapOption.ItemSelected += _ => MapChanged?.Invoke(SelectedMapKey);
        _menuForm.AddChild(_mapOption);

        _codeEdit = MakeLineEdit("Room code (to join)", string.Empty);
        _menuForm.AddChild(_codeEdit);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        _menuForm.AddChild(row);

        Button single = MakeButton("Single Player");
        single.Pressed += () => SinglePlayerRequested?.Invoke(SelectedMapKey);
        row.AddChild(single);

        Button host = MakeButton("Host");
        host.Pressed += () => HostRequested?.Invoke(PlayerNameText, Server, SelectedMapKey);
        row.AddChild(host);

        Button join = MakeButton("Join");
        join.Pressed += () => JoinRequested?.Invoke(PlayerNameText, Server, Code, SelectedMapKey);
        row.AddChild(join);
    }

    private void BuildLobbyForm(VBoxContainer parent)
    {
        _lobbyForm = new VBoxContainer();
        _lobbyForm.AddThemeConstantOverride("separation", 8);
        parent.AddChild(_lobbyForm);

        _codeLabel = MakeLabel("ROOM CODE: ----", 20, Gold);
        _lobbyForm.AddChild(_codeLabel);

        _playersLabel = MakeLabel("Waiting for players...", 13, Parchment);
        _lobbyForm.AddChild(_playersLabel);

        _lobbyMapLabel = MakeLabel("Map: Iron Marches", 12, Muted);
        _lobbyForm.AddChild(_lobbyMapLabel);

        var sideRow = new HBoxContainer();
        sideRow.AddThemeConstantOverride("separation", 8);
        _lobbyForm.AddChild(sideRow);

        _westButton = MakeButton("West");
        _westButton.Pressed += () => SidePressed?.Invoke(0);
        sideRow.AddChild(_westButton);

        _eastButton = MakeButton("East");
        _eastButton.Pressed += () => SidePressed?.Invoke(1);
        sideRow.AddChild(_eastButton);

        _readyButton = MakeButton("Ready");
        _readyButton.Pressed += () => ReadyPressed?.Invoke();
        _lobbyForm.AddChild(_readyButton);

        Button leave = MakeButton("Leave");
        leave.Pressed += () => LeavePressed?.Invoke();
        _lobbyForm.AddChild(leave);
    }

    private string PlayerNameText => _nameEdit.Text.Trim().Length > 0 ? _nameEdit.Text.Trim() : "Player";
    private string Server => _serverEdit.Text.Trim().Length > 0 ? _serverEdit.Text.Trim() : "127.0.0.1:5055";
    private string Code => _codeEdit.Text.Trim().ToUpperInvariant();

    public void ShowMenu()
    {
        Visible = true;
        _menuForm.Visible = true;
        _lobbyForm.Visible = false;
    }

    public void ShowLobbyWaiting(string status)
    {
        Visible = true;
        _menuForm.Visible = false;
        _lobbyForm.Visible = true;
        _codeLabel.Text = "ROOM CODE: ----";
        _playersLabel.Text = "Connecting...";
        SetStatus(status);
    }

    public void SetLobby(
        string roomCode,
        string[] namesBySlot,
        int[] readyBySlot,
        string mapKey,
        bool isHost,
        int mySlot)
    {
        Visible = true;
        _menuForm.Visible = false;
        _lobbyForm.Visible = true;
        _codeLabel.Text = $"ROOM CODE: {roomCode}";
        _lobbyMapLabel.Text = $"Map: {MapDisplayName(mapKey)}" + (isHost ? "  (change it in the menu list above before your guest joins)" : string.Empty);

        string line0 = SlotLine(0, namesBySlot, readyBySlot, mySlot);
        string line1 = SlotLine(1, namesBySlot, readyBySlot, mySlot);
        _playersLabel.Text = $"{line0}\n{line1}";

        bool westMine = mySlot == 0;
        bool eastMine = mySlot == 1;
        _westButton.Text = $"West{SlotSuffix(0, namesBySlot, westMine)}";
        _eastButton.Text = $"East{SlotSuffix(1, namesBySlot, eastMine)}";
        _westButton.Disabled = !westMine && NameAt(namesBySlot, 0).Length > 0;
        _eastButton.Disabled = !eastMine && NameAt(namesBySlot, 1).Length > 0;

        bool mineReady = mySlot >= 0 && mySlot < readyBySlot.Length && readyBySlot[mySlot] != 0;
        _readyButton.Text = mineReady ? "Ready ✓" : "Ready";
        _readyButton.Disabled = mineReady;
    }

    private static string NameAt(string[] names, int slot) =>
        slot < names.Length ? names[slot] : string.Empty;

    private static string SlotSuffix(int slot, string[] names, bool mine)
    {
        string name = NameAt(names, slot);
        if (name.Length == 0) return " (free)";
        return mine ? " (you)" : $" ({name})";
    }

    private static string SlotLine(int slot, string[] names, int[] ready, int mySlot)
    {
        string side = slot == 0 ? "West" : "East";
        string name = NameAt(names, slot);
        if (name.Length == 0) return $"{side}: - empty -";
        string readyText = slot < ready.Length && ready[slot] != 0 ? "ready" : "not ready";
        string you = slot == mySlot ? " (you)" : string.Empty;
        return $"{side}: {name}{you} - {readyText}";
    }

    private static string MapDisplayName(string mapKey) => mapKey switch
    {
        "two_fords" => MapNames[1],
        _ => MapNames[0],
    };

    public void SetStatus(string text)
    {
        if (_statusLabel is not null)
            _statusLabel.Text = text;
    }

    public void HideAll() => Visible = false;

    private static Label MakeLabel(string text, int fontSize, Color color)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static LineEdit MakeLineEdit(string placeholder, string text)
    {
        var edit = new LineEdit
        {
            PlaceholderText = placeholder,
            Text = text,
            CustomMinimumSize = new Vector2(0, 30),
        };
        return edit;
    }

    private static Button MakeButton(string text)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(110, 34) };
        button.AddThemeFontSizeOverride("font_size", 14);
        return button;
    }
}
