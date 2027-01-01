# Bread & Powder — Windows VPS setup guide (relay server)

The relay server publishes as a self-contained Windows .exe, so a Windows VPS
(e.g. Azure B1 / Windows Server 2022) needs nothing installed — not even .NET.

## 1. Build the Windows binary (on your own machine)

```bash
./server/publish-win.sh
```

This produces `server/publish-win/BreadAndPowder.Server.exe`. Copy that whole
folder to the Windows VPS.

## 2. Open the firewall

The relay listens on TCP **5055** by default. Open that port in:

* **Azure portal**: VM -> Networking -> Add inbound port rule — Destination port
  `5055`, Protocol `TCP`, Action `Allow`, Name `bread-relay`.
* **Windows Defender Firewall** (on the VM), inbound rule:
  ```powershell
  New-NetFirewallRule -DisplayName "BreadRelay" -Direction Inbound `
    -LocalPort 5055 -Protocol TCP -Action Allow
  ```

## 3. Run as a service

Use [NSSM](https://nssm.cc/) (Non-Sucking Service Manager) to run the relay as
a Windows service:

```powershell
nssm install BreadRelay "C:\bread-relay\BreadAndPowder.Server.exe" "--port 5055"
nssm set BreadRelay AppDirectory "C:\bread-relay"
nssm set BreadRelay Start SERVICE_AUTO_START
nssm set BreadRelay Restart 1
nssm start BreadRelay
```

View logs:

```powershell
Get-EventLog -LogName Application -Source "BreadRelay" -Newest 20
```

Or run in a console first to verify:

```powershell
.\BreadAndPowder.Server.exe --port 5055 --delay 3
```

## 4. Options

| Option | Default | Meaning |
|--------|---------|---------|
| `--port` | 5055 | TCP port for clients |
| `--tick-ms` | 100 | Room tick period (100 ms = 10 Hz) |
| `--delay` | 3 | Command delay in ticks (300 ms at 10 Hz) |
| `--max-lead` | 50 | How far ahead the server may run before pausing |
| `--max-rooms` | 64 | Max concurrent rooms |
| `--max-connections` | 256 | Max concurrent connections |

Example: `.\BreadAndPowder.Server.exe --port 5055 --delay 3`

## 5. Play

Players connect from the game menu to `<VPS-IP>:5055`, enter the room code,
press Ready, and play lockstep PvP.

## 6. Updates

Stop the service, replace `BreadAndPowder.Server.exe` with the newly built
one from `./server/publish-win.sh`, restart the service.
