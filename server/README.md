# Relay server on an Azure B1 VPS (x86_64)

The relay is a small headless .NET program. It never runs the simulation:
clients send commands, the server orders them, stamps a future tick
(default delay 3 ticks = 300 ms) and broadcasts each tick's commands to both
clients. Plain TCP, no TLS, no accounts, no anti-cheat.

## 1. Build the binary (on your own machine)

```bash
./server/publish.sh
```

This publishes a single self-contained `linux-x64` executable to
`server/publish/BreadAndPowder.Server`. Nothing needs to be installed on the
VPS itself — not even .NET.

## 2. Prepare the VPS

Create the VM (Ubuntu 24.04, B1), note its public IP, then SSH in:

```bash
sudo adduser --system --group --home /opt/bread-relay bread-relay
sudo install -d -o bread-relay -g bread-relay /opt/bread-relay
```

Copy the binary and the unit file:

```bash
scp server/publish/BreadAndPowder.Server you@<VM-IP>:/tmp/
scp server/bread-relay.service you@<VM-IP>:/tmp/
ssh you@<VM-IP> \
  'sudo install -o bread-relay -g bread-relay -m 0755 /tmp/BreadAndPowder.Server /opt/bread-relay/ &&
   sudo install -m 0644 /tmp/bread-relay.service /etc/systemd/system/'
```

## 3. Open the firewall (two layers on Azure)

1. **Azure portal**: VM -> Networking -> Add inbound port rule:
   - Source: Any, Destination port: **5055**, Protocol: TCP, Action: Allow,
     Name: `bread-relay`.
2. **On the VM** (if `ufw` is active):

```bash
sudo ufw allow 5055/tcp
sudo ufw status
```

## 4. Start the service

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now bread-relay
sudo systemctl status bread-relay
journalctl -u bread-relay -f
```

You should see:

```
Bread & Powder relay listening on 0.0.0.0:5055 (tick 100 ms, command delay 3 ticks, ...). Ctrl+C to stop.
```

Change the port or command delay by editing `ExecStart` in
`/etc/systemd/system/bread-relay.service` (e.g. `--port 5055 --delay 3
--max-lead 50`), then `sudo systemctl restart bread-relay`. Remember that a
port change must match the Azure NSG rule and the address players type in
the game menu.

## 5. Play

In the game menu (or via env vars), the host enters the VM address as
`1.2.3.4:5055`, creates a room and shares the 4-character code. The guest
enters the same address and code. Both versions/balance/maps must match.

## 6. Updates and logs

- **Update**: rebuild with `./server/publish.sh`, `scp` the new binary over
  `/opt/bread-relay/BreadAndPowder.Server`, then
  `sudo systemctl restart bread-relay`.
- **Logs**: `journalctl -u bread-relay`.
- **Desync diagnostics**: written to `/opt/bread-relay/desyncs/` when both
  clients disagree about state (also saved on each client).

## Notes

- A B1 (single burstable vCPU) is plenty: the relay only shuffles small JSON
  command batches at 10 Hz per room.
- Traffic is tiny (a few KB/s per match). Watch the VM's bandwidth alerts if
  you host many rooms.
- There is no TLS or password: anyone who knows the address and a room code
  can join that room. Treat the port as a party line, and only share codes
  with your opponent.
