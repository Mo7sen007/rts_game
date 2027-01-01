using BreadAndPowder.Protocol;
using System.Net.Sockets;

namespace BreadAndPowder.Net;

/// <summary>TCP client transport with TCP_NODELAY and background framing reads.</summary>
public sealed class TcpClientTransport : IMessageTransport
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly object _sendGate = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<NetMessage> _inbox = new();
    private volatile bool _disposed;
    private volatile bool _connected = true;

    public bool IsConnected => _connected && !_disposed;
    public string? ConnectionError { get; private set; }

    public TcpClientTransport(string host, int port, int connectTimeoutMs = 10000)
    {
        _client = new TcpClient { NoDelay = true };
        Task connect = _client.ConnectAsync(host, port);
        if (!connect.Wait(connectTimeoutMs))
        {
            _client.Close();
            throw new TimeoutException($"connect to {host}:{port} timed out");
        }
        connect.GetAwaiter().GetResult();
        _stream = _client.GetStream();
        _ = Task.Run(ReadLoop);
    }

    public void Send(NetMessage message)
    {
        if (_disposed || !_connected) return;
        byte[] payload;
        try
        {
            payload = Framing.Encode(message);
        }
        catch (InvalidDataException)
        {
            return; // oversize outbound frames are dropped, never crash the game
        }

        lock (_sendGate)
        {
            try
            {
                Framing.WriteFrame(_stream, payload);
                _stream.Flush();
            }
            catch (Exception ex)
            {
                _connected = false;
                ConnectionError = ex.Message;
            }
        }
    }

    public bool TryReceive(out NetMessage message)
    {
        bool ok = _inbox.TryDequeue(out NetMessage? found);
        message = found!;
        return ok;
    }

    private void ReadLoop()
    {
        try
        {
            while (!_disposed)
            {
                byte[]? payload = Framing.ReadFrame(_stream);
                if (payload is null) break;
                _inbox.Enqueue(Framing.Decode(payload));
            }
        }
        catch (Exception ex)
        {
            ConnectionError = ex.Message;
        }
        finally
        {
            _connected = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _connected = false;
        try { _client.Close(); } catch { /* already gone */ }
    }
}
