using BreadAndPowder.Net;
using BreadAndPowder.Protocol;
using BreadAndPowder.Sim;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class NetLockstepTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private sealed class SimHost : ISimHost
    {
        public Simulation Sim { get; }
        public SimHost(Simulation sim) => Sim = sim;
        public long TickCount => Sim.TickCount;
        public bool IsFinished => Sim.Winner is not null;
        public void ScheduleAt(long tick, GameCommand command) => Sim.ScheduleCommandAt(tick, command);
        public void Step() => Sim.Step();
        public ulong ComputeHash() => Sim.ComputeStateHash();
    }

    private sealed class TrickleStream : Stream
    {
        private readonly MemoryStream _inner;
        public TrickleStream(byte[] data) => _inner = new MemoryStream(data);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, Math.Min(count, 3));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ------------------------------------------------------------ framing

    [Fact]
    public void Framing_RoundTripsThroughSplitReads()
    {
        var message = new NetMessage
        {
            Type = NetMsg.Tick,
            Tick = 42,
            Commands = new List<GameCommand>
            {
                Commands.GroupMove(Faction.Enemy, new[] { 3, 1 }, H(5, 2), SquadMoveMode.AttackMove),
            },
        };

        using var stream = new MemoryStream();
        Framing.WriteFrame(stream, Framing.Encode(message));
        Framing.WriteFrame(stream, Framing.Encode(NetMessage.Of(NetMsg.Ping)));
        stream.Position = 0;

        using var trickle = new TrickleStream(stream.ToArray());
        byte[]? first = Framing.ReadFrame(trickle);
        byte[]? second = Framing.ReadFrame(trickle);
        Assert.NotNull(first);
        Assert.NotNull(second);

        NetMessage decoded = Framing.Decode(first!);
        Assert.Equal(NetMsg.Tick, decoded.Type);
        Assert.Equal(42, decoded.Tick);
        Assert.Equal(1, decoded.Commands[0].Kind);
        Assert.Equal(new[] { 3, 1 }, decoded.Commands[0].Ids);
        Assert.Equal(NetMsg.Ping, Framing.Decode(second!).Type);
        Assert.Null(Framing.ReadFrame(trickle));
    }

    [Fact]
    public void Framing_RejectsOversizeLength()
    {
        byte[] bogus = { 0xFF, 0xFF, 0xFF, 0x7F };
        using var stream = new TrickleStream(bogus);
        Assert.Throws<InvalidDataException>(() => Framing.ReadFrame(stream));
    }

    // ------------------------------------------------------------ relay core

    private sealed class RelayHarness
    {
        public RelayServerCore Core { get; } = new(new RelayOptions
        {
            CommandDelayTicks = 3,
            MaxLeadTicks = 1000,
        });
        public int Host;
        public int Guest;
        public string Code = string.Empty;
        public NetMessage? HostStart;
        public NetMessage? GuestStart;

        public static RelayHarness Started()
        {
            var harness = new RelayHarness();
            harness.Host = harness.Core.RegisterConnection();
            harness.Guest = harness.Core.RegisterConnection();
            harness.Deliver(harness.Host, NetMessage.Hello("Host", "v1", "bal", "maph", "testmap"));
            var created = harness.Deliver(harness.Host, new NetMessage
            {
                Type = NetMsg.CreateRoom,
                GameVersion = "v1",
                BalanceHash = "bal",
                MapHash = "maph",
                MapKey = "testmap",
                Seed = 99,
            });
            harness.Code = created.Single(o => o.Message.Type == NetMsg.RoomCreated).Message.RoomCode;

            harness.Deliver(harness.Guest, NetMessage.Hello("Guest", "v1", "bal", "maph", "testmap"));
            var joined = harness.Deliver(harness.Guest, new NetMessage
            {
                Type = NetMsg.JoinRoom,
                RoomCode = harness.Code,
            });
            harness.HostStart = joined.Single(o => o.ConnectionId == harness.Host).Message;
            harness.GuestStart = joined.Single(o => o.ConnectionId == harness.Guest).Message;
            return harness;
        }

        public List<RelayOutput> Deliver(int conn, NetMessage message) =>
            Core.Handle(conn, message).ToList();

        public List<RelayOutput> Submit(int conn, GameCommand command) =>
            Deliver(conn, new NetMessage { Type = NetMsg.Command, Command = command });

        public List<RelayOutput> Advance(int ticks = 1)
        {
            var all = new List<RelayOutput>();
            for (int i = 0; i < ticks; i++)
                all.AddRange(Core.AdvanceTick());
            return all;
        }
    }

    private static GameCommand Move(Faction owner, int squadId, Hex target) =>
        Commands.GroupMove(owner, new[] { squadId }, target, SquadMoveMode.Move);

    [Fact]
    public void Relay_RejectsMismatchedBalanceOnJoin()
    {
        var harness = new RelayHarness();
        int host = harness.Core.RegisterConnection();
        harness.Deliver(host, NetMessage.Hello("Host", "v1", "bal", "maph", "testmap"));
        var created = harness.Deliver(host, new NetMessage
        {
            Type = NetMsg.CreateRoom,
            GameVersion = "v1", BalanceHash = "bal", MapHash = "maph", MapKey = "testmap", Seed = 1,
        });
        string code = created.Single(o => o.Message.Type == NetMsg.RoomCreated).Message.RoomCode;

        int guest = harness.Core.RegisterConnection();
        harness.Deliver(guest, NetMessage.Hello("Guest", "v1", "OTHER", "maph", "testmap"));
        var joined = harness.Deliver(guest, new NetMessage
        {
            Type = NetMsg.JoinRoom,
            RoomCode = code,
        });

        Assert.Contains(joined, o => o.Message.Type == NetMsg.Error &&
                                     o.Message.Message.Contains("balance"));
        Assert.False(harness.Core.RoomExists(code) && harness.Advance(1)
            .Any(o => o.Message.Type == NetMsg.Start));
    }

    [Fact]
    public void Relay_StampsCommandsWithDelayOwnerAndSequence()
    {
        RelayHarness harness = RelayHarness.Started();
        Assert.Equal(99UL, harness.HostStart!.Seed);
        Assert.Equal(3, harness.HostStart.CommandDelay);
        Assert.Equal(0, harness.HostStart.Slot);
        Assert.Equal(1, harness.GuestStart!.Slot);

        var accepted = harness.Submit(harness.Guest, Move(Faction.Player, 7, H(3, 0)));
        GameCommand stamped = accepted.Single(o => o.Message.Type == NetMsg.CommandAccepted)
            .Message.Command!;
        Assert.Equal(1, stamped.Owner);          // server overrides the claimed owner
        Assert.Equal(3, stamped.Tick);           // current tick 0 + delay 3
        Assert.Equal(1, stamped.Sequence);

        var ticks = harness.Advance(3)
            .Where(o => o.Message.Type == NetMsg.Tick && o.ConnectionId == harness.Host)
            .Select(o => o.Message)
            .ToList();
        Assert.Equal(3, ticks.Count);
        Assert.Empty(ticks[0].Commands);
        Assert.Empty(ticks[1].Commands);
        Assert.Single(ticks[2].Commands);
        Assert.Equal(7, ticks[2].Commands[0].Ids[0]);

        // Ordering inside a tick: owner 0 before owner 1, then sequence.
        harness.Submit(harness.Guest, Move(Faction.Enemy, 8, H(4, 0)));
        harness.Submit(harness.Host, Move(Faction.Player, 9, H(5, 0)));
        var later = harness.Advance(3)
            .Where(o => o.Message.Type == NetMsg.Tick && o.ConnectionId == harness.Host)
            .Select(o => o.Message)
            .Last();
        Assert.Equal(new[] { 9, 8 }, later.Commands.Select(c => c.Ids[0]));
    }

    [Fact]
    public void Relay_DropsMalformedCommands()
    {
        RelayHarness harness = RelayHarness.Started();
        var bad = Move(Faction.Player, 1, H(1, 0));
        bad.Ids = new int[300];
        var accepted = harness.Submit(harness.Host, bad);
        Assert.Empty(accepted);
        Assert.Equal(1, harness.Core.DroppedMessages);

        var ticks = harness.Advance(5);
        Assert.All(ticks.Where(o => o.Message.Type == NetMsg.Tick),
            o => Assert.Empty(o.Message.Commands));
    }

    [Fact]
    public void Relay_HoldsTicksWhenAClientStopsAcking()
    {
        var core = new RelayServerCore(new RelayOptions
        {
            CommandDelayTicks = 1,
            MaxLeadTicks = 3,
        });
        int a = core.RegisterConnection();
        int b = core.RegisterConnection();
        void Send(int conn, NetMessage m) => core.Handle(conn, m).ToList().ForEach(_ => { });
        Send(a, NetMessage.Hello("A", "v1", "bal", "maph", "testmap"));
        var created = core.Handle(a, new NetMessage
        {
            Type = NetMsg.CreateRoom,
            GameVersion = "v1", BalanceHash = "bal", MapHash = "maph", MapKey = "testmap",
        }).ToList();
        string code = created.Single(o => o.Message.Type == NetMsg.RoomCreated).Message.RoomCode;
        Send(b, NetMessage.Hello("B", "v1", "bal", "maph", "testmap"));
        core.Handle(b, new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code }).ToList();

        // B never acks: the server may run at most MaxLeadTicks ahead of tick 0.
        int broadcast = 0;
        for (int i = 0; i < 20; i++)
            broadcast += core.AdvanceTick().Count(o => o.Message.Type == NetMsg.Tick);
        Assert.Equal(4, broadcast / 2); // ticks 1..4 (lead 4 > 3 then holds)

        var ackB = NetMessage.Of(NetMsg.Ack);
        ackB.Tick = 4;
        core.Handle(b, ackB).ToList();
        var ackA = NetMessage.Of(NetMsg.Ack);
        ackA.Tick = 4;
        core.Handle(a, ackA).ToList();
        var more = core.AdvanceTick();
        Assert.Contains(more, o => o.Message.Type == NetMsg.Tick && o.Message.Tick == 5);
    }

    [Fact]
    public void Relay_DetectsHashMismatchAndStops()
    {
        RelayHarness harness = RelayHarness.Started();
        harness.Advance(2);
        harness.Deliver(harness.Host, new NetMessage
        {
            Type = NetMsg.StateHash, Tick = 50, Hash = 111,
        });
        var outputs = harness.Deliver(harness.Guest, new NetMessage
        {
            Type = NetMsg.StateHash, Tick = 50, Hash = 222,
        });

        Assert.Contains(outputs, o => o.Message.Type == NetMsg.Desync &&
                                      o.Message.HashA == 111 && o.Message.HashB == 222);
        Assert.Single(harness.Core.Desyncs);
        // No further ticks are broadcast for a desynced room.
        Assert.DoesNotContain(harness.Advance(3), o => o.Message.Type == NetMsg.Tick);
    }

    [Fact]
    public void Relay_SurrenderEndsTheMatch()
    {
        RelayHarness harness = RelayHarness.Started();
        var outputs = harness.Deliver(harness.Guest, NetMessage.Of(NetMsg.Surrender));
        Assert.Equal(2, outputs.Count(o => o.Message.Type == NetMsg.MatchEnd));
        Assert.All(outputs.Where(o => o.Message.Type == NetMsg.MatchEnd),
            o => Assert.Equal(0, o.Message.WinnerSlot));
        Assert.DoesNotContain(harness.Advance(2), o => o.Message.Type == NetMsg.Tick);
    }

    // ------------------------------------------------------------ two-client lockstep (lagged hub)

    /// <summary>Routes client transports through a RelayServerCore with tick lag.</summary>
    private sealed class Hub
    {
        public RelayServerCore Core { get; } = new(new RelayOptions
        {
            CommandDelayTicks = 3,
            MaxLeadTicks = 1000,
        });

        public sealed class Endpoint : IMessageTransport
        {
            private readonly Hub _hub;
            public int ConnId;
            public readonly ConcurrentQueue<NetMessage> Inbox = new();
            public bool IsConnected => true;
            public Endpoint(Hub hub, int connId) { _hub = hub; ConnId = connId; }
            public void Send(NetMessage message) => _hub.RouteFromClient(this, message);
            public bool TryReceive(out NetMessage message)
            {
                bool ok = Inbox.TryDequeue(out NetMessage? found);
                message = found!;
                return ok;
            }
            public void Dispose() { }
        }

        private readonly Dictionary<int, Endpoint> _endpoints = new();
        private readonly List<(int Due, Endpoint To, NetMessage Msg)> _inFlight = new();
        public int LagTicks { get; set; } = 2;
        public int Iteration { get; private set; }

        public (Endpoint Transport, int ConnId) Connect()
        {
            int connId = Core.RegisterConnection();
            var endpoint = new Endpoint(this, connId);
            _endpoints[connId] = endpoint;
            return (endpoint, connId);
        }

        private void RouteFromClient(Endpoint from, NetMessage message) =>
            Enqueue(Core.Handle(from.ConnId, message));

        private void Enqueue(IReadOnlyList<RelayOutput> outputs)
        {
            foreach (RelayOutput output in outputs)
            {
                if (_endpoints.TryGetValue(output.ConnectionId, out Endpoint? to))
                    _inFlight.Add((Iteration + LagTicks, to, output.Message));
            }
        }

        /// <summary>One server tick plus delivery of messages whose lag has elapsed.</summary>
        public void Step()
        {
            Iteration++;
            Enqueue(Core.AdvanceTick());
            for (int i = _inFlight.Count - 1; i >= 0; i--)
            {
                if (_inFlight[i].Due <= Iteration)
                {
                    _inFlight[i].To.Inbox.Enqueue(_inFlight[i].Msg);
                    _inFlight.RemoveAt(i);
                }
            }
        }
    }

    [Fact]
    public void TwoClients_StayInLockstepThroughLaggedHub()
    {
        var rows = new[] { new string('G', 20) };
        Simulation template = TestData.MakeSimulation(
            rows,
            typedSquads: new[] { ("West", 2, 0, "pikeman") },
            typedEnemySquads: new[] { ("East", 17, 0, "pikeman") });
        var simA = new Simulation(TestData.Balance, template.Map, seed: 99);
        var simB = new Simulation(TestData.Balance, template.Map, seed: 99);

        var hub = new Hub { LagTicks = 2 };
        (IMessageTransport transportA, int connA) = hub.Connect();
        (IMessageTransport transportB, int connB) = hub.Connect();

        const string bal = "bal";
        const string maph = "maph";
        transportA.Send(NetMessage.Hello("West", "v1", bal, maph, "testmap"));
        transportB.Send(NetMessage.Hello("East", "v1", bal, maph, "testmap"));

        var clientA = new LockstepClientCore(new SimHost(simA), transportA, 0);
        var clientB = new LockstepClientCore(new SimHost(simB), transportB, 1);
        var recorderA = new MatchRecorder(simA, GameInfo.Version, "testmap", maph, bal, 99);
        var recorderB = new MatchRecorder(simB, GameInfo.Version, "testmap", maph, bal, 99);
        clientA.AfterStep = () => recorderA.CaptureTick();
        clientB.AfterStep = () => recorderB.CaptureTick();

        transportA.Send(new NetMessage
        {
            Type = NetMsg.CreateRoom,
            GameVersion = "v1", BalanceHash = bal, MapHash = maph, MapKey = "testmap", Seed = 99,
        });

        NetMessage? startA = null;
        NetMessage? startB = null;
        string? code = null;
        for (int i = 0; i < 500 && (startA is null || startB is null); i++)
        {
            hub.Step();
            foreach (NetMessage m in transportA.Drain())
            {
                if (m.Type == NetMsg.RoomCreated) code = m.RoomCode;
                if (m.Type == NetMsg.Start) startA = m;
                clientA.Handle(m);
            }
            foreach (NetMessage m in transportB.Drain())
            {
                if (m.Type == NetMsg.Start) startB = m;
                clientB.Handle(m);
            }
            if (code is not null && startB is null && i == 3)
            {
                transportB.Send(new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });
            }
        }
        Assert.NotNull(startA);
        Assert.NotNull(startB);
        Assert.Empty(hub.Core.Desyncs);

        int squadA = simA.Squads.Single(s => s.Owner == Faction.Player).Id;
        int squadB = simB.Squads.Single(s => s.Owner == Faction.Enemy).Id;

        for (int iter = 0; iter < 220; iter++)
        {
            hub.Step();
            if (iter == 5)
            {
                clientA.SubmitLocal(Move(Faction.Player, squadA, H(10, 0)));
                clientB.SubmitLocal(Move(Faction.Enemy, squadB, H(9, 0)));
            }
            clientA.Poll();
            clientB.Poll();
            if (simA.TickCount == simB.TickCount && simA.TickCount % 50 == 0 && simA.TickCount > 0)
                Assert.Equal(simA.ComputeStateHash(), simB.ComputeStateHash());
        }

        Assert.Equal(simA.TickCount, simB.TickCount);
        Assert.True(simA.TickCount > 150, $"tick {simA.TickCount}");
        Assert.Equal(simA.ComputeStateHash(), simB.ComputeStateHash());
        Assert.Empty(hub.Core.Desyncs);
        Assert.False(clientA.Desynced);
        Assert.False(clientB.Desynced);

        // Both recorders describe the same match and verify.
        Assert.Equal(recorderA.Replay.Commands.Count, recorderB.Replay.Commands.Count);
        ReplayVerifyResult verify = ReplayVerifier.Verify(
            recorderA.Replay, TestData.Balance, template.Map);
        Assert.True(verify.Success, verify.Message);
    }

    // ------------------------------------------------------------ real TCP loopback

    [Fact]
    public void TwoTcpClients_CompleteALockstepMatch()
    {
        var rows = new[] { new string('G', 20) };
        Simulation template = TestData.MakeSimulation(
            rows,
            typedSquads: new[] { ("West", 2, 0, "pikeman") },
            typedEnemySquads: new[] { ("East", 17, 0, "pikeman") });
        var simA = new Simulation(TestData.Balance, template.Map, seed: 99);
        var simB = new Simulation(TestData.Balance, template.Map, seed: 99);

        using var server = new TcpRelayServer(new TcpRelayOptions
        {
            Port = 0,
            TickMs = 10,
            Relay = new RelayOptions { CommandDelayTicks = 3, MaxLeadTicks = 1000 },
        });
        server.Start();
        int port = server.ActualPort;
        Assert.True(port > 0);

        using var transportA = new TcpClientTransport("127.0.0.1", port);
        using var transportB = new TcpClientTransport("127.0.0.1", port);

        const string bal = "bal";
        const string maph = "maph";
        transportA.Send(NetMessage.Hello("West", "v1", bal, maph, "testmap"));
        transportB.Send(NetMessage.Hello("East", "v1", bal, maph, "testmap"));

        var clientA = new LockstepClientCore(new SimHost(simA), transportA, 0);
        var clientB = new LockstepClientCore(new SimHost(simB), transportB, 1);

        transportA.Send(new NetMessage
        {
            Type = NetMsg.CreateRoom,
            GameVersion = "v1", BalanceHash = bal, MapHash = maph, MapKey = "testmap", Seed = 99,
        });

        string? code = null;
        bool startedA = false;
        bool startedB = false;
        int squadA = simA.Squads.Single(s => s.Owner == Faction.Player).Id;
        int squadB = simB.Squads.Single(s => s.Owner == Faction.Enemy).Id;
        bool submitted = false;
        long deadline = Environment.TickCount64 + 30000;

        while (Environment.TickCount64 < deadline)
        {
            foreach (NetMessage m in transportA.Drain())
            {
                if (m.Type == NetMsg.RoomCreated) code = m.RoomCode;
                if (m.Type == NetMsg.Start) startedA = true;
                clientA.Handle(m);
            }
            foreach (NetMessage m in transportB.Drain())
            {
                if (m.Type == NetMsg.Start) startedB = true;
                clientB.Handle(m);
            }

            if (code is not null && !startedB)
            {
                transportB.Send(new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });
                code = null;
            }

            clientA.Pump();
            clientB.Pump();

            if (startedA && startedB && !submitted)
            {
                clientA.SubmitLocal(Move(Faction.Player, squadA, H(10, 0)));
                clientB.SubmitLocal(Move(Faction.Enemy, squadB, H(9, 0)));
                submitted = true;
            }

            if (submitted && simA.TickCount >= 120 && simB.TickCount >= 120 &&
                simA.TickCount == simB.TickCount)
                break;
            Thread.Sleep(5);
        }

        Assert.True(submitted, "clients never started");
        Assert.True(simA.TickCount >= 120, $"A tick {simA.TickCount}");
        Assert.True(simB.TickCount >= 120, $"B tick {simB.TickCount}");
        Assert.Equal(simA.TickCount, simB.TickCount);
        Assert.Equal(simA.ComputeStateHash(), simB.ComputeStateHash());
        Assert.Empty(server.Core.Desyncs);

        clientB.SendSurrender();
        long surrenderDeadline = Environment.TickCount64 + 10000;
        while (Environment.TickCount64 < surrenderDeadline && clientA.MatchEndMessage is null)
        {
            clientA.Poll();
            Thread.Sleep(5);
        }
        Assert.NotNull(clientA.MatchEndMessage);
        Assert.Equal(0, clientA.MatchEndMessage!.WinnerSlot);
        Assert.Equal("surrender", clientA.MatchEndMessage.Reason);
    }
}
