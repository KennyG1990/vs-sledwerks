# SledWerks

**Winter in Vintage Story is dark, slow and hungry. This mod takes care of slow.**

Feed a wolf pup from your hand until it trusts you. Do that four times. Tie the four to a sled with real rope, hang your bags on the rails, step on the footboards, and leave everybody who is on foot behind.

![Four wolves pull a sled two beds wide through a turn](docs/media/team.jpg)

In the picture: a sled two beds wide, four wolves, 118 blocks in 14 seconds, 9.4 blocks a second at her fastest. You sprint at about seven. That is a ride in the running game, with keys and mouse, not a number from a table.

There is no speed setting in here. The wolves pull on ropes. The ropes pull the sled. What you load has its real weight, right where you hung it. Load one side only, and she leans over in the first turn. Leave the big bag loose, brake hard, and it stays behind in the snow with everything in it. Tie a rope over it, and it stays on.

| | |
|---|---|
| ![The big bag under its rope, side bags on the rails](docs/media/loaded.jpg) | ![Seen from the driver's place](docs/media/seat.jpg) |

For Vintage Story `1.22.8`. Stands on **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** for the physics and **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** for the ropes. You need both.

## Parts

| Part | What it does |
|---|---|
| **Sled Bed** (`wood`, `bone`, `iron`) | Two runners, a low lashed bed and side rails in one block, knee high, room for eight stacks. Up to five stand one behind the other, and the foremost one carries the bow. Set a second row beside the first, and the two join into one wide sled: twice the load, and room for a friend. |
| **Sled Bed on Wheels** | The same low bed for ground without snow, on an axle and two spoked wheels with iron tyres. Its wheels do not steer, so one or two stand in a row, and two rows make a wide cart. Stern, bags, ropes, harness and team are the ones you have. On bare soil 362 kg on iron runners drag with 2,060 N, and two wolves pull 900 at their very best. The same load on wheels takes 107. They trot off with it. A whole block in the way stops it, slabs and stairs it takes with some speed. |
| **Sled Stern** | Runners with footboards to stand on, a handlebar and an iron claw brake. A wide sled has two, joined under one long bar. Sneak + right-click on the ground to ready the sled, right-click to step on and drive, Shift for the brake, Sneak + right-click when stopped to park it back into blocks. The claw is down whenever nobody holds the bar. |
| **Rope** | Any coil from RopeWerks. One rope for each wolf, from the front of the sled to the harness. |
| **Side Bag**, **Back Bag** | Four stacks on the side rail, ten on the bed. What lies in them counts with its real weight, right where it hangs. A heavy bag comes off in a hard turn or stop and stays in the snow with everything in it, unless a rope from RopeWerks is tied over it. |
| **Snow Hook** | Twin-fluke iron anchor on a length of RopeWerks rope. Stake into snow or soft earth within 8 blocks of a sled to hold the team fast while away. |
| **Sled Harness** | Leather draft collar for hand-raised wolves, wolves bred to generation 2 and mod-added sled dogs (`config/sledanimals.json`). An animal in harness waits where it stands and leaves people alone. Only whoever put it on, their group (not one that anybody can join) and the owner of the animal take it off, hitch the animal or drive its team. Interoperates cleanly with shared `atlasHarnessed` entity attributes. |

## From Wolf Pup to Sled Dog

Vintage Story has no dogs. It has wolves, and that is how it started in real life too.

1. **Get a pup.** A small animal trap baited with meat holds a wild one. Its mother is rarely far away. Bred pups work as well.
2. **Feed it from your hand.** Hold raw meat and right-click the pup. After the first mouthful it stops running from you. It is hungry again after half a day.
3. **Five meals**, and it trusts people for good. A pup grows up in two weeks.
4. **Grown up**, it does not hunt people, follows on a rope and takes the harness. Hit it, and it bites back, in harness too. In a dark barn it stays, where the game lets other animals vanish.
5. **No sled right now?** A wolf in harness waits where it stands, so tie it to the next sled, or lead it home on a rope. Sneak + right-click with an empty hand takes the harness off, and it is back in your hand. A wolf of the first generations hunts people again without it, one raised by hand does not.

Wolves bred to generation 2 take the harness too. The first generations still hunt people until they wear it, so be quick, or raise them by hand as well. Every generation up to the tenth pulls harder, lasts longer and obeys better, so a breeding line pays off for a long time.

## From Nothing to the First Ride

1. Install Vintage Story `1.22.8`. Download the three ZIP files from [Download](#download). In the game's main menu click **Mod Manager**, then **Open Mods Folder**, and drop them in. Leave them zipped, and start the game again.
2. Raise two or more wolves as above, and fit each grown one with a **sled harness**.
3. Place one to five **sled beds** in a row on the snow and a **sled stern** behind them. For a wide sled do the same again right beside it. Sneak + right-click the stern: the blocks are a sled now.
4. Take a **coil of rope**. Right-click a wolf in harness, and it comes along with you. Lead it to the sled and right-click the front of the sled. Do this for every wolf. The first pair needs 2.8 blocks of rope, every further pair 2.2 blocks more.
5. Right-click the handlebar to step on. **W** starts the team and steps it up from walk to trot to run. **S** steps it down. Whenever she is faster than the pace you set, you drag a foot in the snow. You do the same while one of the team has fallen behind and has to get past, and you lift its rope over the bar when it is caught there. **A** and **D** steer. **Shift** puts the claw down: that is for when the foot is not enough. Right-click again to let go.

## Load It

1. **Side bags.** With the bag in your hand, right-click the bed of a sled that is ready. The bag hangs on the rail of that side.
2. **The back bag.** The same click, and it lies on the bed. Empty-handed, a right-click opens a bag like any chest.
3. **Tie it down.** Take a coil of rope. Right-click one rail, walk round the sled, right-click the other rail. The rope goes up and over the bag.

A stronger rope holds a harder knock. What a rope bears depends on what it is made of, and RopeWerks tells you.

## Core Rules

- **A sled looks like a sled:** one or two beds wide, one to five long, knee high, with only the handlebar above that. Nothing is built on top of it but bags.
- **Teams of 2 to 8:** Eight wolves comfortably pull a musher and 400–500 kg of cargo across snow faster than sprinting.
- **Lead pair matters:** The front pair steers. A young generation turns wide and is drawn to hares and other game, the tenth ignores them.
- **Terrain matters:** Snow gives swift straight glide and crisp carving; ice is faster with wider drift; bare soil drags sleds to a stop.
- **A big wagon with an elk in front?** Build that with [Horizons & Hulls](https://github.com/KennyG1990/vs-horizons-hulls): any blocks on wheels, a driver's seat and a brake.
- **Living animals:** Animals consume stamina and hunger when worked hard, and refuse harnesses while young or wild.
- **Server-first performance:** Full 8-animal team targets `< 1 ms/tick` active and sleeps at rest.

## Download

| File | What it is |
|---|---|
| [Atlas Core 0.3.0-rc.13](https://github.com/KennyG1990/vs-atlas-core/releases/tag/v0.3.0-rc.13) | The physics. **Required.** |
| [RopeWerks 0.1.0-rc.12](https://github.com/KennyG1990/vs-ropewerks/releases/tag/v0.1.0-rc.12) | The ropes. **Required.** |
| [SledWerks 0.1.0-rc.5](https://github.com/KennyG1990/vs-sledwerks/releases/tag/v0.1.0-rc.5) | This mod |

On a server they go into the server's `Mods` folder, and every player needs them too. These are **release candidates**: tested hard, but not yet by crowds.

## Build & Verify

```powershell
python tools/build.py
python tools/test.py all
```

`tools/build.py` outputs clean standalone release archives (zero `.cs` files, zero editor references) into `run/dist/`. `tools/test.py all` runs the disposable dedicated-server verification suite (`cart`, `tencarts`, `runner`, `small`, `shape`, `bags`, `mvp`, `team`, `cases`, `ten`, `restart`, `standalone`, and `interop`). `team` is six parts that also run by themselves: `habits`, `stops`, `stumbles`, `behind`, `turns` and `teamrun`. `tools/hands.py` plays the way from the first pup to the loaded ride in the game itself, with keys and mouse. `tools/test.py oldworld --old FOLDER` lets an older version save a world and opens it with this one.

## Direction & Tracking

- Product direction: [docs/NORTH-STAR.md](docs/NORTH-STAR.md)
- Workflow: [WORKFLOW.md](WORKFLOW.md) & [PROJECT-ADAPTER.md](PROJECT-ADAPTER.md)
- Project board: [Project 87](https://github.com/users/KennyG1990/projects/87)

## Licence

Copyright (c) 2026 Moshine (KennyG1990 on GitHub). All rights reserved. See [LICENSE](LICENSE).
