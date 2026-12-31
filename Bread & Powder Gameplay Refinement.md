# Bread & Powder: Gameplay Refinement

Design revision to the technical requirements · 30 December 2026 · All numbers are starting values for playtesting

## The promise

**Build the network well and you are free.** Inside your supply field, armies eat, reload, heal and move fast with no orders from you. The skill is in deciding where that field goes, how sturdy it is, and how to break the enemy’s.

This keeps the original thesis (the contest is the convoy) and changes who does the work. The player designs logistics. The game runs them.

Five rules protect this:

1. **No manual hauling, ever.** Convoys spawn, route, load and replace themselves.
2. **Working systems are silent.** The game speaks only when something is about to fail.
3. **One decision, long effect.** Placing a building should matter for minutes, not need attention every few seconds.
4. **Failure is gradual and visible.** A cut line gives time to react.
5. **Power must feel good.** A well-supplied army is noticeably faster and livelier, not merely free of penalties.

## The supply field

Every supply building projects a **field**. Soldiers inside it need no physical delivery: they draw straight from the building’s stock.

Convoys still carry goods from extraction sites to warehouses, and between buildings. So the last step is automatic, while the long haul stays on the map where it can be raided.

| State | Where | What the soldiers get |
| --- | --- | --- |
| Supplied | Inside a field with stock | Food and ammo refill automatically, +20% move speed, faster reload, slow healing, faster morale recovery |
| Carrying | Outside every field | Normal stats, living off what they carry |
| Hungry | Carried food gone, first 45 seconds | −25% speed, except when moving toward supply |
| Starving | After that | Health loss, then desertion and rout |

Retreating toward supply is never slowed. A penalty that traps a player’s army feels like a death sentence, while one that says “go back” creates a decision. This replaces the original day-based stages, which opened with −50% speed.

**Reach follows terrain, not a circle.** Each building has a travel budget spent across tiles using their supply cost. Roads stretch the field, hills and swamps pinch it, and deep rivers stop it without a bridge. Players learn to read the land because the field’s shape shows it to them.

**Two bars only.** Each squad shows Food and, for gunpowder units, Ammo. Timber, iron, saltpeter and coin stay in the economy and never appear on a soldier.

## The supply ladder

| Node | Reach (open ground) | Stock | Waste on delivery | Cost and build time | Role |
| --- | --- | --- | --- | --- | --- |
| Town or capital | 22 | 800 | 0% | Start | Heartland, recruiting |
| Warehouse | 16 | 500 | 0% | High, 60 s | Regional hub, sends convoys |
| Outpost or depot | 10 | 200 | 10% | Medium, 30 s | Holds a front |
| Field camp | 5 | 80 | 25% | Low, 15 s, built by soldiers | Pushes into new ground |
| Supply wagon | 3 | 60 | 35% | Low, mobile | Follows an army |
| Drop point | 1 | 40 | 35% | Free flag, uses one convoy | Feeds a small party |

*Waste* means the share of a shipment lost on arrival at that node. Small nodes work, but running a whole war through them is expensive.

Nodes **upgrade in place**: camp to depot to warehouse. Early investments are never thrown away, and a front hardening into a province is something you can watch happen.

A node is **linked** when convoys can reach it from a warehouse or town. An unlinked node keeps serving from its stock, and its field visibly shrinks as that stock drains.

## The signature move: leapfrogging

1. Send a small party beyond your field. They carry about 60 seconds of food.
2. Click a spot to place a **drop point**. A marker appears with the wagon’s route and arrival time.
3. The wagon delivers food and building materials. Its field is tiny: stand on it or go hungry.
4. The party builds a **field camp**, and the field grows around them.
5. Link the camp by road, upgrade it, and the next leap starts from here.

This turns expansion into a small adventure with a clear risk and a clear payoff. The enemy can spot the wagon, ambush it and take the crates. The player who sends a decoy, or escorts the real one, is playing well.

A wagon whose drop point has no friendly soldiers nearby waits briefly, then returns. Nothing is silently wasted through a misclick.

## Once the network works, you can do almost anything

This is the reward. A connected network unlocks freedoms that a stretched army does not have:

- **Fight without counting.** Muskets and guns keep firing while the local stock lasts.
- **Reinforce at the front.** Depots refill damaged squads, so veterans stay in the field.
- **Redeploy fast.** Road speed plus field bonus lets one army cover two threats.
- **Build boldly.** Fortifications inside your field go up faster, fed from local stock.
- **Attack in several places.** Spare throughput feeds raiders, a siege and a feint at once.

Freedom has a ceiling set by **throughput**: how much your convoys can move per minute. Thirty cannon on one hill will drain a depot faster than it refills. The player sees the stock bar falling and knows the fix: another warehouse, a better road, a river port, or fewer guns.

**Redundancy is the mastery layer.** A depot fed by two separate routes shrugs off a single raid. Beginners build lines, good players build loops, and experts find the one bridge both enemy routes share.

## Fighting across fields

Home ground should be comfortable without making attacks hopeless.

- Field bonuses help movement, reload, healing and morale. They add **no damage and no armor**.
- Where two hostile fields overlap, both sides still draw food and ammo, but the speed bonus is off for both. An attacker who builds a camp close enough can fight on fair terms.
- A captured node gives the attacker part of its stock. It can be burned or held.
- Saltpeter deposits and river mouths sit away from starting positions, and early deposits run thin. Staying home loses slowly.

Raiding should pay. Destroying a wagon drops its crates, which hungry raiders can consume on the spot. A skilled raiding party can survive behind enemy lines on the enemy’s own bread.

## The rewarding loop

| Timescale | Player does | Payoff |
| --- | --- | --- |
| Seconds | Catches a wagon, saves a squad | Crates burst, soldiers perk up |
| 1 minute | Places a node | Field spreads across the map with a sound, units speed up |
| 5 minutes | Completes a route or river link | Stocks visibly climb, bigger options open |
| 30 minutes | Unpicks the enemy network | Their field collapses region by region |

The best moment to design for: one raid on the right bridge, and a large enemy front starts to dim. The attacker feels clever, and the defender has time to attempt a rescue.

A target match arc:

1. **Minutes 0–5:** place a warehouse and watch the first convoy make resources spendable.
2. **Minutes 5–12:** first leapfrog toward a contested deposit, first skirmish over a wagon.
3. **Minutes 12–22:** gunpowder arrives. Ammo makes throughput urgent, and roads become targets.
4. **Minutes 22–35:** a siege, a river grab or a deep raid breaks one network.

## Keeping it from being tedious

**Controls**

- A ghost preview before placing any node shows its field, whether it links, and the convoy route.
- Each node has one setting: priority Low, Normal or High. The game splits convoys accordingly.
- Escorts are a toggle. Assign a squad once and it shadows that route.
- Destroyed wagons are rebuilt automatically while resources allow.
- Command squads, not individual soldiers. This is a change from the original unit scale.

**Reading the map**

- Solid tint means supplied and linked. Hatched means running on stock. No tint means no supply.
- Healthy squads show no icons. A bread or powder icon appears only when a bar runs low.
- Alerts are limited to four: route cut, node running dry, army hungry, node under attack. One key jumps to the latest.
- Every warning names a cause, such as “Bridge at the ford destroyed”, so the fix is obvious.

**Learning it**

- Teach in order: field, then link, then drop point and camp, then ammo.
- After a match, replay the supply map over time. Players see the moment they lost, which makes them want another game.

## Prototype this first

The original plan reaches supply in weeks 5–10. Test the fun as early as possible, using colored squares: terrain cost, one warehouse, one wagon type, the field overlay, drop point, camp, and an enemy that raids.

Ask testers to play twice, then check:

- Can they say why an army is hungry within five seconds of looking?
- Do they leapfrog without being told twice?
- Do they spend most of their time choosing, rather than maintaining?
- Does cutting a route make both players lean forward?

If these fail, adjust reach, waste and convoy capacity before adding any new unit.

**Technical notes.** Compute fields with a multi-source shortest-path pass using integer costs, and recalculate only when a building, road or bridge changes. For lockstep, a fixed tick is not enough on its own: the simulation also needs integer or fixed-point math, seeded randomness and a stable processing order. Build that in from the first prototype.

## Open questions

- Should the field need line of sight to the building, or only a passable path? I suggest a path only, for readability.
- Should allied fields be shared in 2v2? Sharing reach but not stock would reward cooperation.
- How fast should a cut-off field shrink? Start at about 90 seconds from full to empty and tune.
