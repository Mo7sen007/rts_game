# Bread & Powder

A logistics-first RTS prototype in Godot 4.8 (.NET) and C#.

**Current stage: online PvP Stage 3 complete — menu, lobby, reconnect, rematch.**
Milestone 6 Stage 3 Step 3 (headless runner/report) remains pending.

Milestone 6 Stage 1 added three unit types, seeded combat, counters, terrain
defence, supply/hunger modifiers, routs, retreats, supply healing, auto-attacks,
focus orders and battle presentation. **Stage 2** added town recruiting queues,
army limits, rally points, building hit points and destruction, the Siege
Workshop and catapults. **Stage 3 Step 1** adds a fair, deterministic AI
opponent (Builder by default) that runs its economy: shipments, roads/repairs,
warehouses/workshop placement, upgraded depots, iron mines, recruiting, rally
points, road guards, tactics, raids and siege — always through the same commands
and costs a player has.

The map now renders as a 3D Kenney hex-tile world under a fixed, slightly tilted
orthographic camera. Rules and controls are unchanged; overlays project onto the
tilted tiles.

The simulation and renderer are deliberately separate:

```
Sim/      Plain C# simulation. No Godot references.
Game/     Godot project: 3D tile world plus 2D screen overlays, JSON data.
Tests/    xUnit tests for simulation rules.
```

The simulation runs at a fixed 10 ticks per second. The renderer paces it with a
plain-C# `SimClock` that supports pause and 1×/2×/3× speed; orders are written
straight into simulation state, so they work while paused. All movement,
production, timers, supply and hunger use integer units with seeded RNG and
stable ordering.

## Run

```bash
./run.sh
```

`run.sh` rebuilds the C# assembly and starts Godot. Set `BP_NO_BUILD=1` to skip
the build when nothing changed. The default map is **Iron Marches** (60×40);
`BP_MAP=two_fords ./run.sh` loads the smaller legacy map.

Godot imports the Kenney GLB models into `Game/.godot/imported` (that cache is
not tracked). On a fresh clone, run the import pass once:

```bash
godot-mono --headless --path Game --import
```


### Note about this machine's .NET install

Godot 4.8 Mono targets .NET 10. The system .NET SDK here is 11.0.101 but the
matching .NET 11 runtime is not installed, so the system `dotnet` command fails
to launch. A local .NET 10 SDK is installed at `~/.dotnet10`; `run.sh` and
`test.sh` put it first on `PATH`.

## Controls

| Input | Action |
| --- | --- |
| Left-click a squad | Select it |
| Left-drag | Box-select your squads |
| Shift + click / drag | Add to / toggle selection |
| Left-click a building | Select it; towns open the recruit/rally card |
| Left-click a route arrow | Select that shipment: edit, pause, delete, waypoints |
| Right-click a hex | Move selected squads there without attacking (**hold fire**) |
| Ctrl + right-click a hex | **Attack-move**: stop and fight enemies in range, then continue |
| Right-click an enemy squad | Focus that enemy; squads close in and prioritise it |
| Right-click an enemy building | Attack it; catapults bombard from range, others close in |
| Town card | Recruit units, cancel the last order, or set a rally point |
| `R` | Retreat selected squads to the nearest friendly building |
| Hover a battle banner | Explanation of why one side is winning |
| `1` – `9` | Toolbar: Warehouse, Depot, Drop point, Road, Route, Siege Workshop, Farm, Logging post, Iron Mine |
| Farm (`7`) | Place on a grass hex (40 timber, 20 s) to grow food production |
| Logging post (`8`) | Place on a forest hex (40 timber, 20 s) to grow timber production |
| Iron Mine (`9`) | Place on a neutral iron vein in a contested region (60 timber, 30 s) |
| Drop point (`3`) | Click a town/warehouse/depot source (gold ring), then a target hex |
| Road tool (`4`) | Drag along hex edges to build or repair a road; release to order it |
| Shift + drag / left-click | Build several roads / buildings in a row |
| Route tool (`5`) | Click a source, then a destination, drag waypoints, then confirm |
| Siege Workshop (`6`) | Build it after a completed Warehouse to unlock catapults |
| Right-click in route draft | Remove the last waypoint (cancels the draft if none) |
| `Enter` in route draft | Confirm the shipment |
| Guard road | Select squads → card button → click a road segment |
| `B` | Re-open the last building/drop tool, or cancel placement |
| Right-click / `Esc` in a mode | Cancel the current mode |
| `U` | Upgrade the hovered camp or depot (same as the card's Upgrade button) |
| `G` | Jump the camera to the latest alert |
| `Space` | Pause / resume (orders work while paused) |
| `-` / `=` | Speed down / up (1×, 2×, 3×; resumes if paused) |
| `Tab` | Show / hide supply fields |
| `F6` | Toggle the optional battle auto-slow (drop to 1× for a few seconds) |
| `F7` | Show / hide attack range rings for selected and hovered squads |
| `F8` | Save the current match replay immediately |
| `H` | Show / hide the controls overlay |
| `F3` | Show / hide the debug overlay |
| `WASD` / arrows, middle-drag, wheel, `Home` | Pan, zoom, fit the whole map |
| Hover a hex | Tooltip: terrain, buildings, extractors, roads, wagons, loot, squads |
The top bar holds timber, total stored food, iron, wagon pool usage (`wagons used/cap`),
a **+ Wagon · 40** button, Pause/Resume and 1×/2×/3× speed. The alert banner sits
top-right; `[G]` jumps to the latest alert.

## Combat (Milestone 6, Stage 1)

- **Units.** Every squad has **100 HP**. All three types deal **4 HP/s ±10%**
  (seeded) to squads. Base speed is 1 hex/s.

  | Unit | Cost | Speed | Range | Notes |
  | --- | --- | --- | --- | --- |
  | Pikemen | 60 food + 20 timber | 0.9× | 1 | counters cavalry |
  | Cavalry | 90 food + 30 timber | 1.6× | 1 | counters archers, eats 2 rations per meal |
  | Archers | 50 food + 40 timber | 1.0× | 3 | counters pikemen, half damage in melee |
  | Catapults | 40 food + 120 timber | 0.5× | 4 | 20 HP/s to buildings, 1 HP/s to squads, 25 HP |

  Countering deals **1.6×**; the countered side deals **0.7×**.
- **Ranges.** Melee starts when enemies are adjacent. Archers shoot at 3 hexes.
  Idle squads auto-attack the nearest enemy in range; nearby squads join a fight
  whenever they come into range. Selected and hovered squads draw a dashed range
  ring (`F7` toggles them).
- **Orders.** Right-click an enemy to focus it (the squad closes in if needed).
  Right-click a hex is a **Move**: the group walks in formation and holds fire.
  **Ctrl + right-click** is an **Attack-move**: the group stops to fight enemies
  in range and resumes toward the target when the way is clear.
- **Group pace.** A selected group moves at its slowest squad's speed, so
  cavalry does not arrive alone. The pace is computed once when the order is
  issued; hungry/supplied modifiers still apply to each squad afterwards.
- **Contact.** A live battle gets a pulsing double ring and crossed swords at the
  contact point, a **CONTACT** label, and a screen-edge pointer when the fight is
  off-screen. `G` still jumps to the latest battle alert.
- **Auto-slow (option).** Off by default. `F6` turns it on: when a new player
  battle starts, speed drops to 1× for `view.autoSlowSeconds` (4 s) and then
  returns to the previous speed. Changing speed manually cancels the restore.
- **Supply.** Fed squads (the normal hunger state, from a linked field or
  carried rations) deal **+20%** damage and take **10%** less. Hungry **−25%**
  damage; starving **−40%**.
- **Defence.** The defender's tile gives forest **15%**, hills **20%**, mountain
  **30%** less damage; swamp is **−10%** (takes more).
- **Rout.** A squad that takes combat damage down to **25 HP** routs: it runs to
  the nearest friendly building and cannot be ordered until it arrives. It does
  not attack while routing.
- **Retreat.** `R` (or the card button) sends selected squads to the nearest
  friendly building; they stop attacking and take **25%** more damage for **3 s**
  while disengaging. They stay controllable after ordering it.
- **Healing.** Fed squads out of combat (no attack dealt or taken for 2 s) heal
  **2 HP/s**.
- **Presentation.** Every squad shows a health bar and icons for unit type,
  supply, terrain defence and counter advantage/disadvantage. Battles get a
  floating two-colour strength banner; hovering it explains the current
  modifiers. Melee clashes, arrow volleys, cavalry charges, routs and deaths have
  short code-drawn effects, and a battle start raises an alert (`G` jumps).

## Recruiting and siege (Milestone 6, Stage 2)

- **Recruit at the town.** Select your town to open its card. Four buttons queue
  pikemen, cavalry, archers or catapults. Each squad takes **10 s**; food is
  spent from that town and timber from the faction pool when queued. Cancelling
  the last order refunds both.
- **Army limit** is **8 squads**, **+2 per completed warehouse**. Living and
  queued squads both count. If a warehouse is lost the limit drops and new
  orders are blocked until you are back under it.
- **Rally point.** The town card's *Set rally point* button, then click a
  passable hex. New squads spawn on a free hex beside the town and march to the
  rally. A gold flag marks it.
- **Building HP:** town **600**, warehouse **300**, depot **200**, camp **80**,
  drop point **40**, siege workshop **200**. Construction sites are invulnerable
  until complete. Upgrades preserve the damaged fraction. A red bar appears over
  damaged buildings, and the building card shows the exact HP.
- **Siege Workshop:** **200 timber**, **45 s**, requires a **completed
  warehouse**. It unlocks catapult recruiting at the town; destroying it stops
  new catapults but does not delete existing ones.
- **Attacking buildings:** right-click an enemy building to order an attack.
  Pikemen, cavalry and archers only damage buildings **in melee**, for **25%**
  of their normal damage. Catapults bombard from **range 4** for **20 HP/s** and
  also hit squads for **1 HP/s**. A destroyed building is removed, its supply
  field disappears and any recruits queued there are lost.
- **Town walls:** squads within **1 hex** of a living friendly town take **25%**
  less damage. The battle tooltip and squad icons show the bonus.

## Commands, replays and determinism (PvP Stage 1)

Every player and AI action is now a **command**, not a direct state mutation.
`GameRoot` and `AiController` submit `GameCommand` objects through
`Simulation.SubmitCommand`; the command is applied at the start of a future tick
(local single-player: next tick; online: the server-assigned tick). The
`Protocol` project holds the versioned command/replay DTOs so the relay server
can use them without referencing the simulation.

- **Replays** record the match config, every applied command (including AI
  commands) and a state hash every 50 ticks. They are saved to
  `user://replays/` on victory or with `F8`.
- The CLI verifier rebuilds the match from tick 0 and checks every recorded
  hash:
  ```bash
  dotnet run --project Tools/Replay -- user://replays/replay-....json
  ```
  Pass a second argument to point at a data directory if the default
  `Game/data` lookup is not right.
- **State hashes** use a stable FNV-1a 64 implementation, sort dictionaries
  before hashing and never use `System.HashCode`. They cover buildings,
  extractors, squads, shipments, wagons, roads/projects, loot, economies,
  capture progress and the combat RNG state.
- Determinism fixes in this pass: AI road/guard iteration is sorted, AI plans
  have a unique sequence tie-breaker, the town-definition fallback is sorted,
  and `Hex.Line` uses integer cube rounding instead of doubles.
- The simulation remains integer-based; the only floats are presentation
  getters and the optional perf counters.

## Online play (PvP Stage 3: menu, lobby, reconnect, rematch)

Deterministic lockstep over a dumb TCP relay: clients send only commands, the
server stamps each with owner, sequence and a future tick (default delay
**3 ticks** = 300 ms at 10 Hz) and broadcasts identical tick batches to both
clients. A client steps its simulation only for ticks it has received, acks
progress, and sends a state hash every 50 ticks; the server compares hashes
and broadcasts `Desync` (both clients then save a diagnostic with the seed,
command log and both hashes). There is no anti-cheat and the server never
runs the simulation.

The game starts with a menu (**Single Player / Host / Join**). Enter your
name and the server address, pick a map, then Host prints a 4-character room
code. In the lobby both players see names, sides (West/East, pickable) and
the map (host can change it before the match starts); press **Ready** on both
sides to start. The HUD shows ping, client/server tick and remaining pauses.

Server-side rules: each player gets **3 pauses of up to 60 s** (either player
can resume); a disconnect pauses the match for **90 s** - a returning player
rebuilds from the server's command log and resumes, after which they forfeit.
After a match ends, **Restart** requests a rematch; when both players agree
the room resets to the lobby with a fresh seed. `F9` surrenders from the menu
flow too. See `server/README.md` for the Azure B1 (x86_64) deployment:
`./server/publish.sh` builds a self-contained binary, plus a systemd unit
and NSG/`ufw` firewall steps for TCP 5055. To update an existing VPS later,
run `./server/deploy-update.sh user@<VM-IP>` (builds, installs, restarts and
verifies the service with automatic rollback; see `server/README.md` §7).
Clients and relay must be updated together to the same version.

The old env-driven flow still works for two clients on one machine:

```bash
# 1. Relay (headless; --port/--delay/--max-lead configurable, env BP_PORT etc.)
dotnet run --project Server -- --port 5055

# 2. Host client - prints a 4-character room code
BP_NET_ROLE=host BP_NAME=Alice ./run.sh

# 3. Join client (BP_LAG_MS simulates network lag on this client)
BP_NET_ROLE=join BP_NAME=Bob BP_ROOM=XXXX BP_LAG_MS=120 ./run.sh
```

- Both clients must run the same game version, `balance.json` and map
  (`BP_MAP`); mismatches are rejected at join with a reason.
- The joiner plays the east (Enemy) side; selection, orders, HUD resources and
  previews all follow the local side.
- Speed controls and battle auto-slow are disabled online; the top bar shows
  ping and the server/client tick. `F9` surrenders.
- Every online match is recorded like a single-player replay (with the real
  command delay) and saved on victory/defeat/surrender/desync.
- `Server/` references only `Net` + `Protocol` — never the simulation.

## Roads

- Pick the **Road** tool (`4`) and **drag** from a hex across hex edges. A preview
  shows every segment with its cost and the total timber/time; release to order.
  Backtracking the drag removes segments. Esc / right-click closes the tool.
- Cost per segment is by **the hex being entered**: grass 5, forest 8, hills 8,
  swamp 12, mountain 15. Entering a water hex is a bridge span at 30. Any
  segment touching water is a bridge.
- Timber is paid up front. Segments are then built **one at a time in order from
  the start**, 2 s per segment.
- Destroyed segments you own are **repaired** when your drag covers them: 40%
  of the segment's stored build cost (rounded down), 3 s per segment, and the
  repair pauses while any enemy squad is within 1 hex of the segment. Destroyed
  enemy or neutral-rubble segments are rebuilt at full price under your flag.
  Dragging over existing or queued segments skips them at no cost.
- **Squad speed:** both sides move 30% faster on any active road (step cost 769
  instead of the terrain move cost). Wagons move **2.0 hexes/s** on roads and
  **0.8 ÷ terrain move cost** off-road (grass 0.8, forest 0.47, hills 0.57,
  mountain/swamp 0.4). Water can only be crossed along an active bridge.
- **Supply:** roads still cost 0.6 supply per step, so they stretch supply
  fields. A bridge also lets a field cross water.
- **Sabotage:** an enemy squad standing on either endpoint of one of your
  segments accumulates sabotage. After 5 s (10 s for a bridge) the segment is
  destroyed; the progress bar is drawn on the segment and the owner gets an
  alert. Standing off the segment resets the progress.
- **Repair** needs no enemy nearby; **Guard road** (squad card button, then click
  a road segment) sends the selected squads to patrol between the segment's
  passable endpoints. A guarding squad of the owner freezes enemy sabotage on
  every segment with an endpoint within 1 hex of the guard's current hex, and a
  gold dot marks guarded segments.

## Shipments

Wagons only ever move on shipments you create; there are no automatic extractor
wagons any more.

1. Pick **Route** (`5`) and click a source (gold rings mark valid choices):
   - a farm or lumber camp (ships its resource), or
   - a town or warehouse (ships food from its stock).
2. Click a destination:
   - from a farm/lumber camp: a completed town or warehouse;
   - from a town/warehouse: a completed town, warehouse, depot or camp (not the
     same building).
   Drop points are one-off deliveries and never need a route.
3. The fastest path (wagon travel time) is suggested. **Drag on the map** to add
   a waypoint (drag an existing diamond to move it); right-click removes the
   last waypoint. The path is recomputed through the waypoints in order.
4. In the draft panel choose **1–3 wagons** (limited by the shared pool),
   **priority** (Low/Normal/High) and **if road cut** policy (Detour/Wait), then
   press **Create shipment** or `Enter`.
5. Click any route arrow to open its card: change wagons, priority, cut policy,
   pause/resume, **Edit waypoints** (same drag editor, applies on confirm) or
   delete. Enemy routes show a read-only card.

**How a shipment runs**
- Each wagon cycles: wait at the source → **load 3 s** (cargo is taken from the
  source when loading starts) → drive through waypoints to the destination →
  **deliver on arrival** and play a **1 s unload beat** (destination waste
  applies; leftover that does not fit rides back to the source) → drive back
  empty → repeat. The destination stock changes on the arrival tick, not when
  the animation ends.
- Wagons take **partial loads**: a wagon is dispatched whenever the destination
  can accept at least one unit. It loads only what will fit after waste and
  leaves the rest at the source, so a half-full depot still gets supplied
  instead of reporting "full" and waiting.
- Food deliveries apply the destination's waste: town/warehouse 0%, depot 10%,
  camp 25%. Timber from lumber camps becomes spendable timber at a town or
  warehouse. Farm/town shipments carry food only.
- Higher-priority shipments load first when several wagons compete for the same
  source stock. Shipments are otherwise updated in priority then creation order.
- **If a road on the committed path is cut:**
  - **Detour (default):** recompute the fastest path through the same waypoints.
    On land this may simply mean crossing the broken segment as slow off-road
    ground (broken road edges are ordinary terrain); if no path exists the
    shipment is **BLOCKED · no route**.
  - **Wait:** keep the route and hold every wagon until the cut commits are
    active again (repaired). The shipment is **BLOCKED · road cut** meanwhile.
- Route warnings are drawn on the map with the reason: `BLOCKED · road cut —
  waiting for repair`, `BLOCKED · no route`, `STARVED · source empty`,
  `FULL · destination full`, `PAUSED`.

**Wagon pool**
- Shared per faction: 6 at start, **+2 per completed warehouse**, and extra
  wagons at **40 timber** each (top-bar button). Every non-deleted shipment's
  wagon count (including slots waiting to respawn) counts against the pool.
- Destroyed wagons drop their cargo as loot and **return after 15 s** at the
  source of the shipment they belonged to.

**Supply coverage: full reach, effective reach and weak spots**
- Every completed building has two fields. **Full coverage** is its reach at full
  stock and never shrinks; it is the stable planning area drawn with a soft team
  border. All building reach values are multiplied by
  `supply.reachScalePermille` (currently **400**, i.e. coverage reduced by 60%):
  town 8.8, warehouse 6.4, depot 4, camp 2, drop point 0.4 hex-equivalents.
- **Effective coverage** is the field at the current stock, rounded to the nearest
  **5% band** (`supply.fieldBandPermille` 50) so the boundary moves in coarse
  steps instead of after every ration. It has **hysteresis**: a newly unlocked
  band is held until the building loses `supply.releaseBands` bands of stock
  (default 2, i.e. 10% of capacity), one band at a time. A squad eating at the
  edge therefore no longer makes the field flicker wider and narrower. Troops
  are fed only inside effective coverage of a building that has food
  (`FieldHexes`).
- Map legend per hex:
  - **solid team tint** — inside effective coverage of a linked building;
  - **hatched amber on team tint** — inside effective coverage, but the supplying
    building is unlinked/running on local stock;
  - **crossed hex (`X`)** — inside full coverage but currently lost because stock
    is too low for that distance (the weak spot); stock bars and cards show why.
- Hovering any hex explains it in words: effective/linked, effective on local
  stock, “within Town full reach, lost while stock is low (x/y)”, or outside
  coverage (carried rations only). This works even with the overlay hidden (`Tab`).
- A sustained drop can still remove an edge hex; a squad there keeps its
  rations and becomes unsupported without losing food. Emptying a building keeps
  its crossed full coverage visible until it is restocked.

**Linking and "needs route"**
- A town is always linked. Any other supply building (warehouse, depot, camp)
  is **linked only while it has an unblocked, active incoming shipment from a
  town or warehouse**. A paused or blocked incoming route leaves it unlinked
  (hatched field, "running on stock").
- A completed supply building with no incoming shipment at all shows a **needs
  route** badge; extractors show it until they have an outgoing shipment.
- Drop points always run on local stock and never show the badge.

## Legacy map: Two Fords

The map JSON defines enemy starting roads, a front depot and four enemy
shipments (5 of the enemy's 6 wagons):

- `Cinder Field Run` — enemy farm → Ashford, 1 wagon.
- `Hollow Pines Haul` — enemy lumber camp → Ashford, 1 wagon.
- `South Road Run` — Ashford → enemy front depot **Hollow Ford**, 2 wagons,
  high priority, **Wait** on cut, 5 hops along the short exposed road
  (35 timber ×5).
- `East Loop Run` — Ashford → Hollow Ford, 1 wagon, low priority, **Detour**,
  15 hops along the enemy-owned road hugging the eastern map edge.

Park a squad on the short enemy road for 5 s and it collapses: `South Road Run`
blocks (and shows it on the map), while the long eastern loop keeps the depot
linked. The two old ford crossings remain neutral pre-built roads that cannot
be sabotaged.

## Enemy AI (Stage 3 Step 2: tactics, raids and capture)

The enemy is controlled by a deterministic plain-C# `AiController` that only
issues the same commands a player can, at the same costs. Strategy runs every
**5 s**; stance (`Expand`/`Defend`) is held for at least **20 s** unless the
town is threatened, which forces `Defend` immediately. Candidate jobs —
shipments, roads, repairs, buildings, upgrades, recruiting, guards, rally —
are scored by profile weights, value, cost, distance and risk, and the best are
executed within an operation budget (path caching and per-strategy candidate
caps spread the work; decisions never depend on wall-clock time).

In Step 1 the AI links extractors and supply buildings with shipments, builds
roads when the time saved over a 20-trip horizon beats the timber cost, repairs
destroyed segments on its own routes, places warehouses and a Siege Workshop, builds an Iron Mine on a nearby free
vein when iron is below its reserve, and recruits iron-gated units when the pool
allows it,
upgrades depots, keeps the town queue recruiting, sets a rally point and guards
critical (especially bridge) segments. Combat tactics, raids, siege and capture
are Step 2; the headless AI-vs-AI runner and F4 overlay are Step 3. Three
profiles (**Builder** default, **Raider**, **Rusher**) differ only by weights
and warehouse targets in `balance.json`. `BP_AI_PROFILE=raider|rusher` selects
one for testing and `BP_NO_AI=1` disables the AI; `F3` shows its stance, task
count and operation usage.

## Alerts

The latest alert is shown top-right and `G` jumps the camera to it. Alerts are
edge-triggered per situation:

| Alert | Fires when |
| --- | --- |
| `ROAD` | one of your road or bridge segments is destroyed |
| `SHIPMENT` | one of your shipments becomes blocked (road cut / no route) |
| `STOCK` | one of your completed buildings' food crosses down to 20% of capacity (re-arms above 30%) |
| `HUNGER` | one of your squads runs out of food and becomes hungry |

## Other rules

- **Squads** eat 1 food per **3 s** and carry 6 rations (18 s). Inside a friendly
  field with stock they eat from the building, refill their carried food and
  gain +20% speed. Outside supply they eat carried food; at zero they are
  hungry (−25% speed, waived when heading to a friendly stocked field), then
  starving after 45 s and lose 2% health every 5 s.
- **Fields** shrink with stock in 5% bands and grow with deliveries; full
  coverage (at full stock) is always shown crossed where it is currently lost.
  Reach is a budget spent on terrain supply cost or road supply cost (0.6);
  bridges can be crossed and also extend both fields.
- **Economy:** town starts with **300** food (capacity 800), **200** timber and
  **0 iron**. New buildings start empty. Farms make 120 food/min, lumber camps
  90 timber/min and iron mines 90 iron/min into 120-cap buffers.
- **Finite deposits:** every extractor has a limited reserve. The home map
  farms/lumber camps have small reserves (600/500 in Iron Marches), while
  player-built farms/logging posts last 900/750 units. An exhausted site stops
  producing, raises an alert and keeps the spent hex occupied; pick a new site
  or move to the contested regions.
- **New production:** farms and logging posts can be built mid-game. A **farm**
  (`7`) goes only on **grass**; a **logging post** (`8`) goes only on **forest**.
  Each costs **40 timber** and takes **20 s**, starts with an empty buffer (map
  sites still start at 60), and then works exactly like a map farm/lumber camp —
  create a shipment from it to a town/warehouse to haul the output. The ghost
  and tooltip name the required terrain.
- **Iron:** an **Iron Mine** (`9`, 60 timber, 30 s) can only be placed on a
  neutral **iron vein** in a contested region. It produces 90 iron/min into a
  120 buffer; haul it to a town/warehouse by shipment and it joins the faction
  iron pool in the top bar. Iron is spent on stronger units: **cavalry 15**,
  **catapults 25**. Iron is refunded with the rest of a cancelled recruit.
- **Iron Marches:** the default 60×40 map has home basins west and east, a
  north-south river with three fords, and three contested regions (north pass,
  central crossroads, southern fen). Two neutral iron veins sit in each region.
  Home is enough to start, but its deposits are small and it has no iron.
- **Drop points:** `3` opens drop mode. Click one of your completed **towns,
  warehouses or depots** with at least 40 food (gold rings) to choose the
  origin, then click a target hex (click another gold ring to change origin).
  Each drop dispatches a special 70-load wagon for 40 food + 30 timber; it
  arrives with 35% lost (26 food + 19 timber), waits 20 s for a friendly squad
  within 1 hex, and returns (full refund) otherwise. Accepted drops become camps
  automatically with a nearby squad and 15 local timber (15 s, pauses without a
  squad). Camps → depots (60 timber, 30 s) and depots → warehouses (150 timber,
  60 s) upgrade in place via the card button or `U`, preserving absolute stock.
- **Raiding:** any squad adjacent to an enemy wagon destroys it and the cargo
  drops as loot; adjacent squads eat looted food. Enemy squads fight back
  automatically; enemy strategic AI is Stage 3.

## Screen layout and symbols

- Slim top bar, hover tooltip near the cursor, bottom toolbar with costs/reasons,
  bottom-left card (squad, building or shipment) / route draft panel above the
  toolbar, notice pill, alert banner, `H` help overlay, `F3` debug overlay.
- Strong blue = yours, red = enemy. Squads are shields with a badge letter;
  buildings are 3D houses with a team ring and a screen badge using the letters
  (`T W D C X`); extractors are 3D farm/log piles with a grain or timber icon;
  wagons are 3D carts with resource icons; loot is a crate with icons. Terrain is
  modelled with Kenney hex tiles, so hover names the tile in the tooltip instead
  of drawing terrain letters.
  Supply coverage is team-tinted (see above); `Tab` toggles the overlay.
- **Drop points** stand out on the map: an inbound drop is a dashed gold square
  with a gold supply crate and a downward chevron; a delivered drop point is a
  square with `X`, a gold outer ring and a small crate pip, plus food and timber
  bars, a gold wait bar while the wagon waits for a squad, and a conversion bar
  while it becomes a camp. Its full/effective micro-field uses the same
  tint/hatch/cross rules (at 26/40 food only its own hex is effective; the
  neighbours are crossed weak spots). Clicking a drop point shows its stock,
  local timber and wait/convert status in the card.
- **Routes and roads fade unless focused.** Unfocused routes are thin and faint
  with sparse small arrows (enemy routes fainter still); focused routes (selected,
  hovered, being edited, or attached to the selected building) are bold with a
  gold halo when selected. Roads are faded and thinner by default and become
  full strength when they are committed by a focused route, hovered, used by the
  Road tool preview, or targeted by Guard road. Construction, repair, sabotage
  and destroyed-road marks stay readable regardless. Unfocused route warnings
  collapse to a small `!` icon; the full reason text appears when the route is
  selected, hovered or related. Wagon tokens and moving carts stay fully visible
  (wagon leg lines are no longer drawn).

## Tests

```bash
./test.sh
```

217 xUnit tests cover balance loading and validation, hex rules and A* (squad
and wagon cost models, bridges), movement, buildings, supply fields (raw budget
shrinkage, 5% band rounding, hysteresis, full vs effective coverage, per-faction
lost/linked precedence, edge-squad support across band changes, drop-point
micro-fields, roads extending both fields), roads
(costs by terrain/bridge, sequential construction, repair at 40% pausing near
enemies, sabotage timers and alerts, Guard road stopping sabotage, roads
stretching fields), shipments (endpoint/pool/wagon validation, loading and
partial-load planning, arrival-tick delivery and unload timing, road and
off-road speeds, priority ordering, source-empty and destination-full warnings, edit/pause/delete, pool growth and buying wagons,
wait-policy cut blocking + unlink + repair resume, detour re-routing over cut roads
and over newly built roads, blocked-no-route with bridge loss and recovery, pause/resume
mid-route, the enemy
map logistics and cutting its short route, alerts, drop points (including
explicit town/warehouse/depot sources), camps, upgrades,
raiding, starvation, iron mine placement/reserves/delivery/refunds, AI vein
expansion, the two maps and their contested-iron layout, command ordering and
next-tick application, replay round-trips and hash mismatch detection, integer
hex lines, AI determinism across road insertion order, and deterministic
logistics, plus Stage 1 combat (type stats,
counters, ranges and archer melee penalty, seeded damage, supply/hunger/terrain
modifiers, retreat penalty, rout destinations and uncontrollability, out-of-combat
regen, focus orders and chasing, battle clusters and one-shot battle alerts,
cavalry rations, group pace and Move/Attack-move orders), plus Stage 2 siege (building HP, the workshop
warehouse gate, recruiting payment/refunds/limits, catapult unlock and stats,
rally spawning, melee damage to buildings, catapult bombardment, town walls,
destruction cleanup and invulnerable construction sites), plus AI Step 1
(balance cadence/budgets/profiles, shipment linking, warehouse/recruit spending
through player commands, road building when the saving pays, stance defence
override, operation budgets and determinism).

## Data

- `Protocol/`: command, replay, protocol-version, wire-message and stable
  hash types shared by client and relay.
- `Net/`: length framing, TCP/memory/lag transports, the pure relay core
  (`RelayServerCore`), the TCP relay host and the lockstep client core.
- `Server/`: headless relay console host (no simulation reference).
- `Tools/Replay/`: replay verifier console.
- `Game/data/balance.json`
  - `road`: `supplyCost` 600; `terrainCosts` G5 F8 H8 S12 M15; `bridgeCost` 30;
    `buildSecondsPerSegment` 2; `repairSecondsPerSegment` 3;
    `repairCostPermille` 400; `sabotageSeconds` 5; `bridgeSabotageSeconds` 10;
    `guardRadius` 1; `squadSpeedBonusPermille` 300.
  - `logistics`: `wagonCapacity` 60; `wagonRoadSpeedPermillePerSecond` 2000;
    `wagonOffroadSpeedPermillePerSecond` 800; `loadSeconds` 3; `unloadSeconds` 1
    (visual only; cargo is delivered on arrival);
    drop-off settings; `lootFoodPerTick`; `dropWagonCapacity` 70;
    `dropAcceptRadius`; `campBuildRadius`.
  - `routes`: `wagonPool` 6; `wagonsPerWarehouse` 2; `extraWagonTimberCost` 40;
    `wagonRespawnSeconds` 15; `minWagonsPerRoute` 1; `maxWagonsPerRoute` 3;
    `pathCacheSize` 256 (bounded per-simulation path query cache);
    `shipmentRouteUpdatesPerTick` 2 (queued shipment route recomputes per tick).
  - `alerts`: `stockLowPermille` 200; `stockRearmPermille` 300.
  - `supply`: `fieldBandPermille` 50 — stock is rounded to the nearest 5% of
    building capacity for the effective field (at least one band while positive);
    `reachScalePermille` 400 — global multiplier on every building's reach
    (400 = all coverage reduced by 60%; applied to full and effective fields,
    previews and drop points alike); `releaseBands` 2 — hysteresis: the held
    field only shrinks after losing this many bands, one at a time.
  - `view`: besides camera fit padding/spread: `unfocusedRouteAlphaPermille` 240,
    `focusedRouteAlphaPermille` 920, `unfocusedRoadAlphaPermille` 380,
    `focusedRoadAlphaPermille` 1000, `unfocusedRoadWidthPermille` 600,
    `focusedRoadWidthPermille` 1000, `lostHexMarkAlphaPermille` 500,
    `autoSlowOnBattle` false, `autoSlowSeconds` 4 (optional battle slow-down).
  - `squads.eatFoodEveryTicks` 30; `economy.startingTimber` 200;
    `economy.townStartingFood` 300; plus clock rules from Stage 1.
  - `extractors`: farm 120 food/min, lumber 90 timber/min, iron 90 iron/min;
    all have 120 buffers; `reserve` is the finite site yield (-1 = unlimited).
  - `combat`: `damagePerSecond` 4; `damageVariancePermille` 100 (±10% seeded);
    `counterDamagePermille` 1600 / `counteredDamagePermille` 700;
    `suppliedDamagePermille` 1200 / `suppliedDefensePermille` 900;
    `hungryDamagePermille` 750; `starvingDamagePermille` 600;
    `routHealthPermille` 250; `retreatSeconds` 3;
    `retreatDamageTakenPermille` 1250; `regenPerSecond` 2;
    `outOfCombatSeconds` 2; `battleRadius` 3; `buildingDamagePermille` 250;
    `townWallDefensePermille` 750; `townWallRadius` 1.
  - `recruit`: `secondsPerSquad` 10; `baseSquadLimit` 8;
    `warehouseSquadLimitBonus` 2.
  - `ai`: `ironReserve` 40 and `ironMineMaxDistance` 18 (the AI builds mines on
    free veins within that reach of its own buildings).
  - `ai`: strategy every 5 s, stance lock 20 s, first raid at 180 s (Step 2),
    threat radius 4, operation budget 400/tick, at most 3 road candidates per
    strategy tick, road horizon 20 trips, path cache 128, timber/food reserves
    40, jitter 250 permille, and Builder/Raider/Rusher weight tables (task
    weights, unit weights, warehouse targets 2/1/1).
  - `squadTypes`: pikeman 60 food / 20 timber, speed 900, meal 1, range 1,
    counters cavalry; cavalry 90/30 + **15 iron**, speed 1600, meal 2, range 1,
    counters archers; archer 50/40, speed 1000, meal 1, range 3, melee damage
    500, counters pikemen; catapult 40/120 + **25 iron**, speed 500, range 4,
    1 HP/s to squads, 20 HP/s to buildings, 25 HP.
  - `buildings.*.maxHealth`: town 600, warehouse 300, depot 200, camp 80,
    drop point 40, siege workshop 200. The workshop costs 200 timber, takes 45 s
    and has `requiresWarehouse` true.
  - `terrain.*.defensePermille`: G 0, F 150, H 200, M 300, S −100, water 0.
- `Game/data/maps/iron_marches.json`: default 60×40 map — home basins, a river
  with three fords, three contested regions, six neutral iron veins, home
  deposits with small reserves.
- `Game/data/maps/two_fords.json`: 30×20 terrain, sites, a starting enemy depot
  (`buildings`), neutral ford roads plus two enemy-owned roads (`roads` with
  `owner`/`path`), four enemy `shipments`, six starting squads (three per side,
  one of each type).

## Performance

Measured with `BP_PERF=1` during a debug fight (Mesa/llvmpipe test box):
combat ≈0.05 ms/tick, battles ≈0.02 ms/tick, supply recompute ≈0.2 ms/tick
averaged, AI ≈0.5 ms/tick averaged with strategy work chunked over five ticks
instead of one burst. The main costs were per-frame 2D redraws (all overlays
now redraw only on tick/camera/selection changes, except moving-squad
interpolation), per-tick allocations in combat/battle/shipment ordering, and
repeated pathfinding for unreachable focus targets (now retried at most once a
second). Supply tint writes are diffed per hex so unchanged tiles don’t
re-upload their MultiMesh buffer.

## Rendering

The map is a 3D world viewed through a fixed-angle orthographic camera
(`Game/scripts/WorldView3D.cs`, `MapProjection.cs`):
- Terrain, buildings, extractors and wagons are Kenney Hexagon Kit GLB models.
  Tiles use one MultiMesh per model for cheap batching; cosmetic variants (rocks,
  rotated forests/mountains) are deterministic from the hex coordinate.
- The tiles share one lit shader (`Game/shaders/terrain_supply.gdshader`) that
  samples the Kenney palette and grades each tile kind (greener vegetation,
  deeper water, grey mountains, warm sand) instead of showing the raw pastel
  palette. Lighting is a raking warm sun plus a low neutral ambient, so tile
  sides, trees and mountains are modelled rather than washed flat.
- Supply coverage is painted onto the tile surface: each hex carries a per-instance
  wash colour/strength in the terrain MultiMesh, blended by the same shader. It
  therefore follows hills, slopes and the camera, and is occluded by buildings and
  trees. Hatches, lost-hex crosses and coverage borders stay as crisp 2D marks
  that redraw whenever the camera moves.
- The hover highlight is drawn in world space by the same shader and drapes over
  the hovered tile (including raised terrain).
- Buildings raise their tile: forests lose their trees under a building or
  extractor so models never intersect props.
- The camera tilts 55° and orbits nowhere: same pan (WASD/arrows, middle-drag),
  wheel zoom-to-cursor and `Home` fit as before. Panning and zooming are clamped
  to the map, and hex picking is height-aware so hills and mountains click
  correctly.
- Roads are raised 3D ribbons that fade when unfocused; routes, selection,
  badges, bars, hatch marks and warnings remain 2D overlays projected into screen
  space, so they always line up with the tilted tiles.
- Asset credit: Kenney *Hexagon Kit* (CC0), `Game/assets/kenney_hexagon-kit/`.

## Debug helpers

- `BP_SCREENSHOT=/path.png`, `BP_DEBUG_LAYOUT=1`, `BP_DEBUG_INPUT=1`,
  `BP_DEBUG_BUILD=depot` as before. `BP_DEBUG_LAYOUT` also reports the
  screen↔hex projection round-trip for the whole map and sample terrain/supply
  colours. `BP_DEBUG_HOVER=q,r` locks the hover highlight to an axial hex
  (useful for screenshots). `BP_DEBUG_COMBAT=1` focuses your starting squads on
  the nearest enemy so they march into a fight for quick combat testing.
  `BP_DEBUG_DROP=0` opens drop mode; `BP_DEBUG_DROP=<buildingId>` also selects
  that building as the drop source. `BP_DEBUG_TOWN=1` selects your town at
  startup so the recruit/rally card is visible for screenshots.
  `BP_AI_PROFILE=builder|raider|rusher` selects the enemy profile
  (default Builder); `BP_NO_AI=1` disables the enemy AI. `BP_MAP=two_fords`
  loads the legacy map (default Iron Marches). `BP_AUTOSLOW=1`/`0` overrides the
  battle auto-slow default. Online (Stage 2): `BP_NET_ROLE=host|join`,
  `BP_SERVER=host:port` (default 127.0.0.1:5055), `BP_NAME`, `BP_ROOM` (join
  code), `BP_SEED`, `BP_CMD_DELAY` (ticks, host only), `BP_LAG_MS` (simulated
  lag on this client). `BP_PERF=1` enables
  simulation timing (AI/combat/battles/supply averages and AI max per tick);
  figures print every 2 s and appear in the F3 debug text. Timing never feeds
  decisions, so replays stay deterministic.

## Assumptions and decisions

1. **Destroyed roads are gone, not impassable:** a road segment can be cut to
   rubble; land hexes remain passable off-road, water remains passable only via
   an active bridge. "Detour" therefore re-runs the fastest path (often just
   slowly over the broken segment); "Wait" holds for repair.
2. **Road cost direction:** cost is by the hex being entered as the drag goes,
   so a segment's stored build price (and its 40% repair price) depends on the
   direction it was first built. Entering water costs 30; leaving water onto
   land costs the land hex's price.
3. **Repair is ordered with the Road tool** by dragging over destroyed own
   segments; repair work pauses while an enemy squad is within 1 hex.
4. **Only opposing squads sabotage roads owned by Player/Enemy**; neutral map
   roads are permanent. The Step 1 AI repairs destroyed segments on its own
   committed routes; there is no automatic repair elsewhere.
5. **Guard road patrols between the selected segment's passable endpoints**
   (a bridge over water is guarded from its land end). Guarding freezes enemy
   sabotage progress on segments with an endpoint within 1 hex of the guard.
6. **Priority** decides which shipment loads first when stock is short; wagons
   still belong to the shipment that allocated them. Editing cannot exceed the
   shared pool; deleting or shrinking a shipment returns its wagons at once.
   A route may be created while its destination building is under construction:
   its wagon waits at the source until construction completes, then loads and
   delivers normally. Destroyed wagons stay allocated and return to the same
   shipment after 15 s.
7. **Town/warehouse-to-supply shipments carry food only**; timber becomes
   spendable at a town or warehouse. Town/warehouse-to-town/warehouse food
   transfers are allowed; farms/lumber camps can only ship to towns/warehouses.
8. **A town is always linked**; drop points are always local-stock. Buildings
   and extractors without any route show "needs route".
9. **Drop points remain one-off dispatches**, and drop wagons now use the same
   road/off-road wagon speeds (no loading timer for them). **Towns, warehouses
   and depots** can all dispatch a drop; the player picks the source in drop
   mode and the chosen building's food is spent. A camp cannot dispatch drops.
10. **Pause and speed live in the game layer** (`SimClock`); simulation results
    stay deterministic at any speed.
11. **Top-bar food is total stored food** across your completed buildings.
12. **Field preview for a new building shows unlinked** (it needs a route first).
13. **Old automatic extractor wagons, old wagon respawn (10 s) and old
    safe-reach linking are gone**, replaced by shipments and route-based linking.
14. **Effective supply fields are quantized into 5% bands** (rounded to nearest,
    minimum one band while stock > 0) **and held by hysteresis**: a band that
    unlocks is kept until stock falls `supply.releaseBands` bands below it, so
    troops eating at the edge cannot make coverage flicker. Full coverage at
    full stock is stable and shown with crossed hexes where it is currently lost.
    Feeding still follows the effective field, so a sustained drop (or stock
    reaching zero) can leave an edge squad unsupported without costing it
    rations.
15. **Overlay states are per faction** and aggregate as Linked > Unlinked > Lost;
    lost cells from one building never hide effective coverage of another.
16. **Drop-point markers**: inbound drops use a dashed square with a crate and
    chevron; delivered drop points use a gold ring, `X` and a crate pip, with
    wait/conversion bars. The `X` letter remains the drop-point building glyph.
    With the 60% coverage reduction the drop point's 0.4-hex reach covers only
    its own hex at full and effective stock.
17. **Routes/roads fade unless focused** (selected, hovered, edited, or attached
    to the selected building; roads also focus on hover/guard target/selected
    route commits). Unfocused warnings show as `!` icons; full text needs focus.
18. **“Supplied” means fed** (the normal hunger state), whether the food came
    from a linked building's field or from carried rations. Hungry/starving
    squads get their penalties instead.
19. **Rout is a combat-morale rule**: it triggers only when combat damage takes a
    squad to 25 HP, not from starvation. The destination is the nearest friendly
    completed building with a path; if there is none the squad cannot rout and
    keeps fighting. It becomes controllable when its path ends.
20. **Retreat uses the same fallback destination** as a rout (nearest friendly
    building) but stays controllable, stops attacking and keeps the +25%
    damage-taken penalty for 3 s even if re-ordered.
21. **Swamp already existed** as terrain `S` in the simulation; it just rendered
    as sand. It now renders as murky dirt and is the −10% defence ground. No new
    terrain code or map tiles were added.
22. **“Half damage in melee” for archers** means any enemy is adjacent to the
    archer, including when it shoots a farther target. An arrow at range 2–3
    deals full damage.
23. **Battle clusters** are connected groups of engaged squads within 3 hexes
    (`combat.battleRadius`); the banner bar compares current HP on each side.
    Battle-start alerts fire once per new cluster, not per reinforcement.
24. **Health is stored as permille** (1000 = 100 HP). Damage is accumulated in
    thousandths of a permille so the seeded ±10% variance survives integer math
    and stays deterministic.
25. **No recruiting in Stage 1**; the six starting squads (one of each type per
    side) are the whole army. Enemy squads fight back automatically but still
    have no strategic AI until Stage 3.
26. **Recruiting is paid when queued**, not when the squad spawns. Food is spent
    from that town and timber from the faction pool. Cancelling the last queued
    order refunds both; if the town is destroyed its queue is lost without a
    refund.
27. **The army limit counts living and queued squads** (8 base, +2 per completed
    warehouse). Losing a warehouse lowers the cap; queued squads still finish,
    but no new orders are accepted until the army is back under the cap.
28. **Squads spawn on a free adjacent hex**, then path to the rally point. If no
    adjacent hex is free the completed squad waits, still paid, until one opens.
29. **Siege Workshop:** 200 timber, 45 s, requires a completed warehouse. It has
    **200 HP** (not specified by the brief). Catapults are trained through the
    town with the normal 10 s squad time (no separate siege time was given).
    Losing the workshop prevents new catapults but does not delete existing
    ones.
30. **Building HP values:** town 600, warehouse 300, depot 200, camp 80; the brief
    did not list drop points or workshops, so they are **40** and **200 HP**.
    Construction sites are invulnerable; upgrades preserve the damaged fraction.
    Towns are destructible in Stage 2; Stage 3 capture can use the town site even
    after the building is gone.
31. **Ordinary squads only damage buildings in melee** for **25%** of their
    normal damage; archers do not bombard at range. Catapults prefer buildings
    (range 4, 20 HP/s) and only hit squads for 1 HP/s. Right-clicking an enemy
    building issues a siege order.
32. **Town walls:** a defender within 1 hex of a living friendly town takes 25%
    less damage. The bonus stops immediately when the town is destroyed.
33. **AI fairness:** the controller only calls the same public commands a player
    can (build, road, shipment, recruit, rally, upgrade, guard, focus, retreat,
    drop) and pays the same costs from its own stocks. It is registered per
    faction, so Step 3's headless runner can give it either side verbatim.
34. **AI cadence and budgets:** strategy runs every 5 s with an operation budget
    (`ai.maxOpsPerTick`) counted in candidate/path operations, a path cache
    keyed by road-network revision, and at most a few road candidates per
    strategy tick. Decisions never use wall-clock time, so a seed replays
    exactly. Stance is locked for 20 s unless the town is threatened.
35. **Step 1 scope:** economy and roads only — shipments, road building/repair,
    warehouses/workshop placement, depot upgrades, basic recruiting, rally
    points and guards. Combat tactics, raids, siege/capture are Step 2; the
    headless runner, report and F4 overlay are Step 3. Spawning falls back to a
    friendly building hex when every adjacent hex is built on.
36. **Extractors:** farms go only on **grass**, logging posts only on
    **forest**, and iron mines only on a neutral **iron vein** in the contested
    regions (60 timber, 30 s). Map farms/lumber camps keep their starting
    buffer of 60. A hex with an extractor cannot also hold a building, and vice
    versa. Every extractor has a finite reserve; exhausted sites stay spent.
    The AI builds iron mines but does not expand its farm/logging network yet.
37. **Performance:** overlays redraw on tick/camera/selection changes instead
    of every frame (moving squads still interpolate); combat, battle clustering
    and shipment ordering reuse buffers/caches; unreachable focus/wagon targets
    repath at most once a second; supply tints diff per hex. AI strategy work
    is chunked over consecutive ticks (shipments → roads → buildings →
    recruit/guard/rally → execute). `BP_PERF=1` timing is measurement-only and
    never influences decisions.

## Publishing

This repo is ready to publish to GitHub as a public repo — see
`PUBLISH-GITHUB.md` for the remote steps, Windows .exe build notes, and the
Azure B1 / Windows VPS server setup guide (`server/setup-windows.md`).
