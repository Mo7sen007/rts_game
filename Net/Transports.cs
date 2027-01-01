using BreadAndPowder.Protocol;
using System.Collections.Concurrent;

namespace BreadAndPowder.Net;

/// <summary>
/// Poll-based message transport. Sends may be called from any thread;
/// received messages are drained on the caller's thread (the Godot main
/// thread or a test loop), which keeps simulation stepping single-threaded.
/// </summary>
public interface IMessageTransport : IDisposable
{
    bool IsConnected { get; }
    void Send(NetMessage message);
    bool TryReceive(out NetMessage message);
}

public static class TransportExtensions
{
    public static List<NetMessage> Drain(this IMessageTransport transport)
    {
        var messages = new List<NetMessage>();
        while (transport.TryReceive(out NetMessage message))
            messages.Add(message);
        return messages;
    }

    public static void SendAll(this IMessageTransport transport, NetMessage message) =>
        transport.Send(message);
}

/// <summary>In-memory endpoint pair for tests and local lockstep harnesses.</summary>
public sealed class MemoryTransport : IMessageTransport
{
    private readonly ConcurrentQueue<NetMessage> _inbox = new();
    private MemoryTransport? _peer;
    private volatile bool _disposed;

    public bool IsConnected => !_disposed && _peer is { IsConnected: true };

    public static (MemoryTransport A, MemoryTransport B) CreatePair()
    {
        var a = new MemoryTransport();
        var b = new MemoryTransport();
        a._peer = b;
        b._peer = a;
        return (a, b);
    }

    public void Send(NetMessage message)
    {
        if (_disposed) return;
        _peer?._inbox.Enqueue(message);
    }

    public bool TryReceive(out NetMessage message)
    {
        bool ok = _inbox.TryDequeue(out NetMessage? found);
        message = found!;
        return ok;
    }

    public void Dispose() => _disposed = true;
}

/// <summary>
/// Real-time one-way delay wrapper (simulated lag). A single pump task moves
/// messages to the inner transport once their due time passes, preserving
/// order. Used by the game client via BP_LAG_MS.
/// </summary>
public sealed class TimedLagTransport : IMessageTransport
{
    private readonly IMessageTransport _inner;
    private readonly int _delayMs;
    private readonly ConcurrentQueue<(long DueMs, NetMessage Message)> _queue = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();

    public bool IsConnected => !_stop.IsCancellationRequested && _inner.IsConnected;

    public TimedLagTransport(IMessageTransport inner, int delayMs)
    {
        _inner = inner;
        _delayMs = Math.Max(0, delayMs);
        _ = Task.Run(PumpAsync);
    }

    public void Send(NetMessage message)
    {
        if (_delayMs <= 0 || _stop.IsCancellationRequested)
        {
            _inner.Send(message);
            return;
        }
        long due = Environment.TickCount64 + _delayMs;
        _queue.Enqueue((due, message));
    }

    public bool TryReceive(out NetMessage message) => _inner.TryReceive(out message);

    private async Task PumpAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                if (_queue.TryPeek(out (long DueMs, NetMessage Message) head))
                {
                    long wait = head.DueMs - Environment.TickCount64;
                    if (wait <= 0)
                    {
                        if (_queue.TryDequeue(out (long DueMs, NetMessage Message) item))
                            _inner.Send(item.Message);
                        continue;
                    }
                    await Task.Delay((int)Math.Min(wait, 50), _stop.Token).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(2, _stop.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // disposed
        }
        catch (Exception)
        {
            // a dead inner transport must not take the pump down loudly
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) return;
            _stop.Cancel();
        }
        _stop.Dispose();
    }
}
