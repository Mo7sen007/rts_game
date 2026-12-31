using System;
using System.Collections.Generic;
using System.Linq;

namespace BreadAndPowder.Sim;

/// <summary>
/// Paces the fixed simulation tick from wall-clock time. It never changes
/// simulation rules: pausing stops ticks, speed multiplies how many ticks a
/// second of wall time buys, and catch-up per frame is capped so a slow frame
/// cannot spiral. Plain C# so pause and speed can be tested without Godot.
/// </summary>
public sealed class SimClock
{
    private readonly int _ticksPerSecond;
    private readonly int[] _speedMultipliers;
    private readonly int _maxCatchUpSteps;
    private double _accumulator;

    public SimClock(int ticksPerSecond, IReadOnlyList<int> speedMultipliers, int maxCatchUpSteps)
    {
        if (ticksPerSecond <= 0)
            throw new ArgumentOutOfRangeException(nameof(ticksPerSecond));
        if (speedMultipliers is null || speedMultipliers.Count == 0)
            throw new ArgumentException("at least one speed multiplier is required", nameof(speedMultipliers));
        foreach (int multiplier in speedMultipliers)
        {
            if (multiplier <= 0)
                throw new ArgumentOutOfRangeException(nameof(speedMultipliers));
        }

        _ticksPerSecond = ticksPerSecond;
        _speedMultipliers = speedMultipliers.ToArray();
        _maxCatchUpSteps = Math.Max(1, maxCatchUpSteps);
    }

    public bool IsPaused { get; private set; }
    public int SpeedIndex { get; private set; }
    public int Speed => _speedMultipliers[SpeedIndex];
    public IReadOnlyList<int> SpeedMultipliers => _speedMultipliers;
    /// <summary>Fractional ticks waiting for the next frame.</summary>
    public double PendingTicks => _accumulator;

    public void SetPaused(bool paused) => IsPaused = paused;

    public void TogglePause() => IsPaused = !IsPaused;

    public bool SetSpeedIndex(int index)
    {
        if (index < 0 || index >= _speedMultipliers.Length) return false;
        SpeedIndex = index;
        return true;
    }

    /// <summary>Steps speed one slot down (-1) or up (+1), clamped at the ends.</summary>
    public bool StepSpeed(int direction)
    {
        int next = Math.Clamp(SpeedIndex + Math.Sign(direction), 0, _speedMultipliers.Length - 1);
        if (next == SpeedIndex) return false;
        SpeedIndex = next;
        return true;
    }

    /// <summary>
    /// Advances wall-clock time by <paramref name="deltaSeconds"/> and returns
    /// how many fixed ticks the caller should run. Paused time accumulates
    /// nothing, so resuming never causes a catch-up burst.
    /// </summary>
    public int Advance(double deltaSeconds)
    {
        if (IsPaused || deltaSeconds <= 0) return 0;

        _accumulator += deltaSeconds * _ticksPerSecond * Speed;
        int steps = 0;
        while (_accumulator >= 1.0 && steps < _maxCatchUpSteps)
        {
            _accumulator -= 1.0;
            steps++;
        }

        // If the process stalled for a long time, drop the backlog instead of spiralling.
        if (steps == _maxCatchUpSteps)
            _accumulator = 0;

        return steps;
    }
}
