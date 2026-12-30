# SledWerks

Winter sleds and dog-sled teams for Vintage Story `1.22.8+`, built cleanly on **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics`) and **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks`).

When deep winter slows travel on foot to a crawl, build a light wooden sled, raise wolf pups by hand into sled dogs, hitch two to eight of them with real rope, and glide across snowfields and frozen lakes faster than you can sprint.

## Parts

| Part | What it does |
|---|---|
| **Sled Bed** (`wood`, `bone`, `iron`) | Two runners, a low lashed bed and side rails in one block: one block wide, knee high, room for eight stacks. Beds stand one behind the other, and the foremost one carries the bow. |
| **Sled Stern** | Runners with footboards to stand on, a handlebar and an iron claw brake. Sneak + right-click on the ground to ready the sled, right-click to step on and drive, Shift for the brake, Sneak + right-click when stopped to park it back into blocks. The claw is down whenever nobody holds the bar. |
| **Rope** | Any coil from RopeWerks. One rope for each wolf, from the front of the sled to the harness. |
| **Side Bag**, **Back Bag** | Four stacks on the side rail, ten on the bed. What lies in them counts with its real weight, right where it hangs. A heavy bag comes off in a hard turn or stop and stays in the snow with everything in it, unless a rope from RopeWerks is tied over it. |
| **Freight Sled** (runner, deck, handlebar) | The wide one for heavy loads: two rows of runners, a deck you can stand chests and other blocks on, and a handlebar for the top. |
| **Snow Hook** | Twin-fluke iron anchor on a length of RopeWerks rope. Stake into snow or soft earth within 8 blocks of a sled to hold the team fast while away. |
| **Sled Harness** | Leather draft collar for hand-raised wolves, wolves bred to generation 2 and mod-added sled dogs (`config/sledanimals.json`). An animal in harness waits where it stands and leaves people alone. Interoperates cleanly with shared `atlasHarnessed` entity attributes. |

## From Wolf Pup to Sled Dog

Vintage Story has no dogs. It has wolves, and that is how it started in real life too.

1. **Get a pup.** A small animal trap baited with meat holds a wild one. Its mother is rarely far away. Bred pups work as well.
2. **Feed it from your hand.** Hold raw meat and right-click the pup. After the first mouthful it stops running from you. It is hungry again after half a day.
3. **Five meals**, and it trusts people for good. A pup grows up in two weeks.
4. **Grown up**, it does not hunt people, follows on a rope and takes the harness. Hit it, and it bites back.

Wolves bred to generation 2 take the harness too. Every generation up to the tenth pulls harder, lasts longer and obeys better, so a breeding line pays off for a long time.

## From Nothing to the First Ride

1. Install Vintage Story `1.22.8`, then put the ZIP files of Atlas Core, RopeWerks and SledWerks into the `Mods` folder. Leave them zipped.
2. Raise two or more wolves as above, and fit each grown one with a **sled harness**.
3. Place one to three **sled beds** in a row on the snow and a **sled stern** behind them. Sneak + right-click the stern: the blocks are a sled now.
4. Take a **coil of rope**. Right-click a wolf in harness, and it comes along with you. Lead it to the sled and right-click the front of the sled. Do this for every wolf. The first pair needs 2.8 blocks of rope, every further pair 2.2 blocks more.
5. Right-click the handlebar to step on. **W** starts the team and steps it up from walk to trot to run, **A** and **D** steer, **Shift** brakes. Right-click again to let go.

## Core Rules

- **Teams of 2 to 8:** Eight wolves comfortably pull a musher and 400–500 kg of cargo across snow faster than sprinting.
- **Lead pair matters:** The front pair steers. A young generation turns wide and is drawn to hares and other game, the tenth ignores them.
- **Terrain matters:** Snow gives swift straight glide and crisp carving; ice is faster with wider drift; bare soil drags sleds to a stop.
- **Living animals:** Animals consume stamina and hunger when worked hard, and refuse harnesses while young or wild.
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
