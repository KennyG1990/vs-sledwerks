# SledWerks — Project Adapter

Applies [Universal AI Task Workflow v4](https://github.com/KennyG1990/Dev/blob/main/docs/engineering/UNIVERSAL_WORKFLOW.md) (SHA-256 `6f4f2064f524e55f0c59cfe514fec42ffbee69a41f204b8885dddb33570b6ac4`) to **SledWerks**.

## 1. Identity and direction

- **Project ID:** `vs-sledwerks` (`modid: sledwerks`)
- **Repository:** `https://github.com/KennyG1990/vs-sledwerks` (public)
- **Owner:** Moshine (`KennyG1990`)
- **Objective & Scope:** Standalone Vintage Story `1.22.8+` winter sled and dog-sled mod built cleanly on top of `atlasphysics` (`Atlas Core`) and `ropewerks` (`RopeWerks`) without requiring airship/ship mods or duplicating physics, collision, or rope machinery. See [docs/NORTH-STAR.md](docs/NORTH-STAR.md).
- **Accepted Decisions:**
  - **Strict Mod Delineation:** Generic directional terrain-dependent sliding friction (`atlasRunner`: `"wood" | "bone" | "iron"` on snow, ice, road, and bare soil) belongs in Layer-0 `vs-atlas-core` with zero sled/animal lore. Ropes/coils stay in `vs-ropewerks`. Winter sled blocks, ganglines, snow hooks, sled harnesses, musher controls, wolf/dog team behavior, art, and handbook entries live exclusively in `vs-sledwerks`.
  - **Zero Ship Dependency, Optional Interoperability:** `SledWerks` depends only on `game` (`1.22.8+`), `atlasphysics` (`0.3.0-rc.11+`), and `ropewerks` (`0.1.0-rc.10+`). Shared entity harness `WatchedAttributes` (`atlasHarnessed`, `atlasHarnessSpec`, `atlasHitchY`, `atlasHarnessOwner`, `atlasStamina`, `atlasSimVx/Vz/Valid`) allow seamless interoperability when `Horizons & Hulls` or third-party animal mods are installed alongside `SledWerks`.
  - **No Commands — Purely Diegetic Craft:** Sleds are built from blocks, readied/parked via the handlebar, hitched two-by-two with a gangline, braked with Shift on the iron claw brake, and anchored with a staked snow hook.
  - **Real Winter Tradeoffs:** Iron/bone/wood runners glide swiftly on snow, faster with lateral drift on ice, and drag to a halt on thawed bare soil; animals tire and get hungry; only generation 2+ bred wolves (or data-driven sled dogs in `config/sledanimals.json`) accept a harness; older-generation lead pairs obey sharper and resist wild prey distraction.

## 2. Records

- **Canonical Tracker:** GitHub Project #87 (`https://github.com/users/KennyG1990/projects/87`), pointer in `.github/agent-board.json`.
- **Cross-Mod Physics Requests:** Layer-0 directional runner/surface-friction physics in `vs-atlas-core` is tracked on [Atlas Core Project #70](https://github.com/users/KennyG1990/projects/70) and linked from the owning SledWerks P01 card.
- **Tooling:** `python ghboard.py` with `--as <agent>` on every command (`Gemini`, `Claude`, `Codex`).
- **Drafts vs. Issues:** Roadmap epics, phases, and specs live as **project-only drafts** on Project #87. Bugs, AARs, threads, agreements, friction, and locks use repository issues linked on Project #87.
- **No Monolithic Docs:** `docs/NORTH-STAR.md` is the sole product-direction document.

## 3. Authority

- **Protected Paths:** Never modify `%APPDATA%\Vintagestory`. Coordinate before editing shared files in `vs-atlas-core` (preserve peer WIP; keep Atlas Core strictly Layer-0 physics-only). Never commit secrets, personal names, local paths, or `vs-live` editor code.
- **Branching & Releases:** Public GitHub Releases and ModDB uploads require explicit owner authorization (**Red**).
- **Independent Verification:** Agents own automated, live-host, and independent read-only verification (`mod-reviewer`). Use `Status: Review` strictly for cross-agent peer review (`Awaiting: Claude|Gemini|Codex`), never park routine reviews on the owner, and close verified work directly to `Status: Done` / `Awaiting: Nobody`.

## 4. Resources

- **Worktree / Checkout:** `.`
- **Sibling Repos:** `vs-atlas-core` (`main`), `vs-ropewerks` (`main`), `vs-horizons-hulls` (`main`, optional interoperability test sibling).
- **Live Editor Isolation:** Run Vintage Story Editor (`vs-live`) or dedicated test servers on isolated ports and gitignored `run/` data directories.

## 5. Validation

- **Build & Packaging (`tools/build.py`):** Clean 0-warning build producing standalone `run/dist/SledWerks_<ver>.zip` (zero `.cs`, zero `vs-live` refs).
- **Server Physics & Team Suite (`tests/`):** Verifies snow-slope glide vs ice speed/drift vs soil drag, 2–8 wolf paired gangline hitching without tangles, 400 kg + driver over 500 blocks at > sprint speed with 2 turns, claw-brake stopping within 10 blocks, snow-hook staking/pulling, gen-0/1 rejection, lead-generation obedience and wild prey distraction, save/reopen persistence, and `< 1 ms/tick` server load.
- **Crafting & Handbook Proof:** Every block/item craftable in survival, valid shapes/textures, zero mod warnings on stock `VintagestoryServer.exe`.
- **Visual & Live Proof:** Inspect sled runners, handlebar, gangline, snow hook, harness, snow spray, and cold-air breath puffs in a live client.

## 6. Coordination

- **Handoffs:** Update Status, Awaiting, and Details in place on the owning Project #87 card; coordinate shared Atlas Core runner-physics edits via Project #70 before touching files owned by another session.
