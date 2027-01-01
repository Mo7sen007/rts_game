# Bread & Powder — GitHub public repo

This repository contains the full Bread & Powder source: deterministic C#
simulation, Godot 4.8 Mono client, deterministic-lockstep relay server, and
tests.

## Repo layout

| Path | Contents |
|------|----------|
| `Sim/` | Plain-C# deterministic simulation (no Godot references) |
| `Protocol/` | Versioned command, replay, wire-message and hash types (shared by client + server) |
| `Net/` | Lockstep client core, relay core, TCP framing/transports |
| `Server/` | Headless relay console host (`Server.csproj`) |
| `Game/` | Godot Mono game client (`Game.csproj`, scripts, data maps/balance) |
| `Tools/Replay/` | Replay verifier console |
| `server/` | Publish scripts, systemd unit, Windows/Linux VPS setup guides |

## Build

Linux/macOS (server + client build scripts need .NET 10 SDK at `~/.dotnet10`):

```bash
./server/publish.sh          # linux-x64 relay .exe
./server/publish-win.sh      # win-x64 relay .exe
./Game/publish-win.sh        # Windows Desktop Godot export (needs Godot export templates)
./run.sh                     # start the game (Linux, Godot Mono)
```

Online smoke test (three terminals):

```bash
dotnet run --project Server -- --port 5055
BP_NET_ROLE=host BP_NAME=Alice ./run.sh
BP_NET_ROLE=join BP_NAME=Bob BP_ROOM=XXXX BP_LAG_MS=120 ./run.sh
```

Tests:

```bash
./test.sh
```

## Publishing to GitHub

1. Create an empty **public** repo on GitHub (do not initialize it with a
   README/LICENSE/gitignore — this repo already has them).
2. From this machine:

```bash
cd /home/mo7sen007/Projects/rts_game
git remote add origin https://github.com/<YOUR-USER>/<YOUR-REPO>.git
git branch -M main
git push -u origin main
```

If you have an SSH key set up instead:

```bash
git remote add origin git@github.com:<YOUR-USER>/<YOUR-REPO>.git
git branch -M main
git push -u origin main
```

3. CI/CD release pipeline is pre-configured at
   `.github/workflows/release.yml`. It runs on every `v*` tag and:

   - builds and runs the .NET test suite,
   - publishes a self-contained **Linux x64** relay server tarball,
   - exports the Godot game client for **Linux x64** and **Windows x64**,
   - creates a GitHub Release with all three artifacts attached.

   No extra secrets are needed — `GITHUB_TOKEN` is provided automatically.
   To cut a release, just push a tag:

   ```bash
   git tag v0.1.0
   git push origin v0.1.0
   ```

   The Windows server setup guide is at `server/setup-windows.md`; the Linux
   systemd unit is at `server/bread-relay.service`.

## License

Add a `LICENSE` file if you want one — none is committed yet.
