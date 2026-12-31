using BreadAndPowder.Sim;
using Godot;

namespace BreadAndPowder.Game;

/// <summary>Small code-drawn food or timber icon used by HUD rows.</summary>
public sealed partial class HudIcon : Control
{
    private ResourceType _resource = ResourceType.Food;

    public ResourceType Resource
    {
        get => _resource;
        set
        {
            if (_resource == value) return;
            _resource = value;
            QueueRedraw();
        }
    }

    public HudIcon()
    {
        CustomMinimumSize = new Vector2(20, 20);
        MouseFilter = MouseFilterEnum.Ignore;
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
    }

    public override void _Draw()
    {
        Vector2 center = new(Size.X * 0.5f, Size.Y * 0.5f);
        TokenArt.DrawResourceIcon(this, _resource, center, 8.6f, TokenArt.ResourceIconColor(_resource));
    }
}
