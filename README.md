# SledWerks

Winter sleds and dog-sled teams for Vintage Story `1.22.8+`, built cleanly on **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics`) and **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks`).

When deep winter slows travel on foot to a crawl, build a light wooden sled on directional runners, hitch two to eight bred wolves (or mod-added sled dogs) two-by-two on a gangline, and glide across snowfields and frozen lakes faster than you can sprint.

## Parts

| Part | What it does |
|---|---|
| **Sled Runner** (`wood`, `bone`, `iron`) | Directional low-friction runners that glide swiftly on snow, faster with drift on ice, and scrape to a halt on thawed bare soil. |
| **Slatted Sled Deck** | Lightweight lashed wooden cargo bed (30 kg) that spans parallel runners and supports chests, baskets, and rear handlebars flush without weighing down the team. |
| **Sled Handlebar** | Rear musher handlebar with footboard and foot-operated iron claw brake. Sneak + right-click ashore to ready your sled; right-click aboard to drive; Shift stomps the claw brake; Sneak + right-click when stopped to park back into blocks. |
| **Sled Gangline** | Braided central towline with paired staggered branch traces for hitching 2 to 8 harnessed animals two-by-two without tangling. |
| **Snow Hook** | Twin-fluke iron anchor on a short towline. Stake into snow or soft earth within 8 blocks of a sled to hold the team fast while away. |
| **Sled Harness** | Leather draft collar for bred wolves (generation 2+) and mod-added sled dogs (`config/sledanimals.json`). Interoperates cleanly with shared `atlasHarnessed` entity attributes. |

## Core Rules

- **Teams of 2 to 8:** Eight wolves comfortably pull a musher and 400–500 kg of cargo across snow faster than sprinting.
- **Lead pair matters:** The front pair steers; higher-generation leaders turn sharper and ignore nearby hares and wild game.
- **Terrain matters:** Snow gives swift straight glide and crisp carving; ice is faster with wider drift; bare soil drags sleds to a stop.
- **Living animals:** Animals consume stamina and hunger when worked hard, and refuse harnesses before generation 2 (for wolves) or while young.
- **Server-first performance:** Full 8-animal team targets `< 1 ms/tick` active and sleeps at rest.

## Dependencies

- **Vintage Story** `1.22.8+`
- **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics` `0.3.0-rc.10+`)
- **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks` `0.1.0-rc.9+`)

## Build & Verify

```powershell
python tools/build.py
python tools/test.py all
```

`tools/build.py` outputs clean standalone release archives (zero `.cs` files, zero editor references) into `run/dist/`. `tools/test.py all` runs the disposable dedicated-server verification suite (`runner`, `mvp`, `team`, `restart`, `standalone`, and `interop`).

## Direction & Tracking

- Product direction: [docs/NORTH-STAR.md](docs/NORTH-STAR.md)
- Workflow: [WORKFLOW.md](WORKFLOW.md) & [PROJECT-ADAPTER.md](PROJECT-ADAPTER.md)
- Project board: [Project 87](https://github.com/users/KennyG1990/projects/87)

## Licence

Copyright (c) 2026 Moshine (KennyG1990 on GitHub). All rights reserved. See [LICENSE](LICENSE).
