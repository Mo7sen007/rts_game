using Godot;

namespace BreadAndPowder.Game;

/// <summary>Screen-space drag rectangle for squad selection.</summary>
public sealed partial class SelectionBox : Control
{
    private Rect2 _rect;
    private bool _active;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    public void ShowRect(Rect2 rect)
    {
        _rect = rect;
        _active = true;
        QueueRedraw();
    }

    public void HideRect()
    {
        _active = false;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!_active) return;

        DrawRect(_rect, new Color(0.93f, 0.82f, 0.53f, 0.12f));
        DrawRect(_rect, new Color(0.93f, 0.82f, 0.53f, 0.85f), false, 1.5f, true);
    }
}
