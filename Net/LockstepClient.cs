using BreadAndPowder.Protocol;

namespace BreadAndPowder.Net;

/// <summary>Simulation surface needed by the lockstep client (implemented in Game).</summary>
public interface ISimHost
{
    long TickCount { get; }
    bool IsFinished { get; }
    void ScheduleAt(long tick, GameCommand command);
    void Step();
    ulong ComputeHash();
}

/// <summary>
/// Client side of deterministic lockstep: buffers server tick messages,
/// schedules their commands, steps the simulation only for ticks it has
/// received, acks progress and reports state hashes every 50 ticks.
/// </summary>
public sealed class LockstepClientCore
{
    private readonly ISimHost _sim;
    private readonly IMessageTransport _transport;
    private readonly int _localSlot;
    private readonly Func<long> _clockMs;
    private readonly Dictionary<long, List<GameCommand>> _bufferedTicks = new();
    private long _highestTickReceived;

    /// <summary>Called after every simulation step (recorder, combat FX).</summary>
    public Action? AfterStep { get; set; }
    /// <summary>Called once when the server reports a state-hash mismatch.</summary>
    public Action<NetMessage>? OnDesync { get; set; }
    /// <summary>Called once when the server ends the match (surrender/forfeit).</summary>
    public Action<NetMessage>? OnMatchEnd { get; set; }
    /// <summary>Called when the room pause state changes.</summary>
    public Action<NetMessage>? OnPauseState { get; set; }
    /// <summary>Called for lobby state messages (including rematch resets).</summary>
    public Action<NetMessage>? OnLobbyState { get; set; }

    public int LocalSlot => _localSlot;
    public long ServerTick => _highestTickReceived;
    public long LastAckTick { get; private set; }
    public int BufferedTickCount => _bufferedTicks.Count;
    public bool Desynced { get; private set; }
    public NetMessage? DesyncMessage { get; private set; }
    public NetMessage? MatchEndMessage { get; private set; }
    public bool Paused { get; private set; }
    public int PauseSlot { get; private set; } = -1;
    public int DisconnectedSlot { get; private set; } = -1;
    public IReadOnlyList<int> PausesLeft { get; private set; } = new[] { 3, 3 };
    public int PingMs { get; private set; } = -1;
    public long LastPingSentMs { get; private set; } = -1;

    public LockstepClientCore(
        ISimHost sim,
        IMessageTransport transport,
        int localSlot,
        Func<long>? clockMs = null)
    {
        _sim = sim;
        _transport = transport;
        _localSlot = localSlot;
        _clockMs = clockMs ?? (() => Environment.TickCount64);
    }

    /// <summary>
    /// Sends a local order to the relay. Owner is forced to this client's slot;
    /// the server stamps the tick and sequence. Nothing is applied locally
    /// until the server broadcasts that tick back.
    /// </summary>
    public void SubmitLocal(GameCommand command)
    {
        GameCommand copy = command.Clone();
        copy.Owner = _localSlot;
        copy.Sequence = 0;
        copy.Tick = 0;
        _transport.Send(new NetMessage
        {
            Type = NetMsg.Command,
            Command = copy,
        });
    }

    public void SendPing()
    {
        LastPingSentMs = _clockMs();
        _transport.Send(new NetMessage
        {
            Type = NetMsg.Ping,
            ClientTimeMs = LastPingSentMs,
        });
    }

    public void SendSurrender() =>
        _transport.Send(NetMessage.Of(NetMsg.Surrender));

    public void SendReady() =>
        _transport.Send(NetMessage.Of(NetMsg.Ready));

    public void SendSidePick(int slot)
    {
        NetMessage message = NetMessage.Of(NetMsg.SidePick);
        message.Slot = slot;
        _transport.Send(message);
    }

    public void SendPauseRequest(bool paused, int seconds)
    {
        NetMessage message = NetMessage.Of(NetMsg.PauseRequest);
        message.Paused = paused;
        message.PauseSeconds = seconds;
        _transport.Send(message);
    }

    public void SendRematchRequest() =>
        _transport.Send(NetMessage.Of(NetMsg.RematchRequest));

    /// <summary>Processes one inbound message. Returns true if it was handled.</summary>
    public bool Handle(NetMessage message)
    {
        switch (message.Type)
        {
            case NetMsg.Tick:
                if (message.Tick <= _sim.TickCount) return true; // duplicate
                _highestTickReceived = Math.Max(_highestTickReceived, message.Tick);
                var commands = new List<GameCommand>();
                foreach (GameCommand command in message.Commands)
                {
                    GameCommand copy = command.Clone();
                    _sim.ScheduleAt(message.Tick, copy);
                    commands.Add(copy);
                }
                _bufferedTicks[message.Tick] = commands;
                return true;

            case NetMsg.Pong:
                if (message.ClientTimeMs > 0)
                    PingMs = (int)Math.Max(0, _clockMs() - message.ClientTimeMs);
                return true;

            case NetMsg.Desync:
                if (!Desynced)
                {
                    Desynced = true;
                    DesyncMessage = message;
                    OnDesync?.Invoke(message);
                }
                return true;

            case NetMsg.MatchEnd:
                MatchEndMessage ??= message;
                OnMatchEnd?.Invoke(message);
                return true;

            case NetMsg.PauseState:
                Paused = message.Paused;
                PauseSlot = message.PauseSlot;
                DisconnectedSlot = message.DisconnectedSlot;
                if (message.PausesLeft.Count == 2)
                    PausesLeft = message.PausesLeft;
                OnPauseState?.Invoke(message);
                return true;

            case NetMsg.LobbyState:
                if (message.PausesLeft.Count == 2)
                    PausesLeft = message.PausesLeft;
                OnLobbyState?.Invoke(message);
                return true;

            case NetMsg.CommandAccepted:
            case NetMsg.RoomCreated:
            case NetMsg.Welcome:
            case NetMsg.Start:
            case NetMsg.LogReplay:
                return true;

            case NetMsg.Error:
                return true;

            default:
                return false;
        }
    }

    /// <summary>Drains the transport, handles every message, then steps.</summary>
    public int Poll()
    {
        while (_transport.TryReceive(out NetMessage message))
            Handle(message);
        return Pump();
    }

    /// <summary>Steps the simulation for every contiguous received tick.</summary>
    public int Pump()
    {
        int steps = 0;
        while (!Desynced && !Paused && !_sim.IsFinished)
        {
            long next = _sim.TickCount + 1;
            if (!_bufferedTicks.ContainsKey(next)) break;

            _bufferedTicks.Remove(next);
            _sim.Step();
            AfterStep?.Invoke();
            steps++;

            if (_sim.TickCount % GameInfo.ReplayHashIntervalTicks == 0)
            {
                _transport.Send(new NetMessage
                {
                    Type = NetMsg.StateHash,
                    Tick = _sim.TickCount,
                    Hash = _sim.ComputeHash(),
                });
            }
        }

        if (steps > 0)
        {
            LastAckTick = _sim.TickCount;
            _transport.Send(new NetMessage
            {
                Type = NetMsg.Ack,
                Tick = _sim.TickCount,
            });
        }
        return steps;
    }

    /// <summary>Highest tick the client can step to once buffered ticks arrive.</summary>
    public long NextTick => _sim.TickCount + 1;
}
