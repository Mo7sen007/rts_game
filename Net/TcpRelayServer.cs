using BreadAndPowder.Protocol;
using System.Net;
using System.Net.Sockets;

namespace BreadAndPowder.Net;

public sealed class TcpRelayOptions
{
    public IPAddress BindAddress { get; set; } = IPAddress.Any;
    /// <summary>0 = let the OS pick an ephemeral port (see ActualPort).</summary>
    public int Port { get; set; } = 5055;
    /// <summary>Server tick period in milliseconds (100 = 10 Hz).</summary>
    public int TickMs { get; set; } = 100;
    public RelayOptions Relay { get; set; } = new();
    /// <summary>Per-connection inbound frame budget per second.</summary>
    public int MaxFramesPerSecond { get; set; } = 300;
}

/// <summary>
/// TCP host around <see cref="RelayServerCore"/>: framing, rate limiting,
/// the 10 Hz room tick, and console-safe failure handling. Malformed input
/// closes only that connection.
/// </summary>
public sealed class TcpRelayServer : IDisposable
{
    private sealed class Connection
    {
        public int Id;
        public TcpClient Client = null!;
        public NetworkStream Stream = null!;
        public readonly object Gate = new();
        public long WindowStartMs;
        public int WindowFrames;
    }

    private readonly TcpRelayOptions _options;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<int, Connection> _connections = new();
    private readonly object _connectionsGate = new();
    // Core calls and their outbound Flush happen under one gate so a Tick can
    // never be written to a connection before the Start/LogReplay/PauseState
    // that preceded it in core order.
    private readonly object _dispatchGate = new();
    private int _desyncsWritten;

    public RelayServerCore Core { get; }
    public int ActualPort { get; private set; }
    public int ConnectionCount
    {
        get { lock (_connectionsGate) return _connections.Count; }
    }

    public TcpRelayServer(TcpRelayOptions? options = null)
    {
        _options = options ?? new TcpRelayOptions();
        Core = new RelayServerCore(_options.Relay);
        _listener = new TcpListener(_options.BindAddress, _options.Port);
    }

    public void Start()
    {
        _listener.Start();
        ActualPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
        _ = Task.Run(TickLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token)
                    .ConfigureAwait(false);
                client.NoDelay = true;
                int id = Core.RegisterConnection();
                if (id < 0)
                {
                    client.Close();
                    continue;
                }

                var connection = new Connection
                {
                    Id = id,
                    Client = client,
                    Stream = client.GetStream(),
                    WindowStartMs = Environment.TickCount64,
                };
                lock (_connectionsGate)
                    _connections[id] = connection;
                _ = Task.Run(() => ReadLoop(connection));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* listener stopped */ }
    }

    private async Task TickLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(Math.Max(1, _options.TickMs), _stop.Token).ConfigureAwait(false);
                try
                {
                    lock (_dispatchGate)
                        Flush(Core.AdvanceTick());
                    WriteNewDesyncFiles();
                }
                catch (Exception ex)
                {
                    // A failed relay tick must be visible; silently exiting the
                    // loop leaves clients in the lobby/tick-0 forever.
                    Console.Error.WriteLine($"[relay] tick loop error: {ex}");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ReadLoop(Connection connection)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                byte[]? payload = Framing.ReadFrame(connection.Stream);
                if (payload is null) break;

                if (!CheckRate(connection))
                    break;

                NetMessage message;
                try
                {
                    message = Framing.Decode(payload);
                }
                catch (Exception)
                {
                    break; // malformed frame: drop this connection only
                }
                lock (_dispatchGate)
                {
                    IReadOnlyList<RelayOutput> outputs = Core.Handle(connection.Id, message);
                    Flush(outputs);
                }
                WriteNewDesyncFiles();
            }
        }
        catch (Exception)
        {
            // peer went away or sent garbage; handled below
        }
        finally
        {
            Cleanup(connection);
        }
    }

    private bool CheckRate(Connection connection)
    {
        long now = Environment.TickCount64;
        lock (connection.Gate)
        {
            if (now - connection.WindowStartMs >= 1000)
            {
                connection.WindowStartMs = now;
                connection.WindowFrames = 0;
            }
            connection.WindowFrames++;
            return connection.WindowFrames <= _options.MaxFramesPerSecond;
        }
    }

    private void Cleanup(Connection connection)
    {
        lock (_connectionsGate)
            _connections.Remove(connection.Id);
        try
        {
            lock (_dispatchGate)
                Flush(Core.Disconnect(connection.Id));
        }
        catch { /* shutting down */ }
        try { connection.Client.Close(); } catch { /* already gone */ }
    }

    private void Flush(IReadOnlyList<RelayOutput> outputs)
    {
        foreach (RelayOutput output in outputs)
        {
            Connection? connection;
            lock (_connectionsGate)
            {
                if (!_connections.TryGetValue(output.ConnectionId, out connection))
                    continue;
            }

            byte[] payload;
            try
            {
                payload = Framing.Encode(output.Message);
            }
            catch (Exception ex)
            {
                // An oversize/failed frame would leave a permanent tick gap;
                // close this connection so the client reconnects instead.
                Console.Error.WriteLine(
                    $"[relay] failed to encode {output.Message.Type}: {ex.Message}");
                try { connection.Client.Close(); } catch { /* already gone */ }
                continue;
            }

            try
            {
                lock (connection.Gate)
                {
                    Framing.WriteFrame(connection.Stream, payload);
                    connection.Stream.Flush();
                }
            }
            catch (Exception)
            {
                // The reader loop will clean the connection up; closing here
                // wakes it up if the write failed on a half-open socket.
                try { connection.Client.Close(); } catch { /* already gone */ }
            }
        }
    }

    private void WriteNewDesyncFiles()
    {
        // Best effort: clients also save full diagnostics locally.
        IReadOnlyList<DesyncInfo> desyncs = Core.DesyncSnapshot();
        while (_desyncsWritten < desyncs.Count)
        {
            DesyncInfo info = desyncs[_desyncsWritten++];
            try
            {
                var replay = new ReplayFile
                {
                    GameVersion = GameInfo.Version,
                    Seed = Core.RoomSeed(info.RoomCode) ?? 0,
                    EndedTick = info.Tick,
                    Result = "desync",
                };
                foreach (GameCommand command in Core.CommandLog(info.RoomCode))
                {
                    replay.Commands.Add(new ReplayCommand
                    {
                        Tick = command.Tick,
                        Owner = command.Owner,
                        Sequence = command.Sequence,
                        Command = command,
                    });
                }
                Directory.CreateDirectory("desyncs");
                string path = $"desyncs/desync-{info.RoomCode}-{info.Tick}.json";
                DesyncReport.Save(path, replay, info.Tick, info.HashA, info.HashB,
                    "state hash mismatch");
                Console.WriteLine(
                    $"[relay] desync in room {info.RoomCode} at tick {info.Tick} -> {path}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[relay] desync save failed: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { /* already stopped */ }
        Connection[] snapshot;
        lock (_connectionsGate)
            snapshot = _connections.Values.ToArray();
        foreach (Connection connection in snapshot)
        {
            try { connection.Client.Close(); } catch { /* already gone */ }
        }
        _stop.Dispose();
    }
}
