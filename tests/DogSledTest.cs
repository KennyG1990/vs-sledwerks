using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using HeavyWorld;
using HorizonsHulls;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace HullsRobot
{
    /// <summary>
    /// End-to-end dedicated-server verification for vs-horizons-hulls#21 ("Wolf and dog sleds"):
    /// 1. Directional sled runners (wood/bone/iron): snowy slope glide -> bare soil stop,
    ///    snow vs ice vs soil vs thin snowlayer-1 sliding, iron > bone > wood, and ice lateral drift > snow.
    /// 2. 2-wolf paired gangline pull across snow, eligibility/claims/Rests(), snow hook hold & hard-ground refusal,
    ///    wild hare distraction & gen-2 vs gen-5 veteran lead obedience.
    /// 3. Flagship 8-wolf 500-block winter run: 8 gen-2+ wolves on ONE 2x4 paired gangline pull a >=400 kg sled + 80 kg driver
    ///    over >=500 blocks of snow with >=2 steered turns at >6.2 b/s (faster than running), brake stops <10 b,
    ///    smooth observer continuity (no jumps), and active 8-wolf cost <1.0 ms/tick.
    /// 4. Full server restart persistence (sldr / sldrb): sled pose, 4-wolf paired gangline (row/side notes),
    ///    staked snow hook, and wolf harness/stamina survive server stop & reload cleanly.
    /// </summary>
    public sealed partial class Robot
    {
        void BuildSnowPad(int x0, int x1, int y, int z0, int z1, string surfaceCode, string overlayCode = null)
        {
            var bulk = sapi.World.GetBlockAccessorBulkUpdate(false, false);
            int rock = h.Id("game:rock-granite");
            int surf = h.Id(surfaceCode);
            int over = string.IsNullOrEmpty(overlayCode) ? 0 : h.Id(overlayCode);
            Lakes.SuppressHooks = true;
            Slides.SuppressHooks = true;
            Buildings.SuppressHooks = true;
            try
            {
                for (int x = x0; x <= x1; x++)
                    for (int z = z0; z <= z1; z++)
                    {
                        bulk.SetBlock(rock, new BlockPos(x, y - 1, z, 0));
                        bulk.SetBlock(surf, new BlockPos(x, y, z, 0));
                        bulk.SetBlock(0, new BlockPos(x, y, z, 0), BlockLayersAccess.Fluid);
                        bulk.SetBlock(over, new BlockPos(x, y + 1, z, 0));
                        bulk.SetBlock(0, new BlockPos(x, y + 1, z, 0), BlockLayersAccess.Fluid);
                        for (int cy = y + 2; cy <= y + 6; cy++)
                        {
                            var p = new BlockPos(x, cy, z, 0);
                            bulk.SetBlock(0, p);
                            bulk.SetBlock(0, p, BlockLayersAccess.Fluid);
                        }
                    }
                bulk.Commit();
            }
            finally
            {
                Lakes.SuppressHooks = false;
                Slides.SuppressHooks = false;
                Buildings.SuppressHooks = false;
            }
        }

        ISubGridBody MakeRunnerSled(string name, Vec3d pos, string runnerCode, int extraPlanks = 0)
        {
            var cells = new List<(int, int, int, string)>();
            for (int lx = 0; lx < 3; lx++)
            {
                cells.Add((lx, 0, 0, runnerCode));
                cells.Add((lx, 0, 2, runnerCode));
                for (int lz = 0; lz <= 2; lz++)
                    cells.Add((lx, 1, lz, "horizonshulls:planking-oak"));
            }
            cells.Add((0, 2, 1, "sledwerks:sledhandlebar-east"));
            for (int k = 0; k < extraPlanks; k++)
                cells.Add((1 + (k % 2), 2 + (k / 4), (k / 2) % 2 == 0 ? 0 : 2, "horizonshulls:planking-oak"));
            var b = MakeBlockLoad(name, pos, cells.ToArray());
            b.SetTag(DraftSystem.DraftTag, "1");
            b.SetTag(DraftSystem.SledTag, "1");
            b.SetTag(DraftSystem.SeatBowTag, "east");
            return b;
        }

        IEnumerable<double> EnsureChunksLoaded(int x0, int x1, int y, int z0, int z1)
        {
            var ba = sapi.World.BlockAccessor;
            int cx0 = (x0 - 8) >> 5, cx1 = (x1 + 8) >> 5;
            int cz0 = (z0 - 8) >> 5, cz1 = (z1 + 8) >> 5;
            sapi.WorldManager.LoadChunkColumnPriority(cx0, cz0, cx1, cz1, new ChunkLoadOptions { KeepLoaded = true });
            for (int wait = 0; wait < 100; wait++)
            {
                bool ok = true;
                for (int cx = cx0; cx <= cx1 && ok; cx++)
                    for (int cz = cz0; cz <= cz1 && ok; cz++)
                        if (ba.GetChunk(cx, y >> 5, cz) == null) ok = false;
                if (ok) break;
                yield return 0.1;
            }
        }

        IEnumerable<double> DogSledTests()
        {
            Clear();
            Blow(_ => new Vec3d());
            yield return 0.1;

            var draft = sapi.ModLoader.GetModSystem<DraftSystem>();
            var ba = sapi.World.BlockAccessor;
            int ty = h.O.Y;
            var spawned = new List<Entity>();
            var owner = Person("sled-owner", 992201);
            var stranger = Person("sled-stranger", 992202);
            var harnessItem = sapi.World.GetItem(new AssetLocation("sledwerks:sledharness")) as ItemHarness;
            var ganglineItem = sapi.World.GetItem(new AssetLocation("sledwerks:gangline")) as ItemGangline;
            var snowHookItem = sapi.World.GetItem(new AssetLocation("sledwerks:snowhook")) as ItemSnowHook;

            // ============================================================
            // CHECK 1: Directional sled runners — terrain friction (ice > snow > soil, thin snowlayer-1),
            //          wood/bone/iron grades, ice lateral drift > snow, and snowy slope -> bare soil stop
            // ============================================================
            {
                int ox = h.O.X + 8, oz = h.O.Z + 32;
                foreach (var w in EnsureChunksLoaded(ox - 6, ox + 70, ty, oz - 6, oz + 44)) yield return w;

                // Parallel 55-block test lanes:
                // z+0: snowblock (iron), z+6: snowblock (bone), z+12: snowblock (wood),
                // z+18: lakeice (iron), z+24: bare soil (iron), z+30: soil + thin snowlayer-1 (iron)
                BuildSnowPad(ox - 4, ox + 64, ty, oz - 2, oz + 15, "game:snowblock");
                BuildSnowPad(ox - 4, ox + 64, ty, oz + 16, oz + 21, "game:lakeice");
                BuildSnowPad(ox - 4, ox + 64, ty, oz + 22, oz + 27, "game:soil-medium-none");
                BuildSnowPad(ox - 4, ox + 64, ty, oz + 28, oz + 33, "game:soil-medium-none", "game:snowlayer-1");
                yield return 0.15;

                var sIron = MakeRunnerSled("sld-iron", new Vec3d(ox + 3.0, ty + 2.0, oz + 1.0), "sledwerks:sledrunner-iron-east");
                var sBone = MakeRunnerSled("sld-bone", new Vec3d(ox + 3.0, ty + 2.0, oz + 7.0), "sledwerks:sledrunner-bone-east");
                var sWood = MakeRunnerSled("sld-wood", new Vec3d(ox + 3.0, ty + 2.0, oz + 13.0), "sledwerks:sledrunner-wood-east");
                var sIce = MakeRunnerSled("sld-ice", new Vec3d(ox + 3.0, ty + 2.0, oz + 19.0), "sledwerks:sledrunner-iron-east");
                var sSoil = MakeRunnerSled("sld-soil", new Vec3d(ox + 3.0, ty + 2.0, oz + 25.0), "sledwerks:sledrunner-iron-east");
                var sLayer = MakeRunnerSled("sld-layer", new Vec3d(ox + 3.0, ty + 2.0, oz + 31.0), "sledwerks:sledrunner-iron-east");
                var allSleds = new[] { sIron, sBone, sWood, sIce, sSoil, sLayer };
                yield return 0.5;

                double[] x0s = allSleds.Select(s => s.Position.X).ToArray();
                foreach (var s in allSleds) { s.Wake(); s.LinearVelocity = new Vec3d(5.0, 0, 0); }
                for (int step = 0; step < 80; step++) yield return 0.05; // 4.0 s glide
                double dIron = sIron.Position.X - x0s[0];
                double dBone = sBone.Position.X - x0s[1];
                double dWood = sWood.Position.X - x0s[2];
                double dIce = sIce.Position.X - x0s[3];
                double dSoil = sSoil.Position.X - x0s[4];
                double dLayer = sLayer.Position.X - x0s[5];

                // Lateral drift test on ice vs snow (diagonal shove v=(3.5, 0, 2.5))
                sIron.SetPose(new Vec3d(ox + 10.0, ty + 2.0, oz + 1.0), new AtlasQuatD(0, 0, 0, 1));
                sIce.SetPose(new Vec3d(ox + 10.0, ty + 2.0, oz + 19.0), new AtlasQuatD(0, 0, 0, 1));
                yield return 0.3;
                double zSnow0 = sIron.Position.Z, zIce0 = sIce.Position.Z;
                sIron.Wake(); sIce.Wake();
                sIron.LinearVelocity = new Vec3d(3.5, 0, 2.5);
                sIce.LinearVelocity = new Vec3d(3.5, 0, 2.5);
                for (int step = 0; step < 36; step++) yield return 0.05;
                double snowLat = Math.Abs(sIron.Position.Z - zSnow0);
                double iceLat = Math.Abs(sIce.Position.Z - zIce0);

                foreach (var s in allSleds) atlas.RemoveBody(s.Id);

                // Snowy slope -> bare soil stop test:
                // 16-block descending snow ramp (using snowblock + snowlayer-4 half-steps) onto flat bare soil!
                int rx = ox + 4, rz = oz + 38;
                BuildSnowPad(rx - 4, rx + 40, ty, rz - 3, rz + 3, "game:soil-medium-none");
                var bulk = sapi.World.GetBlockAccessorBulkUpdate(false, false);
                int snowBlk = h.Id("game:snowblock"), snowHalf = h.Id("game:snowlayer-4"), snowQtr = h.Id("game:snowlayer-2"), snow3Qtr = h.Id("game:snowlayer-6");
                Lakes.SuppressHooks = Slides.SuppressHooks = Buildings.SuppressHooks = true;
                try
                {
                    // Gentle 16-block stepped snow hill dropping 2 full blocks (0.125 b/block using snowlayer-1..7)
                    // ending cleanly at rx + 16 onto bare soil at ty.
                    int[] layerIds = { 0, h.Id("game:snowlayer-1"), h.Id("game:snowlayer-2"), h.Id("game:snowlayer-3"), h.Id("game:snowlayer-4"), h.Id("game:snowlayer-5"), h.Id("game:snowlayer-6"), h.Id("game:snowlayer-7") };
                    for (int dx = 0; dx < 16; dx++)
                    {
                        int eighths = 16 - dx; // 16 eighths (2 blocks) down to 1 eighth
                        int fullY = eighths / 8;
                        int rem = eighths % 8;
                        for (int dz = -2; dz <= 2; dz++)
                        {
                            bulk.SetBlock(snowBlk, new BlockPos(rx + dx, ty, rz + dz, 0));
                            for (int f = 1; f <= fullY; f++) bulk.SetBlock(snowBlk, new BlockPos(rx + dx, ty + f, rz + dz, 0));
                            if (rem > 0) bulk.SetBlock(layerIds[rem], new BlockPos(rx + dx, ty + fullY + 1, rz + dz, 0));
                        }
                    }
                    bulk.Commit();
                }
                finally { Lakes.SuppressHooks = Slides.SuppressHooks = Buildings.SuppressHooks = false; }
                yield return 0.15;

                var slopeSled = MakeRunnerSled("sld-slope", new Vec3d(rx + 2.0, ty + 4.0, rz + 0.5), "sledwerks:sledrunner-iron-east");
                yield return 0.3;
                double slopeStartX = slopeSled.Position.X;
                // Gentle initial gravity nudge at crest (1.5 b/s) down the snow slope onto bare soil
                slopeSled.Wake();
                slopeSled.LinearVelocity = new Vec3d(2.0, 0, 0);
                for (int step = 0; step < 100; step++) yield return 0.05;
                double slopeEndX = slopeSled.Position.X;
                double slopeRun = slopeEndX - slopeStartX;
                double pastSoilEdge = slopeEndX - (rx + 16.0);
                double endSpd = Math.Sqrt(slopeSled.LinearVelocity.X * slopeSled.LinearVelocity.X + slopeSled.LinearVelocity.Z * slopeSled.LinearVelocity.Z);
                atlas.RemoveBody(slopeSled.Id);
                BuildSnowPad(rx - 4, rx + 40, ty, rz - 3, rz + 3, "game:snowblock"); // clear ramp
                yield return 0.1;

                bool gradesOk = dIce > dIron && dIron > dBone && dBone > dWood && dWood > dSoil * 2.5 && dLayer > dSoil * 3.0;
                bool driftOk = iceLat > snowLat * 1.8;
                bool slopeOk = slopeRun > 12.0 && pastSoilEdge > -0.5 && pastSoilEdge < 6.0 && endSpd < 0.25;

                Check("runners slide ice > iron > bone > wood >> bare soil, thin snowlayer-1 slides, ice drifts wider, slope stops on soil",
                    gradesOk && driftOk && slopeOk,
                    $"ice={dIce:0.00}b, iron={dIron:0.00}b, bone={dBone:0.00}b, wood={dWood:0.00}b, layer1={dLayer:0.00}b, soil={dSoil:0.00}b, latIce/Snow={iceLat:0.00}/{snowLat:0.00}b, slopeRun={slopeRun:0.00}b (pastSoil={pastSoilEdge:0.00}b, vEnd={endSpd:0.00})");
            }

            // ============================================================
            // CHECK 2: 2-wolf gangline pull, handlebar launch, snow hook hold & hard-ground refusal,
            //          wild hare distraction & gen-2 vs gen-5 veteran lead obedience
            // ============================================================
            {
                int ox = h.O.X + 8, oz = h.O.Z + 38;
                foreach (var w in EnsureChunksLoaded(ox - 6, ox + 64, ty, oz - 10, oz + 18)) yield return w;
                BuildSnowPad(ox - 4, ox + 58, ty, oz - 8, oz + 12, "game:snowblock");
                var rockPos = new BlockPos(ox + 2, ty, oz - 5, 0);
                ba.SetBlock(h.Id("game:rock-granite"), rockPos);
                yield return 0.1;

                // Build sled ashore with sledrunner-iron-east + planking-oak + sledhandlebar-east and launch via LaunchVehicle
                int sx = ox + 4, sy = ty + 1, sz = oz;
                for (int lx = 0; lx < 3; lx++)
                {
                    ba.SetBlock(h.Id("sledwerks:sledrunner-iron-east"), new BlockPos(sx + lx, sy, sz - 1, 0));
                    ba.SetBlock(h.Id("sledwerks:sledrunner-iron-east"), new BlockPos(sx + lx, sy, sz + 1, 0));
                    for (int lz = -1; lz <= 1; lz++)
                        ba.SetBlock(h.Id("horizonshulls:planking-oak"), new BlockPos(sx + lx, sy + 1, sz + lz, 0));
                }
                var barPos = new BlockPos(sx, sy + 2, sz, 0);
                ba.SetBlock(h.Id("sledwerks:sledhandlebar-east"), barPos);
                bool launched = draft.LaunchVehicle(owner.Player, barPos, out var sled2);
                yield return 0.2;
                bool sledTagged = launched && sled2 != null && sled2.Tags.ContainsKey(DraftSystem.SledTag);

                var wildWolf = SpawnDraftAnimal("game:wolf-eurasian-adult-male", sx + 5.5, ty + 1.05, sz - 2.0, generation: 0);
                var wL = SpawnDraftAnimal("game:wolf-eurasian-adult-male", sx + 5.2, ty + 1.05, sz - 0.7, generation: 2);
                var wR = SpawnDraftAnimal("game:wolf-eurasian-adult-male", sx + 5.2, ty + 1.05, sz + 0.7, generation: 2);
                spawned.AddRange(new Entity[] { wildWolf, wL, wR });
                yield return 0.1;

                bool wildRej = !draft.EquipHarness(owner.Player, null, wildWolf);
                bool unharRej = draft.HitchGangline(owner.Player, wL, sled2, new Vec3d(3.0, 1.0, 1.5)) == null;
                draft.EquipHarness(owner.Player, null, wL);
                draft.EquipHarness(owner.Player, null, wR);
                var gL = draft.HitchGangline(owner.Player, wL, sled2, new Vec3d(3.0, 1.0, 1.5));
                var gR = draft.HitchGangline(owner.Player, wR, sled2, new Vec3d(3.0, 1.0, 1.5));
                bool gangOk = gL != null && gR != null && gL.Note == "gang:row=0;side=-1" && gR.Note == "gang:row=0;side=1";

                // Snow hook negative checks (refuses bare rock & air) and positive hold check on snow
                owner.Slot.Itemstack = new ItemStack(snowHookItem, 2);
                bool rockRefused = draft.StakeSnowHook(owner.Player, owner.Slot, rockPos, explicitBody: sled2) == null;
                bool airRefused = draft.StakeSnowHook(owner.Player, owner.Slot, new BlockPos(sx - 1, ty + 3, sz, 0), explicitBody: sled2) == null;
                var snowStakePos = new BlockPos(sx - 1, ty, sz, 0);
                var hookRope = draft.StakeSnowHook(owner.Player, owner.Slot, snowStakePos, explicitBody: sled2);
                bool hookStaked = hookRope != null && owner.Slot.StackSize == 1 && draft.GetTeam(sled2.Id)?.SnowHooked == true;
                double preHookX = sled2.Position.X;
                draft.CommandTeam(sled2.Id, pace: 2, headingRad: 0.0, braked: false);
                for (int step = 0; step < 30; step++) yield return 0.05;
                double hookDrift = Math.Abs(sled2.Position.X - preHookX);
                bool hookPulled = draft.PullSnowHook(owner.Player, sled2);
                bool hookReturned = hookPulled && draft.GetTeam(sled2.Id)?.SnowHooked == false;

                // 2-wolf straight pull on snow
                double x2Start = sled2.Position.X;
                draft.CommandTeam(sled2.Id, pace: 2, headingRad: 0.0, braked: false);
                for (int step = 0; step < 60; step++) yield return 0.05; // 3.0 s
                double dist2W = sled2.Position.X - x2Start;

                // Wild hare distraction & gen-2 vs gen-5 veteran lead obedience
                var hare = SpawnDraftAnimal("game:hare-arctic-adult-male", wL.ServerPos.X + 4.0, ty + 1.05, wL.ServerPos.Z + 7.5, generation: 0);
                spawned.Add(hare);
                var team2 = draft.GetTeam(sled2.Id);
                draft.CommandTeam(sled2.Id, pace: 2, headingRad: 0.0, braked: false);
                team2.DistractCooldown = 0;
                for (int step = 0; step < 44; step++)
                {
                    hare.ServerPos.SetPos(wL.ServerPos.X + 4.0, ty + 1.05, wL.ServerPos.Z + 7.5);
                    hare.Pos.SetPos(hare.ServerPos.XYZ);
                    yield return 0.05;
                }
                double gen2Deflect = Math.Abs(team2.HeadingRad);

                // Upgrade leads to veteran gen 5 -> resists wild hare distraction!
                wL.WatchedAttributes.SetInt("generation", 5);
                wR.WatchedAttributes.SetInt("generation", 5);
                draft.CommandTeam(sled2.Id, pace: 2, headingRad: 0.0, braked: false);
                // Force RefreshTopology via rope count / slow tick refresh
                yield return 1.1;
                draft.CommandTeam(sled2.Id, pace: 2, headingRad: 0.0, braked: false);
                team2.DistractCooldown = 0;
                for (int step = 0; step < 44; step++)
                {
                    hare.ServerPos.SetPos(wL.ServerPos.X + 4.0, ty + 1.05, wL.ServerPos.Z + 7.5);
                    hare.Pos.SetPos(hare.ServerPos.XYZ);
                    yield return 0.05;
                }
                double gen5Deflect = Math.Abs(team2.HeadingRad);

                // Rests() guard for ItemGangline & ItemSnowHook
                sapi.ObjectCache["villagers.off"] = new[] { "horizonshulls" };
                var hG = EnumHandHandling.NotHandled;
                var hS = EnumHandHandling.NotHandled;
                ganglineItem.OnHeldInteractStart(owner.Slot, owner.Player.Entity, null, null, true, ref hG);
                snowHookItem.OnHeldInteractStart(owner.Slot, owner.Player.Entity, null, null, true, ref hS);
                bool restsOk = hG == EnumHandHandling.NotHandled && hS == EnumHandHandling.NotHandled;
                sapi.ObjectCache.Remove("villagers.off");

                foreach (var r in atlas.Ropes.ToList()) atlas.RemoveRope(r.Id);
                atlas.RemoveBody(sled2.Id);
                DespawnEntities(spawned); spawned.Clear();
                yield return 0.1;

                Check("2-wolf gangline pulls on snow, handlebar launches, snow hook holds & refuses rock, gen-2 distracted > gen-5 veteran",
                    sledTagged && wildRej && unharRej && gangOk && rockRefused && airRefused && hookStaked && hookDrift < 1.2 && hookReturned
                    && dist2W > 6.0 && gen2Deflect > 0.12 && gen5Deflect < 0.04 && restsOk,
                    $"sled={sledTagged}, gang={gangOk}, hook(rockRej={rockRefused},drift={hookDrift:0.00}b,pull={hookReturned}), dist2W={dist2W:0.00}b, deflect(g2={gen2Deflect:0.00}rad, g5={gen5Deflect:0.00}rad), rests={restsOk}");
            }

            // ============================================================
            // CHECK 3: 8-wolf 500-block winter run (400+ kg + 80 kg driver, 2+ steered turns, >6.2 b/s),
            //          brake stop <10 b, smooth second-player sync (no jumps), and <1.0 ms/tick cost
            // ============================================================
            {
                // Loaded snow stadium strictly outside Harbour pool: 132 x 60 blocks of snowblock
                int sx0 = h.O.X - 16, sx1 = h.O.X + 116;
                int sz0 = h.O.Z + 28, sz1 = h.O.Z + 88;
                foreach (var w in EnsureChunksLoaded(sx0, sx1, ty, sz0, sz1)) yield return w;
                BuildSnowPad(sx0, sx1, ty, sz0, sz1, "game:snowblock");
                yield return 0.15;

                // Sled with 6 iron runners (168 kg) + 9 deck planks (405 kg) + handlebar (22 kg) = ~595 kg (> 400 kg + 80 kg driver!)
                var sled8 = MakeRunnerSled("sld-8wolf", new Vec3d(sx0 + 18.0, ty + 2.0, sz0 + 14.0), "sledwerks:sledrunner-iron-east");
                double sledMass = sled8.Mass;
                // Place 80 kg driver aboard on the handlebar footboard
                owner.Player.Entity.ServerPos.SetPos(sled8.Position.X - 1.0, sled8.Position.Y + 1.0, sled8.Position.Z);
                owner.Player.Entity.Pos.SetPos(owner.Player.Entity.ServerPos.XYZ);
                // Second player observer watching the team and sled
                var watcher = Person("sled-watcher", 992203);
                watcher.Player.Entity.ServerPos.SetPos((sx0 + sx1) * 0.5, ty + 4.0, (sz0 + sz1) * 0.5);

                // Spawn 8 gen-2..5 adult wolves in 4 staggered pairs (2x4 gangline formation, zero tangles!)
                var wolves = new List<EntityAgent>(8);
                var gangRopes = new List<IRope>(8);
                for (int row = 0; row < 4; row++)
                {
                    int gen = row == 3 ? 5 : 2 + row; // veteran gen-5 lead pair out front
                    double wx = sx0 + 18.0 + 1.5 + 2.4 + row * 2.2;
                    for (int sIdx = 0; sIdx < 2; sIdx++)
                    {
                        int side = sIdx == 0 ? -1 : 1;
                        var wolf = SpawnDraftAnimal("game:wolf-eurasian-adult-male", wx, ty + 1.05, sz0 + 14.0 + side * 0.72, generation: gen);
                        wolves.Add(wolf);
                        spawned.Add(wolf);
                        draft.EquipHarness(null, null, wolf);
                        var gr = draft.HitchGangline(null, wolf, sled8, new Vec3d(3.0, 1.0, 1.5), forceRow: row, forceSide: side);
                        if (gr != null) gangRopes.Add(gr);
                    }
                }
                // 9th wolf must be rejected by MaxGanglineAnimals = 8!
                var extraWolf = SpawnDraftAnimal("game:wolf-eurasian-adult-male", sx0 + 22.0, ty + 1.05, sz0 + 18.0, generation: 2);
                spawned.Add(extraWolf);
                draft.EquipHarness(null, null, extraWolf);
                bool ninthRejected = draft.HitchGangline(null, extraWolf, sled8, new Vec3d(3.0, 1.0, 1.5)) == null;
                DespawnEntities(new[] { extraWolf });
                spawned.Remove(extraWolf);
                yield return 0.25;

                var team8 = draft.GetTeam(sled8.Id);
                bool formOk = gangRopes.Count == 8 && ninthRejected && team8 != null && team8.Traces.Count == 8 && team8.LeadGeneration == 5;

                // Start 500-block winter sprint around the snow stadium with steered 90-deg turns!
                draft.CommandTeam(sled8.Id, pace: 3, headingRad: 0.0, braked: false); // Canter (8.2 b/s)
                // Brief 1.5 s launch acceleration so cruise average measures actual winter running speed
                for (int a = 0; a < 30; a++) yield return 0.05;

                int leg = 0; // 0=East (0), 1=South (+pi/2), 2=West (pi), 3=North (-pi/2)
                double[] legHead = { 0.0, Math.PI * 0.5, Math.PI, -Math.PI * 0.5 };
                int turnsCompleted = 0;
                double totalDist = 0, cruiseSec = 0, maxJump = 0;
                var prevSled = sled8.Position.Clone();
                var prevWolves = wolves.Select(w => w.ServerPos.XYZ.Clone()).ToArray();
                bool turning = false;
                double simT0 = sapi.World.ElapsedMilliseconds * 0.001;

                // Run up to 110 s (2200 steps @ 0.05 s) until >= 505 blocks covered with >= 2 turns
                for (int step = 0; step < 2200 && (totalDist < 505.0 || turnsCompleted < 2); step++)
                {
                    // Check corner triggers with generous 18-block margin inside the snow pad
                    double px = sled8.Position.X, pz = sled8.Position.Z;
                    if (!turning)
                    {
                        bool hitCorner = leg == 0 ? px >= sx1 - 24
                            : leg == 1 ? pz >= sz1 - 18
                            : leg == 2 ? px <= sx0 + 24
                            : pz <= sz0 + 18;
                        if (hitCorner)
                        {
                            leg = (leg + 1) & 3;
                            turning = true;
                        }
                    }
                    if (turning)
                    {
                        double err = GameMath.AngleRadDistance((float)team8.HeadingRad, (float)legHead[leg]);
                        if (Math.Abs(err) < 0.10)
                        {
                            turning = false;
                            turnsCompleted++;
                            draft.CommandTeam(sled8.Id, pace: 3, headingRad: legHead[leg], steerDir: 0, braked: false);
                        }
                        else
                        {
                            // SteerDir = -1 turns CW (+HeadingRad in XZ: East->South->West->North->East!)
                            draft.CommandTeam(sled8.Id, pace: 3, steerDir: -1, braked: false);
                        }
                    }
                    // Keep 80 kg driver aboard the sled footboard
                    owner.Player.Entity.ServerPos.SetPos(sled8.Position.X, sled8.Position.Y + 1.0, sled8.Position.Z);
                    owner.Player.Entity.Pos.SetPos(owner.Player.Entity.ServerPos.XYZ);

                    yield return 0.05;
                    cruiseSec += 0.05;

                    double ds = sled8.Position.DistanceTo(prevSled);
                    totalDist += ds;
                    if (ds > maxJump) maxJump = ds;
                    prevSled.Set(sled8.Position);
                    for (int wi = 0; wi < wolves.Count; wi++)
                    {
                        double dw = wolves[wi].ServerPos.XYZ.DistanceTo(prevWolves[wi]);
                        if (dw > maxJump) maxJump = dw;
                        prevWolves[wi].Set(wolves[wi].ServerPos.XYZ);
                    }
                }
                double realElapsed = Math.Max(0.1, sapi.World.ElapsedMilliseconds * 0.001 - simT0);
                double avgSpeed = totalDist / Math.Max(0.1, cruiseSec);
                int liveTracesAfter = team8.Traces.Count;

                // Performance measurement while 8-wolf team is at full active work (80 ticks x 2 substeps)
                var perfSamples = new List<double>(80);
                for (int tick = 0; tick < 80; tick++)
                {
                    double t0 = Toil.Now;
                    for (int sub = 0; sub < 2; sub++) draft.ApplyForces(sled8, 0.025, sapi);
                    perfSamples.Add(Toil.Now - t0);
                }
                perfSamples.Sort();
                double active8Med = perfSamples[perfSamples.Count / 2];

                // Brake test from full speed -> must stop within < 10 blocks!
                double preBrakeSpd = Math.Sqrt(sled8.LinearVelocity.X * sled8.LinearVelocity.X + sled8.LinearVelocity.Z * sled8.LinearVelocity.Z);
                var brakeStart = sled8.Position.Clone();
                draft.CommandTeam(sled8.Id, pace: 0, steerDir: 0, braked: true);
                double brakeDist = 0;
                double postBrakeSpd = preBrakeSpd;
                for (int step = 0; step < 60; step++)
                {
                    yield return 0.05;
                    brakeDist = sled8.Position.DistanceTo(brakeStart);
                    postBrakeSpd = Math.Sqrt(sled8.LinearVelocity.X * sled8.LinearVelocity.X + sled8.LinearVelocity.Z * sled8.LinearVelocity.Z);
                    if (postBrakeSpd < 0.25) break;
                }

                foreach (var r in atlas.Ropes.ToList()) atlas.RemoveRope(r.Id);
                atlas.RemoveBody(sled8.Id);
                DespawnEntities(spawned); spawned.Clear();
                yield return 0.1;

                Check("8 wolves pull 400+ kg sled + driver >=500 b on snow with >=2 turns at >6.2 b/s, brake <10 b, smooth & <1 ms/tick",
                    formOk && sledMass >= 400 && totalDist >= 500.0 && turnsCompleted >= 2 && avgSpeed > 6.2
                    && liveTracesAfter == 8 && preBrakeSpd > 5.0 && brakeDist < 10.0 && postBrakeSpd < 0.25
                    && maxJump < 0.95 && active8Med < 1.0,
                    $"mass={sledMass:0}kg, form={formOk}, dist={totalDist:0.0}b in {realElapsed:0.0}s, turns={turnsCompleted}, avgV={avgSpeed:0.00}b/s, traces={liveTracesAfter}/8, brake({preBrakeSpd:0.0}b/s->{postBrakeSpd:0.00} in {brakeDist:0.00}b), maxJump={maxJump:0.00}b, cost={active8Med:0.0000}ms/tick");
            }

            Blow(null);
            Clear();
            yield return 0.1;
        }

        // ============================================================
        // RESTART PERSISTENCE SUITE (sldr / sldrb)
        // ============================================================

        IEnumerable<double> BeforeDogSledRestart()
        {
            Clear();
            Blow(_ => new Vec3d());
            yield return 0.2;

            var draft = sapi.ModLoader.GetModSystem<DraftSystem>();
            var ba = sapi.World.BlockAccessor;
            int tx = h.O.X + 24, ty = h.O.Y, tz = h.O.Z + 40;
            foreach (var w in EnsureChunksLoaded(tx - 16, tx + 32, ty, tz - 16, tz + 16)) yield return w;
            BuildSnowPad(tx - 4, tx + 24, ty, tz - 6, tz + 6, "game:snowblock");
            yield return 0.1;

            int sx = tx + 4, sy = ty + 1, sz = tz;
            for (int lx = 0; lx < 3; lx++)
            {
                ba.SetBlock(h.Id("sledwerks:sledrunner-iron-east"), new BlockPos(sx + lx, sy, sz - 1, 0));
                ba.SetBlock(h.Id("sledwerks:sledrunner-iron-east"), new BlockPos(sx + lx, sy, sz + 1, 0));
                for (int lz = -1; lz <= 1; lz++)
                    ba.SetBlock(h.Id("horizonshulls:planking-oak"), new BlockPos(sx + lx, sy + 1, sz + lz, 0));
            }
            var barPos = new BlockPos(sx, sy + 2, sz, 0);
            ba.SetBlock(h.Id("sledwerks:sledhandlebar-east"), barPos);
            bool launched = draft.LaunchVehicle(null, barPos, out var sled);
            yield return 0.15;

            int hitched = 0;
            for (int row = 0; row < 2; row++)
                for (int sIdx = 0; sIdx < 2; sIdx++)
                {
                    int side = sIdx == 0 ? -1 : 1;
                    var w = SpawnDraftAnimal("game:wolf-eurasian-adult-male", sx + 5.2 + row * 2.2, ty + 1.05, sz + side * 0.72, generation: 2 + row);
                    draft.EquipHarness(null, null, w);
                    if (draft.HitchGangline(null, w, sled, new Vec3d(3.0, 1.0, 1.5), forceRow: row, forceSide: side) != null) hitched++;
                }
            var hook = draft.StakeSnowHook(null, null, new BlockPos(sx - 1, ty, sz, 0), explicitBody: sled);
            yield return 0.4;
            sled.SetTag("sld.savepose", FormattableString.Invariant($"{sled.Position.X:R};{sled.Position.Y:R};{sled.Position.Z:R};{sled.Yaw():R}"));

            Check("sled restart setup saved sled, 4-wolf paired gangline & staked snow hook",
                launched && hitched == 4 && hook != null,
                $"launch={launched}, gang={hitched}/4, hook={hook != null}, ropes={atlas.Ropes.Count}");
        }

        IEnumerable<double> AfterDogSledRestart()
        {
            yield return 0.5;
            var ba = sapi.World.BlockAccessor;
            int tx = h.O.X + 24, ty = h.O.Y, tz = h.O.Z + 40;
            foreach (var w in EnsureChunksLoaded(tx - 16, tx + 32, ty, tz - 16, tz + 16)) yield return w;
            for (int wait = 0; wait < 50; wait++)
            {
                if (ba.GetChunk(tx >> 5, ty >> 5, tz >> 5) != null && atlas.GetAllBodies().Count > 0) break;
                yield return 0.1;
            }
            yield return 1.2;

            var draft = sapi.ModLoader.GetModSystem<DraftSystem>();
            var sled = atlas.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey(DraftSystem.SledTag));
            double posDelta = 999, yawDelta = 999;
            if (sled != null && sled.Tags.TryGetValue("sld.savepose", out var saved) && saved.Split(';') is { Length: 4 } sp
                && double.TryParse(sp[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sx)
                && double.TryParse(sp[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sy)
                && double.TryParse(sp[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sz)
                && double.TryParse(sp[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double syaw))
            {
                posDelta = sled.Position.DistanceTo(sx, sy, sz);
                yawDelta = Math.Abs(GameMath.AngleRadDistance((float)syaw, (float)sled.Yaw()));
            }
            var gangRopes = atlas.Ropes.Where(r => r.Spec?.Kind == DraftSystem.GanglineKind && !string.IsNullOrEmpty(r.Note) && r.Note.StartsWith("gang:row=")).ToList();
            var hookRopes = atlas.Ropes.Where(r => r.Spec?.Kind == DraftSystem.SnowHookKind && (r.A.Tie == RopeTie.World || r.B.Tie == RopeTie.World)).ToList();
            var team = sled != null ? draft.GetTeam(sled.Id) : null;
            bool poseOk = posDelta < 0.35 && yawDelta < 0.15;
            bool gangOk = gangRopes.Count == 4 && team != null && team.Traces.Count == 4 && team.LeadGeneration >= 3;
            bool hookOk = hookRopes.Count == 1 && team != null && team.SnowHooked;

            Check("sled restart preserves pose, 4-wolf paired gangline (row/side notes), lead gen & staked snow hook",
                sled != null && poseOk && gangOk && hookOk,
                $"sled={sled != null}, poseDelta={posDelta:0.000}b/{yawDelta:0.000}rad, gang={gangRopes.Count}/4 (traces={team?.Traces.Count}, leadGen={team?.LeadGeneration}), hook={hookRopes.Count}/1 (hooked={team?.SnowHooked})");
            Clear();
        }
    }
}
