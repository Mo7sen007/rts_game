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
        private static int _seedCounter = 1000;
        public RelayServerCore Core { get; } = new(new RelayOptions
        {
            CommandDelayTicks = 3,
            MaxLeadTicks = 1000,
            SeedFactory = () => (ulong)(++_seedCounter),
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
            harness.Deliver(harness.Guest, new NetMessage
            {
                Type = NetMsg.JoinRoom,
                RoomCode = harness.Code,
            });
            harness.Deliver(harness.Host, NetMessage.Of(NetMsg.Ready));
            var started = harness.Deliver(harness.Guest, NetMessage.Of(NetMsg.Ready));
            harness.HostStart = started.Single(o => o.ConnectionId == harness.Host &&
                o.Message.Type == NetMsg.Start).Message;
            harness.GuestStart = started.Single(o => o.ConnectionId == harness.Guest &&
                o.Message.Type == NetMsg.Start).Message;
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
        core.Handle(a, NetMessage.Of(NetMsg.Ready)).ToList();
        core.Handle(b, NetMessage.Of(NetMsg.Ready)).ToList();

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
        private static int _seedCounter = 1000;
        public RelayServerCore Core { get; } = new(new RelayOptions
        {
            CommandDelayTicks = 3,
            MaxLeadTicks = 1000,
            SeedFactory = () => (ulong)(++_seedCounter),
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
        bool hostReadied = false;
        bool guestReadied = false;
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
            if (code is not null && !hostReadied)
            {
                transportA.Send(NetMessage.Of(NetMsg.Ready));
                hostReadied = true;
            }
            if (code is not null && startB is null && i == 3)
            {
                transportB.Send(new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });
                transportB.Send(NetMessage.Of(NetMsg.Ready));
                guestReadied = true;
            }
        }
        Assert.True(hostReadied && guestReadied);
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
        bool hostReadied = false;
        bool guestReadied = false;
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

            if (code is not null && !hostReadied)
            {
                transportA.Send(NetMessage.Of(NetMsg.Ready));
                hostReadied = true;
            }
            if (code is not null && !startedB && !guestReadied)
            {
                transportB.Send(new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });
                transportB.Send(NetMessage.Of(NetMsg.Ready));
                guestReadied = true;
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

    // ------------------------------------------------------------ stage 3: lobby

    [Fact]
    public void Lobby_StartsOnlyWhenBothPlayersAreReady()
    {
        var harness = new RelayHarness();
        int host = harness.Core.RegisterConnection();
        int guest = harness.Core.RegisterConnection();
        harness.Deliver(host, NetMessage.Hello("Host", "v1", "bal", "maph", "testmap"));
        string code = harness.Deliver(host, new NetMessage
        {
            Type = NetMsg.CreateRoom,
            GameVersion = "v1", BalanceHash = "bal", MapHash = "maph", MapKey = "testmap", Seed = 5,
        }).Single(o => o.Message.Type == NetMsg.RoomCreated).Message.RoomCode;
        harness.Deliver(guest, NetMessage.Hello("Guest", "v1", "bal", "maph", "testmap"));
        harness.Deliver(guest, new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });

        // Joined but not ready: no ticks flow.
        Assert.DoesNotContain(harness.Advance(3), o => o.Message.Type == NetMsg.Tick);

        harness.Deliver(host, NetMessage.Of(NetMsg.Ready));
        Assert.DoesNotContain(harness.Advance(2), o => o.Message.Type == NetMsg.Tick);

        var started = harness.Deliver(guest, NetMessage.Of(NetMsg.Ready));
        Assert.Equal(2, started.Count(o => o.Message.Type == NetMsg.Start));
        Assert.Contains(harness.Advance(1), o => o.Message.Type == NetMsg.Tick);
    }

    [Fact]
    public void Lobby_SidePickMovesAndConflictsAreRejected()
    {
        var harness = new RelayHarness();
        int host = harness.Core.RegisterConnection();
        harness.Deliver(host, NetMessage.Hello("Host", "v1", "bal", "maph", "testmap"));
        string code = harness.Deliver(host, new NetMessage
        {
            Type = NetMsg.CreateRoom,
            GameVersion = "v1", BalanceHash = "bal", MapHash = "maph", MapKey = "testmap", Seed = 5,
        }).Single(o => o.Message.Type == NetMsg.RoomCreated).Message.RoomCode;

        var picked = new NetMessage { Type = NetMsg.SidePick, Slot = 1 };
        var outputs = harness.Deliver(host, picked);
        Assert.Contains(outputs, o => o.Message.Type == NetMsg.LobbyState &&
                                      o.ConnectionId == host && o.Message.Slot == 1);

        int guest = harness.Core.RegisterConnection();
        harness.Deliver(guest, NetMessage.Hello("Guest", "v1", "bal", "maph", "testmap"));
        harness.Deliver(guest, new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });
        var conflict = harness.Deliver(guest, new NetMessage { Type = NetMsg.SidePick, Slot = 1 });
        Assert.Contains(conflict, o => o.Message.Type == NetMsg.Error);
    }

    [Fact]
    public void Lobby_OnlyHostCanChangeTheMap()
    {
        var harness = new RelayHarness();
        int host = harness.Core.RegisterConnection();
        int guest = harness.Core.RegisterConnection();
        harness.Deliver(host, NetMessage.Hello("Host", "v1", "bal", "maph", "testmap"));
        string code = harness.Deliver(host, new NetMessage
        {
            Type = NetMsg.CreateRoom,
            GameVersion = "v1", BalanceHash = "bal", MapHash = "maph", MapKey = "testmap", Seed = 5,
        }).Single(o => o.Message.Type == NetMsg.RoomCreated).Message.RoomCode;
        harness.Deliver(guest, NetMessage.Hello("Guest", "v1", "bal", "maph", "testmap"));
        harness.Deliver(guest, new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });

        var guestSet = harness.Deliver(guest, new NetMessage
        {
            Type = NetMsg.SetMap, MapKey = "other", MapHash = "otherhash",
        });
        Assert.DoesNotContain(guestSet, o => o.Message.Type == NetMsg.LobbyState &&
                                             o.Message.MapKey == "other");

        var hostSet = harness.Deliver(host, new NetMessage
        {
            Type = NetMsg.SetMap, MapKey = "other", MapHash = "otherhash",
        });
        Assert.Contains(hostSet, o => o.Message.Type == NetMsg.LobbyState &&
                                      o.Message.MapKey == "other");
    }

    [Fact]
    public void Pause_BudgetExpiryAndResume()
    {
        RelayHarness harness = RelayHarness.Started();

        var pause = harness.Deliver(harness.Host, new NetMessage
        {
            Type = NetMsg.PauseRequest, Paused = true, PauseSeconds = 1,
        });
        Assert.Contains(pause, o => o.Message.Type == NetMsg.PauseState &&
                                    o.Message.Paused && o.Message.PauseSlot == 0);
        Assert.Equal(2, pause.First(o => o.Message.Type == NetMsg.PauseState).Message.PausesLeft[0]);

        // Ticks stop while paused; the pause auto-expires after 1 s (10 ticks).
        var during = harness.Advance(5);
        Assert.DoesNotContain(during, o => o.Message.Type == NetMsg.Tick);
        var resumed = harness.Advance(6);
        Assert.Contains(resumed, o => o.Message.Type == NetMsg.PauseState && !o.Message.Paused);
        Assert.Contains(harness.Advance(1), o => o.Message.Type == NetMsg.Tick);

        // Burn the remaining pauses quickly (guest resumes each), then a 4th is refused.
        for (int i = 0; i < 2; i++)
        {
            harness.Deliver(harness.Host, new NetMessage
            {
                Type = NetMsg.PauseRequest, Paused = true, PauseSeconds = 5,
            });
            var resume = harness.Deliver(harness.Guest, new NetMessage
            {
                Type = NetMsg.PauseRequest, Paused = false,
            });
            Assert.Contains(resume, o => o.Message.Type == NetMsg.PauseState && !o.Message.Paused);
        }
        var refused = harness.Deliver(harness.Host, new NetMessage
        {
            Type = NetMsg.PauseRequest, Paused = true, PauseSeconds = 5,
        });
        Assert.DoesNotContain(refused, o => o.Message.Type == NetMsg.PauseState && o.Message.Paused);
        Assert.Contains(harness.Advance(1), o => o.Message.Type == NetMsg.Tick);
    }

    [Fact]
    public void Disconnect_PausesThenForfeitsAfterGrace()
    {
        RelayHarness harness = RelayHarness.Started();
        harness.Advance(3);

        var outputs = harness.Core.Disconnect(harness.Guest);
        Assert.Contains(outputs, o => o.ConnectionId == harness.Host &&
                                      o.Message.Type == NetMsg.PauseState &&
                                      o.Message.Paused && o.Message.DisconnectedSlot == 1);
        Assert.DoesNotContain(harness.Advance(10), o => o.Message.Type == NetMsg.Tick);

        var end = harness.Advance(1000);
        Assert.Contains(end, o => o.Message.Type == NetMsg.MatchEnd &&
                                      o.Message.WinnerSlot == 0 &&
                                      o.Message.Reason == "forfeit");
    }

    [Fact]
    public void Reconnect_ReceivesStartAndFullCommandLog()
    {
        RelayHarness harness = RelayHarness.Started();
        harness.Submit(harness.Host, Move(Faction.Player, 1, H(3, 0)));
        harness.Submit(harness.Guest, Move(Faction.Enemy, 2, H(4, 0)));
        harness.Advance(10);

        harness.Core.Disconnect(harness.Guest);
        int rejoined = harness.Core.RegisterConnection();
        harness.Deliver(rejoined, NetMessage.Hello("Guest", "v1", "bal", "maph", "testmap"));
        var outputs = harness.Deliver(rejoined, new NetMessage
        {
            Type = NetMsg.Reconnect,
            RoomCode = harness.Code,
            Slot = 1,
            Name = "Guest",
        });

        NetMessage start = outputs.Single(o => o.Message.Type == NetMsg.Start).Message;
        Assert.Equal(1, start.Slot);
        Assert.Equal(99UL, start.Seed);
        NetMessage log = outputs.Single(o => o.Message.Type == NetMsg.LogReplay).Message;
        Assert.Equal(2, log.Commands.Count);
        Assert.True(log.Tick >= 10);

        // The room resumes ticking for both connections.
        var ticks = harness.Advance(2);
        Assert.Contains(ticks, o => o.ConnectionId == rejoined && o.Message.Type == NetMsg.Tick);
        Assert.Contains(ticks, o => o.ConnectionId == harness.Host && o.Message.Type == NetMsg.Tick);
    }

    [Fact]
    public void Rematch_ResetsRoomToLobbyWithFreshSeed()
    {
        RelayHarness harness = RelayHarness.Started();
        harness.Submit(harness.Host, Move(Faction.Player, 1, H(3, 0)));
        harness.Advance(5);
        harness.Deliver(harness.Guest, NetMessage.Of(NetMsg.Surrender));

        var firstRequest = harness.Deliver(harness.Host, NetMessage.Of(NetMsg.RematchRequest));
        Assert.DoesNotContain(firstRequest, o => o.Message.Type == NetMsg.LobbyState);

        var reset = harness.Deliver(harness.Guest, NetMessage.Of(NetMsg.RematchRequest));
        Assert.Equal(2, reset.Count(o => o.Message.Type == NetMsg.LobbyState &&
                                         o.Message.Reason == "rematch"));
        Assert.Empty(harness.Core.CommandLog(harness.Code));
        Assert.DoesNotContain(harness.Advance(2), o => o.Message.Type == NetMsg.Tick);

        harness.Deliver(harness.Host, NetMessage.Of(NetMsg.Ready));
        var started = harness.Deliver(harness.Guest, NetMessage.Of(NetMsg.Ready));
        NetMessage start = started.First(o => o.Message.Type == NetMsg.Start).Message;
        Assert.True(start.Seed > 1000, $"seed {start.Seed}");
    }

    [Fact]
    public void Client_PauseBlocksSteppingUntilResumed()
    {
        Simulation template = TestData.MakeSimulation(new[] { new string('G', 10) });
        var sim = new Simulation(TestData.Balance, template.Map, seed: 5);
        (MemoryTransport clientSide, MemoryTransport peer) = MemoryTransport.CreatePair();
        var host = new SimHost(sim);
        var core = new LockstepClientCore(host, clientSide, 0);

        peer.Send(new NetMessage { Type = NetMsg.Tick, Tick = 1 });
        Assert.Equal(1, core.Poll());
        Assert.Equal(1, sim.TickCount);

        peer.Send(new NetMessage { Type = NetMsg.PauseState, Paused = true, PauseSlot = 1 });
        peer.Send(new NetMessage { Type = NetMsg.Tick, Tick = 2 });
        Assert.Equal(0, core.Poll());
        Assert.Equal(1, sim.TickCount);

        peer.Send(new NetMessage { Type = NetMsg.PauseState, Paused = false });
        Assert.Equal(1, core.Poll());
        Assert.Equal(2, sim.TickCount);
    }

    [Fact]
    public void TwoTcpClients_TicksQueuedBeforeClientCreation_AreNotLost()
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
            Relay = new RelayOptions { CommandDelayTicks = 2, MaxLeadTicks = 4 },
        });
        server.Start();

        using var transportA = new TcpClientTransport("127.0.0.1", server.ActualPort);
        using var transportB = new TcpClientTransport("127.0.0.1", server.ActualPort);
        const string bal = "bal";
        const string maph = "maph";
        transportA.Send(NetMessage.Hello("West", "v1", bal, maph, "testmap"));
        transportB.Send(NetMessage.Hello("East", "v1", bal, maph, "testmap"));
        transportA.Send(new NetMessage
        {
            Type = NetMsg.CreateRoom,
            GameVersion = "v1", BalanceHash = bal, MapHash = maph, MapKey = "testmap",
            Seed = 99,
        });

        // Read only up to Start on each connection, like the real client did
        // before constructing LockstepClientCore (BuildWorld delay). Anything
        // after Start must stay queued.
        NetMessage? startA = null;
        NetMessage? startB = null;
        string? code = null;
        bool hostReadied = false;
        bool guestJoined = false;
        long lobbyDeadline = Environment.TickCount64 + 15000;
        while ((startA is null || startB is null) && Environment.TickCount64 < lobbyDeadline)
        {
            if (startA is null)
            {
                while (transportA.TryReceive(out NetMessage message))
                {
                    if (message.Type == NetMsg.RoomCreated) code = message.RoomCode;
                    if (message.Type == NetMsg.Start) { startA = message; break; }
                }
            }
            if (startB is null)
            {
                while (transportB.TryReceive(out NetMessage message))
                {
                    if (message.Type == NetMsg.Start) { startB = message; break; }
                }
            }
            if (code is not null && !hostReadied)
            {
                transportA.Send(NetMessage.Of(NetMsg.Ready));
                hostReadied = true;
            }
            if (code is not null && !guestJoined)
            {
                transportB.Send(new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });
                transportB.Send(NetMessage.Of(NetMsg.Ready));
                guestJoined = true;
            }
            if (startA is null || startB is null) Thread.Sleep(2);
        }
        Assert.NotNull(startA);
        Assert.NotNull(startB);

        // Let the relay broadcast ticks while no lockstep client exists.
        Thread.Sleep(250);

        var clientA = new LockstepClientCore(new SimHost(simA), transportA, 0);
        var clientB = new LockstepClientCore(new SimHost(simB), transportB, 1);
        int firstA = clientA.Poll();
        int firstB = clientB.Poll();
        Assert.InRange(firstA, 2, 5);
        Assert.Equal(firstA, firstB);
        Assert.Equal(firstA, simA.TickCount);
        Assert.Equal(firstB, simB.TickCount);

        // The ack for those queued ticks must let the relay continue past MaxLeadTicks.
        long resumeDeadline = Environment.TickCount64 + 15000;
        while (Environment.TickCount64 < resumeDeadline &&
               (simA.TickCount < 30 || simB.TickCount < 30))
        {
            clientA.Poll();
            clientB.Poll();
            Thread.Sleep(5);
        }
        Assert.True(simA.TickCount >= 30, $"A tick {simA.TickCount}");
        Assert.True(simB.TickCount >= 30, $"B tick {simB.TickCount}");
        Assert.Equal(simA.TickCount, simB.TickCount);
        Assert.Equal(simA.ComputeStateHash(), simB.ComputeStateHash());
        Assert.Empty(server.Core.Desyncs);
    }

    [Fact]
    public async Task Relay_CoreIsThreadSafeUnderConcurrentTraffic()
    {
        int seed = 500;
        var core = new RelayServerCore(new RelayOptions
        {
            CommandDelayTicks = 2,
            MaxLeadTicks = 1000,
            MaxRooms = 128,
            MaxConnections = 256,
            SeedFactory = () => (ulong)Interlocked.Increment(ref seed),
        });
        const int pairs = 6;
        var rooms = new List<(int Host, int Guest, string Code)>();

        for (int i = 0; i < pairs; i++)
        {
            int host = core.RegisterConnection();
            int guest = core.RegisterConnection();
            core.Handle(host, NetMessage.Hello($"H{i}", "v1", "bal", "maph", "testmap"));
            var created = core.Handle(host, new NetMessage
            {
                Type = NetMsg.CreateRoom,
                GameVersion = "v1", BalanceHash = "bal", MapHash = "maph", MapKey = "testmap",
            }).ToList();
            string code = created.Single(o => o.Message.Type == NetMsg.RoomCreated).Message.RoomCode;
            core.Handle(guest, NetMessage.Hello($"G{i}", "v1", "bal", "maph", "testmap"));
            core.Handle(guest, new NetMessage { Type = NetMsg.JoinRoom, RoomCode = code });
            core.Handle(host, NetMessage.Of(NetMsg.Ready));
            core.Handle(guest, NetMessage.Of(NetMsg.Ready));
            rooms.Add((host, guest, code));
        }

        var errors = new ConcurrentBag<Exception>();
        var tasks = new List<Task>();
        void Guarded(Action action)
        {
            try { action(); }
            catch (Exception ex) { errors.Add(ex); }
        }

        tasks.Add(Task.Run(() => Guarded(() =>
        {
            for (int i = 0; i < 300; i++)
            {
                IReadOnlyList<RelayOutput> outputs = core.AdvanceTick();
                if (outputs is null) throw new InvalidOperationException("null outputs");
                Thread.SpinWait(50);
            }
        })));

        foreach ((int host, int guest, string code) in rooms)
        {
            foreach (int conn in new[] { host, guest })
            {
                int captured = conn;
                tasks.Add(Task.Run(() => Guarded(() =>
                {
                    int owner = captured == host ? 0 : 1;
                    for (int i = 0; i < 40; i++)
                    {
                        var ping = NetMessage.Of(NetMsg.Ping);
                        ping.ClientTimeMs = 123;
                        core.Handle(captured, ping);
                        var ack = NetMessage.Of(NetMsg.Ack);
                        ack.Tick = 100;
                        core.Handle(captured, ack);
                        var command = Commands.GroupMove(
                            owner == 0 ? Faction.Player : Faction.Enemy,
                            new[] { 1 }, H(3, 0), SquadMoveMode.Move);
                        var outputs = core.Handle(captured, new NetMessage
                        {
                            Type = NetMsg.Command,
                            Command = command,
                        });
                        if (!outputs.Any(o => o.Message.Type == NetMsg.CommandAccepted))
                            throw new InvalidOperationException("command was not accepted");
                        if (!core.RoomExists(code))
                            throw new InvalidOperationException("room disappeared");
                        if (core.RoomSeed(code) is null)
                            throw new InvalidOperationException("seed missing");
                        if (core.CommandLog(code) is null)
                            throw new InvalidOperationException("command log missing");
                        _ = core.RoomCount;
                    }
                })));
            }
        }

        tasks.Add(Task.Run(() => Guarded(() =>
        {
            for (int i = 0; i < 40; i++)
            {
                int conn = core.RegisterConnection();
                if (conn < 0) throw new InvalidOperationException("connection cap reached");
                core.Handle(conn, NetMessage.Hello($"T{i}", "v1", "bal", "maph", "testmap"));
                var created = core.Handle(conn, new NetMessage
                {
                    Type = NetMsg.CreateRoom,
                    GameVersion = "v1", BalanceHash = "bal", MapHash = "maph",
                    MapKey = "testmap", Seed = (ulong)(i + 1),
                }).ToList();
                if (!created.Any(o => o.Message.Type == NetMsg.RoomCreated))
                    throw new InvalidOperationException("churn room creation failed");
                core.Disconnect(conn).ToList();
            }
        })));

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Empty(errors);
        Assert.Equal(pairs, core.RoomCount);
        foreach ((_, _, string code) in rooms)
            Assert.Equal(80, core.CommandLog(code).Count);
        Assert.All(core.CommandLog(rooms[0].Code), c => Assert.True(c.Sequence > 0));
        Assert.Equal(0, core.DroppedMessages);
    }
}
