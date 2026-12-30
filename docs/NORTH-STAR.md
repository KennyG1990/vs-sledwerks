# SledWerks: North Star

## What We Are Building

**SledWerks** (`modid: sledwerks`) is a standalone Vintage Story `1.22.8+` winter sled and dog-sled mod built cleanly on top of **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics`) and **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks`). In deep winter, when walking through snow slows to a crawl, a player-built wooden sled pulled by a paired team of bred wolves (or mod-added sled dogs) glides smoothly across snowfields and frozen lakes faster than sprinting, hauling a musher and 400–500 kg of cargo — without duplicating physics, collision, or rope machinery and without requiring airship/ship mods.

- **GitHub Repository:** [KennyG1990/vs-sledwerks](https://github.com/KennyG1990/vs-sledwerks)
- **GitHub Project Board:** [Project 87 (`vs-sledwerks`)](https://github.com/users/KennyG1990/projects/87)

## Non-Negotiable Principles

1. **Strict Mod Delineation:** Atlas Core owns Layer-0 rigid-body physics, generic directional surface-friction contacts (`atlasRunner`), rope constraints, collision, sync, and saves. RopeWerks owns rope coils, material strengths, and cutting. SledWerks owns sled beds and their runners, musher handlebars, ganglines, snow hooks, sled harnesses, wolf/dog team behavior, winter audio/visual polish, and handbook pages — zero ship code here and zero sled code inside Atlas Core, RopeWerks, or Horizons & Hulls.
2. **Real Winter Terrain Physics:** Directional runners (plain wood, bone-shod, iron-shod) read real terrain underfoot via Atlas Core — gliding swiftly with crisp lateral bite on snow, flying faster with wider drift on ice, and scraping heavily to a halt on thawed bare soil.
3. **Believable Living Teams (2–8 Animals):** Bred wolves (generation 2+) and data-driven sled dogs (`config/sledanimals.json`) hitch two-by-two on a staggered central gangline without tangling. Animals draw real Hill-curve force, consume stamina and hunger, tire if overworked, and obey sharpest with an experienced oldest-generation lead pair (younger leads can veer briefly toward nearby wild game).
4. **Purely Diegetic Craft — Zero Gameplay Commands:** Build a sled from beds and a stern: one or two beds wide, one to five long, always knee high with only the handlebar above. No other block goes onto it, so no build turns into a tower on runners. Ready/park from the rear handlebar, clip a gangline to the bridle and hitch animals by hand, stomp Shift on the iron claw brake to stop within 10 blocks, and stake a twin-fluke snow hook into snow or soft soil to hold the team while away.
5. **Server-First Performance (< 1 ms/tick):** Full 8-animal team at speed costs `< 1 ms/tick` server time, sleeps cleanly when parked or snow-hooked, and syncs smoothly for other players.
6. **100% Standalone & Interoperable:** Release ZIP depends solely on stock Vintage Story `1.22.8+`, `atlasphysics`, and `ropewerks` (zero `.cs` files, zero `vs-live` refs). Shared `atlasHarnessed` entity attributes ensure seamless compatibility alongside Horizons & Hulls and third-party animal mods.

## Architecture Split Across the Ecosystem

| Mod | Owns |
|---|---|
| **Atlas Core (`atlasphysics`)** | Generic Layer-0 directional sliding-contact friction (`atlasRunner`: `"wood" \| "bone" \| "iron"` over snow, ice, road, and bare ground in `GroundContacts` / `HullMap` / `SubGridBody`), `IRope` (`RopeEnd.ToEntity`), collision, sync, and `.vcdbs` saves. Zero sled or animal lore. |
| **RopeWerks (`ropewerks`)** | Stays slim — real rope/chain coils, material strengths, knife/chisel cutting, and tying coils to harnessed animals. |
| **SledWerks (`sledwerks`)** | `BlockSledBed` (`wood`/`bone`/`iron`), `BlockSledHandlebar` (the stern, with iron claw brake), `SledShape` (what a sled can look like), the parts of the old high sled (kept for worlds that hold them, neither built nor driven), `ItemGangline` (paired 2–8 hitch), `ItemSnowHook`, `ItemSledHarness`, data-driven `config/sledanimals.json`, `SledTeamSystem` (steering, pace, stamina/hunger, lead-generation obedience, wild prey distraction), client FX/audio/tracks, survival recipes, art, and Handbook guide. |
| **Horizons & Hulls (`horizonshulls`, optional)** | Ships, boats, submarines, airships, and generic draft harness. Never required by SledWerks; interoperates cleanly via shared `atlasHarnessed` entity attributes and disjoint body tags (`sledwerks.sled` vs `horizonshulls.draft`). |

## Phases

| Phase | Outcome |
|---|---|
| **P00 Setup** | Public repo, linked Project 87 board, Workflow v4 & Project Adapter, North Star, brand icon, and migrated sled code/assets/tests. |
| **P01 Runner Physics** | Generic Layer-0 directional terrain-dependent sliding friction (`atlasRunner`) merged cleanly into `vs-atlas-core` with zero sled/animal references and verified snow/ice/soil friction curves. |
| **P02 Sled and Gangline MVP** | Standalone `SledWerks` blocks/items (`sledbed`, `sledhandlebar`, `gangline`, `snowhook`, `sledharness`), block-built sled assembly/park, and 2-wolf straight pull across snow. |
| **P03 Teams and Braking** | Full 2–8 staggered paired gangline without tangles, 400 kg + driver over 500 blocks at > sprint speed with turns, Shift claw brake (< 10 blocks), snow-hook hold, lead-generation obedience, wild prey distraction, hunger/stamina, and save/reopen persistence. |
| **P04 Art Audio and Polish** | Custom block/item textures, worn harness & sled track visuals in snow, runner spray, cold-air muzzle breath puffs, glide/brake/harness sounds, survival recipes, and illustrated Handbook guide. |
| **P05 Release and Integration** | Cross-mod compatibility verification (standalone + alongside Horizons & Hulls), multiplayer sync proof, `< 1 ms/tick` server benchmark, clean release ZIP (`tools/build.py`), and ModDB readiness. |
