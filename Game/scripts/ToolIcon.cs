using Godot;

namespace BreadAndPowder.Game;

/// <summary>Compact code-drawn icon for a bottom-toolbar button.</summary>
public sealed partial class ToolIcon : Control
{
    private string _toolKey = string.Empty;
    private bool _enabled = true;
    private bool _active;

    public string ToolKey
    {
        get => _toolKey;
        set
        {
            if (_toolKey == value) return;
            _toolKey = value;
            QueueRedraw();
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            QueueRedraw();
        }
    }

    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            QueueRedraw();
        }
    }

    public ToolIcon()
    {
        CustomMinimumSize = new Vector2(44, 36);
        MouseFilter = MouseFilterEnum.Ignore;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
    }

    public override void _Draw()
    {
        Color color = _active
            ? TokenArt.Gold
            : _enabled
                ? TokenArt.Paper
                : new Color(0.44f, 0.49f, 0.48f, 0.85f);
        Vector2 center = new Vector2(Size.X * 0.5f, Size.Y * 0.5f + 1f);
        float size = Mathf.Min(Size.X, Size.Y) * 0.31f;
        TokenArt.DrawToolIcon(this, _toolKey, center, size, color);
    }
}
