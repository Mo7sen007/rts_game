using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Immediate, optimistic feedback for submitted commands: a short expanding
/// ring at the target so the player sees the input before the delayed command
/// is applied by the simulation.
/// </summary>
public sealed partial class OrderMarkerView : Node2D
{
    private sealed class Pulse
    {
        public Vector2 Center;
        public Color Color;
        public bool Attack;
        public float Remaining;
    }

    private const float Duration = 0.65f;
    private readonly List<Pulse> _pulses = new();
    private MapProjection? _projection;

    public void Initialize(MapProjection projection)
    {
        _projection = projection;
    }

    public void Add(Hex hex, Color color, bool attack)
    {
        if (_projection is null) return;
        _pulses.Add(new Pulse
        {
            Center = _projection.HexToScreen(hex, 0.08f),
            Color = color,
            Attack = attack,
            Remaining = Duration,
        });
        QueueRedraw();
    }

    public void Clear()
    {
        _pulses.Clear();
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_pulses.Count == 0) return;

        for (int i = _pulses.Count - 1; i >= 0; i--)
        {
            _pulses[i].Remaining -= (float)delta;
            if (_pulses[i].Remaining <= 0f) _pulses.RemoveAt(i);
        }
        QueueRedraw();
    }

    public override void _Draw()
    {
        foreach (Pulse pulse in _pulses)
        {
            float t = 1f - Mathf.Clamp(pulse.Remaining / Duration, 0f, 1f);
            float alpha = 1f - t;
            float radius = Mathf.Lerp(12f, 34f, t);
            var color = new Color(pulse.Color.R, pulse.Color.G, pulse.Color.B, alpha * 0.9f);
            DrawCircle(pulse.Center, radius, new Color(
                pulse.Color.R, pulse.Color.G, pulse.Color.B, alpha * 0.12f));
            DrawArc(pulse.Center, radius, 0f, Mathf.Tau, 28, color, 2.4f, true);
            DrawArc(pulse.Center, radius * 0.55f, 0f, Mathf.Tau, 20,
                new Color(color.R, color.G, color.B, alpha * 0.55f), 1.4f, true);
            if (pulse.Attack)
            {
                TokenArt.DrawCrossedSwords(this, pulse.Center, 6f,
                    new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, alpha));
            }
        }
    }
}
