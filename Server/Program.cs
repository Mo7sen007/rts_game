using BreadAndPowder.Net;
using BreadAndPowder.Protocol;
using System.Net;

string? Arg(string name) =>
    args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

int IntArg(string name, int fallback)
{
    string? value = Arg(name) ?? Environment.GetEnvironmentVariable("BP_" + name.TrimStart('-').ToUpperInvariant().Replace('-', '_'));
    return int.TryParse(value, out int parsed) ? parsed : fallback;
}

var options = new TcpRelayOptions
{
    BindAddress = IPAddress.TryParse(Arg("--bind") ?? Environment.GetEnvironmentVariable("BP_BIND") ?? "0.0.0.0",
        out IPAddress? bind) ? bind : IPAddress.Any,
    Port = IntArg("--port", 5055),
    TickMs = IntArg("--tick-ms", 100),
    Relay = new RelayOptions
    {
        CommandDelayTicks = IntArg("--delay", GameInfo.DefaultCommandDelayTicks),
        MaxLeadTicks = IntArg("--max-lead", 50),
        MaxRooms = IntArg("--max-rooms", 64),
        MaxConnections = IntArg("--max-connections", 256),
    },
};

using var server = new TcpRelayServer(options);
server.Start();
Console.WriteLine(
    $"Bread & Powder relay listening on {options.BindAddress}:{server.ActualPort} " +
    $"(tick {options.TickMs} ms, command delay {options.Relay.CommandDelayTicks} ticks, " +
    $"protocol {GameInfo.Version}). Ctrl+C to stop.");

using var shutdown = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    shutdown.Set();
};
shutdown.Wait();
Console.WriteLine("[relay] shut down.");
