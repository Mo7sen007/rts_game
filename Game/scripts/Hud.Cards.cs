using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

public sealed partial class Hud
{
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
    /// Squad selection card (no bars). An optional action button is shown with
    /// a short hint under it. Empty title hides it.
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
}
