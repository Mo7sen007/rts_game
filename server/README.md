# Relay server on a Linux VPS (Azure B1, x86_64)

The relay is a small headless .NET program. It never runs the simulation:
clients send commands, the server orders them, stamps a future tick
(default delay 3 ticks = 300 ms) and broadcasts each tick's commands to both
clients. Plain TCP, no TLS, no accounts, no anti-cheat.

The published binary is **self-contained** — nothing needs to be installed on
the VPS itself (not even .NET).

## 1. Get the binary

### Option A — download the prebuilt release (recommended)

Grab `server-linux-x64.tar.gz` from the releases page:

```bash
curl -fsSL -O \
  https://github.com/Mo7sen007/rts_game/releases/download/v0.2.0/server-linux-x64.tar.gz
```

### Option B — build it yourself

On your own machine, from the repo root:

```bash
./server/publish.sh
# or, to build everything (server + both game clients) locally:
./release.sh
```

This builds `server/publish/BreadAndPowder.Server` (or
`release/server-linux-x64.tar.gz`). Copy that to the VPS.

## 2. Prepare the VPS

SSH into the VM (Ubuntu 24.04, x86_64), note its public IP, then create the
service user and install directory:

```bash
sudo adduser --system --group --home /opt/bread-relay bread-relay
sudo install -d -o bread-relay -g bread-relay /opt/bread-relay
sudo install -d -o bread-relay -g bread-relay /opt/bread-relay/desyncs
```

Copy the tarball to the VPS and extract it:

```bash
# from your machine:
scp release/server-linux-x64.tar.gz you@<VM-IP>:/tmp/

# on the VPS:
sudo tar -xzf /tmp/server-linux-x64.tar.gz -C /opt/bread-relay
sudo chown -R bread-relay:bread-relay /opt/bread-relay
sudo chmod +x /opt/bread-relay/BreadAndPowder.Server
```

If you built it yourself, copy the single binary instead:

```bash
scp server/publish/BreadAndPowder.Server you@<VM-IP>:/tmp/
ssh you@<VM-IP> \
  'sudo install -o bread-relay -g bread-relay -m 0755 /tmp/BreadAndPowder.Server /opt/bread-relay/'
```

## 3. Install the systemd service

Copy `server/bread-relay.service` to `/etc/systemd/system/`:

```bash
# from your machine:
scp server/bread-relay.service you@<VM-IP>:/tmp/

# on the VPS:
sudo install -m 0644 /tmp/bread-relay.service /etc/systemd/system/
```

(If you prefer to write it inline, use the contents of
`server/bread-relay.service` — it runs as `bread-relay`, working directory
`/opt/bread-relay`, `ExecStart=/opt/bread-relay/BreadAndPowder.Server --port 5055 --delay 3`,
with `ReadWritePaths=/opt/bread-relay/desyncs`.)

## 4. Open the firewall (two layers on Azure)

1. **Azure portal**: VM -> Networking -> Add inbound port rule:
   - Source: Any, Destination port: **5055**, Protocol: TCP, Action: Allow,
     Name: `bread-relay`.
2. **On the VM** (if `ufw` is active):

```bash
sudo ufw allow 5055/tcp
sudo ufw status
```

## 5. Start the service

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

Verify the port is listening and reachable from your own PC:

```bash
# on the VPS:
ss -ltnp | grep 5055

# from your PC (Linux/macOS):
nc -vz <VM-IP> 5055
```

Change the port or command delay by editing `ExecStart` in
`/etc/systemd/system/bread-relay.service` (e.g. `--port 5055 --delay 3
--max-lead 50`), then `sudo systemctl restart bread-relay`. Remember that a
port change must match the Azure NSG rule and the address players type in
the game menu. Options can also be set via environment variables
(`BP_PORT`, `BP_DELAY`, `BP_TICK_MS`, `BP_BIND`, `BP_MAX_ROOMS`,
`BP_MAX_CONNECTIONS`, `BP_MAX_LEAD`).

## 6. Play

1. In the game menu (Windows `Game.exe` or Linux `BreadAndPowder.x86_64`),
   enter the server address as `<VM-IP>:5055`.
2. One player picks **Host**, gets a 4-character room code and shares it.
3. The other picks **Join**, enters the same address and code.
4. Both pick sides/map, press **Ready**, and the match starts.

Both clients must have the same game version / balance / map files.

## 7. Updates and logs

### Automatic update from your machine (recommended)

From the repo root on your PC (needs `ssh`, `scp`, `sudo` on the VPS and the
existing `bread-relay` service):

```bash
./server/deploy-update.sh root@<VM-IP>
```

By default it builds the current checkout with `./server/publish.sh`, copies
the binary over SSH, stops the service, keeps a timestamped backup of the old
binary, installs the new one, and restarts `bread-relay`. It then verifies
that:

- the service is active,
- exactly one TCP listener on port 5055 belongs to the service process,
- the startup banner reports the expected protocol version.

If verification fails, the previous binary is restored and the service is
restarted automatically.

Other ways to run it:

```bash
# Reuse the most recently built binary instead of building again:
./server/deploy-update.sh root@<VM-IP> --no-build

# Download a published release's server-linux-x64.tar.gz and install it
# (pass --protocol to also verify the banner against that release's version):
./server/deploy-update.sh root@<VM-IP> --release <TAG> --protocol <VERSION>

# Install an existing binary / directory / tarball:
./server/deploy-update.sh root@<VM-IP> --artifact release/server-linux-x64.tar.gz

# Run on the VPS itself:
./server/deploy-update.sh --local --artifact server/publish/BreadAndPowder.Server

# Avoid typing the host every time:
export BREAD_RELAY_HOST=root@<VM-IP>
./server/deploy-update.sh

# Use a specific SSH private key / non-standard SSH port:
./server/deploy-update.sh mo@<VM-IP> -i ~/path/to/key.pem
./server/deploy-update.sh mo@<VM-IP> -i ~/path/to/key.pem --ssh-port 2222
```

Useful flags: `--service NAME`, `--service-user USER`, `--install-dir PATH`,
`--port PORT`, `--protocol VERSION`, `-i/--identity PATH`, `--ssh-port PORT`,
`--help`. The default protocol version is read from `Protocol/GameInfo.cs`
for local builds. `BREAD_RELAY_IDENTITY` and `BREAD_RELAY_SSH_PORT` can also
provide the key path and SSH port defaults.

If the script fails at the SSH check with `Permission denied (publickey)` or
`scp: Connection closed`, the relay server was not reached yet: test
`ssh -i /path/to/key mo@<VM-IP> true` first and pass the same `-i` key (or set
`BREAD_RELAY_IDENTITY`) to the deploy script.

> Remember to rebuild/update both **game clients** as well when a release
> fixes client-side behaviour; updating only the relay does not update the
> game code players run.

### Manual update (fallback)

Download the new `server-linux-x64.tar.gz`, stop the service, extract over
`/opt/bread-relay`, `chown` it back to `bread-relay`, and restart:

```bash
sudo systemctl stop bread-relay
sudo tar -xzf /tmp/server-linux-x64.tar.gz -C /opt/bread-relay
sudo chown -R bread-relay:bread-relay /opt/bread-relay
sudo systemctl start bread-relay
```

- **Logs**: `journalctl -u bread-relay -f`.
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
- A **Windows VPS** works too: build `BreadAndPowder.Server.exe` with
  `./server/publish-win.sh` and follow `server/setup-windows.md` (firewall
  rule + NSSM service).
