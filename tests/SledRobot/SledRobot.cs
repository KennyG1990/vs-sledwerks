using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using AtlasCore.Api;
using ProtoBuf;
using SledWerks;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SledRobot
{
    public class Pretend : DispatchProxy
    {
        readonly Dictionary<string, System.Func<object[], object>> says = new();
        protected override object Invoke(MethodInfo m, object[] a) =>
            says.TryGetValue(m.Name, out var f) ? f(a) : (m.ReturnType == typeof(void) || !m.ReturnType.IsValueType ? null : Activator.CreateInstance(m.ReturnType));
        public static T Of<T>(params (string Name, System.Func<object[], object> Says)[] all) where T : class
        {
            var p = Create<T, Pretend>();
            foreach (var (n, f) in all) ((Pretend)(object)p).says[n] = f;
            return p;
        }
    }

    public sealed class SledRobotMod : ModSystem
    {
        ICoreServerAPI sapi;
        IAtlasPhysicsApi atlas;
        SledTeamSystem sleds;
        IEnumerator<double> active;
        double waitLeft;
        long tickId, walkId;
        double walkOwed;
        readonly List<EntityAgent> crew = new();
        string curMode = "";
        int passCount, failCount;

        sealed class Guest : Vintagestory.Server.ServerPlayer, IServerPlayer, IPlayer
        {
            readonly Somebody who;
            readonly string name;
            readonly IPlayerInventoryManager bag;
            readonly IWorldPlayerData world;
            readonly IPlayerRole role;
            public Guest(Somebody who, string name, IPlayerInventoryManager bag, IWorldPlayerData world, IPlayerRole role) : base(null, null)
                => (this.who, this.name, this.bag, this.world, this.role) = (who, name, bag, world, role);
            protected override void Init() { }
            public override string PlayerUID => name;
            public override IPlayerRole Role { get => role; set { } }
            public override bool HasPrivilege(string p) => p == Privilege.useblock || p == Privilege.buildblocks;
            string IPlayer.PlayerName => name;
            EntityPlayer IPlayer.Entity => who.Body;
            IPlayerInventoryManager IPlayer.InventoryManager => bag;
            IWorldPlayerData IPlayer.WorldData => world;
            PlayerGroupMembership[] IPlayer.Groups => who.AllGroups().Select(g => new PlayerGroupMembership { GroupUid = g, Level = EnumPlayerGroupMemberShip.Member }).ToArray();
            PlayerGroupMembership IPlayer.GetGroup(int groupUid) => groupUid != 0 && who.AllGroups().Contains(groupUid) ? new PlayerGroupMembership { GroupUid = groupUid, Level = EnumPlayerGroupMemberShip.Member } : null;
            void IServerPlayer.SendIngameError(string code, string message, params object[] with) => who.Told.Add(code);
        }

        sealed class Somebody
        {
            public IServerPlayer Player;
            public EntityPlayer Body;
            public InventoryGeneric Bar;
            public readonly List<string> Told = new();
            /// <summary>The one group this player is in, or 0 for none.</summary>
            public int Group;
            public int[] ExtraGroups;
            public IEnumerable<int> AllGroups()
            {
                if (Group != 0) yield return Group;
                if (ExtraGroups != null) foreach (int g in ExtraGroups) if (g != 0 && g != Group) yield return g;
            }
            public ItemSlot Slot => Bar[0];
        }

        Somebody Person(string name, long id)
        {
            var p = new Somebody
            {
                Body = new EntityPlayer { EntityId = id, World = sapi.World },
                Bar = new InventoryGeneric(6, "hotbar-" + name, sapi)
            };
            var bag = Pretend.Of<IPlayerInventoryManager>(
                ("get_ActiveHotbarSlot", _ => p.Bar[0]),
                ("get_OffhandHotbarSlot", _ => p.Bar[1]),
                ("GetOwnInventory", a => (string)a[0] == GlobalConstants.hotBarInvClassName ? p.Bar : null),
                ("TryGiveItemstack", a =>
                {
                    var stack = (ItemStack)a[0];
                    var slot = p.Bar.FirstOrDefault(x => x.Empty);
                    if (slot != null) { slot.Itemstack = stack; return true; }
                    return false;
                }));
            var world = Pretend.Of<IWorldPlayerData>(
                ("get_CurrentGameMode", _ => EnumGameMode.Survival),
                ("get_PickingRange", _ => 4.5f));
            var role = Pretend.Of<IPlayerRole>(("get_PrivilegeLevel", _ => 0));
            p.Player = new Guest(p, name, bag, world, role);
            return p;
        }

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        public override void StartServerSide(ICoreServerAPI api)
        {
            if (Environment.GetEnvironmentVariable("SLED_TEST_MODE") != "1") return;
            sapi = api;
            api.ChatCommands.Create("sledtest")
                .WithDescription("Disposable SledWerks verification harness")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(api.ChatCommands.Parsers.Word("mode"))
                .HandleWith(args =>
                {
                    if (active != null) return TextCommandResult.Error("Already running");
                    atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
                    sleds = api.ModLoader.GetModSystem<SledTeamSystem>();
                    if (atlas == null || sleds == null) return TextCommandResult.Error("Missing Atlas Core or SledWerks API");
                    curMode = args[0].ToString().ToLowerInvariant();
                    passCount = 0; failCount = 0;
                    active = Dispatch(curMode).GetEnumerator();
                    waitLeft = 0;
                    if (tickId == 0) tickId = api.Event.RegisterGameTickListener(Step, 20);
                    return TextCommandResult.Success("Started " + curMode);
                });
        }

        void Step(float dt)
        {
            if (active == null) return;
            waitLeft -= Math.Min(0.05, dt);
            if (waitLeft > 0) return;
            try
            {
                if (active.MoveNext())
                {
                    waitLeft = Math.Max(0, waitLeft + active.Current);
                    return;
                }
            }
            catch (Exception ex)
            {
                failCount++;
                sapi.Logger.Notification("[sledtest] FAIL unhandled exception in {0}: {1}", curMode, ex);
            }
            active?.Dispose();
            active = null;
            if (tickId != 0) { sapi.Event.UnregisterGameTickListener(tickId); tickId = 0; }
            if (walkId != 0) { sapi.Event.UnregisterGameTickListener(walkId); walkId = 0; }
            sapi.Logger.Notification("[sledtest] DONE {0} pass={1} fail={2}", curMode, passCount, failCount);
        }

        void Walk(float dt)
        {
            if (sapi.World.AllOnlinePlayers.Length > 0) return;
            crew.RemoveAll(e => e == null || !e.Alive || e.State == EnumEntityState.Despawned);
            walkOwed = Math.Min(walkOwed + dt, 0.3);
            for (; walkOwed > 0; walkOwed -= 1.0 / 30.0)
                foreach (var e in crew)
                    if (e.State == EnumEntityState.Active)
                        foreach (var q in e.SidedProperties.Behaviors)
                            if (q is IPhysicsTickable t) { t.OnPhysicsTick(1f / 30f); t.AfterPhysicsTick(1f / 30f); }
        }

        void Check(string name, bool ok, string detail)
        {
            if (ok) { passCount++; sapi.Logger.Notification("[sledtest] PASS {0}: {1}", name, detail); }
            else { failCount++; sapi.Logger.Notification("[sledtest] FAIL {0}: {1}", name, detail); }
        }

        int Id(string code) => sapi.World.GetBlock(new AssetLocation(code))?.Id ?? throw new Exception("Missing block: " + code);

        void ClearWorld()
        {
            foreach (var r in atlas.Ropes.ToList()) atlas.RemoveRope(r.Id);
            foreach (var b in atlas.GetAllBodies().ToList()) atlas.RemoveBody(b.Id);
            // what the part before has left lying, such as the hook of a sled that was taken away: whoever counts hooks would count it too
            foreach (var e in sapi.World.LoadedEntities.Values.OfType<EntityItem>().ToList()) e.Die(EnumDespawnReason.Removed);
        }

        IEnumerable<double> EnsureChunks(int x0, int x1, int y, int z0, int z1)
        {
            var ba = sapi.World.BlockAccessor;
            int cx0 = (x0 - 8) >> 5, cx1 = (x1 + 8) >> 5;
            int cz0 = (z0 - 8) >> 5, cz1 = (z1 + 8) >> 5;
            sapi.WorldManager.LoadChunkColumnPriority(cx0, cz0, cx1, cz1, new ChunkLoadOptions { KeepLoaded = true });
            for (int w = 0; w < 120; w++)
            {
                bool ok = true;
                for (int cx = cx0; cx <= cx1 && ok; cx++)
                    for (int cz = cz0; cz <= cz1 && ok; cz++)
                        if (ba.GetChunk(cx, y >> 5, cz) == null) ok = false;
                if (ok) break;
                yield return 0.1;
            }
            Wind("still");
        }

        /// <summary>The wind stays as the check wants it. It blows to the east. The game's own command for it asks for a player.</summary>
        void Wind(string kind)
        {
            var sky = sapi.ModLoader.GetModSystem<WeatherSystemServer>(); sky.autoChangePatterns = false; if (!sky.weatherSimByMapRegion.Any()) throw new Exception("no weather yet");
            foreach (var r in sky.weatherSimByMapRegion.Values) { if (!r.SetWindPattern(kind, true)) throw new Exception("no wind called " + kind); r.TickEvery25ms(0.025f); }
        }

        void BuildPad(int x0, int x1, int y, int z0, int z1, string surfaceCode, string overlayCode = null, bool sync = false)
        {
            var bulk = sapi.World.GetBlockAccessorBulkUpdate(sync, sync);
            int rock = Id("game:rock-granite");
            int surf = Id(surfaceCode);
            int over = string.IsNullOrEmpty(overlayCode) ? 0 : Id(overlayCode);
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    bulk.SetBlock(rock, new BlockPos(x, y - 1, z, 0));
                    bulk.SetBlock(0, new BlockPos(x, y, z, 0), BlockLayersAccess.Solid);
                    bulk.SetBlock(0, new BlockPos(x, y, z, 0), BlockLayersAccess.Fluid);
                    bulk.SetBlock(surf, new BlockPos(x, y, z, 0));
                    bulk.SetBlock(0, new BlockPos(x, y + 1, z, 0), BlockLayersAccess.Solid);
                    bulk.SetBlock(0, new BlockPos(x, y + 1, z, 0), BlockLayersAccess.Fluid);
                    if (over != 0) bulk.SetBlock(over, new BlockPos(x, y + 1, z, 0));
                    for (int cy = y + 2; cy <= y + 6; cy++)
                    {
                        var p = new BlockPos(x, cy, z, 0);
                        bulk.SetBlock(0, p);
                        bulk.SetBlock(0, p, BlockLayersAccess.Fluid);
                    }
                }
            bulk.Commit();
        }

        // The wide sled of the checks, on its own grid: the sterns at x 0, the bow ends at x 3, and the middle is the seam at z 1. Whoever drives stands behind the left half of the bar.
        static Vec3d Bridle => new(3.0, .35, 1.0);
        static BlockPos BowCell => new(2, 0, 1, 0);
        static BlockPos Bar => new(0, 0, 0, 0);
        static Vec3d AtBar => new(.4, .25, .5);

        /// <summary>A wide sled that points east: two rows of two beds, a stern behind each, and iron in the beds until it weighs what is asked for. Its middle is above the given place, a block below the given height it stands on the ground.</summary>
        ISubGridBody MakeSled(string name, Vec3d pos, string shoe = "iron", bool mixedNormalBottom = false, double kg = 460)
        {
            var b = atlas.CreateBody(name, pos); var iron = new ItemStack(sapi.World.GetItem(new AssetLocation("game:ingot-iron")), 1); double empty = 4 * (shoe == "wood" ? 14 : shoe == "bone" ? 15 : shoe == "wheel" ? 25 : 18) + 2 * 14;
            int ingots = (int)Math.Round(Math.Max(0, kg - empty) / AtlasCore.Physics.Weights.StackCargoKg(iron)), bed = 0;
            foreach (var (z, half) in new[] { (0, "left"), (1, "right") })
            {
                b.SetBlock(0, 0, z, $"sledwerks:sledhandlebar-low{(shoe == "wheel" ? "roll" : "")}{half}-east");
                foreach (var (x, part) in new[] { (1, "bed"), (2, "bow") }) b.SetBlock(x, 0, z, $"sledwerks:sledbed-{shoe}-{part}{half}-east", Load(iron, (ingots + bed++) / 4, Id($"sledwerks:sledbed-{shoe}-{part}{half}-east")));
            }
            for (int x = 0; mixedNormalBottom && x < 3; x++) b.SetBlock(x, 0, 2, "game:planks-oak-we");
            var mid = b.LocalCenterOfMass; b.SetPose(pos.AddCopy(mid.X - 1.5, mid.Y - 1, mid.Z - 1), new AtlasQuatD(0, 0, 0, 1));
            b.SetTag(SledTeamSystem.SledTag, "1");
            b.SetTag(SledTeamSystem.TeamOwnerTag, "sledwerks");
            b.SetTag(SledTeamSystem.SledBowTag, "east");
            sleds.CommandTeam(b.Id, pace: 0, braked: false);          // without anybody at the bar the claw would be down
            return b;
        }

        /// <summary>What a bed with so many of a thing in it writes down.</summary>
        byte[] Load(ItemStack of, int much, int bedId)
        {
            var inv = new InventoryGeneric(8, "sled-load", null, sapi); for (int i = 0; i < 8 && much > 0; i++, much -= of.Collectible.MaxStackSize) { inv[i].Itemstack = of.Clone(); inv[i].Itemstack.StackSize = Math.Min(of.Collectible.MaxStackSize, much); }
            var all = new TreeAttribute(); var bed = new TreeAttribute(); inv.ToTreeAttributes(all); bed["inventory"] = all; bed.SetInt("forBlockId", bedId); return bed.ToBytes();
        }

        /// <summary>The high sled of 0.1.0-rc.2. Worlds of that version still have it.</summary>
        void OldSled(int x, int y, int z, Action<int, int, int, string> set)
        {
            for (int k = 0; k < 3; k++) { set(x + k, y, z, "sledwerks:sledrunner-iron-east"); set(x + k, y, z + 2, "sledwerks:sledrunner-iron-east"); for (int n = 0; n < 3; n++) set(x + k, y + 1, z + n, "sledwerks:sleddeck-east"); }
            set(x, y + 2, z + 1, "sledwerks:sledhandlebar-east");
        }

        EntityAgent SpawnAnimal(string code, double x, double y, double z, int generation = 0)
        {
            var type = sapi.World.EntityTypes.FirstOrDefault(t => t.Code.ToString() == code)
                ?? sapi.World.EntityTypes.FirstOrDefault(t => t.Code.Path == code)
                ?? throw new Exception("EntityType not found: " + code);
            var e = (EntityAgent)sapi.World.ClassRegistry.CreateEntity(type);
            e.Pos.SetPos(x, y, z);
            e.PositionBeforeFalling.Set(x, y, z);
            e.AlwaysActive = true;
            if (generation > 0)
            {
                e.WatchedAttributes.SetInt("generation", generation);
                e.WatchedAttributes.MarkPathDirty("generation");
            }
            sapi.World.SpawnEntity(e);
            e.State = EnumEntityState.Active;
            // Whatever hurts one of them is written down, with where its sled was.
            if (e.GetBehavior<EntityBehaviorHealth>() is { } health) health.onDamaged += (harm, by) =>
            {
                var sled = atlas.GetAllBodies().OrderBy(b => b.Position.SquareDistanceTo(e.Pos.XYZ)).FirstOrDefault();
                sapi.Logger.Notification("[sledtest] HURT {0} by {1:0.0} of {2:0.0}: {3} {4} block={5} from={6}, runs {7:0.0}/{8:0.0}, stands={9} wall={10}, sled {11} away, going {12}", e.EntityId, harm, health.Health, by?.Source, by?.Type, by?.SourceBlock?.Code, by?.SourceEntity?.Code, e.Pos.Motion.X * 60, e.Pos.Motion.Z * 60, e.OnGround, e.CollidedHorizontally, sled == null ? "none" : (e.Pos.XYZ - sled.Position).ToString(), sled?.LinearVelocity);
                return harm;
            };
            Drive(e);
            return e;
        }

        /// <summary>Without a player near, the game neither wakes an animal nor moves it. The robot does both, for its own animals and for those of a world that was loaded.</summary>
        void Drive(EntityAgent e)
        {
            e.AlwaysActive = true; e.State = EnumEntityState.Active; if (walkId == 0) walkId = sapi.Event.RegisterGameTickListener(Walk, 20);
            if (!crew.Contains(e)) crew.Add(e);
        }

        /// <summary>Counts the ticks that the game gives an animal.</summary>
        sealed class Pulse : EntityBehavior { public int Beats; public Pulse(Entity e) : base(e) { } public override string PropertyName() => "sledtest-pulse"; public override void OnGameTick(float dt) => Beats++; }
        static Pulse Feel(Entity e) { var p = new Pulse(e); e.AddBehavior(p); return p; }

        void Despawn(IEnumerable<Entity> list)
        {
            foreach (var e in list)
            {
                if (e is EntityAgent ea) crew.Remove(ea);
                if (e != null && e.Alive) e.Die(EnumDespawnReason.Removed);
            }
        }

        IEnumerable<double> Dispatch(string mode) => mode switch
        {
            "runner" => TestRunnerPhysics(),
            "mvp" => TestMvp(),
            "small" => TestSmall(),
            "shape" => TestShape(),
            "bags" => TestBags(),
            "team" => TestFullTeam(),
            "habits" => TestTeamHabits(),
            "stops" => TestTeamStops(),
            "stumbles" => TestTeamStumbles(),
            "behind" => TestTeamBehind(),
            "turns" => TestTeamTurns(),
            "teamrun" => TestTeamRun(),
            "restart_a" => TestRestartBefore(),
            "restart_b" => TestRestartAfter(),
            "oldworld" => TestOldWorld(),
            "cases" => TestCases(),
            "ten" => TestTen(),
            "cart" => TestCart(),
            "tencarts" => TestTenCarts(),
            "interop" => TestInterop(),
            "visual" => SetupVisualScene(),
            "visualrun" => RunVisualScene(),
            _ => throw new Exception("Unknown mode: " + mode)
        };

        // ============================================================
        // P01: Atlas Core Layer-0 Directional Runner Friction
        // ============================================================
        /// <summary>Bags on the small sled: what they weigh, when they come off, and what a rope over them does.</summary>
        IEnumerable<double> TestBags()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int ox = sp.X + 8, oz = sp.Z + 16; var ba = sapi.World.BlockAccessor;
            foreach (var w in EnsureChunks(ox - 10, ox + 90, 10, oz - 10, oz + 90)) yield return w;
            int ty = Math.Max(4, ba.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0))); BuildPad(ox - 8, ox + 80, ty, oz - 8, oz + 80, "game:snowblock"); yield return .15;
            int Id(string code) => sapi.World.GetBlock(new AssetLocation(code))?.Id ?? throw new Exception("no block " + code);
            // stern at 0, bed at 1, bow at 2, all pointing east. South of them is z+1.
            ISubGridBody Build(int z, bool south, bool north, bool back)
            {
                ba.SetBlock(Id("sledwerks:sledhandlebar-low-east"), new BlockPos(ox, ty + 1, z, 0)); ba.SetBlock(Id("sledwerks:sledbed-iron-bed-east"), new BlockPos(ox + 1, ty + 1, z, 0)); ba.SetBlock(Id("sledwerks:sledbed-iron-bow-east"), new BlockPos(ox + 2, ty + 1, z, 0));
                if (south) ba.SetBlock(Id("sledwerks:sledbag-side-on-north"), new BlockPos(ox + 1, ty + 1, z + 1, 0)); if (north) ba.SetBlock(Id("sledwerks:sledbag-side-on-south"), new BlockPos(ox + 1, ty + 1, z - 1, 0)); if (back) ba.SetBlock(Id("sledwerks:sledbag-back-on-east"), new BlockPos(ox + 1, ty + 2, z, 0));
                return sleds.LaunchSled(null, new BlockPos(ox, ty + 1, z, 0), out var made) ? made : null;
            }
            // cells count from the lowest corner of the build
            BlockPos Cell(ISubGridBody b, string start) => b.GetBlockPositions().FirstOrDefault(c => b.GetBlockCode(c.X, c.Y, c.Z).StartsWith(start));
            void Fill(ISubGridBody b, string start, int stacks, int each) { var c = Cell(b, start); var box = ba.GetBlockEntity(atlas.LivePos(b.Id, c.X, c.Y, c.Z)) as BlockEntityContainer; for (int i = 0; i < stacks; i++) { box.Inventory[i].Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("game:ingot-iron")), each); box.Inventory[i].MarkDirty(); } box.MarkDirty(true); }
            (double Kg, double Pull, double Holds, int Straps) On(ISubGridBody b) => sleds.BagsOf(b.Id).Select(x => (x.Kg, x.Pull, x.Holds, x.Straps)).FirstOrDefault();
            // from rail to rail over the big bag, as it runs when a player ties it
            IRope Strap(ISubGridBody b, string kind, double tons)
            {
                var c = Cell(b, "sledwerks:sledbag-back"); RopeEnd On(double up, double z, BlockPos cell) { var e = RopeEnd.ToBody(b.Id, new Vec3d(c.X + .5, c.Y + up, c.Z + z), cell); e.KnotFactor = .65; return e; }
                var r = atlas.AddRope(new RopeSpec { Kind = "ropewerks:coil-" + kind, Texture = "ropewerks:rope/" + kind, Thickness = .07, KgPerBlock = .3, Breaks = tons * 9810, Stretch = .08, Grip = RopeGrip.Rope }, On(-.62, .02, c.DownCopy()), On(-.62, .98, c.DownCopy()), 6, 10);
                foreach (double z in new[] { .13, .87 }) atlas.AddRopeGuide(r.Id, new RopeGuide { At = On(.06, z, c), Friction = .25 }); atlas.SetRopeLength(r.Id, 2.15, 10); return r;
            }

            // who points at the bag means the bag, at its roll as well, whichever way the sled faces
            var missed = new List<string>(); var lies0 = new BlockPos(ox, ty + 1, oz, 0);
            foreach (var f in BlockFacing.HORIZONTALS)
            {
                ba.SetBlock(Id("sledwerks:sledbed-iron-bed-" + f.Code), lies0); ba.SetBlock(Id("sledwerks:sledbag-back-on-" + f.Code), lies0.UpCopy());
                var seen = ba.GetBlock(lies0).GetSelectionBoxes(ba, lies0); var fills = ba.GetBlock(lies0.UpCopy()).CollisionBoxes;
                if (seen is not { Length: 2 } || fills is not { Length: 2 } || fills.Any(q => q.X1 < seen[1].X1 - .001 || q.X2 > seen[1].X2 + .001 || q.Z1 < seen[1].Z1 - .001 || q.Z2 > seen[1].Z2 + .001)) missed.Add($"{f.Code}: {seen?.Length} places on the bed, {fills?.Length} boxes of the bag");
                ba.SetBlock(0, lies0.UpCopy()); ba.SetBlock(0, lies0);
            }
            Check("pointing at the back bag or its roll means the bag, whichever way the sled faces", missed.Count == 0, missed.Count == 0 ? "all four" : string.Join("; ", missed)); yield return .5;
            var one = Build(oz, true, false, false); var bare = Build(oz + 8, false, false, false); yield return 1; Check("a side bag goes along with the sled", one != null && one.BlockCount == 4 && On(one).Kg > 0, $"{one?.BlockCount} blocks, the bag {On(one).Kg:0.0} kg"); if (one == null) yield break;
            double kg0 = one.Mass; var mid0 = one.WeightAt.Clone(); Fill(one, "sledwerks:sledbag-side", 2, 16); yield return 2; double kg1 = one.Mass; double bedZ = Cell(one, "sledwerks:sledbed").Z + .5;
            Check("what lies in it counts with its real weight, on its side", kg1 - kg0 > 20 && one.WeightAt.Z - bedZ > .2 && Math.Abs(On(one).Kg - 2 - (kg1 - kg0)) < 1, $"{kg0:0} kg, with 32 iron ingots {kg1:0} kg, the middle of the weight {one.WeightAt.Z - bedZ:0.00} to the side (was {mid0.Z - bedZ:0.00}), the bag {On(one).Kg:0} kg");

            // what a turn does to it: a push to the side the load is on
            var even = Build(oz + 16, true, true, false); yield return .5; Fill(even, "sledwerks:sledbag-side-on-north", 1, 16); Fill(even, "sledwerks:sledbag-side-on-south", 1, 16); yield return 2; double Lean(ISubGridBody b) { var a = b.LocalToWorld(new Vec3d()); var e = b.LocalToWorld(new Vec3d(0, 0, 1)); return Math.Asin(Math.Clamp(e.Y - a.Y, -1, 1)) * GameMath.RAD2DEG; }
            double most1 = 0, most2 = 0, rest1 = Lean(one), rest2 = Lean(even); foreach (var b in new[] { one, even }) sleds.CommandTeam(b.Id, pace: 0, braked: false);
            for (int k = 0; k < 40; k++) { if (k < 24) foreach (var b in new[] { one, even }) b.AddImpulse(new Vec3d(0, 0, b.Mass * 4 * .05), b.LocalToWorld(b.WeightAt)); yield return .05; most1 = Math.Max(most1, Math.Abs(Lean(one))); most2 = Math.Max(most2, Math.Abs(Lean(even))); }
            Check("loaded on one side it tips sooner in a turn, evenly loaded it stays flat", Math.Abs(rest1) < 2 && most1 > most2 + 4, $"standing it leans {rest1:0.0} and {rest2:0.0} degrees, pushed to that side with 4 m/s2 {most1:0.0} and {most2:0.0}, afterwards {Lean(one):0.0} and {Lean(even):0.0}"); foreach (var b in new[] { one, even }) sleds.CommandTeam(b.Id, pace: 0, braked: true); yield return 1;

            // Up to speed the way a team does it, over three seconds. From nothing to full speed at once is a crash.
            IEnumerable<double> Run(double to, params ISubGridBody[] who) { foreach (var b in who) { sleds.CommandTeam(b.Id, pace: 0, braked: false); b.Wake(); } for (int k = 1; k <= 60; k++) { foreach (var b in who) b.LinearVelocity = new Vec3d(to * k / 60, b.LinearVelocity.Y, 0); yield return .05; } }

            // a hard stop from a run: light stays, heavy comes off, heavy under a rope stays
            bool Has(ISubGridBody b) => Cell(b, "sledwerks:sledbag") != null;
            var light = Build(oz + 24, false, false, true); var heavy = Build(oz + 32, false, false, true); var tied = Build(oz + 40, false, false, true); yield return .5; Fill(light, "sledwerks:sledbag-back", 1, 2); Fill(heavy, "sledwerks:sledbag-back", 4, 16); Fill(tied, "sledwerks:sledbag-back", 4, 16); var strap = Strap(tied, "flax", 4); yield return 1; var lay = tied.LocalToWorld(new Vec3d()); yield return 3;
            Check("a rope over the bag is a strap, and does not move the sled", On(tied).Straps == 1 && On(heavy).Straps == 0 && tied.LocalToWorld(new Vec3d()).DistanceTo(lay) < .05 && Math.Abs(Lean(tied)) < 1, $"{On(tied).Straps} over the bag of {On(tied).Kg:0} kg, it holds {On(tied).Holds:0} N by itself; in 3 s the sled moved {tied.LocalToWorld(new Vec3d()).DistanceTo(lay):0.00} and leans {Lean(tied):0.0} degrees"); double pull = 0;
            foreach (var w in Run(8, light, heavy, tied)) yield return w; bool before = Has(light) && Has(heavy) && Has(tied); foreach (var b in new[] { light, heavy, tied }) sleds.CommandTeam(b.Id, pace: 0, braked: true); for (int k = 0; k < 40; k++) { yield return .05; pull = Math.Max(pull, On(tied).Pull); }
            BlockPos lies = null; ba.WalkBlocks(new BlockPos(ox - 5, ty, oz + 28, 0), new BlockPos(ox + 40, ty + 4, oz + 37, 0), (b, x, y, z) => { if (b.Code?.Path.StartsWith("sledbag-back-lying") == true) lies = new BlockPos(x, y, z, 0); });
            int inIt = lies != null && ba.GetBlockEntity(lies) is BlockEntityContainer bx ? bx.Inventory.Sum(q => q.StackSize) : -1;
            Check("in a hard stop the heavy bag comes off, the light one and the strapped one stay", before && Has(light) && !Has(heavy) && Has(tied), $"up to speed all three on {before}; then light {Has(light)}, heavy {Has(heavy)}, heavy under a rope {Has(tied)}; {pull:0} N pulled at it");
            var spot = lies == null ? null : heavy.WorldToLocal(new Vec3d(lies.X + .5, lies.Y, lies.Z + .5)); var own = heavy.GetBlockPositions(); double low = heavy.LocalToWorld(new Vec3d(1.5, 0, .5)).Y - light.LocalToWorld(new Vec3d(1.5, 0, .5)).Y;
            Check("it lies clear of the sled, and the sled stands flat on the snow", spot != null && !(spot.X > own.Min(c => c.X) - .45 && spot.X < own.Max(c => c.X) + 1.45 && spot.Z > own.Min(c => c.Z) - .45 && spot.Z < own.Max(c => c.Z) + 1.45) && Math.Abs(low) < .05 && Math.Abs(Lean(heavy)) < 2, $"the bag at {spot?.X:0.0}/{spot?.Z:0.0} on the sled's own grid, the sled {low:0.00} higher than the one that kept its bag, leaning {Lean(heavy):0.0} degrees");
            Check("and nothing of what was in it is lost", inIt == 64, $"{inIt} of 64 ingots in the bag at {lies}");

            // The same stop beside and on somebody else's land. The claim lies on the side where the bag above fell, so without the rule it would fall there again.
            if (lies != null)
            {
                int turn = Math.Sign(lies.Z - (oz + 32)); var edge = Build(oz + 64, false, false, true); var within = Build(oz + 72, false, false, true); yield return .5; Fill(edge, "sledwerks:sledbag-back", 4, 16); Fill(within, "sledwerks:sledbag-back", 4, 16); yield return 1.5;
                var claims = (turn > 0 ? new[] { new Cuboidi(ox - 8, 0, oz + 65, ox + 80, 255, oz + 79) } : new[] { new Cuboidi(ox - 8, 0, oz + 57, ox + 80, 255, oz + 64), new Cuboidi(ox - 8, 0, oz + 67, ox + 80, 255, oz + 79) }).Select(a => { var c = new LandClaim { OwnedByPlayerUid = "somebody-else", LastKnownOwnerName = "somebody else", ProtectionLevel = 1 }; c.AddArea(a); return c; }).ToArray(); foreach (var c in claims) sapi.World.Claims.Add(c);
                foreach (var w in Run(8, edge, within)) yield return w; foreach (var b in new[] { edge, within }) sleds.CommandTeam(b.Id, pace: 0, braked: true); yield return 2;
                BlockPos fell = null; ba.WalkBlocks(new BlockPos(ox - 5, ty, oz + 59, 0), new BlockPos(ox + 40, ty + 4, oz + 78, 0), (b, x, y, z) => { if (b.Code?.Path.StartsWith("sledbag-back-lying") == true) fell = new BlockPos(x, y, z, 0); }); bool foreign = fell != null && sapi.World.Claims.Get(fell) is { Length: > 0 }; foreach (var c in claims) sapi.World.Claims.Remove(c);
                Check("a bag never falls onto land where the driver could not pick it up", turn != 0 && !Has(edge) && fell != null && !foreign && Has(within), $"the free one fell to side {turn}; beside the claim it lies at {fell?.X - ox}/{fell?.Z - oz - 64}, claimed {foreign}; with a claim all round it is {(Has(within) ? "still on" : "off")}");
            }

            // tied down while it was still blocks on the snow
            ba.SetBlock(Id("sledwerks:sledhandlebar-low-east"), new BlockPos(ox, ty + 1, oz - 6, 0)); ba.SetBlock(Id("sledwerks:sledbed-iron-bed-east"), new BlockPos(ox + 1, ty + 1, oz - 6, 0)); ba.SetBlock(Id("sledwerks:sledbed-iron-bow-east"), new BlockPos(ox + 2, ty + 1, oz - 6, 0)); ba.SetBlock(Id("sledwerks:sledbag-back-on-east"), new BlockPos(ox + 1, ty + 2, oz - 6, 0));
            RopeEnd Rail(double z) => RopeEnd.ToWorld(new Vec3d(ox + 1.5, ty + 1.38, oz - 6 + z), new BlockPos(ox + 1, ty + 1, oz - 6, 0)); var before2 = atlas.AddRope(new RopeSpec { Kind = "ropewerks:coil-flax", Texture = "ropewerks:rope/flax", Thickness = .07, KgPerBlock = .35, Breaks = 39240, Stretch = .08, Grip = RopeGrip.Rope }, Rail(-.02), Rail(1.02), 3.2, 10, new[] { new Vec3d(ox + 1.5, ty + 1.38, oz - 6.02), new Vec3d(ox + 1.5, ty + 2.7, oz - 6), new Vec3d(ox + 1.5, ty + 2.7, oz - 5), new Vec3d(ox + 1.5, ty + 1.38, oz - 4.98) }); yield return 1;
            sleds.LaunchSled(null, new BlockPos(ox, ty + 1, oz - 6, 0), out var early); yield return 2; Check("a rope tied over the bag before the sled was readied holds it too", early != null && On(early).Straps == 1, $"{(early == null ? "no sled" : $"{On(early).Straps} strap(s)")}, the rope {before2.Length:0.0} long over {before2.Guides.Count} edges");
            if (early != null) { double tight = before2.Length; atlas.SetRopeLength(before2.Id, tight * .98, 10); yield return .5; Check("hauled in it pulls back, so that hands come to an end", before2.Tension > 500 && before2.Tension < before2.EffectiveBreaks, $"2 % shorter it carries {before2.Tension:0} N of {before2.EffectiveBreaks:0}"); }

            // what the bags cost the server: two physics steps a tick, and a look five times a second
            {
                var hold = typeof(SledTeamSystem).GetField("bags", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(sleds); var feel = hold.GetType().GetMethod("Feel").CreateDelegate<Action<ISubGridBody, double>>(hold); var look = hold.GetType().GetMethod("Check").CreateDelegate<Action<IEnumerable<ISubGridBody>, IReadOnlyCollection<IRope>>>(hold);
                var just = new[] { tied }; var ropes = atlas.Ropes; for (int k = 0; k < 200; k++) feel(tied, .025); var t1 = Stopwatch.StartNew(); for (int k = 0; k < 2000; k++) feel(tied, .025); t1.Stop(); var all = atlas.GetAllBodies().Where(b => b.Tags.ContainsKey(SledTeamSystem.SledTag) && sleds.BagsOf(b.Id).Any()).ToList(); var t2 = Stopwatch.StartNew(); for (int k = 0; k < 400; k++) look(all, ropes); t2.Stop();
                double step = t1.Elapsed.TotalMilliseconds / 2000, slow = t2.Elapsed.TotalMilliseconds / 400 / Math.Max(1, all.Count), tick = step * 2 + slow * 5 / 20; Check("a loaded sled costs the server next to nothing", tick < .01, $"{tick:0.0000} ms a tick: {step:0.0000} a step, {slow:0.0000} a look, with {all.Count} loaded sleds and {ropes.Count} ropes about");
            }

            // into a wall: more than a knotted reed rope bears
            var reed = Build(oz + 48, false, false, true); yield return .5; Fill(reed, "sledwerks:sledbag-back", 4, 16); Strap(reed, "reed", .5); yield return 1.5; int had = On(reed).Straps; for (int y = 1; y < 4; y++) for (int z = 46; z < 52; z++) ba.SetBlock(Id("game:rock-granite"), new BlockPos(ox + 30, ty + y, oz + z, 0));
            foreach (var w in Run(12, reed)) yield return w; had = Has(reed) ? On(reed).Straps : 0; double hit = 0; for (int k = 0; k < 50; k++) { yield return .05; hit = Math.Max(hit, On(reed).Pull); } Check("a crash breaks a reed rope", had == 1 && (Has(reed) ? On(reed).Straps == 0 : true), $"{had} before, {(Has(reed) ? On(reed).Straps : 0)} after, the bag is {(Has(reed) ? "still on" : "off")}, {hit:0} N pulled at it, the sled stands {reed.Position.X - ox:0.0} from the start");

            var big = Build(oz + 56, false, false, true); yield return .5; Fill(big, "sledwerks:sledbag-back", 3, 16); yield return 1.5; Check("the back bag lies on the bed and counts too", big.BlockCount == 4 && On(big).Kg > 100, $"{big.BlockCount} blocks, {On(big).Kg:0} kg, the whole sled {big.Mass:0} kg");
        }

        /// <summary>The small sled: it stays where it was left, and rope from RopeWerks hitches a team to it.</summary>
        IEnumerable<double> TestSmall()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos;
            int ox = sp.X + 8, oz = sp.Z + 16;
            foreach (var w in EnsureChunks(ox - 40, ox + 72, 10, oz - 8, oz + 40)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0)));
            BuildPad(ox - 40, ox + 64, ty, oz - 6, oz + 24, "game:snowblock");
            BuildPad(ox - 40, ox + 64, ty, oz + 25, oz + 34, "game:lakeice");
            yield return 0.15;
            ISubGridBody Small(int x, int z)
            {
                var ba = sapi.World.BlockAccessor;
                int Id(string code) => sapi.World.GetBlock(new AssetLocation(code)).Id;
                ba.SetBlock(Id("sledwerks:sledhandlebar-low-east"), new BlockPos(x, ty + 1, z, 0));
                ba.SetBlock(Id("sledwerks:sledbed-iron-bed-east"), new BlockPos(x + 1, ty + 1, z, 0));
                ba.SetBlock(Id("sledwerks:sledbed-iron-bow-east"), new BlockPos(x + 2, ty + 1, z, 0));
                return sleds.LaunchSled(null, new BlockPos(x, ty + 1, z, 0), out var made) ? made : null;
            }
            var snow = Small(ox, oz); var ice = Small(ox, oz + 28); var wide = Small(ox + 20, oz + 8);
            Check("a small sled is one block wide and light", snow != null && ice != null && snow.BlockCount == 3 && snow.Mass < 90, $"{snow?.BlockCount} blocks, {snow?.Mass:0} kg");
            if (snow == null || ice == null || wide == null) yield break;
            yield return 1.5;
            var all = new[] { snow, ice }; var from = all.Select(b => b.Position.Clone()).ToArray();
            foreach (var b in all) b.Wake();
            yield return 12;
            double Moved(int n) => Math.Sqrt(Math.Pow(all[n].Position.X - from[n].X, 2) + Math.Pow(all[n].Position.Z - from[n].Z, 2));
            var air = sapi.World.BlockAccessor.GetWindSpeedAt(new Vec3d(ox, ty + 3, oz));
            Check("an empty sled stays where it was left in the wind", Moved(0) < 0.1 && Moved(1) < 0.1, $"in 12 s: {Moved(0):0.00} blocks on snow, {Moved(1):0.00} on ice; wind {air.X:0.00}/{air.Z:0.00}");
            // somebody bumps into both of them. Control: the one on the ice has its claw up.
            sleds.CommandTeam(ice.Id, pace: 0, braked: false); from = all.Select(b => b.Position.Clone()).ToArray(); foreach (var b in all) { b.Wake(); b.LinearVelocity = new Vec3d(1.2, 0, 0); } yield return 4;
            Check("the claw is down while nobody holds the bar", snow.GetSignal("brake") > 0.5 && Moved(0) < 0.3, $"{Moved(0):0.00} blocks after a push");
            Check("with the claw up the same push sends it off", Moved(1) > 1, $"{Moved(1):0.00} blocks on ice in 4 s");

            // whoever walks into the side of it keeps the ground under their feet, from every side
            double sunk = 0; int walkers = 0;
            foreach (var (fx, fz, gx, gz) in new[] { (1.5, 2.6, 0.0, -1.0), (0.4, -1.6, 0.0, 1.0), (4.6, .5, -1.0, 0.0), (2.4, 2.6, -.3, -1.0) })
            {
                var c = snow.LocalToWorld(new Vec3d(fx, 0, fz)); var walker = SpawnAnimal("game:wolf-eurasian-adult-female", c.X, ty + 1.1, c.Z, 3); sleds.TryHarness(null, walker, null); yield return .8;
                double floor = walker.Pos.Y, low = floor; for (int k = 0; k < 50; k++) { walker.Pos.Motion.X = gx * .045; walker.Pos.Motion.Z = gz * .045; yield return .05; low = Math.Min(low, walker.Pos.Y); }
                sunk = Math.Max(sunk, floor - low); if (floor - low < .1) walkers++; walker.Die(EnumDespawnReason.Removed);
            }
            Check("whoever walks into the sled keeps the ground under their feet", walkers == 4, $"{walkers} of 4, the deepest sank {sunk:0.00} blocks");

            // rope from RopeWerks: the order of tying gives the places, the length of the rope sets how far ahead a pair can run
            var coil = sapi.World.GetItem(new AssetLocation("ropewerks:coil-flax")); var a = coil?.Attributes?["rope"];
            var spec = new RopeSpec { Kind = "ropewerks:coil-flax", Texture = a?["texture"].AsString("") ?? "", Thickness = .07, KgPerBlock = a?["kg"].AsDouble(.35) ?? .35, Breaks = (a?["tons"].AsDouble(4) ?? 4) * 9810, Stretch = .08, Grip = RopeGrip.Rope };
            var pack = new List<EntityAgent>();
            // in harness a wolf waits, whatever runs about in front of it
            var idle = SpawnAnimal("game:wolf-eurasian-adult-male", ox + 10, ty + 1.1, oz + 16, 3); var free = SpawnAnimal("game:wolf-eurasian-adult-male", ox + 10, ty + 1.1, oz + 20, 3); sleds.TryHarness(null, idle, null);
            var hares = new[] { SpawnAnimal("game:hare-arctic-adult-male", ox + 14, ty + 1.1, oz + 16), SpawnAnimal("game:hare-arctic-adult-male", ox + 14, ty + 1.1, oz + 20) }; var idleAt = idle.Pos.XYZ; var freeAt = free.Pos.XYZ; double roamed = 0, strayed = 0;
            for (int k = 0; k < 80; k++) { yield return .25; strayed = Math.Max(strayed, idle.Pos.XYZ.DistanceTo(idleAt)); roamed = Math.Max(roamed, free.Pos.XYZ.DistanceTo(freeAt)); }
            Check("a wolf in harness waits where it stands, with a hare in sight", idle.Alive && strayed < 1, $"{strayed:0.0} blocks in 20 s; one without a harness went {roamed:0.0} blocks");
            foreach (var e in hares.Append(idle).Append(free)) e.Die(EnumDespawnReason.Removed);
            var tiedAt = wide.Position.Clone();
            for (int n = 0; n < 6; n++)
            {
                var wolf = SpawnAnimal("game:wolf-eurasian-adult-" + (n % 2 == 0 ? "male" : "female"), n == 5 ? ox + 25 : ox + 25 + n / 2 * 2, ty + 1.1, oz + 8 + (n == 5 ? 3 : n % 2 == 0 ? -.8 : 1.8), 3);          // the last one within reach of its short rope
                sleds.TryHarness(null, wolf, null); pack.Add(wolf); yield return .1;
                atlas.AddRope(spec, RopeEnd.ToBody(wide.Id, new Vec3d(2.95, .35, .5), new BlockPos(2, 0, 0, 0)), RopeEnd.ToEntity(wolf.EntityId, new Vec3d(0, .65, 0), 0), n == 5 ? 4 : 6, n == 5 ? 4 : 10); yield return .3;
            }
            yield return 1;
            Check("she stays where she is while the ropes are tied and hauled in", wide.Position.DistanceTo(tiedAt) < .5, $"{wide.Position.DistanceTo(tiedAt):0.00} blocks");
            var team = sleds.GetTeam(wide.Id); var got = team?.Traces.Select(t => (t.GangRow, t.GangSide, Long: atlas.GetRope(t.RopeId)?.Length ?? 0)).ToList() ?? new();
            Check("each rope gives its wolf a place of its own", got.Count == 6 && got.Select(g => (g.GangRow, g.GangSide)).Distinct().Count() == 6 && got.All(g => g.GangRow >= 0), string.Join(", ", got.Select(g => $"pair {g.GangRow + 1} {(g.GangSide < 0 ? "left" : "right")} {g.Long:0.0}")));
            Check("a rope is let out as far as its pair needs, and never beyond its end", got.Count == 6 && got.Count(g => Math.Abs(g.Long - (2.8 + 2.2 * g.GangRow)) < .3) == 5 && got.Count(g => Math.Abs(g.Long - 4) < .1) == 1, "the last one was only 4 blocks long");
            var start = wide.Position.Clone(); sapi.Logger.Notification("[sledtest]   at the start the sled is {0:0.0} from where it was built, wolves {1}", wide.Position.X - ox - 21.5, string.Join(" ", pack.Select(w => FormattableString.Invariant($"{w.Pos.X - wide.Position.X:0.0}/{w.Pos.Z - wide.Position.Z:0.0}")))); sleds.CommandTeam(wide.Id, pace: 2, headingRad: 0.0); double top = 0; for (int k = 0; k < 40; k++) { yield return .2; top = Math.Max(top, Math.Sqrt(Math.Pow(wide.LinearVelocity.X, 2) + Math.Pow(wide.LinearVelocity.Z, 2))); if (k % 5 == 4) sapi.Logger.Notification("[sledtest]   {0:0.0} s: sled {1:0.0}/{2:0.0} at {3:0.0} b/s, tilt {4:0.00}, wolves {5}", (k + 1) * .2, wide.Position.X - start.X, wide.Position.Z - start.Z, wide.LinearVelocity.Length(), wide.LocalToWorld(new Vec3d(0, 1, 0)).Y - wide.LocalToWorld(new Vec3d()).Y, string.Join(" ", pack.Select(w => FormattableString.Invariant($"{w.Pos.X - wide.Position.X:0.0}/{w.Pos.Z - wide.Position.Z:0.0}")))); }
            Check("and the team pulls the sled away", wide.Position.X - start.X > 15 && Math.Abs(wide.Position.Z - start.Z) < 4, $"{wide.Position.X - start.X:0.0} blocks in 8 s, {top:0.0} blocks/s at most, {wide.Position.Z - start.Z:0.0} to the side");
            sleds.CommandTeam(wide.Id, pace: 0, braked: true); yield return 2;
        }

        /// <summary>What a sled can look like: one or two beds wide, knee high, and nothing on top of it but bags, whichever way somebody tries.</summary>
        IEnumerable<double> TestShape()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int ox = sp.X + 8, oz = sp.Z + 16; var ba = sapi.World.BlockAccessor; foreach (var w in EnsureChunks(ox - 10, ox + 90, 10, oz - 10, oz + 90)) yield return w;
            int ty = Math.Max(4, ba.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0))), y = ty + 1; BuildPad(ox - 8, ox + 80, ty, oz - 8, oz + 80, "game:snowblock"); yield return .15;
            var man = Person("builder", 995320); man.Body.Pos.SetPos(ox - 6, y, oz - 6); void Face(BlockFacing to) { for (int k = 0; k < 4; k++) { man.Body.Pos.Yaw = k * GameMath.PIHALF; if (SledModSystem.FacingFromLook(man.Body) == to) return; } throw new Exception("cannot look to the " + to.Code); }
            // as the game does it when a player clicks with a block in the hand: "" when it stands there, or else the reason
            string PutAt(BlockPos at, string code, double hitX = .5, double hitZ = .5) { var b = sapi.World.GetBlock(new AssetLocation(code)); string no = ""; bool ok = b.TryPlaceBlock(sapi.World, man.Player, new ItemStack(b), new BlockSelection { Position = at.Copy(), Face = BlockFacing.UP, HitPosition = new Vec3d(hitX, 0, hitZ), DidOffset = true }, ref no); if (ok) ba.TriggerNeighbourBlockUpdate(at); return ok ? "" : no; }
            string Put(int x, int up, int z, string code, double hitX = .5, double hitZ = .5) => PutAt(new BlockPos(ox + x, y + up, oz + z, 0), code, hitX, hitZ); string Is(int x, int up, int z) => ba.GetBlock(new BlockPos(ox + x, y + up, oz + z, 0)).Code.Path; void Set(int x, int up, int z, string code) => ba.SetBlock(Id(code), new BlockPos(ox + x, y + up, oz + z, 0));
            const string Bed = "sledwerks:sledbed-iron-bed-north", Stern = "sledwerks:sledhandlebar-low-north", Back = "sledwerks:sledbag-back-lying-north", Side = "sledwerks:sledbag-side-lying-north", Plank = "game:planks-oak-we";

            // the second row is put down by somebody who stands beside the sled and looks across it
            Face(BlockFacing.EAST); for (int x = 3; x >= 1; x--) Put(x, 0, 0, Bed); Put(0, 0, 0, Stern); string narrow = string.Join(" ", Enumerable.Range(0, 4).Select(x => Is(x, 0, 0))); Face(BlockFacing.NORTH); for (int x = 3; x >= 1; x--) Put(x, 0, 1, Bed); Put(0, 0, 1, Stern); yield return .2;          // the game tells the neighbours with the next tick
            string left = string.Join(" ", Enumerable.Range(0, 4).Select(x => Is(x, 0, 0))), right = string.Join(" ", Enumerable.Range(0, 4).Select(x => Is(x, 0, 1)));
            Check("two rows of beds become one wide sled that points one way", narrow == "sledhandlebar-low-east sledbed-iron-bed-east sledbed-iron-bed-east sledbed-iron-bow-east" && left == "sledhandlebar-lowleft-east sledbed-iron-bedleft-east sledbed-iron-bedleft-east sledbed-iron-bowleft-east" && right == left.Replace("left", "right"), $"one row: {narrow}; then left: {left}; right: {right}");
            string third = Put(2, 0, 2, Bed), sternToo = Put(0, 0, 2, Stern); Face(BlockFacing.EAST); for (int x = 0; x < 5; x++) Put(20 + x, 0, 0, Bed); string sixth = Put(25, 0, 0, Bed);
            Check("a third row and a sixth bed are refused", third == "sledwide" && sternToo == "sledwide" && sixth == "sledlong" && Is(24, 0, 0) == "sledbed-iron-bow-east", $"third bed '{third}', third stern '{sternToo}', sixth bed '{sixth}'");
            string plank = Put(2, 1, 0, Plank), onBar = Put(0, 1, 0, Plank), chest = Put(3, 1, 1, "game:chest-east"), bed = Put(2, 1, 0, Bed), bag = Put(2, 1, 0, Back), onBag = Put(2, 2, 0, Plank), inner = Put(1, 1, 0, Side, hitZ: .95), other = Put(1, 1, 1, Side, hitZ: .05);
            Check("on top of a sled lies the big bag and nothing else", new[] { plank, onBar, chest, bed, onBag }.All(q => q == "sledtop") && bag == "" && Is(2, 1, 0) == "sledbag-back-on-east", $"planks '{plank}', on the stern '{onBar}', a chest '{chest}', another bed '{bed}', the big bag '{bag}', planks on the bag '{onBag}'");
            Check("a side bag hangs on the outside of a wide sled, wherever somebody clicks", inner == "" && other == "" && Is(1, 0, -1) == "sledbag-side-on-south" && Is(1, 0, 2) == "sledbag-side-on-north", $"'{inner}' {Is(1, 0, -1)}, '{other}' {Is(1, 0, 2)}");

            // a wall and a post right beside it are no part of it
            Set(3, 0, -1, "game:rock-granite"); Set(3, 1, -1, "game:rock-granite"); Set(4, 0, 0, Plank); bool ready = sleds.LaunchSled(man.Player, new BlockPos(ox, y, oz, 0), out var sled); yield return .5; if (!ready) { Check("a wide sled is readied", false, string.Join(" ", man.Told)); yield break; }
            var cells = sled.GetBlockPositions().Select(c => (c.X, c.Y, c.Z, Code: sled.GetBlockCode(c.X, c.Y, c.Z))).ToList(); var own = cells.Where(c => !c.Code.Contains("sledbag")).ToList(); double High((int X, int Y, int Z, string Code) c) => c.Y + sapi.World.GetBlock(new AssetLocation(c.Code)).CollisionBoxes.Max(q => q.Y2); double deck = own.Where(c => c.Code.Contains("sledbed")).Max(High), top = own.Max(High);
            Check("readied it is two wide, four long and knee high, and takes nothing along that is not its own", own.Count == 8 && cells.Count == 11 && own.All(c => c.Y == 0) && deck < .5 && top <= 1.01 && Is(3, 0, -1) == "rock-granite" && Is(3, 1, -1) == "rock-granite" && Is(4, 0, 0) == "planks-oak-we", $"{own.Count} parts and {cells.Count - own.Count} bags, {sled.Mass:0} kg, the bed {deck:0.00} high, the bar {top:0.00}; the wall and the post still stand {Is(3, 0, -1)} {Is(4, 0, 0)}");
            string Aboard(int x, int up, int z, string code) => PutAt(atlas.LivePos(sled.Id, x, up, z), code); string a1 = Aboard(1, 1, 1, Plank), a2 = Aboard(1, 1, 1, "game:chest-east"), a3 = Aboard(2, 0, 2, Plank), a4 = Aboard(2, 0, 2, Bed), a5 = Aboard(4, 0, 0, Plank), a6 = Aboard(3, 1, 0, Back), a8 = Aboard(-1, 0, 0, Bed), a9 = Aboard(4, 0, 1, Bed), a10 = Aboard(4, 0, 1, Stern); ba.SetBlock(0, atlas.LivePos(sled.Id, 0, 0, 1)); yield return .5; int without = sled.BlockCount; string a7 = Aboard(0, 0, 1, Stern); yield return .5;
            Check("nothing is built onto a readied sled but bags, and a part that is missing goes back", a1 == "sledtop" && a2 == "sledtop" && a3 == "sledpart" && a4 == "sledpart" && a5 == "sledpart" && new[] { a8, a9, a10 }.All(q => q == "sledpart") && a6 == "" && a7 == "" && without == 11 && sled.BlockCount == 12, $"planks on it '{a1}', a chest '{a2}', planks beside it '{a3}', a third row '{a4}', planks before it '{a5}', a bed behind it '{a8}' and before it '{a9}', a stern before it '{a10}', a bag '{a6}'; a stern taken off, {without} left, put back '{a7}', {sled.BlockCount}");

            // builds that are no sled. They stay what they are
            string Try(int x, int z) { man.Told.Clear(); int had = atlas.GetAllBodies().Count(); bool made = sleds.LaunchSled(man.Player, new BlockPos(ox + x, y, oz + z, 0), out _) || atlas.GetAllBodies().Count() != had; return made ? "a sled" : man.Told.LastOrDefault() ?? "nothing said"; }
            void Row(int x, int z, int beds, string half = "") { Set(x, 0, z, $"sledwerks:sledhandlebar-low{half}-east"); for (int k = 1; k <= beds; k++) Set(x + k, 0, z, $"sledwerks:sledbed-iron-bed{half}-east"); }
            Row(0, 12, 3, "left"); Row(0, 13, 2, "right"); Row(0, 18, 0); Row(0, 24, 2); Set(1, 1, 24, "game:chest-east"); Row(0, 30, 2); Row(0, 31, 2); Row(0, 32, 2); Row(0, 38, 6); OldSled(ox, y, oz + 44, (x, yy, z, code) => ba.SetBlock(Id(code), new BlockPos(x, yy, z, 0)));
            string uneven = Try(0, 12), noBed = Try(0, 18), high = Try(0, 24), three = Try(0, 30), six = Try(0, 38); man.Told.Clear(); bool oldOne = sleds.LaunchSled(man.Player, new BlockPos(ox, y + 2, oz + 45, 0), out _); string old = man.Told.LastOrDefault();
            Check("what is no sled is not readied, and the driver is told why", uneven == "sledwerks-sled-uneven" && noBed == "sledwerks-sled-nobed" && high == "sledwerks-sled-ontop" && three == "sledwerks-sled-uneven" && six == "sledwerks-sled-long" && !oldOne && old == "sledwerks-sled-old" && Is(1, 1, 24) == "chest-east", $"one bed too few: {uneven}; a stern alone: {noBed}; a chest on it: {high}; three rows: {three}; six beds: {six}; the old high sled: {old}");

            // loaded while it was narrow, made wide, and parked in every direction: left stays left, and each bed keeps what is in it
            Face(BlockFacing.EAST); for (int x = 2; x >= 1; x--) Put(60 + x, 0, 20, Bed); Put(60, 0, 20, Stern); void Iron(int z, int much) { var box = (BlockEntityContainer)ba.GetBlockEntity(new BlockPos(ox + 61, y, oz + z, 0)); box.Inventory[0].Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("game:ingot-iron")), much); box.Inventory[0].MarkDirty(); box.MarkDirty(true); }
            Iron(20, 7); for (int x = 2; x >= 1; x--) Put(60 + x, 0, 21, Bed); Put(60, 0, 21, Stern); Iron(21, 3); var stern = new BlockPos(ox + 60, y, oz + 20, 0); string turned = ""; bool same = true;
            for (int k = 0; k < 4 && same; k++)
            {
                same = sleds.LaunchSled(man.Player, stern, out var t4); if (!same) { turned += " not readied"; break; } yield return .6; double half = k * Math.PI / 4; t4.SetPose(t4.Position.AddCopy(0, .1, 0), new AtlasQuatD(0, Math.Sin(half), 0, Math.Cos(half))); yield return 1.5; same = sleds.ParkSled(man.Player, t4); yield return .4;
                BlockPos l = null, r = null; ba.WalkBlocks(new BlockPos(ox + 52, y - 1, oz + 12, 0), new BlockPos(ox + 70, y + 2, oz + 30, 0), (b, x, yy, z) => { if (b.Code?.Path.StartsWith("sledhandlebar-lowleft-") == true) l = new BlockPos(x, yy, z, 0); if (b.Code?.Path.StartsWith("sledhandlebar-lowright-") == true) r = new BlockPos(x, yy, z, 0); });
                if (l == null || r == null) { turned += $" turn {k}: left {l != null}, right {r != null}"; same = false; break; }
                var to = ((BlockSledHandlebar)ba.GetBlock(l)).Side; int In(BlockPos p) => ba.GetBlockEntity(p.AddCopy(to)) is BlockEntityContainer box ? box.Inventory[0].StackSize : -1; string Codes(BlockPos p) => string.Join(" ", Enumerable.Range(0, 3).Select(n => ba.GetBlock(p.AddCopy(to.Normali.X * n, 0, to.Normali.Z * n)).Code.Path));
                same &= l.AddCopy(to.GetCW()).Equals(r) && In(l) == 7 && In(r) == 3 && Codes(l) == $"sledhandlebar-lowleft-{to.Code} sledbed-iron-bedleft-{to.Code} sledbed-iron-bowleft-{to.Code}" && Codes(r) == Codes(l).Replace("left", "right"); turned += $" {to.Code} {In(l)}/{In(r)}"; stern = l;
            }
            Check("a wide sled is parked in every direction, left stays left, and each bed keeps what is in it", same && new[] { "east", "north", "west", "south" }.All(turned.Contains), $"iron in the left and the right bed after each turn:{turned}");

            // parked right beside another sled, the two would become one
            Row(40, 60, 2); bool up = sleds.LaunchSled(man.Player, new BlockPos(ox + 40, y, oz + 60, 0), out var guest); yield return .5; Row(40, 61, 2); for (int x = 0; x < 3; x++) ba.TriggerNeighbourBlockUpdate(new BlockPos(ox + 40 + x, y, oz + 61, 0)); bool parked = up && sleds.ParkSled(man.Player, guest); yield return .3; var bars = new List<BlockPos>(); ba.WalkBlocks(new BlockPos(ox + 34, y, oz + 55, 0), new BlockPos(ox + 48, y + 1, oz + 67, 0), (b, x, yy, z) => { if (b.Code?.Path.StartsWith("sledhandlebar-") == true) bars.Add(new BlockPos(x, yy, z, 0)); });
            Check("a sled that is parked keeps a gap to the next one", parked && bars.Count == 2 && (Math.Abs(bars[0].Z - bars[1].Z) > 1 || Math.Abs(bars[0].X - bars[1].X) > 3) && bars.All(b => ba.GetBlock(b).Code.Path == "sledhandlebar-low-east"), $"parked {parked}, the sterns at {string.Join(" and ", bars.Select(b => $"{b.X - ox}/{b.Z - oz} {ba.GetBlock(b).Code.Path}"))}");

            // the parts of the high sled: nobody makes them, nobody finds them in a list
            var made = new HashSet<string>(sapi.World.GridRecipes.Where(r => r.Output?.Code != null).Select(r => r.Output.Code.ToString())); var olds = sapi.World.Blocks.Where(b => b?.Code?.Domain == "sledwerks" && (b.Code.Path.StartsWith("sledrunner-") || b.Code.Path.StartsWith("sleddeck-") || b.Code.Path.StartsWith("sledhandlebar-") && !b.Code.Path.StartsWith("sledhandlebar-low"))).ToList(); int listed = olds.Count(b => b.CreativeInventoryTabs is { Length: > 0 } || b.Attributes?["handbook"]["exclude"].AsBool() != true), craft = olds.Count(b => made.Contains(b.Code.ToString()));
            Check("the parts of the old high sled are in no recipe, no creative list and no handbook", olds.Count == 20 && listed == 0 && craft == 0, $"{olds.Count} blocks kept for old worlds, {listed} still listed, {craft} still craftable"); ClearWorld(); yield return .2;

            // a rope tied to either end of the bow comes to the bridle in the middle, and pulls her straight
            {
                BuildPad(ox - 8, ox + 80, ty, oz - 8, oz + 80, "game:snowblock"); var pull = MakeSled("bridle", new Vec3d(ox + 2, ty + 2, oz + 10)); var flax = sapi.World.GetItem(new AssetLocation("ropewerks:coil-flax")).Attributes["rope"]; var spec = new RopeSpec { Kind = "ropewerks:coil-flax", Texture = flax["texture"].AsString(""), Thickness = .07, KgPerBlock = flax["kg"].AsDouble(.35), Breaks = flax["tons"].AsDouble(4) * 9810, Stretch = .08, Grip = RopeGrip.Rope };
                yield return .5; var two = new List<EntityAgent>(); for (int n = 0; n < 2; n++) { var q = SpawnAnimal("game:wolf-eurasian-adult-male", ox + 6, ty + 1.05, oz + 10 + (n == 0 ? -.8 : .8), 5); sleds.TryHarness(null, q, null); two.Add(q); atlas.AddRope(spec, RopeEnd.ToBody(pull.Id, new Vec3d(2.95, .35, .15), new BlockPos(2, 0, 0, 0)), RopeEnd.ToEntity(q.EntityId, new Vec3d(0, .65, 0), 0), 5, 10); yield return .3; }
                yield return 1; var team = sleds.GetTeam(pull.Id); var knots = team.Traces.Select(l => atlas.GetRope(l.RopeId)).Select(r => r.A.Tie == RopeTie.Body ? r.A.At : r.B.At).ToList(); double z0 = pull.Position.Z, x0 = pull.Position.X; sleds.CommandTeam(pull.Id, pace: 2, headingRad: 0.0, braked: false); yield return 6;
                Check("ropes tied to one end of a wide bow come to its middle, and the sled runs straight", knots.Count == 2 && knots.All(k => Math.Abs(k.Z - 1) < .01) && pull.Position.X - x0 > 8 && Math.Abs(pull.Position.Z - z0) < 1.5, $"knots at {string.Join(" and ", knots.Select(k => $"{k.Z:0.00}"))} of 2, {pull.Position.X - x0:0.0} blocks ahead and {pull.Position.Z - z0:0.0} to the side"); Despawn(two); ClearWorld(); yield return .2;
            }

            // room for more than one: two stand on the beds while the team trots off and round a bend
            BuildPad(ox - 8, ox + 80, ty, oz - 8, oz + 80, "game:snowblock"); var t = Team("bus", ox + 2, ty, oz + 30, 5, pairs: 2); yield return .5; var riders = new[] { new Vec3d(1.6, .45, .5), new Vec3d(2.4, .45, 1.5) }.Select(p => { var at = t.Sled.LocalToWorld(p); return SpawnAnimal("game:strawdummy", at.X, at.Y, at.Z); }).ToArray(); yield return 1; var from = t.Sled.Position.Clone(); double far = 0, fast = 0;
            sleds.CommandTeam(t.Sled.Id, pace: 2, headingRad: 0.0, braked: false); for (int k = 0; k < 160; k++) { if (k == 70) sleds.CommandTeam(t.Sled.Id, pace: 2, headingRad: 0.7, braked: false); yield return .05; fast = Math.Max(fast, Along(t.Sled)); foreach (var r in riders) { var l = t.Sled.WorldToLocal(r.Pos.XYZ); far = Math.Max(far, Math.Max(Math.Max(1 - l.X, l.X - 3), Math.Max(-l.Z, l.Z - 2))); } }
            Check("two more ride along on the beds, round a bend as well", t.Sled.Position.DistanceTo(from) > 15 && fast > 3 && far < .3 && riders.All(r => r.Alive && t.Sled.WorldToLocal(r.Pos.XYZ).Y > .3), $"{t.Sled.Position.DistanceTo(from):0} blocks at up to {fast:0.0} blocks/s, never more than {far:0.00} over the edge, now {string.Join(" and ", riders.Select(r => { var l = t.Sled.WorldToLocal(r.Pos.XYZ); return FormattableString.Invariant($"{l.X:0.0}/{l.Y:0.0}/{l.Z:0.0}"); }))}"); Despawn(t.Wolves.Concat(riders)); ClearWorld(); yield return .2;
        }

        IEnumerable<double> TestRunnerPhysics()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos;
            int ox = sp.X + 8, oz = sp.Z + 16;
            foreach (var w in EnsureChunks(ox - 8, ox + 72, 10, oz - 8, oz + 56)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0)));

            // 7 parallel 55-block lanes:
            // z+0: snow (iron), z+6: snow (bone), z+12: snow (wood), z+18: ice (iron),
            // z+24: soil (iron), z+30: soil + thin snowlayer-1 (iron), z+36: snow (mixed runner+plank bottom)
            BuildPad(ox - 4, ox + 64, ty, oz - 2, oz + 15, "game:snowblock");
            BuildPad(ox - 4, ox + 64, ty, oz + 16, oz + 21, "game:lakeice");
            BuildPad(ox - 4, ox + 64, ty, oz + 22, oz + 27, "game:soil-medium-none");
            BuildPad(ox - 4, ox + 64, ty, oz + 28, oz + 33, "game:soil-medium-none", "game:snowlayer-1");
            BuildPad(ox - 4, ox + 64, ty, oz + 34, oz + 39, "game:snowblock");
            yield return 0.15;

            var sIron = MakeSled("r-iron", new Vec3d(ox + 3, ty + 2, oz + 1));
            var sBone = MakeSled("r-bone", new Vec3d(ox + 3, ty + 2, oz + 7), "bone");
            var sWood = MakeSled("r-wood", new Vec3d(ox + 3, ty + 2, oz + 13), "wood");
            var sIce = MakeSled("r-ice", new Vec3d(ox + 3, ty + 2, oz + 19));
            var sSoil = MakeSled("r-soil", new Vec3d(ox + 3, ty + 2, oz + 25));
            var sLayer = MakeSled("r-layer", new Vec3d(ox + 3, ty + 2, oz + 31));
            var sMixed = MakeSled("r-mixed", new Vec3d(ox + 3, ty + 2, oz + 37), mixedNormalBottom: true);
            var all = new[] { sIron, sBone, sWood, sIce, sSoil, sLayer, sMixed };
            yield return 0.5;

            double[] x0s = all.Select(s => s.Position.X).ToArray();
            foreach (var s in all) { s.Wake(); s.LinearVelocity = new Vec3d(5.0, 0, 0); }
            for (int step = 0; step < 80; step++) yield return 0.05;
            double dIron = sIron.Position.X - x0s[0];
            double dBone = sBone.Position.X - x0s[1];
            double dWood = sWood.Position.X - x0s[2];
            double dIce = sIce.Position.X - x0s[3];
            double dSoil = sSoil.Position.X - x0s[4];
            double dLayer = sLayer.Position.X - x0s[5];
            double dMixed = sMixed.Position.X - x0s[6];

            // Brake signal check on snow & ice
            sIron.SetPose(new Vec3d(ox + 5, ty + 1.52, oz + 1), new AtlasQuatD(0, 0, 0, 1));
            sIce.SetPose(new Vec3d(ox + 5, ty + 1.52, oz + 19), new AtlasQuatD(0, 0, 0, 1));
            sIron.SetSignal("brake", 1.0);
            sIce.SetSignal("brake", 1.0);
            yield return 0.3;
            double bxSnow0 = sIron.Position.X, bxIce0 = sIce.Position.X;
            sIron.Wake(); sIce.Wake();
            sIron.LinearVelocity = new Vec3d(5.0, 0, 0);
            sIce.LinearVelocity = new Vec3d(5.0, 0, 0);
            for (int step = 0; step < 50; step++) yield return 0.05;
            double brakedSnow = sIron.Position.X - bxSnow0;
            double brakedIce = sIce.Position.X - bxIce0;
            sIron.SetSignal("brake", 0.0);
            sIce.SetSignal("brake", 0.0);

            // Lateral drift test: ice vs snow (diagonal shove)
            sIron.SetPose(new Vec3d(ox + 10, ty + 1.52, oz + 1), new AtlasQuatD(0, 0, 0, 1));
            sIce.SetPose(new Vec3d(ox + 10, ty + 1.52, oz + 19), new AtlasQuatD(0, 0, 0, 1));
            yield return 0.3;
            double zSnow0 = sIron.Position.Z, zIce0 = sIce.Position.Z;
            sIron.Wake(); sIce.Wake();
            sIron.LinearVelocity = new Vec3d(3.5, 0, 2.5);
            sIce.LinearVelocity = new Vec3d(3.5, 0, 2.5);
            for (int step = 0; step < 36; step++) yield return 0.05;
            double snowLat = Math.Abs(sIron.Position.Z - zSnow0);
            double iceLat = Math.Abs(sIce.Position.Z - zIce0);
            ClearWorld();

            // Snowy stepped slope -> bare soil stop
            int rx = ox + 4, rz = oz + 46;
            BuildPad(rx - 4, rx + 40, ty, rz - 3, rz + 3, "game:soil-medium-none");
            var bulk = sapi.World.GetBlockAccessorBulkUpdate(false, false);
            int snowBlk = Id("game:snowblock");
            int[] layers = { 0, Id("game:snowlayer-1"), Id("game:snowlayer-2"), Id("game:snowlayer-3"), Id("game:snowlayer-4"), Id("game:snowlayer-5"), Id("game:snowlayer-6"), Id("game:snowlayer-7") };
            for (int dx = 0; dx < 16; dx++)
            {
                int eighths = 16 - dx;
                int fullY = eighths / 8, rem = eighths % 8;
                for (int dz = -2; dz <= 2; dz++)
                {
                    bulk.SetBlock(snowBlk, new BlockPos(rx + dx, ty, rz + dz, 0));
                    for (int f = 1; f <= fullY; f++) bulk.SetBlock(snowBlk, new BlockPos(rx + dx, ty + f, rz + dz, 0));
                    if (rem > 0) bulk.SetBlock(layers[rem], new BlockPos(rx + dx, ty + fullY + 1, rz + dz, 0));
                }
            }
            bulk.Commit();
            yield return 0.15;

            var slope = MakeSled("r-slope", new Vec3d(rx + 2, ty + 4, rz + 0.5));
            yield return 0.3;
            double slopeX0 = slope.Position.X;
            // Glide down the 16-block stepped snow hill (4.5 b/s crest push -> ~27 b stopping distance on snow) onto bare soil -> stops sharply at soil edge
            slope.Wake();
            slope.LinearVelocity = new Vec3d(4.5, 0, 0);
            for (int step = 0; step < 100; step++) yield return 0.05;
            double slopeRun = slope.Position.X - slopeX0;
            double pastSoil = slope.Position.X - (rx + 16.0);
            double endSpd = Math.Sqrt(slope.LinearVelocity.X * slope.LinearVelocity.X + slope.LinearVelocity.Z * slope.LinearVelocity.Z);
            ClearWorld();

            bool gradesOk = dIce > dIron && dIron > dBone && dBone > dWood && dWood > dSoil * 2.5 && dLayer > dSoil * 3.0;
            bool brakeOk = brakedSnow < dIron * 0.45 && brakedIce < dIce * 0.55;
            bool mixedOk = dMixed < dWood * 0.65;
            bool driftOk = iceLat > snowLat * 1.8;
            bool slopeOk = slopeRun > 12.0 && pastSoil > -0.5 && pastSoil < 6.0 && endSpd < 0.25;

            Check("Layer-0 atlasRunner friction: ice > iron > bone > wood >> soil, thin snowlayer-1, brake, mixed-foot fallback, ice drift, and snow slope -> soil stop",
                gradesOk && brakeOk && mixedOk && driftOk && slopeOk,
                $"ice={dIce:0.00}b, iron={dIron:0.00}b, bone={dBone:0.00}b, wood={dWood:0.00}b, layer1={dLayer:0.00}b, soil={dSoil:0.00}b, mixed={dMixed:0.00}b, brake(snow={brakedSnow:0.00}b, ice={brakedIce:0.00}b), latIce/Snow={iceLat:0.00}/{snowLat:0.00}b, slope={slopeRun:0.00}b(past={pastSoil:0.00}b, v={endSpd:0.00})");
        }

        // ============================================================
        // P02: Standalone SledWerks MVP (blocks, launch/park, harness, gangline, 2-wolf snow pull)
        // ============================================================
        IEnumerable<double> TestMvp()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos;
            int ox = sp.X + 8, oz = sp.Z + 16;
            foreach (var w in EnsureChunks(ox - 8, ox + 64, 10, oz - 12, oz + 20)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0)));
            BuildPad(ox - 4, ox + 58, ty, oz - 8, oz + 12, "game:snowblock");
            yield return 0.1;

            var ba = sapi.World.BlockAccessor;
            var owner = Person("sled-owner", 995101);
            var stranger = Person("sled-stranger", 995102);
            var spawned = new List<Entity>();

            int sx = ox + 4, sy = ty + 1, sz = oz;
            var barPos = new BlockPos(sx, sy, sz - 1, 0);
            foreach (var (z, half) in new[] { (sz - 1, "left"), (sz, "right") }) foreach (var (x, part) in new[] { (0, "sledhandlebar-low"), (1, "sledbed-iron-bed"), (2, "sledbed-iron-bow") }) ba.SetBlock(Id($"sledwerks:{part}{half}-east"), new BlockPos(sx + x, sy, z, 0));

            bool launched = sleds.LaunchSled(owner.Player, barPos, out var sled);
            yield return 0.2;
            bool tagged = launched && sled != null && sled.Tags.ContainsKey(SledTeamSystem.SledTag)
                && sled.Tags.GetValueOrDefault(SledTeamSystem.TeamOwnerTag) == "sledwerks";

            var wildWolf = SpawnAnimal("game:wolf-eurasian-adult-male", sx + 5.5, ty + 1.05, sz - 2.0, generation: 0);
            var pup = SpawnAnimal("game:wolf-eurasian-baby-male", sx + 5.5, ty + 1.05, sz + 2.0, generation: 4);
            var wL = SpawnAnimal("game:wolf-eurasian-adult-male", sx + 5.2, ty + 1.05, sz - 0.7, generation: 2);
            var wR = SpawnAnimal("game:wolf-eurasian-adult-male", sx + 5.2, ty + 1.05, sz + 0.7, generation: 2);
            spawned.AddRange(new Entity[] { wildWolf, pup, wL, wR });
            yield return 0.1;

            // Verify RequireTamed enforcement on data-driven specs
            bool reqTamedOk;
            {
                var origSpec = sleds.Registry.GetById("wolf");
                int origMinGen = origSpec.MinGeneration;
                bool origReq = origSpec.RequireTamed;
                try
                {
                    origSpec.MinGeneration = 0;
                    origSpec.RequireTamed = true;
                    bool rejUntamed = !sleds.Registry.Match(wildWolf, out _, out var fk, out _) && fk == "harness-untamed";
                    wildWolf.WatchedAttributes.SetBool("tamed", true);
                    bool accTamed = sleds.Registry.Match(wildWolf, out _, out _, out _);
                    wildWolf.WatchedAttributes.RemoveAttribute("tamed");
                    reqTamedOk = rejUntamed && accTamed;
                }
                finally { origSpec.MinGeneration = origMinGen; origSpec.RequireTamed = origReq; }
            }

            var hItem = sapi.World.GetItem(new AssetLocation("sledwerks:sledharness"));
            owner.Slot.Itemstack = new ItemStack(hItem, 4);
            bool wildRej = !sleds.TryHarness(owner.Player, wildWolf, owner.Slot);
            bool pupRej = !sleds.TryHarness(owner.Player, pup, owner.Slot);
            bool unharRej = sleds.HitchGangline(owner.Player, wL, sled, Bridle) == null;
            // Remove rejected wild wolf & pup before straight-pull check so gen-2 wild-game distraction does not hijack the straight pull
            Despawn(new Entity[] { wildWolf, pup });
            spawned.Remove(wildWolf);
            spawned.Remove(pup);

            // Land-claim negative tests (stranger denied harness, unharness, hitch, snow-hook stake, cross-border hook pull, & park-with-hook)
            bool claimDenyOk = false;
            var claim = new LandClaim { OwnedByPlayerUid = owner.Player.PlayerUID, LastKnownOwnerName = "sled-owner", ProtectionLevel = 1 };
            claim.AddArea(new Cuboidi(sx - 4, 0, sz - 4, sx + 12, 255, sz + 4));
            sapi.World.Claims.Add(claim);
            try
            {
                stranger.Slot.Itemstack = new ItemStack(hItem, 2);
                bool denyHar = !sleds.TryHarness(stranger.Player, wL, stranger.Slot);
                bool hL0 = sleds.TryHarness(owner.Player, wL, owner.Slot);
                bool hR0 = sleds.TryHarness(owner.Player, wR, owner.Slot);
                bool denyUnhar = !sleds.Unharness(stranger.Player, wL);
                bool denyHitch = sleds.HitchGangline(stranger.Player, wL, sled, Bridle) == null;
                var shItem = sapi.World.GetItem(new AssetLocation("sledwerks:snowhook"));
                stranger.Slot.Itemstack = new ItemStack(shItem, 1);
                // Place hook right on the west claim border (sx - 4): clicking outside at sx - 5 is 1.12 b (< 1.6 b radius) and must still be denied by stakeCell claim!
                var borderHookPos = new BlockPos(sx - 4, ty, sz, 0);
                bool denyStake = sleds.StakeSnowHook(stranger.Player, stranger.Slot, borderHookPos, explicitBody: sled) == null;
                var ownerHook = sleds.StakeSnowHook(owner.Player, null, borderHookPos, explicitBody: sled);
                bool denyCrossBorderPull = !sleds.PullSnowHookAt(stranger.Player, new BlockPos(sx - 5, ty, sz, 0));
                // Now shrink claim to ONLY the snow-hook anchor cell (sled cells are unclaimed!) so ParkSled reaches the pre-mutation snow-hook claim check directly
                sapi.World.Claims.Remove(claim);
                claim = new LandClaim { OwnedByPlayerUid = owner.Player.PlayerUID, LastKnownOwnerName = "sled-owner", ProtectionLevel = 1 };
                claim.AddArea(new Cuboidi(sx - 4, 0, sz - 1, sx - 3, 255, sz + 1));
                sapi.World.Claims.Add(claim);
                bool denyParkHook = !sleds.ParkSled(stranger.Player, sled) && atlas.GetRope(ownerHook.Id) != null;
                bool ownerPull = sleds.PullSnowHook(owner.Player, sled);
                claimDenyOk = denyHar && hL0 && hR0 && denyUnhar && denyHitch && denyStake && ownerHook != null
                    && denyCrossBorderPull && denyParkHook && ownerPull;
            }
            finally { sapi.World.Claims.Remove(claim); }

            bool stackConsumed = owner.Slot.StackSize == 2;
            // Verify auto-hitch via HitchGanglineFromPending attaches a non-null Cell on the sled bridle
            var gL = sleds.HitchGanglineFromPending(owner.Player, wL);
            var gR = sleds.HitchGanglineFromPending(owner.Player, wR);
            bool nonNullCell = gL != null && gR != null && gL.B.Cell != null && gR.B.Cell != null;
            bool gangOk = nonNullCell && gL.Note == "gang:row=0;side=-1" && gR.Note == "gang:row=0;side=1";

            // Verify shared attributes written cleanly (atlasMassKg, atlasHarnessItem, atlasDraftId, atlasHarnessStamina, atlasSatiety)
            bool attrsOk = wL.WatchedAttributes.GetDouble(SledTeamSystem.AttrMassKg, 0) >= 70.0
                && wL.WatchedAttributes.GetString(SledTeamSystem.AttrHarnessItem, "") == "sledwerks:sledharness"
                && wL.WatchedAttributes.GetString(SledTeamSystem.AttrDraftId, "") == "wolf";

            // 2-wolf straight pull across snow
            double x0 = sled.Position.X;
            sleds.CommandTeam(sled.Id, pace: 2, headingRad: 0.0, braked: false);
            for (int step = 0; step < 90; step++) yield return 0.05;
            double dist2 = sled.Position.X - x0;

            // Stop, unhitch, unharness, and park back into world blocks!
            sleds.CommandTeam(sled.Id, pace: 0, braked: true);
            for (int step = 0; step < 60; step++)
            {
                yield return 0.05;
                if (sled.OnGround && sled.LinearVelocity.Length() < 0.25) break;
            }
            bool unhitched = sleds.UnhitchGangline(owner.Player, wL) && sleds.UnhitchGangline(owner.Player, wR);
            bool unhar = sleds.Unharness(owner.Player, wL) && sleds.Unharness(owner.Player, wR);
            bool parked = sleds.ParkSled(owner.Player, sled);
            int foundBars = 0;
            int px = (int)Math.Floor(sled.Position.X), pz = (int)Math.Floor(sled.Position.Z);
            for (int x = px - 5; x <= px + 5; x++)
                for (int y = ty; y <= ty + 5; y++)
                    for (int z = pz - 5; z <= pz + 5; z++)
                        if (ba.GetBlock(new BlockPos(x, y, z, 0))?.Code?.Path?.StartsWith("sledhandlebar-") == true) foundBars++;

            // Clean up parked sled blocks and entities
            for (int x = px - 6; x <= px + 6; x++)
                for (int y = ty + 1; y <= ty + 6; y++)
                    for (int z = pz - 6; z <= pz + 6; z++) ba.SetBlock(0, new BlockPos(x, y, z, 0));
            Despawn(spawned);
            ClearWorld();

            Check("SledWerks standalone MVP: launch, eligibility/RequireTamed, land-claim denials, auto-hitch non-null cell, shared attrs, 2-wolf pull, unhitch/unharness & park",
                tagged && reqTamedOk && wildRej && pupRej && unharRej && claimDenyOk && stackConsumed && gangOk && attrsOk && dist2 > 6.0 && unhitched && unhar && parked && foundBars == 2,
                $"launch={tagged}, reqTamed={reqTamedOk}, rej(wild={wildRej},pup={pupRej},unhar={unharRej}), claims={claimDenyOk}, gang={gangOk}(cell={nonNullCell}), attrs={attrsOk}, pull2W={dist2:0.00}b, unhitch={unhitched}, unhar={unhar}, parked={parked}(bars={foundBars})");

            // P04 content verification: all survival grid recipes, custom textures, handbook links, lang keys, & Rests() help
            {
                string[] wantOutputs = {
                    "sledwerks:sledharness", "sledwerks:snowhook",
                    "sledwerks:sledbed-wood-bed-north", "sledwerks:sledbed-bone-bed-north", "sledwerks:sledbed-iron-bed-north", "sledwerks:sledhandlebar-low-north",
                    "sledwerks:sledbag-side-lying-north", "sledwerks:sledbag-back-lying-north"
                };
                var gridCodes = new HashSet<string>(sapi.World.GridRecipes.Where(r => r.Output?.Code != null).Select(r => r.Output.Code.ToString()));
                int missingRecipes = wantOutputs.Count(c => !gridCodes.Contains(c)); bool noTowline = !gridCodes.Contains("sledwerks:gangline"); string stern = new ItemStack(sapi.World.GetBlock(new AssetLocation("sledwerks:sledhandlebar-low-north"))).GetName(), bar = new ItemStack(sapi.World.GetBlock(new AssetLocation("sledwerks:sledhandlebar-north"))).GetName();

                string[] wantBlockLang = {
                    "sledwerks:block-sledrunner-wood-north", "sledwerks:block-sledrunner-bone-north", "sledwerks:block-sledrunner-iron-north",
                    "sledwerks:block-sleddeck-north", "sledwerks:block-sledhandlebar-north", "sledwerks:block-sledhandlebar-lowleft-north", "sledwerks:block-sledbed-iron-bowright-north",
                    "game:placefailure-sledtop", "game:placefailure-sledpart", "game:placefailure-sledwide", "game:placefailure-sledlong"
                };
                string[] wantExactLang = {
                    "sledwerks:item-sledharness", "sledwerks:item-gangline", "sledwerks:item-snowhook",
                    "sledwerks:hud-sled-brake", "sledwerks:hud-sled-gap", "sledwerks:hud-sled-keys",
                    "sledwerks:handbook-dogsleds-title", "sledwerks:handbook-dogsleds-text"
                };
                string hudLine = Lang.Get("sledwerks:hud-sled-line", "Run", 7.5, 8, 95);
                bool hudFmtOk = hudLine != "sledwerks:hud-sled-line" && hudLine.Contains("7.5") && hudLine.Contains("8/8") && hudLine.Contains("95%");
                int missingLang = wantBlockLang.Count(k => Lang.GetMatching(k) == k)
                    + wantExactLang.Count(k => Lang.Get(k) == k)
                    + (hudFmtOk ? 0 : 1);

                string[] wantTex = {
                    "sledwerks:textures/block/sledwood.png", "sledwerks:textures/block/sledshoe_iron.png",
                    "sledwerks:textures/block/sledshoe_bone.png", "sledwerks:textures/block/sledleather.png",
                    "sledwerks:textures/block/sledmetal.png", "sledwerks:textures/block/sledbrass.png",
                    "sledwerks:textures/block/sledrope.png"
                };
                int missingTex = wantTex.Count(t => sapi.Assets.TryGet(new AssetLocation(t)) == null);

                // Verify Rests() clears placed/held interaction help cleanly
                var barBlk = sapi.World.GetBlock(new AssetLocation("sledwerks:sledhandlebar-low-north"));
                bool activeHelp = barBlk.GetPlacedBlockInteractionHelp(sapi.World, null, owner.Player).Length > 0;
                bool restedHelp;
                sapi.ObjectCache["villagers.off"] = new[] { "sledwerks" };
                try { restedHelp = barBlk.GetPlacedBlockInteractionHelp(sapi.World, null, owner.Player).Length == 0; }
                finally { sapi.ObjectCache.Remove("villagers.off"); }

                Check("P04 survival recipes, names of stern and handlebar, custom textures (7/7), HUD/handbook lang keys, and Rests() interaction help",
                    missingRecipes == 0 && noTowline && stern == "Sled stern" && bar != stern && missingLang == 0 && missingTex == 0 && activeHelp && restedHelp,
                    $"recipes={wantOutputs.Length - missingRecipes}/{wantOutputs.Length} (missing {string.Join(" ", wantOutputs.Where(c => !gridCodes.Contains(c)))}), old towline {(noTowline ? "gone" : "still craftable")}, '{stern}' and '{bar}', tex={wantTex.Length - missingTex}/{wantTex.Length}, missingLang={missingLang}, restsHelp={activeHelp}/{restedHelp}");
            }
        }

        // ============================================================
        // P03 + P05: Full 2-8 Team, Snow Hook, Obedience, Distraction, Brake, 500b Run, <1 ms/tick
        // ============================================================
        IEnumerable<double> TestFullTeam()
        {
            foreach (var w in TestTeamHabits()) yield return w;
            foreach (var w in TestTeamStops()) yield return w;
            foreach (var w in TestTeamStumbles()) yield return w;
            foreach (var w in TestTeamRun()) yield return w;
        }

        static float Hale(Entity e) => e.Alive ? e.GetBehavior<EntityBehaviorHealth>()?.Health ?? 0 : 0;
        static double Along(ISubGridBody b) => Math.Sqrt(b.LinearVelocity.X * b.LinearVelocity.X + b.LinearVelocity.Z * b.LinearVelocity.Z);

        void Trace(ISubGridBody b, EntityAgent[] pack, string when) { var bow = b.DirectionToWorld(new Vec3d(1, 0, 0)); sapi.Logger.Notification("[sledtest]   {0}: {1:0.0} b/s, ropes {4:0} N, foot {5:0} N, bow {2:0} deg, before it {3}", when, Along(b), Math.Atan2(bow.Z, bow.X) * GameMath.RAD2DEG, string.Join(" ", pack.Select(q => { var at = b.WorldToLocal(q.Pos.XYZ); return FormattableString.Invariant($"{at.X - 3:0.0}/{at.Z - 1.0:0.0}"); })), sleds.GetTeam(b.Id)?.LastPullN ?? 0, sleds.GetTeam(b.Id)?.FootN ?? 0); }

        /// <summary>A coil of flax rope between a wolf and the bow, ten blocks of it, as a player hitches it. The old towline can no longer be crafted and has checks of its own.</summary>
        IRope Coil(EntityAgent wolf, ISubGridBody sled, int row, int side)
        {
            var a = sapi.World.GetItem(new AssetLocation("ropewerks:coil-flax"))?.Attributes?["rope"];
            var spec = new RopeSpec { Kind = "ropewerks:coil-flax", Texture = a?["texture"].AsString("") ?? "", Thickness = .07, KgPerBlock = a?["kg"].AsDouble(.35) ?? .35, Breaks = (a?["tons"].AsDouble(4) ?? 4) * 9810, Stretch = .08, Grip = RopeGrip.Rope };
            var r = atlas.AddRope(spec, RopeEnd.ToEntity(wolf.EntityId, new Vec3d(0, .65, 0), 0), RopeEnd.ToBody(sled.Id, Bridle, BowCell), 2.8 + row * 2.2, 10);
            if (r != null) r.Note = FormattableString.Invariant($"gang:row={row};side={side}");
            return r;
        }
        void Refresh() => typeof(SledTeamSystem).GetMethod("RefreshTopology", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(sleds, null);

        /// <summary>A sled heading east with its wolves in pairs in front of it, all in harness and roped on.</summary>
        (ISubGridBody Sled, EntityAgent[] Wolves, SledTeamSystem.SledTeam Team) Team(string name, double x, int ty, double z, int gen, int pairs = 1, bool cargo = false, bool old = false, string shoe = "iron", double kg = 460)
        {
            var sled = MakeSled(name, new Vec3d(x, ty + 2, z), shoe, kg: cargo ? 580 : kg);
            var wolves = new EntityAgent[pairs * 2];
            for (int i = 0; i < wolves.Length; i++)
            {
                int row = i / 2, side = (i & 1) == 0 ? -1 : 1;
                wolves[i] = SpawnAnimal("game:wolf-eurasian-adult-male", x + 1.5 + 2.4 + row * 2.2, ty + 1.05, z + side * 0.72, gen);
                sleds.TryHarness(null, wolves[i], null);
                if (old) sleds.HitchGangline(null, wolves[i], sled, Bridle, forceRow: row, forceSide: side); else Coil(wolves[i], sled, row, side);
            }
            if (!old) Refresh();
            return (sled, wolves, sleds.GetTeam(sled.Id));
        }

        /// <summary>What a pair of wolves does. Every question has a sled and a pair of its own in a lane of its own, so that none depends on where the one before came to rest.</summary>
        IEnumerable<double> TestTeamHabits()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; var ba = sapi.World.BlockAccessor;
            int x0 = sp.X - 24, x1 = sp.X + 60, z0 = sp.Z + 16, z1 = sp.Z + 100;
            foreach (var w in EnsureChunks(x0, x1, 10, z0, z1)) yield return w;
            int ty = Math.Max(4, ba.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0)));
            BuildPad(x0, x1, ty, z0, z1, "game:snowblock");
            int rock = Id("game:rock-granite"); var rockPos = new BlockPos(x0 + 10, ty, z0 + 36, 0); ba.SetBlock(rock, rockPos);
            yield return 0.15;
            var owner = Person("musher", 995201); double Lane(int n) => z0 + 8 + n * 12;
            void Off(params (ISubGridBody Sled, EntityAgent[] Wolves, SledTeamSystem.SledTeam Team)[] all) { foreach (var t in all) { Despawn(t.Wolves); atlas.RemoveBody(t.Sled.Id); } }

            // a hare beside a young team and beside an old one, far enough apart that neither sees the other's; between them a team on its snow hook
            {
                var young = Team("hare-2", x0 + 14, ty, Lane(0), 2); var old = Team("hare-10", x0 + 14, ty, Lane(5), 10); var held = Team("hook", x0 + 14, ty, Lane(2) + 6, 2);
                yield return 0.3;
                owner.Slot.Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("sledwerks:snowhook")), 2); int hz = (int)Math.Floor(held.Sled.Position.Z);
                bool rockNo = sleds.StakeSnowHook(owner.Player, owner.Slot, rockPos, explicitBody: held.Sled) == null, airNo = sleds.StakeSnowHook(owner.Player, owner.Slot, new BlockPos(x0 + 12, ty + 3, hz, 0), explicitBody: held.Sled) == null;
                bool staked = sleds.StakeSnowHook(owner.Player, owner.Slot, new BlockPos(x0 + 12, ty, hz, 0), explicitBody: held.Sled) != null && owner.Slot.StackSize == 1 && held.Team.SnowHooked; var from = held.Sled.Position.Clone();
                var hares = new[] { young, old }.Select(t => (Hare: SpawnAnimal("game:hare-arctic-adult-male", t.Wolves[0].Pos.X + 4, ty + 1.05, t.Wolves[0].Pos.Z + 7.5), t.Wolves)).ToArray();
                foreach (var t in new[] { young, old, held }) { sleds.CommandTeam(t.Sled.Id, pace: 2, headingRad: 0.0, braked: false); t.Team.DistractCooldown = 0; }
                for (int i = 0; i < 44; i++) { foreach (var (hare, pack) in hares) hare.Pos.SetPos(pack[0].Pos.X + 4, ty + 1.05, pack[0].Pos.Z + 7.5); yield return 0.05; }
                double bent = Math.Abs(young.Team.HeadingRad), straight = Math.Abs(old.Team.HeadingRad), slid = held.Sled.Position.DistanceTo(from); bool pulled = sleds.PullSnowHook(owner.Player, held.Sled) && !held.Team.SnowHooked;
                Check("a snow hook does not hold in rock or air, holds a pulling pair in snow, and comes out again", rockNo && airNo && staked && slid < 1.2 && pulled, $"rock refused {rockNo}, air refused {airNo}, staked {staked}, slid {slid:0.00} blocks in 2.2 s, out again {pulled}");
                Check("a hare draws a team of generation 2 off its course, one of generation 10 not", bent > 0.12 && straight < 0.04, $"{bent:0.00} rad against {straight:0.00}");
                Despawn(hares.Select(h => (Entity)h.Hare)); Off(young, old, held); yield return 0.2;
            }

            // a hook right at the stern, one under the beds, and one before the bow that the sled is pulled across: each is pulled as far as its line lets it, the line comes tight and holds, and never throws the sled about
            {
                var set = new[] { (Where: "at the stern", X: 12, Lane: 1, Far: .2), (Where: "under the beds", X: 14, Lane: 3, Far: 3.5), (Where: "before the bow", X: 16, Lane: 5, Far: 7.5) }.Select(h => { var t = Team("hook-" + h.X, x0 + 14, ty, Lane(h.Lane), 5); return (h.Where, h.Far, t.Sled, t.Wolves, t.Team, Line: sleds.StakeSnowHook(null, null, new BlockPos(x0 + h.X, ty, (int)Math.Floor(Lane(h.Lane)), 0), explicitBody: t.Sled), From: t.Sled.Position.Clone()); }).ToArray();
                var fastest = new double[set.Length]; var hardest = new double[set.Length]; yield return 0.3; foreach (var h in set) sleds.CommandTeam(h.Sled.Id, pace: 1, headingRad: 0.0, braked: false);
                for (int i = 0; i < 160; i++) { yield return 0.05; for (int k = 0; k < set.Length; k++) { fastest[k] = Math.Max(fastest[k], set[k].Sled.LinearVelocity.Length()); hardest[k] = Math.Max(hardest[k], set[k].Line?.Tension ?? 1e9); } }
                bool Holds(int k) => set[k].Line != null && atlas.GetRope(set[k].Line.Id) != null && set[k].Team.SnowHooked && fastest[k] < 4 && hardest[k] > 100 && hardest[k] < SledTeamSystem.SnowHookSpec.Breaks && set[k].Sled.Position.DistanceTo(set[k].From) is var gone && gone > set[k].Far && gone < 2 * set[k].Line.Length + 0.3;
                Check("a snow hook at the stern, under the beds or before the bow holds, and its line neither tears nor throws the sled", Enumerable.Range(0, set.Length).All(Holds), string.Join("; ", set.Select((h, k) => $"{h.Where}: holds {Holds(k)}, line {h.Line?.Length:0.0}, moved {h.Sled.Position.DistanceTo(h.From):0.0}, at most {fastest[k]:0.0} blocks/s and {hardest[k]:0} N")));
                foreach (var h in set) Off((h.Sled, h.Wolves, h.Team)); yield return 0.2;
            }

            // six pairs at once: two that turn, a hungry one and a fed one, one before a gap, one that runs as fast as it can
            {
                var turn2 = Team("turn-2", x0 + 14, ty, Lane(4), 2); var turn10 = Team("turn-10", x0 + 14, ty, Lane(5), 10); var hungry = Team("hungry", x0 + 14, ty, Lane(0), 5); var fed = Team("fed", x0 + 14, ty, Lane(1), 5); var gap = Team("gap", x0 + 14, ty, Lane(2), 5); var fast = Team("fast", x0 + 14, ty, Lane(3), 5);
                foreach (var wolf in hungry.Wolves.Concat(fed.Wolves)) wolf.WatchedAttributes.SetDouble(SledTeamSystem.AttrSatiety, 0.05);
                owner.Slot.Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("game:redmeat-raw")), 2);
                bool ate = fed.Wolves.All(wolf => sleds.FeedAnimal(owner.Player, wolf, owner.Slot) && wolf.WatchedAttributes.GetDouble(SledTeamSystem.AttrSatiety, 0) > 0.99) && owner.Slot.Empty;
                int gx = (int)Math.Floor(gap.Wolves.Max(q => q.Pos.X)) + 2, gz = (int)Math.Floor(gap.Wolves.Average(q => q.Pos.Z)); void Posts(int id) { for (int y = ty + 1; y <= ty + 2; y++) foreach (int z in new[] { gz - 1, gz + 1 }) ba.SetBlock(id, new BlockPos(gx, y, z, 0)); }
                Posts(rock); yield return 0.3;
                SledTeamSystem.TraceLink Fast() => fast.Team.Traces.First(l => l.EntityId == fast.Wolves[0].EntityId); int news = 0; fast.Wolves[0].WatchedAttributes.RegisterModifiedListener(SledTeamSystem.AttrStamina, () => news++);
                // one that has eaten by itself has the game's own hunger as well, as every mother has
                var own = new TreeAttribute(); own.SetFloat("currentsaturation", 900); own.SetFloat("maxsaturation", 1500); fast.Wolves[1].WatchedAttributes["hunger"] = own; int meals = 0; fast.Wolves[1].WatchedAttributes.RegisterModifiedListener("hunger", () => meals++);
                double stam = Fast().Stamina, sat = Fast().Satiety; var all = new[] { turn2, turn10, hungry, fed, gap, fast }; var from = all.Select(t => t.Sled.Position.Clone()).ToArray(); double Way(int n) => all[n].Sled.Position.DistanceTo(from[n]);
                foreach (var t in all) sleds.CommandTeam(t.Sled.Id, pace: t.Sled == fast.Sled ? 3 : 2, headingRad: 0.0, steerDir: t.Sled == turn2.Sled || t.Sled == turn10.Sled ? -1 : 0, braked: false);
                yield return 0.8; double g2 = Math.Abs(turn2.Team.HeadingRad), g10 = Math.Abs(turn10.Team.HeadingRad), stood = Way(4), w2 = Way(0), w10 = Way(1); bool refused = gap.Team.BlockedGap;
                foreach (var t in new[] { turn2, turn10 }) sleds.CommandTeam(t.Sled.Id, pace: 0, braked: true);
                Posts(0); yield return 5.2;
                double slow = Way(2), quick = Way(3), on = Way(4), tired = Fast().Stamina, emptier = Fast().Satiety; int often = news, hungers = meals; float left = own.GetFloat("currentsaturation"); double[] Pull() => hungry.Team.Traces.Select(l => (double)typeof(SledTeamSystem.TraceLink).GetField("HungerMul", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(l)).ToArray(); var weak = Pull(); Refresh(); var stillWeak = Pull(); double shown = fast.Wolves[0].WatchedAttributes.GetDouble(SledTeamSystem.AttrStamina, 1); foreach (var t in all) sleds.CommandTeam(t.Sled.Id, pace: 0, braked: true);
                yield return 2.5; double rested = Fast().Stamina;
                Check("generation 10 in front turns the team sharper than generation 2", g10 > g2 * 1.15 && g2 > 0.05, $"{g2:0.00} rad on {w2:0.0} blocks against {g10:0.00} on {w10:0.0}");
                Check("a hungry pair is slower than one that was fed from the hand", ate && slow > 1 && quick > slow * 1.15, $"fed {ate}, {slow:0.0} blocks against {quick:0.0} in 6 s");
                Check("a gap of one block stops the team, and when it is gone they go on", refused && stood < 0.5 && on > 3, $"refused {refused}, {stood:0.0} blocks before it, {on:0.0} after it was opened");
                Check("running tires them and makes them hungry, standing rests them", tired < stam - 0.01 && emptier < sat && rested > tired && Math.Abs(shown - tired) < .021 && often < 30, $"breath {stam:0.00} to {tired:0.00} and back to {rested:0.00}, players see {shown:0.00} and were told {often} times in 6 s, food {sat:0.0000} to {emptier:0.0000}");
                Check("a starving pair stays weak when the team is put together anew", weak.Length == 2 && weak.All(q => q < 1) && stillWeak.SequenceEqual(weak), $"pulls {string.Join("/", weak.Select(q => $"{q:0.00}"))} of its strength before and {string.Join("/", stillWeak.Select(q => $"{q:0.00}"))} after");
                Check("the game's own hunger is not sent over and over", left < 900 && left > 880 && hungers <= 1, $"{900 - left:0.0} of 1500 used up in 6 s, told {hungers} times");
                Check("nobody is hurt by all that", all.SelectMany(t => t.Wolves).All(q => Hale(q) > 14.9), string.Join(" ", all.Select(t => string.Join("/", t.Wolves.Select(q => $"{Hale(q):0.0}")))));

                // one bar, one driver; what is sent arrives as it was sent
                var peer = Person("sled-peer", 995202); var bar = fast.Sled.LocalToWorld(AtBar); owner.Body.Pos.SetPos(bar); peer.Body.Pos.SetPos(bar); var cell = Bar;
                sleds.UseHandlebarAboard(owner.Player, fast.Sled, cell, false); bool took = fast.Team.DriverUid == owner.Player.PlayerUID; sleds.UseHandlebarAboard(peer.Player, fast.Sled, cell, false); bool told = fast.Team.DriverUid == owner.Player.PlayerUID && peer.Told.Contains("sledwerks-sled-taken");
                sleds.HandleInput(owner.Player, new SledInputPacket { PaceStep = 1, SteerDir = 1 }); bool heard = fast.Team.Pace == 1 && fast.Team.SteerDir == 1; sleds.HandleInput(owner.Player, new SledInputPacket { LetGo = true }); bool free = fast.Team.DriverUid == null;
                T Sent<T>(T what) { using var ms = new MemoryStream(); Serializer.Serialize(ms, what); ms.Position = 0; return Serializer.Deserialize<T>(ms); }
                var i1 = Sent(new SledInputPacket { PaceStep = 1, SteerDir = -1, ToggleBrake = true, UnharnessEntityId = 42, FeedEntityId = 99 }); var i2 = Sent(new SledStatusPacket { Driving = true, SledId = fast.Sled.Id.ToString(), Pace = 3, Braked = true, TeamCount = 8, MinStamina = 0.75f, Speed = 7.5f, PullKg = 120f, BlockedGap = true }); var i3 = Sent(new SledUseAboardPacket { BodyId = fast.Sled.Id.ToString(), X = 0, Y = 2, Z = 1, Sneak = true });
                bool whole = i1.PaceStep == 1 && i1.SteerDir == -1 && i1.ToggleBrake && i1.FeedEntityId == 99 && i2.Driving && i2.TeamCount == 8 && i2.BlockedGap && i3.Sneak && i3.Y == 2;
                Check("one bar, one driver, and the packets arrive whole", took && told && heard && free && whole, $"took {took}, second one told {told}, heard {heard}, let go {free}, packets {whole}");

                // switched off, the things in the hand do nothing
                bool rests; sapi.ObjectCache["villagers.off"] = new[] { "sledwerks" };
                try { var hG = EnumHandHandling.NotHandled; var hS = EnumHandHandling.NotHandled; sapi.World.GetItem(new AssetLocation("sledwerks:gangline")).OnHeldInteractStart(owner.Slot, owner.Body, null, null, true, ref hG); sapi.World.GetItem(new AssetLocation("sledwerks:snowhook")).OnHeldInteractStart(owner.Slot, owner.Body, null, null, true, ref hS); rests = hG == EnumHandHandling.NotHandled && hS == EnumHandHandling.NotHandled; }
                finally { sapi.ObjectCache.Remove("villagers.off"); }
                Check("switched off, the things in the hand do nothing", rests, $"{rests}");

                // the wolves that guard a village are nobody's to harness or to raise, and one that a village gave away is like any other
                {
                    var guard = SpawnAnimal("game:wolf-eurasian-adult-female", x0 + 6, ty + 1.1, Lane(6), 10); guard.WatchedAttributes.SetString("village:belongs", "oakham"); bool kept = !sleds.TryHarness(null, guard, null) && !guard.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed); sleds.Registry.Match(guard, out _, out var why, out _);
                    var young = SpawnAnimal("game:wolf-eurasian-baby-female", x0 + 7, ty + 1.1, Lane(6)); bool raised = sleds.Registry.Young(young) != null; young.WatchedAttributes.SetString("village:belongs", "oakham"); bool pupKept = sleds.Registry.Young(young) == null;
                    guard.WatchedAttributes.SetString("village:belongs", ""); bool given = sleds.TryHarness(null, guard, null); Despawn(new[] { guard, young });
                    Check("nobody puts a harness on a wolf that guards a village", kept && why == "harness-village" && raised && pupKept && given, $"refused {kept} ({why}), its pup is left alone {pupKept}, any other pup can be raised {raised}, one that was given away takes the harness {given}");
                }

                // a wolf waits in our own harness. In that of another mod it does what that mod wants
                {
                    var q = fast.Wolves[1]; var man = q.GetBehavior<EntityBehaviorTaskAI>().TaskManager; var ask = typeof(AiTaskManager).GetMethod("ShouldExecuteTask", BindingFlags.Instance | BindingFlags.NonPublic); List<string> Not() => man.AllTasks.Where(t => !(bool)ask.Invoke(man, new object[] { t })).Select(t => t.GetType().Name[6..]).Distinct().OrderBy(n => n).ToList();
                    string was = q.WatchedAttributes.GetString(SledTeamSystem.AttrHarnessItem); var ours = Not(); q.WatchedAttributes.SetString(SledTeamSystem.AttrHarnessItem, "another:harness"); var theirs = Not(); q.WatchedAttributes.SetString(SledTeamSystem.AttrHarnessItem, was); var again = Not();
                    Check("only our own harness makes a wolf wait", theirs.Count == 0 && ours.Any(n => n.StartsWith("Wander")) && ours.Any(n => n.StartsWith("SeekEntity")) && again.SequenceEqual(ours), $"in our harness it does not {string.Join(" ", ours)}, in another one it leaves out {theirs.Count}");
                }

                // of all that is in the game, a wolf eats meat, fish, fat and bones
                var food = sapi.World.Items.Where(i => i?.Code != null && SledModSystem.IsSledFeedItem(new ItemStack(i))).Select(i => i.Code.Path).ToList(); string[] must = { "redmeat-raw", "bushmeat-raw", "poultry-raw", "fat", "bone" }; var odd = food.Where(f => !new[] { "redmeat", "bushmeat", "poultry", "fish", "fat", "bone" }.Contains(f.Split('-')[0]) && !f.StartsWith("fishraw-") && !f.StartsWith("fishchunk-") && !f.StartsWith("fishfillet-")).ToList();
                Check("a wolf eats meat, fish, fat and bones, and no clothes", must.All(food.Contains) && food.Any(f => f.StartsWith("fishraw-")) && odd.Count == 0, $"{food.Count} things, missing {string.Join(" ", must.Except(food))}, odd {string.Join(" ", odd.Take(6))}");
                Off(all); ClearWorld(); yield return 0.2;
            }

            // eight on ropes from RopeWerks. One dies, and the next one takes its place. One more has none.
            {
                var sled = MakeSled("full", new Vec3d(x0 + 14, ty + 2, Lane(2))); var a = sapi.World.GetItem(new AssetLocation("ropewerks:coil-flax"))?.Attributes?["rope"]; var spec = new RopeSpec { Kind = "ropewerks:coil-flax", Texture = a?["texture"].AsString("") ?? "", Thickness = .07, KgPerBlock = .35, Breaks = 39240, Stretch = .08, Grip = RopeGrip.Rope };
                EntityAgent Tie(double x, double z) { var q = SpawnAnimal("game:wolf-eurasian-adult-male", x, ty + 1.05, z, 3); sleds.TryHarness(null, q, null); atlas.AddRope(spec, RopeEnd.ToBody(sled.Id, Bridle, BowCell), RopeEnd.ToEntity(q.EntityId, new Vec3d(0, .65, 0), 0), 9.5, 10); return q; }
                var pack = new List<EntityAgent>(); for (int n = 0; n < 8; n++) { pack.Add(Tie(x0 + 18 + n / 2 * 2, Lane(2) + (n % 2 == 0 ? -.8 : .8))); yield return 0.25; }
                yield return 0.5; var team = sleds.GetTeam(sled.Id); string Who() => string.Join(" ", team.Traces.Select(t => $"{t.GangRow + 1}{(t.GangSide < 0 ? "l" : "r")}")); bool eight = team.Traces.Count == 8; var ninth = Tie(x0 + 16, Lane(2) + 4); yield return 1.2; bool left = team.Traces.Count == 8 && team.Traces.All(t => t.EntityId != ninth.EntityId);
                foreach (var r in atlas.Ropes.Where(r => r.A.Tie == RopeTie.Entity && r.A.EntityId == ninth.EntityId || r.B.Tie == RopeTie.Entity && r.B.EntityId == ninth.EntityId).ToList()) atlas.RemoveRope(r.Id); Despawn(new[] { ninth });
                var gone = pack[2]; gone.Die(EnumDespawnReason.Death, new DamageSource { Source = EnumDamageSource.Unknown, Type = EnumDamageType.Injury }); yield return 1.5; int seven = team.Traces.Count; var next = Tie(x0 + 18, Lane(2) - 2); yield return 1.5; var its = team.Traces.FirstOrDefault(t => t.EntityId == next.EntityId);
                Check("eight on ropes, a ninth has no place, and after a death the next one takes the place that is free", eight && left && seven == 7 && team.Traces.Count == 8 && its is { GangRow: 1, GangSide: -1 }, $"eight {eight}, ninth left out {left}, {seven} after a death, then {team.Traces.Count}, the new one in {(its == null ? "no place" : $"pair {its.GangRow + 1} {(its.GangSide < 0 ? "left" : "right")}")}: {Who()}");

                // One is untied at the sled, another one takes its place, and then it is tied again: it must not come back into the place it had.
                IRope Its(EntityAgent q) => atlas.Ropes.First(r => r.A.Tie == RopeTie.Entity && r.A.EntityId == q.EntityId || r.B.Tie == RopeTie.Entity && r.B.EntityId == q.EntityId); int Places() => team.Traces.Select(t => (t.GangRow, t.GangSide)).Distinct().Count();
                var back = pack[3]; var line = Its(back); bool endB = line.B.Tie == RopeTie.Body; var knot = endB ? line.B : line.A; atlas.TieRope(line.Id, endB, RopeEnd.Loose()); yield return 1.2; int without = team.Traces.Count; var other = Tie(x0 + 18, Lane(2) + 2); yield return 1.2; atlas.TieRope(line.Id, endB, knot); yield return 1.2;
                bool waits = team.Traces.Count == 8 && Places() == 8 && team.Traces.All(t => t.EntityId != back.EntityId); atlas.RemoveRope(Its(other).Id); yield return 1.5; bool again = team.Traces.Count == 8 && Places() == 8 && team.Traces.Any(t => t.EntityId == back.EntityId);
                Check("untied and tied again, a wolf gets a place that is free, never one that is taken", without == 7 && waits && again, $"{without} without it, left out while all were taken {waits}, back in when one was free {again}: {Who()}"); Despawn(new[] { other });

                // a sled from before the claw stayed down by itself
                var old = atlas.CreateBody("old", new Vec3d(x0 + 14, ty + 2.2, Lane(5))); OldSled(0, 0, 0, (x, y, z, code) => old.SetBlock(x, y, z, code));
                foreach (var (k, v) in new[] { (SledTeamSystem.SledTag, "1"), (SledTeamSystem.TeamOwnerTag, "sledwerks"), (SledTeamSystem.SledBowTag, "east"), (SledTeamSystem.SledBrakeTag, "0") }) old.SetTag(k, v); bool up = old.GetSignal("brake") < 0.5; yield return 1.5;
                Check("a sled from an older version gets its claw put down", up && old.GetSignal("brake") > 0.5, $"brake {old.GetSignal("brake"):0}");
                Despawn(pack.Append(next)); ClearWorld(); yield return 0.2;
            }
        }

        /// <summary>What can happen to a team, a sled and what lies on it while its owner is not looking. Every question has a place of its own.</summary>
        IEnumerable<double> TestCases()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; var ba = sapi.World.BlockAccessor; int x0 = sp.X - 8, x1 = sp.X + 60, z0 = sp.Z + 16, z1 = sp.Z + 100;
            foreach (var w in EnsureChunks(x0, x1, 10, z0, z1)) yield return w; int ty = Math.Max(4, ba.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0))); BuildPad(x0, x1, ty, z0, z1, "game:snowblock"); yield return .2; int rock = Id("game:rock-granite"); double Lane(int n) => z0 + 8 + n * 12;
            int Lying(string item, Vec3d at, double far) => sapi.World.GetEntitiesAround(at, (float)far, 8, e => e is EntityItem i && i.Itemstack?.Collectible?.Code?.ToString() == item).Sum(e => ((EntityItem)e).Itemstack.StackSize);

            // it is hit while it stands in harness, and has to get its bite in. A bite takes half a second to a whole one.
            {
                var t = Team("bites", x0 + 10, ty, Lane(0), 2); sleds.CommandTeam(t.Sled.Id, pace: 0, braked: true); yield return 2; var wolf = t.Wolves[1]; var from = wolf.Pos.XYZ; var foe = SpawnAnimal("game:strawdummy", wolf.Pos.X, ty + 1.05, wolf.Pos.Z + 1.3); yield return .3; float whole = Hale(foe); double first = -1; int hits = 0; var beat = Feel(wolf); var ai = wolf.GetBehavior<EntityBehaviorTaskAI>(); float turns = ai.PathTraverser.curTurnRadPerSec; string did = "";
                for (double s = 0; s < 12; s += .1) { if (s >= hits * 2 && hits++ < 9) wolf.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, SourceEntity = foe, Type = EnumDamageType.BluntAttack, KnockbackStrength = 0 }, .1f); yield return .1; if (first < 0 && Hale(foe) < whole) first = s; foreach (var a in ai.TaskManager.ActiveTasksBySlot) if (a != null && !did.Contains(a.GetType().Name[6..])) did += " " + a.GetType().Name[6..]; }
                float bitten = whole - Hale(foe); double off = wolf.Pos.DistanceTo(from); Check("a team that stands in harness bites back, and stays in its place", bitten >= 8 && off < 2.5 && t.Team.Traces.Count == 2, $"{bitten:0.0} harm done, first after {first:0.0} s, the wolf {off:0.0} blocks from where it stood, {t.Team.Traces.Count} in the team; hit {hits} times, {beat.Beats} ticks, could turn {turns:0} before and {ai.PathTraverser.curTurnRadPerSec:0} now, did:{did}");

                // and the harness of one that dies
                var dies = t.Wolves[0]; var there = dies.Pos.XYZ; dies.Die(EnumDespawnReason.Death, new DamageSource { Source = EnumDamageSource.Unknown, Type = EnumDamageType.Injury }); yield return 1.5; int left = Lying("sledwerks:sledharness", there, 5);
                Check("the harness of a wolf that dies lies beside it, once", left == 1 && !SledTeamSystem.InSledHarness(dies) && t.Team.Traces.Count == 1, $"{left} on the ground, still wearing one {SledTeamSystem.InSledHarness(dies)}, {t.Team.Traces.Count} left in the team"); Despawn(new Entity[] { foe, wolf }); atlas.RemoveBody(t.Sled.Id);
            }

            // the game's five minutes in the dark, for a wild wolf, one in harness and a pup that has eaten once
            {
                // The boxes are built without working out the light anew, and what is inside is made dark by hand each time it is looked at. Worked out by the game it took longer than the check, or came in again from the ground, and started the five minutes anew
                var quiet = sapi.World.GetBlockAccessorBulkUpdate(true, false); void Box(int x, int z) { for (int dx = 0; dx < 4; dx++) for (int dz = 0; dz < 4; dz++) for (int y = 1; y <= 3; y++) if (dx is 0 or 3 || dz is 0 or 3 || y == 3) quiet.SetBlock(rock, new BlockPos(x + dx, ty + y, z + dz, 0)); quiet.Commit(); }
                void Darken(int x, int z) { for (int dx = 0; dx < 4; dx++) for (int dz = 0; dz < 4; dz++) for (int y = 0; y <= 3; y++) { var q = new BlockPos(x + dx, ty + y, z + dz, 0); if (ba.GetChunkAtBlockPos(q) is not { } chunk) continue; chunk.Unpack(); chunk.Lighting.SetSunlight((q.Y % 32 * 32 + q.Z % 32) * 32 + q.X % 32, 0); } }
                var all = new List<EntityAgent>(); int bz = (int)Lane(1); foreach (var (code, n) in new[] { ("adult", 0), ("adult", 1), ("baby", 2) }) { Box(x0 + 6 + n * 6, bz); all.Add(SpawnAnimal($"game:wolf-eurasian-{code}-male", x0 + 8 + n * 6, ty + 1.05, bz + 2, n == 1 ? 2 : 0)); }
                var keeper = Person("keeper", 995301); keeper.Slot.Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("game:redmeat-raw")), 1); bool worn = sleds.TryHarness(null, all[1], null), fed = sleds.FeedAnimal(keeper.Player, all[2], keeper.Slot);
                int Light(Entity e) => ba.GetLightLevel(e.Pos.AsBlockPos, EnumLightLevelType.MaxLight); void Night() { for (int k = 0; k < 3; k++) Darken(x0 + 6 + k * 6, bz); } for (double s = 0; s < 1; s += .1) { Night(); yield return .1; } string light = string.Join("/", all.Select(Light));
                string Says(Entity e) { var s = new System.Text.StringBuilder(); e.GetBehavior<EntityBehaviorDespawn>().GetInfoText(s); return s.ToString().Trim(); } string warned = string.Join("|", all.Select(e => Says(e) == "" ? "-" : "dark"));
                var beat = Feel(all[0]); var gone = all[0].GetBehavior<EntityBehaviorDespawn>(); string clock = ""; var home = all.Select(e => e.Pos.XYZ).ToArray(); int strayed = 0, lit = 0; foreach (var e in all) e.GetBehavior<EntityBehaviorDespawn>().DeathTime = 400;
                // All three are held in their boxes, and light that comes in all the same starts the five minutes again, for those that stay as for the one that goes
                for (double s = 0; s < 9 || s < 18 && all[0].Alive; s += .1) { Night(); for (int k = 0; k < 3; k++) if (all[k].Alive) { var e = all[k]; e.NearestPlayerDistance = 99; if (e.Pos.DistanceTo(home[k]) > .8) { strayed++; e.Pos.SetPos(home[k]); e.Pos.Motion.Set(0, 0, 0); } if (Light(e) >= 8) lit++; else if (e.GetBehavior<EntityBehaviorDespawn>() is { DeathTime: < 300 } again) again.DeathTime = 400; } if ((int)(s * 10 + .5) % 15 == 0) clock += FormattableString.Invariant($" {gone.DeathTime:0}/{Light(all[0])}") + (Light(all[0]) >= 8 ? FormattableString.Invariant($" at {all[0].Pos.X - home[0].X:0.0}/{all[0].Pos.Y - home[0].Y:0.0}/{all[0].Pos.Z - home[0].Z:0.0}") : ""); yield return .1; }
                Check("in the dark a wild wolf vanishes, one in harness and a pup fed by hand stay", worn && fed && !all[0].Alive && all[1].Alive && all[2].Alive && warned == "dark|-|-", $"light {light}; wild one there {all[0].Alive}, in harness {all[1].Alive}, fed pup {all[2].Alive}; the game warns of the dark at: {warned}; put back into a box {strayed} times, in the light {lit} times; the wild one had {beat.Beats} ticks, vanishes after {gone.DespawnSeconds:0} s in the dark, seconds and light:{clock}"); Despawn(all);
            }

            // a pup on the game's own rope grows up, and one that runs free
            {
                var free = SpawnAnimal("game:wolf-eurasian-baby-male", x0 + 62, ty + 1.05, Lane(1), 0); free.WatchedAttributes.SetInt(HandRearing.AttrMeals, 5); free.WatchedAttributes.SetBool(HandRearing.AttrTrusts, true); free.WatchedAttributes.GetTreeAttribute("grow").SetDouble("timeSpawned", sapi.World.Calendar.TotalHours - 400);
                var pup = SpawnAnimal("game:wolf-eurasian-baby-male", x0 + 40, ty + 1.05, Lane(1), 0); pup.WatchedAttributes.SetInt(HandRearing.AttrMeals, 5); pup.WatchedAttributes.SetBool(HandRearing.AttrTrusts, true); var post = new BlockPos(x0 + 42, ty + 1, (int)Lane(1), 0); ba.SetBlock(Id("game:woodenfence-oak-empty-free"), post);
                var knots = sapi.ModLoader.GetModSystem<ClothManager>(); var lead = ClothSystem.CreateRope(sapi, knots, post.ToVec3d().Add(.5, 1, .5), pup.Pos.XYZ.Add(0, .5, 0), null); knots.RegisterCloth(lead); lead.FirstPoint.PinTo(post, new Vec3f(.5f, 1, .5f)); pup.GetBehavior<EntityBehaviorRopeTieable>().Attach(lead, lead.LastPoint); yield return .5; bool tied = lead.LastPoint.PinnedToEntity == pup;
                pup.WatchedAttributes.GetTreeAttribute("grow").SetDouble("timeSpawned", sapi.World.Calendar.TotalHours - 400); for (double s = 0; s < 8 && (pup.Alive || free.Alive); s += .1) yield return .1; yield return 2;
                var grown = sapi.World.GetEntitiesAround(post.ToVec3d(), 10, 6, e => e.Code.Path.Contains("wolf") && e.Code.Path.Contains("adult") && HandRearing.Trusts(e)).FirstOrDefault(); int its = grown?.GetBehavior<EntityBehaviorRopeTieable>()?.ClothIds?.value.Count(i => i == lead.ClothId) ?? 0; bool held = grown != null && lead.LastPoint.PinnedToEntity == grown, post2 = lead.FirstPoint.Pinned; float stays = grown?.GetBehavior<EntityBehaviorDespawn>()?.DespawnSeconds ?? 0;
                Check("a pup on a rope is still on it when it is a wolf", tied && !pup.Alive && held && post2 && its == 1 && stays > 1e6, $"tied as a pup {tied}, grown up {!pup.Alive && grown != null}, the rope holds the wolf {held} and the post {post2}, it knows {its} rope, and does not vanish in the dark {stays > 1e6}");
                var loose = sapi.World.GetEntitiesAround(free.Pos.XYZ, 9, 6, e => e != grown && e.Code.Path.Contains("wolf") && e.Code.Path.Contains("adult") && e.Alive).ToArray(); var dark = loose.FirstOrDefault()?.GetBehavior<EntityBehaviorDespawn>(); var line = new System.Text.StringBuilder(); dark?.GetInfoText(line);
                Check("a pup raised by hand becomes one tame wolf that stays", !free.Alive && loose.Length == 1 && HandRearing.Trusts(loose[0]) && dark?.DespawnSeconds > 1e6 && line.Length == 0, $"the pup is gone {!free.Alive}, wolves in its place {loose.Length}, trusts people {loose.Length > 0 && HandRearing.Trusts(loose[0])}, stays in the dark {dark?.DespawnSeconds > 1e6}, warned of it {line.Length > 0}"); foreach (var e in loose) e.Die(EnumDespawnReason.Removed);
                lead.FirstPoint.UnPin(); lead.LastPoint.UnPin(); knots.UnregisterCloth(lead.ClothId); if (grown != null) grown.Die(EnumDespawnReason.Removed); Despawn(new[] { pup, free });
            }

            // whose sled is it? First on open land, then in a yard that somebody owns
            {
                int sx = x0 + 10, sz = (int)Lane(3), y = ty + 1; foreach (var (code, dx, dy) in new[] { ("sledhandlebar-low-east", 0, 0), ("sledbed-iron-bed-east", 1, 0), ("sledbed-iron-bow-east", 2, 0), ("sledbag-back-on-east", 1, 1) }) ba.SetBlock(Id("sledwerks:" + code), new BlockPos(sx + dx, y + dy, sz, 0));
                Somebody guest = Person("guest", 995302), landlord = Person("landlord", 995303), thief = Person("thief", 995304), friend = Person("friend", 995305); bool ready = sleds.LaunchSled(guest.Player, new BlockPos(sx, y, sz, 0), out var sled); yield return .5; if (!ready) { Check("a small sled is readied", false, "no sled"); yield break; }
                BlockPos At(string what) => sled.GetBlockPositions().First(c => sled.GetBlockCode(c.X, c.Y, c.Z).StartsWith("sledwerks:" + what)).Copy(); var bar = At("sledhandlebar"); var bag = At("sledbag"); foreach (var p in new[] { guest, landlord, thief, friend }) p.Body.Pos.SetPos(sled.LocalToWorld(new Vec3d(bar.X + .4, bar.Y + .24, bar.Z + .5)));
                void Grip(Somebody p, bool sneak = false) => sleds.UseHandlebarAboard(p.Player, sled, bar, sneak); string Drives() => sleds.GetTeam(sled.Id)?.DriverUid; bool Bag(Somebody p) => SledModSystem.MayUse(sapi.World, p.Player, atlas.LivePos(sled.Id, bag.X, bag.Y, bag.Z)); void Let(Somebody p) => sleds.HandleInput(p.Player, new SledInputPacket { LetGo = true });

                Grip(guest); bool took = Drives() == guest.Player.PlayerUID; Grip(thief, true); yield return .3; bool whole = atlas.GetBody(sled.Id) != null && Drives() == guest.Player.PlayerUID && thief.Told.Contains("sledwerks-sled-taken"); Let(guest); bool open = Bag(thief) && Bag(landlord);
                Check("nobody turns a sled into blocks under whoever drives it", took && whole, $"driver {took}, the sled is still there and driven {whole}"); // whoever has borrowed it drives it with a wolf of their own: the bar of an empty sled makes nobody its driver
                var loan = SpawnAnimal("game:wolf-eurasian-adult-male", sx + 5, y + .05, sz + .5, 2); sleds.TryHarness(friend.Player, loan, null); var rein = sleds.HitchGangline(friend.Player, loan, sled, null); Grip(friend); bool lent = rein != null && Drives() == friend.Player.PlayerUID && sled.Tags.GetValueOrDefault(SledTeamSystem.DrivenByTag) == friend.Player.PlayerUID; Let(friend); if (rein != null) atlas.RemoveRope(rein.Id); Despawn(new[] { loan });

                var claim = new LandClaim { OwnedByPlayerUid = landlord.Player.PlayerUID, LastKnownOwnerName = "landlord", ProtectionLevel = 1 }; claim.AddArea(new Cuboidi(sx - 8, 0, sz - 5, sx + 14, 255, sz + 5)); sapi.World.Claims.Add(claim); bool shut, back, theirs, no;
                try { shut = !Bag(thief); Grip(thief); no = Drives() == null; Grip(thief, true); no &= atlas.GetBody(sled.Id) != null; back = Bag(guest) && Bag(friend); Grip(guest); back &= Drives() == guest.Player.PlayerUID; Let(guest); theirs = Bag(landlord); Grip(landlord); theirs &= Drives() == landlord.Player.PlayerUID; Let(landlord); }
                finally { sapi.World.Claims.Remove(claim); }
                Check("on claimed land a readied sled is open to those who live there, who readied it and who drove it last, and to nobody else", open && lent && shut && no && back && theirs, $"open land: everybody {open}, a friend drives {lent}; claimed: bags shut for a stranger {shut}, bar too {no}, whoever readied it gets it back {back}, the landlord may {theirs}");

                // a container that could not be made aboard: its contents are only kept
                var live = atlas.LivePos(sled.Id, bag.X, bag.Y, bag.Z); var box = ba.GetBlockEntity(live) as BlockEntityContainer; box.Inventory[0].Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("game:ingot-iron")), 16); box.MarkDirty(true); byte[] inside = sled.GetBlockEntityData(bag.X, bag.Y, bag.Z); ba.RemoveBlockEntity(live); sled.SetBlockEntityData(bag.X, bag.Y, bag.Z, inside);
                const BindingFlags In = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance; var hold = typeof(SledTeamSystem).GetField("bags", In).GetValue(sleds); object[] load = { sled.Id, null }; var loads = hold.GetType().GetField("loads", In).GetValue(hold); loads.GetType().GetMethod("TryGetValue").Invoke(loads, load); var one = load[1] == null ? null : ((System.Collections.IList)load[1].GetType().GetField("Bags", In).GetValue(load[1]))[0]; bool empty = ba.GetBlockEntity(live) == null, kept = sled.GetBlockEntityData(bag.X, bag.Y, bag.Z) != null;
                bool fell = one != null && (bool)hold.GetType().GetMethod("Fall", In).Invoke(hold, new[] { sled, one }); int ingots = -1; ba.WalkBlocks(new BlockPos(sx - 6, ty, sz - 6, 0), new BlockPos(sx + 10, ty + 4, sz + 6, 0), (b, x, yy, z) => { if (b.Code?.Path.StartsWith("sledbag-back-lying") == true && ba.GetBlockEntity(new BlockPos(x, yy, z, 0)) is BlockEntityContainer c) ingots = c.Inventory.Sum(q => q.StackSize); });
                Check("a bag whose container is missing aboard falls down with what was kept for it", empty && kept && fell && ingots == 16, $"container gone {empty}, contents kept {kept}, fell {fell}, {ingots} of 16 ingots in it"); atlas.RemoveBody(sled.Id);
            }

            // the line of a snow hook snaps
            {
                var t = Team("snaps", x0 + 14, ty, Lane(5), 2); yield return .3; var ground = new BlockPos(x0 + 9, ty, (int)Math.Floor(t.Sled.Position.Z), 0); var line = sleds.StakeSnowHook(null, null, ground, explicitBody: t.Sled); yield return .5; bool set = line != null && t.Team.SnowHooked; var parts = line == null ? null : atlas.PartRope(line.Id, line.Length / 2); yield return 2;
                int near = Lying("sledwerks:snowhook", ground.ToVec3d().Add(.5, 1, .5), 2), hooks = Lying("sledwerks:snowhook", ground.ToVec3d(), 20), lines = atlas.Ropes.Count(r => r.Spec?.Kind == SledTeamSystem.SnowHookKind);
                Check("a snow hook whose line snaps is one hook, and lies where it was staked", set && parts != null && hooks == 1 && near == 1 && lines == 0 && !t.Team.SnowHooked, $"staked {set}, snapped {parts != null}, {hooks} hooks on the ground, {near} of them at its place, {lines} pieces of line left, still hooked {t.Team.SnowHooked}"); Despawn(t.Wolves);
            }

            // whose harness it is, on open land where no claim helps
            {
                var sled = MakeSled("whose", new Vec3d(x0 + 14, ty + 2, Lane(6))); var wolf = SpawnAnimal("game:wolf-eurasian-adult-male", x0 + 19, ty + 1.05, Lane(6), 2); yield return .3;
                var own = Person("whose-owner", 995401); var other = Person("whose-stranger", 995402); var w = wolf.WatchedAttributes; var bridle = Bridle;
                bool Worn() => w.GetBool(SledTeamSystem.AttrHarnessed);
                bool On(Somebody p) => sleds.TryHarness(p.Player, wolf, null);
                bool Off(Somebody p) { foreach (var s in p.Bar) s.Itemstack = null; return sleds.Unharness(p.Player, wolf); }
                string Got(Somebody p) => p.Bar.FirstOrDefault(s => !s.Empty)?.Itemstack.Collectible.Code.ToString() ?? "nothing";
                void Again(Somebody p, int group = 0) { if (Worn()) sleds.Unharness(null, wolf); p.Group = group; On(p); }

                Again(own); bool taken = Off(other), carted = sleds.HitchGangline(other.Player, wolf, sled, bridle) != null; int told = other.Told.Count(c => c == "sledwerks-harness-not-yours");
                bool hitched = sleds.HitchGangline(own.Player, wolf, sled, bridle) != null, loosed = sleds.UnhitchGangline(other.Player, wolf), let = sleds.UnhitchGangline(own.Player, wolf), mine = Off(own);
                Check("a stranger neither takes a harness off nor hitches the wolf nor lets it go, whoever put it on does all three", !taken && !carted && told == 2 && hitched && !loosed && let && mine && Got(own) == "sledwerks:sledharness" && !w.HasAttribute("atlasHarnessGroups"), $"stranger: takes it off {taken}, hitches {carted}, lets go {loosed}, told {told} times. Owner: hitches {hitched}, lets go {let}, takes it off {mine} and gets {Got(own)}");

                Again(own, 7); other.Group = 9; bool wrong = Off(other); other.Group = 7; bool friend = Off(other);
                // before the owner has a record on this server, nobody can say that they are gone
                other.Group = 0; Again(own); bool unknown = Off(other);
                var record = (IServerPlayerData)sapi.PlayerData.GetType().GetMethod("GetOrCreateServerPlayerData").Invoke(sapi.PlayerData, new object[] { own.Player.PlayerUID, "whose-owner" });
                void Seen(double daysAgo) { var at = DateTime.UtcNow.AddDays(-daysAgo); record.LastJoinDate = at.ToShortDateString() + " " + at.ToShortTimeString(); }          // the way the game writes it
                void Joined(bool yes) { if (yes) record.PlayerGroupMemberships[7] = new PlayerGroupMembership { GroupUid = 7, Level = EnumPlayerGroupMemberShip.Member }; else record.PlayerGroupMemberships.Remove(7); }
                Seen(1); Again(own); Joined(true); other.Group = 9; bool lateWrong = Off(other); other.Group = 7; bool late = Off(other); Again(own, 7); Joined(false); bool gone = Off(other);
                Again(own); w.RemoveAttribute("atlasHarnessGroups"); Joined(true); other.Group = 9; bool oldWrong = Off(other); other.Group = 7; bool oldFriend = Off(other); Joined(false); other.Group = 0;
                Check("somebody of the same group takes a harness off, also one from before groups were written down", !wrong && friend && !oldWrong && oldFriend, $"another group {wrong}, the same {friend}; without the note: another group {oldWrong}, the same {oldFriend}");
                Check("groups count as they are now: whoever puts a harness on and joins later has friends, and whoever leaves has none", !lateWrong && late && !gone, $"joined later: another group {lateWrong}, the same {late}; left since then {gone}");

                void Belongs(string uid) { if (uid == null) w.RemoveAttribute("ownedby"); else { var tree = new Vintagestory.API.Datastructures.TreeAttribute(); tree.SetString("uid", uid); w["ownedby"] = tree; } }
                Again(own); Seen(29); bool lately = Off(other); Seen(31); Belongs("somebody-else"); bool owned = Off(other); Belongs(null); bool forgotten = Off(other);
                Check("a harness is anybody's when whoever put it on has not been here for a month, but not on an animal that has an owner", !unknown && !lately && !owned && forgotten, $"never seen {unknown}, 29 days {lately}, 31 days {forgotten}, 31 days on somebody's animal {owned}");

                Seen(0); Again(other); Belongs(own.Player.PlayerUID); bool ownersWord = Off(own), strangers = On(other); Belongs(null);
                Check("the owner of an animal takes off a stranger's harness, and a stranger puts none on it", ownersWord && !strangers && other.Told.Contains("sledwerks-animal-not-yours"), $"owner takes it off {ownersWord}, stranger puts one on {strangers}");

                // any item that is there and not ours stands for the harness of another mod, and one that is not there for a mod that is gone
                Again(own); w.SetString(SledTeamSystem.AttrHarnessItem, "game:stick"); bool foreign = Off(own), still = Worn() && w.GetString(SledTeamSystem.AttrHarnessItem) == "game:stick"; w.SetString(SledTeamSystem.AttrHarnessItem, "amodthatisgone:harness"); bool goneStranger = Off(other), goneOwner = Off(own);
                Check("a harness of another mod stays on, and one whose mod is gone comes off", !foreign && still && !goneStranger && goneOwner && Got(own) == "sledwerks:sledharness", $"of another mod: comes off {foreign}, unchanged {still}. Of a mod that is gone: for a stranger {goneStranger}, for whoever put it on {goneOwner}, who gets {Got(own)}");

                // in a town that is somebody else's: whoever drives through sees to their own animals before their own sled, and to nothing else
                void Readied(Somebody p) => sled.SetTag(SledTeamSystem.ReadiedByTag, p?.Player.PlayerUID);
                Again(own, 7); Joined(true); other.Group = 7; var town = new LandClaim { OwnedByPlayerUid = "somebody-else", LastKnownOwnerName = "town", ProtectionLevel = 1 }; town.AddArea(new Cuboidi(x0 + 4, 0, (int)Lane(6) - 8, x0 + 34, 255, (int)Lane(6) + 8)); sapi.World.Claims.Add(town); bool guestOff, guestHitch, townsSled, ownHitch, ownLet, ownOff;
                try
                {
                    Readied(own); guestOff = Off(other); guestHitch = sleds.HitchGangline(other.Player, wolf, sled, bridle) != null; Readied(null); townsSled = sleds.HitchGangline(own.Player, wolf, sled, bridle) != null;
                    Readied(own); ownHitch = sleds.HitchGangline(own.Player, wolf, sled, bridle) != null; ownLet = sleds.UnhitchGangline(own.Player, wolf); ownOff = Off(own);
                }
                finally { sapi.World.Claims.Remove(town); Readied(null); }
                Again(own, 7); bool openLand = Off(other); Joined(false); other.Group = 0;
                Check("in somebody else's town a guest hitches, lets go and unharnesses their own animal before their own sled, and nobody else does", ownHitch && ownLet && ownOff && !townsSled && !guestOff && !guestHitch && openLand, $"own: hitches {ownHitch}, lets go {ownLet}, takes it off {ownOff}, hitches it to a sled of the town {townsSled}. A friend there: takes it off {guestOff}, hitches it {guestHitch}, and on open land takes it off {openLand}");

                // the same at the bar, and for whoever hitches one more to a team that is already there
                var cell = Bar; var second = SpawnAnimal("game:wolf-eurasian-adult-male", x0 + 19, ty + 1.05, Lane(6) + 1.5, 2);
                bool Drives(Somebody p)
                {
                    p.Body.Pos.SetPos(sled.LocalToWorld(AtBar)); sleds.UseHandlebarAboard(p.Player, sled, cell, false); bool has = sleds.GetTeam(sled.Id)?.DriverUid == p.Player.PlayerUID;
                    if (has) sleds.UseHandlebarAboard(p.Player, sled, cell, false); return has;
                }
                void Clear() { sleds.UnhitchGangline(null, wolf); sleds.UnhitchGangline(null, second); if (second.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed)) sleds.Unharness(null, second); }
                Seen(0); other.Group = 0; other.Told.Clear(); Again(own); bool empty = Drives(other); sleds.HitchGangline(own.Player, wolf, sled, bridle); bool drives = Drives(other); int toldBar = other.Told.Count(c => c == "sledwerks-team-not-yours");
                sleds.TryHarness(other.Player, second, null); bool joins = sleds.HitchGangline(other.Player, second, sled, bridle) != null; bool ownDrives = Drives(own) && Drives(own);
                Check("a stranger drives an empty sled, but not somebody else's team, and hitches no wolf into it", empty && !drives && !joins && toldBar == 1 && other.Told.Count(c => c == "sledwerks-team-not-yours") == 2 && ownDrives, $"stranger: takes the bar without a team {empty}, with one {drives}, hitches a wolf of their own to it {joins}. Whoever put the harness on takes the bar, lets go and takes it again {ownDrives}");
                Clear(); Again(own, 7); Joined(true); sleds.HitchGangline(own.Player, wolf, sled, bridle); other.Group = 7; sleds.TryHarness(other.Player, second, null); bool together = sleds.HitchGangline(other.Player, second, sled, bridle) != null && sleds.GetTeam(sled.Id)?.Traces.Count == 2, both = Drives(other) && Drives(own);
                Check("two of one group hitch their wolves to one sled, and both drive it", together && both, $"hitched together {together}, both take the bar {both}"); Clear();

                // the same with coils of rope, as everybody hitches now. RopeWerks ties them, and only here they get a place in the team
                IRope Tied(EntityAgent q) { var r = Coil(q, sled, 0, 1); r.Note = ""; Refresh(); return r; } bool Before(IRope r) => r.B.Tie == RopeTie.Body && r.Note.StartsWith("gang:"); int Pull() => sleds.GetTeam(sled.Id)?.Traces.Count ?? 0;
                Joined(false); other.Group = 0; Again(own); sleds.TryHarness(other.Player, second, null); var first = Tied(wolf); var strange = Tied(second); bool refused = Before(first) && strange.B.Tie == RopeTie.Loose && Pull() == 1, mineStill = Drives(own) && !Drives(other); atlas.RemoveRope(strange.Id);
                sleds.Unharness(null, second); own.Group = other.Group = 7; sleds.TryHarness(other.Player, second, null); Joined(true); var friendly = Tied(second); bool taken2 = Before(friendly) && Pull() == 2, bothDrive = Drives(own) && Drives(other);
                Check("a stranger's wolf on a coil gets no place in somebody's team, a friend's does", refused && mineStill && taken2 && bothDrive, $"stranger's: refused {refused}, the owner drives on {mineStill}. Friend's: has a place {taken2}, both drive {bothDrive}"); atlas.RemoveRope(first.Id); atlas.RemoveRope(friendly.Id); Clear();
                // the driver who is there already, a second coil on one wolf, and several ropes at once
                Joined(false); other.Group = 0; Again(own); sleds.TryHarness(other.Player, second, null); other.Body.Pos.SetPos(sled.LocalToWorld(AtBar)); sleds.UseHandlebarAboard(other.Player, sled, cell, false); bool holds = sleds.GetTeam(sled.Id)?.DriverUid == other.Player.PlayerUID;
                var foreignOne = Tied(wolf); bool keptOut = foreignOne.B.Tie == RopeTie.Loose && Pull() == 0; atlas.RemoveRope(foreignOne.Id); var theirs = Tied(second); bool letIn = Before(theirs) && Pull() == 1; sleds.UseHandlebarAboard(other.Player, sled, cell, false); atlas.RemoveRope(theirs.Id); Refresh();
                Check("whoever holds the bar gets no stranger's wolf before the sled, but their own", holds && keptOut && letIn, $"has the bar {holds}, the stranger's wolf stays out {keptOut}, their own gets a place {letIn}");
                {
                    var next = MakeSled("next", sled.Position.AddCopy(0, 1, 6)); var one = Tied(wolf); var two = Coil(wolf, next, 0, 1); two.Note = ""; Refresh(); bool once = Before(one) && !Before(two) && Pull() == 1 && (sleds.GetTeam(next.Id)?.Traces.Count ?? 0) == 0; atlas.RemoveRope(one.Id); Refresh(); bool then = Before(two) && Pull() == 0 && sleds.GetTeam(next.Id)?.Traces.Count == 1;
                    Check("a wolf on two coils has one place, and the other one when the first rope is gone", once && then, $"one place {once}, then the other {then}"); atlas.RemoveRope(two.Id); atlas.RemoveBody(next.Id); Refresh();
                }
                Readied(own); int mineFirst = 0; for (int k = 0; k < 8; k++) { var s = Coil(second, sled, 0, 1); var m = Coil(wolf, sled, 0, -1); s.Note = m.Note = ""; Refresh(); if (Before(m) && s.B.Tie == RopeTie.Loose && Pull() == 1) mineFirst++; atlas.RemoveRope(s.Id); atlas.RemoveRope(m.Id); Refresh(); } Readied(null);
                Check("of ropes that come all at once, those of whoever readied the sled go first", mineFirst == 8, $"{mineFirst} of 8 times");
                foreach (var q in new[] { wolf, second }) q.WatchedAttributes.GetOrAddTreeAttribute("ownedby").SetString("uid", "one-master"); var m1 = Tied(wolf); var m2 = Tied(second); bool sameMaster = Before(m1) && Before(m2) && Pull() == 2; second.WatchedAttributes.GetTreeAttribute("ownedby").SetString("uid", "another"); atlas.RemoveRope(m2.Id); Refresh(); m2 = Tied(second); bool twoMasters = m2.B.Tie == RopeTie.Loose && Pull() == 1; foreach (var q in new[] { wolf, second }) q.WatchedAttributes.RemoveAttribute("ownedby");
                Check("two animals of one owner go before one sled, whoever harnessed them, those of two owners do not", sameMaster && twoMasters, $"one owner {sameMaster}, two owners kept apart {twoMasters}"); atlas.RemoveRope(m1.Id); atlas.RemoveRope(m2.Id); Clear();
                // a group that anybody can join makes no friends, for as long as it is open
                void Policy(string how) { if (how == null) sapi.Groups.PlayerGroupsById.Remove(7); else sapi.Groups.PlayerGroupsById[7] = new PlayerGroup { Uid = 7, Name = "seven", JoinPolicy = how }; }
                bool Pair() { Again(own, 7); sleds.TryHarness(other.Player, second, null); var p1 = Tied(wolf); var p2 = Tied(second); bool two = Before(p1) && Before(p2) && Pull() == 2; atlas.RemoveRope(p1.Id); atlas.RemoveRope(p2.Id); Clear(); return two; }
                other.Group = 7; Joined(true); var offs = new List<bool>(); var pairs = new List<bool>(); foreach (var how in new[] { "inviteonly", "everyone", "inviteonly" }) { Policy(how); Again(own, 7); offs.Add(Off(other)); pairs.Add(Pair()); } Policy(null); Joined(false); other.Group = 0;
                Check("a group that anybody can join makes no friends, and does again when it is closed", offs.SequenceEqual(new[] { true, false, true }) && pairs.SequenceEqual(new[] { true, false, true }), $"by invitation, open, by invitation again: a friend takes the harness off {string.Join("/", offs)}, their wolves go before one sled {string.Join("/", pairs)}");

                // whoever takes the bar of an empty sled that somebody else readied is not its last driver, or they would have a say over the team that comes before it later. With a team, or when nobody readied it, they are
                string Last() => sled.Tags.GetValueOrDefault(SledTeamSystem.DrivenByTag); string own1 = own.Player.PlayerUID, other1 = other.Player.PlayerUID; void Forget(Somebody readied) { Readied(readied); sled.SetTag(SledTeamSystem.DrivenByTag, null); }
                Clear(); Refresh(); Forget(own); bool touched = Drives(other); string afterTouch = Last(); Again(own); var line = Tied(wolf); bool ownTeam = Drives(own); string afterTeam = Last(); atlas.RemoveRope(line.Id); Refresh();
                Forget(other); own.Body.Pos.SetPos(sled.LocalToWorld(AtBar)); sleds.UseHandlebarAboard(own.Player, sled, cell, false); string before1 = Last(); line = Tied(wolf); string hitchedLater = Last(); sleds.UseHandlebarAboard(own.Player, sled, cell, false); atlas.RemoveRope(line.Id); Refresh(); Forget(null); bool nobodys = Drives(other); string afterNobodys = Last(); Forget(null); Clear();
                Check("whoever takes the bar of an empty sled of somebody else's is not its last driver, with a team they are", touched && afterTouch == null && ownTeam && afterTeam == own1 && before1 == null && hitchedLater == own1 && nobodys && afterNobodys == other1, $"empty: took the bar {touched}, noted {afterTouch != null}. With a team: took it {ownTeam}, noted {afterTeam == own1}. Bar first and hitched then: noted before {before1 != null}, after {hitchedLater == own1}. Readied by nobody: took it {nobodys}, noted {afterNobodys == other1}");

                // parking asks whose team it is, or a stranger would be the one who readied the sled two clicks later. An empty sled and one that they readied themselves they do park
                var spare = MakeSled("spare", sled.Position.AddCopy(0, .6, 6)); sleds.UnhitchGangline(null, wolf); Again(own); var lead = Tied(wolf); Readied(null); sled.SetTag(SledTeamSystem.DrivenByTag, null); yield return 1.5; other.Told.Clear(); bool stands = sled.OnGround && spare.OnGround;
                bool strangerParks = sleds.ParkSled(other.Player, sled), leadStays = atlas.GetBody(sled.Id) != null && Before(lead) && Pull() == 1; int toldPark = other.Told.Count(c => c == "sledwerks-team-not-yours"); var spots = new[] { sled.Position.AsBlockPos, spare.Position.AsBlockPos }; bool emptyParks = sleds.ParkSled(other.Player, spare);
                bool there = atlas.GetBody(sled.Id) != null; if (there) Readied(other); bool ownSled = there && sleds.ParkSled(other.Player, sled) && atlas.GetBody(sled.Id) == null;
                // it stands ashore now, with the wolf still on its rope. Readying it asks the same
                BlockPos stern = null; sapi.World.BlockAccessor.WalkBlocks(spots[0].AddCopy(-3, -2, -2), spots[0].AddCopy(3, 2, 2), (b, x, y, z) => { if (stern == null && b is BlockSledHandlebar) stern = new BlockPos(x, y, z, 0); }); var post = atlas.GetRope(lead.Id); bool ashore = stern != null && post != null && (post.A.Tie == RopeTie.World || post.B.Tie == RopeTie.World);
                other.Told.Clear(); bool strangerReadies = ashore && sleds.LaunchSled(other.Player, stern, out _); int toldReady = other.Told.Count(c => c == "sledwerks-team-not-yours"); ISubGridBody again = null; bool ownReadies = ashore && sleds.LaunchSled(own.Player, stern, out again) && again.Tags.GetValueOrDefault(SledTeamSystem.ReadiedByTag) == own1 && sleds.GetTeam(again.Id)?.Traces.Count == 1;
                Check("a stranger does not ready a parked sled with somebody else's wolf on its rope, and whoever the wolf belongs to does", ashore && !strangerReadies && toldReady == 1 && ownReadies, $"parked with the wolf still tied {ashore}. Stranger: readied {strangerReadies}, told {toldReady} times. Its owner: readied, with the wolf in the team {ownReadies}");
                if (again != null) atlas.RemoveBody(again.Id); if (atlas.GetRope(lead.Id) != null) atlas.RemoveRope(lead.Id);
                Check("a stranger parks no sled with somebody else's team before it, but an empty one, and their own with a stranger's wolf", stands && !strangerParks && leadStays && toldPark == 1 && emptyParks && ownSled, $"both on the ground {stands}. With a team: parked {strangerParks}, told {toldPark} times, the wolf still before it {leadStays}. Empty: parked {emptyParks}. Readied by themselves, with a stranger's wolf: parked {ownSled}");
                foreach (var spot in spots) sapi.World.BlockAccessor.WalkBlocks(spot.AddCopy(-4, -2, -4), spot.AddCopy(4, 3, 4), (b, x, y, z) => { if (b.Code?.Domain == "sledwerks") sapi.World.BlockAccessor.SetBlock(0, new BlockPos(x, y, z, 0)); });
                Despawn(new[] { wolf, second });
            }

            // aboard something that sails away a sled is not parked, or it would stay behind in the air. When the same one stands on the ground, it is
            {
                double rx = x0 + 24, rz = Lane(6) - 3; var raft = atlas.CreateBody("raft", new Vec3d(rx, ty + 1, rz)); for (int x = 0; x < 8; x++) for (int z = 0; z < 6; z++) raft.SetBlock(x, 0, z, "game:planks-oak-we"); var mid = raft.LocalCenterOfMass; raft.SetPose(new Vec3d(rx + mid.X, ty + 1.02 + mid.Y, rz + mid.Z), new AtlasQuatD(0, 0, 0, 1));
                var ferry = MakeSled("ferry", new Vec3d(rx + 4, ty + 3.1, rz + 3)); var man = Person("ferryman", 995403); yield return 1.5; bool aboard = ferry.OnGround && ferry.Position.Y > ty + 2 && ferry.Position.Y < ty + 3;
                bool parkedAboard = sleds.ParkSled(man.Player, ferry), stays = atlas.GetBody(ferry.Id) != null; int toldLand = man.Told.Count(c => c == "sledwerks-sled-land-first"); atlas.RemoveBody(raft.Id); yield return 1.5; bool down = stays && ferry.OnGround && ferry.Position.Y < ty + 2, parkedAshore = down && sleds.ParkSled(man.Player, ferry) && atlas.GetBody(ferry.Id) == null;
                Check("a sled is not parked on the deck of something that can sail away, and on the ground it is", aboard && !parkedAboard && stays && toldLand == 1 && parkedAshore, $"stood on the deck {aboard}: parked {parkedAboard}, told {toldLand} times. Down on the ground {down}: parked {parkedAshore}");
                sapi.World.BlockAccessor.WalkBlocks(new BlockPos((int)rx - 2, ty, (int)rz - 2, 0), new BlockPos((int)rx + 10, ty + 5, (int)rz + 8, 0), (b, x, y, z) => { if (b.Code?.Domain == "sledwerks") sapi.World.BlockAccessor.SetBlock(0, new BlockPos(x, y, z, 0)); });
            }

            // a rope that breaks while they pull: whoever drives is told once, that wolf is out of the team and the other one pulls on. When a rope is untied nobody is told
            {
                ClearWorld(); yield return .3; var t = Team("parts", x0 + 8, ty, Lane(2), 5, kg: 250); var man = Person("teamster", 995404); yield return 1; void On() => man.Body.Pos.SetPos(t.Sled.LocalToWorld(AtBar)); int Heard() => man.Told.Count(c => c == "sledwerks-trace-broke");
                On(); sleds.UseHandlebarAboard(man.Player, t.Sled, Bar, false); bool drives = t.Team.DriverUid == man.Player.PlayerUID; int before = t.Team.Traces.Count; atlas.GetRope(t.Team.Traces.First(l => l.EntityId == t.Wolves[0].EntityId).RopeId).Spec.Breaks = 40; for (int k = 0; k < 2; k++) sleds.HandleInput(man.Player, new SledInputPacket { PaceStep = 1 });
                double broke = -1; for (double s = 0; s < 6; s += .1) { On(); yield return .1; if (broke < 0 && t.Team.Traces.Count == 1) broke = s; } int heard = Heard(), left = t.Team.Traces.Count; double speed = Along(t.Sled); bool other = left == 1 && t.Team.Traces[0].EntityId == t.Wolves[1].EntityId;
                if (other) { var link = t.Team.Traces[0]; atlas.TieRope(link.RopeId, !link.EntityIsA, RopeEnd.Loose()); } for (double s = 0; s < 1; s += .1) { On(); yield return .1; } int after = Heard(), none = t.Team.Traces.Count;
                Check("the driver is told when the rope of a wolf breaks, and not when one is untied", drives && before == 2 && broke >= 0 && heard == 1 && other && speed > .5 && none == 0 && after == 1, $"drives {drives}, {before} in the team, one rope broke after {broke:0.0} s, told {heard} times, {left} left and it is the other one {other}, which pulls on at {speed:0.0} blocks/s. Untied: {none} left, told {after} times in all");
            }

            // #22: on claimed land a stranger cannot break or open a readied sled's bags/beds, owner and private group can, dynamic hitch/unhitch + group leave + open-policy toggle update atlasClaimGroups live, legacy sleds backfill on load, and atlasWhole=0 keeps impact breakage intact
            {
                ClearWorld(); yield return .3;
                int sx = x0 + 10, sz = (int)Lane(2);
                var own = Person("claim-owner", 995405); own.Group = 7; own.ExtraGroups = new[] { 8 };
                var friend7 = Person("claim-friend7", 995406); friend7.Group = 7;
                var friend8 = Person("claim-friend8", 995408); friend8.Group = 8;
                var wolfOwner = Person("claim-wolfowner", 995409); wolfOwner.Group = 7;
                var stranger = Person("claim-stranger", 995407); stranger.Group = 9;
                var getData = sapi.PlayerData.GetType().GetMethod("GetOrCreateServerPlayerData");
                var ownData = (IServerPlayerData)getData.Invoke(sapi.PlayerData, new object[] { own.Player.PlayerUID, "claim-owner" });
                var wolfOwnerData = (IServerPlayerData)getData.Invoke(sapi.PlayerData, new object[] { wolfOwner.Player.PlayerUID, "claim-wolfowner" });
                void SetDataGroups(IServerPlayerData data, params int[] gids)
                {
                    data.PlayerGroupMemberships.Clear();
                    foreach (int gid in gids) data.PlayerGroupMemberships[gid] = new PlayerGroupMembership { GroupUid = gid, Level = EnumPlayerGroupMemberShip.Member };
                }
                SetDataGroups(ownData, 7, 8);
                SetDataGroups(wolfOwnerData, 7);
                var priv7 = new PlayerGroup { Uid = 7, Name = "priv-7", JoinPolicy = "inviteonly" };
                var priv8 = new PlayerGroup { Uid = 8, Name = "priv-8", JoinPolicy = "inviteonly" };
                var openGroup = new PlayerGroup { Uid = 99, Name = "public-open", JoinPolicy = "everyone" };
                sapi.Groups.PlayerGroupsById[7] = priv7;
                sapi.Groups.PlayerGroupsById[8] = priv8;
                sapi.Groups.PlayerGroupsById[99] = openGroup;
                var claim = new LandClaim { OwnedByPlayerUid = own.Player.PlayerUID, LastKnownOwnerName = "claim-owner", ProtectionLevel = 1 };
                claim.AddArea(new Cuboidi(sx - 6, 0, sz - 6, sx + 16, 255, sz + 18));
                sapi.World.Claims.Add(claim);
                ISubGridBody claimed = null, openSled = null, legacy = null;
                EntityAgent wolf = null;
                IRope hitchRope = null;
                try
                {
                    ba.SetBlock(Id("sledwerks:sledhandlebar-low-east"), new BlockPos(sx, ty + 1, sz, 0));
                    ba.SetBlock(Id("sledwerks:sledbed-iron-bed-east"), new BlockPos(sx + 1, ty + 1, sz, 0));
                    ba.SetBlock(Id("sledwerks:sledbed-iron-bow-east"), new BlockPos(sx + 2, ty + 1, sz, 0));
                    ba.SetBlock(Id("sledwerks:sledbag-back-on-east"), new BlockPos(sx + 1, ty + 2, sz, 0));
                    bool ok1 = sleds.LaunchSled(own.Player, new BlockPos(sx, ty + 1, sz, 0), out claimed); yield return .3;
                    var bagCell = claimed?.GetBlockPositions().FirstOrDefault(c => claimed.GetBlockCode(c.X, c.Y, c.Z)?.StartsWith("sledwerks:sledbag-", StringComparison.Ordinal) == true);
                    var bedCell = claimed?.GetBlockPositions().FirstOrDefault(c => claimed.GetBlockCode(c.X, c.Y, c.Z)?.StartsWith("sledwerks:sledbed-", StringComparison.Ordinal) == true);
                    var liveBag = bagCell != null ? atlas.LivePos(claimed.Id, bagCell.X, bagCell.Y, bagCell.Z) : null;
                    var liveBed = bedCell != null ? atlas.LivePos(claimed.Id, bedCell.X, bedCell.Y, bedCell.Z) : null;
                    bool tagsOk = ok1 && claimed != null && claimed.Tags.GetValueOrDefault(SledTeamSystem.ClaimOwnersTag) == own.Player.PlayerUID && claimed.Tags.GetValueOrDefault(SledTeamSystem.ClaimGroupsTag) == "7,8" && claimed.Tags.GetValueOrDefault(SledTeamSystem.ClaimWholeTag) == "0";
                    bool CanBreak(Somebody p, BlockPos at) => at != null && sapi.World.Claims.TestAccess(p.Player, at, EnumBlockAccessFlags.BuildOrBreak) == EnumWorldAccessResponse.Granted;
                    bool CanOpen(Somebody p, BlockPos at) => at != null && SledModSystem.MayUse(sapi.World, p.Player, at);
                    bool strangerDenied = !CanBreak(stranger, liveBag) && !CanBreak(stranger, liveBed) && !CanOpen(stranger, liveBag);
                    bool ownerAllowed = CanBreak(own, liveBag) && CanBreak(own, liveBed) && CanOpen(own, liveBag);
                    bool friendAllowed = CanBreak(friend7, liveBag) && CanBreak(friend7, liveBed) && CanOpen(friend7, liveBag) && CanBreak(friend8, liveBag) && CanOpen(friend8, liveBag);

                    // Dynamic hitching narrows atlasClaimGroups to the intersection with the harnessed wolf's owner (#10), and unhitching widens it back.
                    wolf = SpawnAnimal("game:wolf-eurasian-adult-male", sx + 18, ty + 1.05, sz + .5, 2); yield return .2;
                    bool harnessed = sleds.TryHarness(wolfOwner.Player, wolf, null);
                    wolf.TeleportToDouble(sx + 6, ty + 1.05, sz + .5); yield return .1;
                    hitchRope = sleds.HitchGangline(own.Player, wolf, claimed, null); yield return 1.2;
                    string narrowed = claimed?.Tags.GetValueOrDefault(SledTeamSystem.ClaimGroupsTag);
                    bool narrowOk = harnessed && hitchRope != null && narrowed == "7" && CanBreak(friend7, liveBag) && CanOpen(friend7, liveBag) && !CanOpen(friend8, liveBag);

                    // Harness owner leaving group 7 revokes group 7 dynamically even though stale atlasHarnessGroups on the wolf still lists "7".
                    SetDataGroups(wolfOwnerData); yield return 1.2;
                    string afterLeave = claimed?.Tags.GetValueOrDefault(SledTeamSystem.ClaimGroupsTag);
                    bool leaveRevoked = string.IsNullOrEmpty(afterLeave) && !CanOpen(friend7, liveBag);

                    // Unhitching (by wolf's owner, since own is no longer in group 7 with wolfOwner) restores owner's live private groups "7,8".
                    bool unhitched = sleds.UnhitchGangline(wolfOwner.Player, wolf); hitchRope = null; yield return 1.2;
                    string restored = claimed?.Tags.GetValueOrDefault(SledTeamSystem.ClaimGroupsTag);
                    bool unhitchOk = unhitched && restored == "7,8" && CanOpen(friend7, liveBag) && CanOpen(friend8, liveBag);

                    // Toggling group 7 to JoinPolicy="everyone" revokes group 7 dynamically without touching any rope.
                    priv7.JoinPolicy = "everyone"; yield return 1.2;
                    string afterPublic = claimed?.Tags.GetValueOrDefault(SledTeamSystem.ClaimGroupsTag);
                    bool policyRevoked = afterPublic == "8" && !CanOpen(friend7, liveBag) && !CanBreak(friend7, liveBag) && CanOpen(friend8, liveBag);
                    priv7.JoinPolicy = "inviteonly"; yield return 1.2;

                    // Open group (JoinPolicy=everyone) at launch is excluded from atlasClaimGroups and grants neither break nor open rights.
                    own.Group = 99; own.ExtraGroups = null; SetDataGroups(ownData, 99); stranger.Group = 99;
                    ba.SetBlock(Id("sledwerks:sledhandlebar-low-east"), new BlockPos(sx, ty + 1, sz + 6, 0));
                    ba.SetBlock(Id("sledwerks:sledbed-iron-bed-east"), new BlockPos(sx + 1, ty + 1, sz + 6, 0));
                    ba.SetBlock(Id("sledwerks:sledbed-iron-bow-east"), new BlockPos(sx + 2, ty + 1, sz + 6, 0));
                    bool ok2 = sleds.LaunchSled(own.Player, new BlockPos(sx, ty + 1, sz + 6, 0), out openSled); yield return .3;
                    var openBedCell = openSled?.GetBlockPositions().FirstOrDefault(c => openSled.GetBlockCode(c.X, c.Y, c.Z)?.StartsWith("sledwerks:sledbed-", StringComparison.Ordinal) == true);
                    var openLiveBed = openBedCell != null ? atlas.LivePos(openSled.Id, openBedCell.X, openBedCell.Y, openBedCell.Z) : null;
                    bool openExcluded = ok2 && openSled != null && !openSled.Tags.ContainsKey(SledTeamSystem.ClaimGroupsTag) && !CanBreak(stranger, openLiveBed) && !CanOpen(stranger, openLiveBed);

                    // Legacy sled backfill (pre-rc.5 sled with only ReadiedByTag) populates atlasClaimOwners, atlasClaimGroups, and atlasWhole=0 on refresh.
                    SetDataGroups(ownData, 7);
                    legacy = MakeSled("legacy-claims", new Vec3d(sx, ty + 1.5, sz + 11));
                    legacy.SetTag(SledTeamSystem.ReadiedByTag, own.Player.PlayerUID);
                    legacy.SetTag(SledTeamSystem.ClaimOwnersTag, null);
                    legacy.SetTag(SledTeamSystem.ClaimGroupsTag, null);
                    legacy.SetTag(SledTeamSystem.ClaimWholeTag, null);
                    yield return 1.2;
                    bool legacyBackfill = legacy.Tags.GetValueOrDefault(SledTeamSystem.ClaimOwnersTag) == own.Player.PlayerUID && legacy.Tags.GetValueOrDefault(SledTeamSystem.ClaimGroupsTag) == "7" && legacy.Tags.GetValueOrDefault(SledTeamSystem.ClaimWholeTag) == "0";

                    // atlasWhole=0 ensures Atlas Core Rights.Whole(body) stays false so rock impacts still fracture blocks.
                    var rightsType = typeof(IAtlasPhysicsApi).Assembly.GetType("AtlasCore.Runtime.Rights");
                    var wholeMethod = rightsType?.GetMethod("Whole", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    bool wholeNow = wholeMethod != null && (bool)wholeMethod.Invoke(null, new object[] { claimed });
                    claimed?.SetTag(SledTeamSystem.ClaimWholeTag, null);
                    bool wholeWithoutTag = wholeMethod != null && (bool)wholeMethod.Invoke(null, new object[] { claimed });
                    claimed?.SetTag(SledTeamSystem.ClaimWholeTag, "0");

                    Check("on claimed land #22 protects bags/beds (break + MayUse) for owner and private group, narrows/restores on hitch/unhitch, revokes on group leave or open policy, backfills legacy sleds, and keeps impact breakage",
                        tagsOk && strangerDenied && ownerAllowed && friendAllowed && narrowOk && leaveRevoked && unhitchOk && policyRevoked && openExcluded && legacyBackfill && !wholeNow && wholeWithoutTag,
                        $"tags={tagsOk}, strangerDenied={strangerDenied}, owner={ownerAllowed}, friend={friendAllowed}, narrow={narrowOk}({narrowed}), leaveRevoked={leaveRevoked}({afterLeave}), unhitch={unhitchOk}({restored}), policyRevoked={policyRevoked}({afterPublic}), openExcluded={openExcluded}, legacy={legacyBackfill}, wholeOff={!wholeNow} (without={wholeWithoutTag})");
                }
                finally
                {
                    sapi.World.Claims.Remove(claim);
                    sapi.Groups.PlayerGroupsById.Remove(7);
                    sapi.Groups.PlayerGroupsById.Remove(8);
                    sapi.Groups.PlayerGroupsById.Remove(99);
                    ownData.PlayerGroupMemberships.Clear();
                    wolfOwnerData.PlayerGroupMemberships.Clear();
                    if (hitchRope != null) atlas.RemoveRope(hitchRope.Id);
                    if (wolf != null) Despawn(new[] { wolf });
                    if (claimed != null) atlas.RemoveBody(claimed.Id);
                    if (openSled != null) atlas.RemoveBody(openSled.Id);
                    if (legacy != null) atlas.RemoveBody(legacy.Id);
                }
            }
            ClearWorld(); yield return .2;
        }

        /// <summary>The work of one thread, as the processor counts it. A clock also counts the time in which other programs had the processor, and there are always some.</summary>
        sealed class Work
        {
            [DllImport("kernel32")] static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
            [DllImport("kernel32")] static extern IntPtr GetCurrentThread();
            static ulong Now() => OperatingSystem.IsWindows() && QueryThreadCycleTime(GetCurrentThread(), out ulong c) ? c : (ulong)Stopwatch.GetTimestamp();
            static readonly double inOneMs = Enumerable.Range(0, 20).Max(_ => { var w = Stopwatch.StartNew(); ulong a = Now(); while (w.Elapsed.TotalMilliseconds < 1) { } return (Now() - a) / w.Elapsed.TotalMilliseconds; });
            ulong from, sum;
            public void Start() => from = Now(); public void Stop() => sum += Now() - from; public void Reset() => sum = 0; public double Ms => sum / inOneMs;
        }

        /// <summary>Passes the calls of the physics on and takes the time.</summary>
        sealed class Timed : IForceProvider
        {
            public IForceProvider Real; public readonly Stopwatch Clock = new(); public readonly Work Work = new(); public int Calls;
            public string ProviderId => Real.ProviderId;
            public void ApplyForces(ISubGridBody body, double dt, ICoreServerAPI api) { Calls++; Clock.Start(); Work.Start(); Real.ApplyForces(body, dt, api); Work.Stop(); Clock.Stop(); }
        }

        /// <summary>Ten full teams at once: what SledWerks costs the server, measured in the calls that the physics itself makes.</summary>
        IEnumerable<double> TestTen()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int x0 = sp.X - 10, x1 = sp.X + 110, z0 = sp.Z + 16, z1 = z0 + 100; foreach (var w in EnsureChunks(x0, x1, 10, z0, z1)) yield return w; int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0))); BuildPad(x0, x1, ty, z0, z1, "game:snowblock"); yield return .3;
            var all = new List<(ISubGridBody Sled, EntityAgent[] Wolves, SledTeamSystem.SledTeam Team)>(); for (int n = 0; n < 10; n++) { all.Add(Team("ten-" + n, x0 + 6, ty, z0 + 7 + n * 9.5, 10, pairs: 4)); yield return .2; } yield return 1;
            var slow = typeof(SledTeamSystem).GetMethod("TickSlow", BindingFlags.NonPublic | BindingFlags.Instance); var slowly = new Work(); int ticks = 0; long count = sapi.Event.RegisterGameTickListener(_ => ticks++, 0); var timed = new Timed { Real = sleds }; double run = 0, stand = 0, way = 0, most = 0, clock = 0, five = 0; int still = 0, ran = 0, calls = 0;
            try
            {
                atlas.RegisterForceProvider(timed); void Zero() { ticks = timed.Calls = 0; timed.Clock.Reset(); timed.Work.Reset(); slowly.Reset(); } void Look() { slowly.Start(); slow.Invoke(sleds, new object[] { 0f }); slowly.Stop(); } double Cost() => (timed.Work.Ms + slowly.Ms) / Math.Max(1, ticks);
                foreach (var t in all) sleds.CommandTeam(t.Sled.Id, pace: 0, braked: true); yield return 1.5; Zero(); for (int k = 0; k < 20; k++) { yield return .2; Look(); } stand = Cost(); still = ticks;
                var from = all.Select(t => t.Sled.Position.Clone()).ToArray(); foreach (var t in all) sleds.CommandTeam(t.Sled.Id, pace: 2, headingRad: 0, braked: false); yield return 1.5; Zero(); for (int k = 0; k < 30; k++) { double was = timed.Work.Ms; int at = ticks; yield return .2; most = Math.Max(most, (timed.Work.Ms - was) / Math.Max(1, ticks - at)); Look(); } run = Cost(); ran = ticks; calls = timed.Calls; clock = timed.Clock.Elapsed.TotalMilliseconds / Math.Max(1, ticks); five = slowly.Ms / 30; way = all.Select((t, i) => t.Sled.Position.DistanceTo(from[i])).Min();
            }
            finally { atlas.RegisterForceProvider(sleds); sapi.Event.UnregisterGameTickListener(count); }
            foreach (var t in all) sleds.CommandTeam(t.Sled.Id, pace: 0, braked: true); yield return 2;
            Check("ten full teams at a run cost less than half a millisecond a tick, and next to nothing standing", way > 20 && all.All(t => t.Team.Traces.Count == 8) && ran > 60 && still > 40 && run < .5 && stand < .1, $"80 wolves, {run:0.000} ms a tick running, in the busiest fifth of a second {most:0.000}, {stand:0.000} standing, over {ran} and {still} ticks, {run * ran / Math.Max(1, calls) / 8 * 1000:0.0} microseconds for one wolf in one of {(double)calls / Math.Max(1, ran) / 10:0.0} steps, {five:0.000} ms for each round five times a second; by the clock {clock:0.000}, with whatever else had the processor; the slowest sled came {way:0} blocks far, {all.Min(t => t.Team.Traces.Count)} to {all.Max(t => t.Team.Traces.Count)} in a team");
            foreach (var t in all) Despawn(t.Wolves); ClearWorld(); yield return .3;
        }

        /// <summary>
        /// The bed on wheels: what is built from it, how it rolls, what wolves do with it on bare ground, and what it costs.
        /// Every number was worked out before the first run, from weights and from what Atlas Core gives a wheel: 0.03 of the weight on soil, 0.0165 on a road, 0.55 with the claw down. Iron runners on soil have 0.58.
        /// </summary>
        IEnumerable<double> TestCart()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int ox = sp.X + 8, oz = sp.Z + 16; var ba = sapi.World.BlockAccessor; foreach (var w in EnsureChunks(ox - 14, ox + 104, 10, oz - 8, oz + 96)) yield return w;
            int ty = Math.Max(4, ba.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0))), y = ty + 1; const string Soil = "game:soil-medium-none"; BuildPad(ox - 14, ox + 104, ty, oz - 8, oz + 96, Soil); yield return .15;
            var man = Person("wainwright", 995330); man.Body.Pos.SetPos(ox - 6, y, oz - 6); void Face(BlockFacing to) { for (int k = 0; k < 4; k++) { man.Body.Pos.Yaw = k * GameMath.PIHALF; if (SledModSystem.FacingFromLook(man.Body) == to) return; } throw new Exception("cannot look to the " + to.Code); }
            string PutAt(BlockPos at, string code, double hitZ = .5) { var b = sapi.World.GetBlock(new AssetLocation(code)); string no = ""; bool ok = b.TryPlaceBlock(sapi.World, man.Player, new ItemStack(b), new BlockSelection { Position = at.Copy(), Face = BlockFacing.UP, HitPosition = new Vec3d(.5, 0, hitZ), DidOffset = true }, ref no); if (ok) ba.TriggerNeighbourBlockUpdate(at); return ok ? "" : no; }
            string Put(int x, int up, int z, string code, double hitZ = .5) => PutAt(new BlockPos(ox + x, y + up, oz + z, 0), code, hitZ); string Is(int x, int up, int z) => ba.GetBlock(new BlockPos(ox + x, y + up, oz + z, 0)).Code.Path; string Line(int z, int many = 3) => string.Join(" ", Enumerable.Range(0, many).Select(x => Is(x, 0, z)));
            const string Wheel = "sledwerks:sledbed-wheel-bed-north", Iron = "sledwerks:sledbed-iron-bed-north", Stern = "sledwerks:sledhandlebar-low-north", Back = "sledwerks:sledbag-back-lying-north", Side = "sledwerks:sledbag-side-lying-north";

            var made = sapi.World.GridRecipes.Where(r => r.Output?.Code?.ToString() == Wheel).ToList(); var shown = sapi.World.Blocks.Where(b => b?.Code?.Domain == "sledwerks" && b.Code.Path.Contains("wheel") || b?.Code?.Path.StartsWith("sledhandlebar-lowroll") == true).ToList(); string called = new ItemStack(sapi.World.GetBlock(new AssetLocation(Wheel))).GetName(); var listed = shown.Where(b => b.CreativeInventoryTabs is { Length: > 0 }).Select(b => b.Code.Path).ToList();
            Check("it is crafted from things that exist, and one bed on wheels is in the list, not every shape of it", made.Count > 0 && made.All(r => r.ResolvedIngredients.Where(i => i != null).All(i => sapi.World.Collectibles.Any(c => c?.Code != null && i.SatisfiesAsIngredient(new ItemStack(c, c.MaxStackSize))))) && shown.Count == 36 && listed.Count == 1 && listed[0] == "sledbed-wheel-bed-north" && called == "Sled bed on wheels", $"{made.Count} recipes, {shown.Count} shapes, listed {string.Join(" ", listed)}, called '{called}'");

            // ---- what is built from it
            Face(BlockFacing.EAST); for (int x = 2; x >= 1; x--) Put(x, 0, 0, Wheel); Put(0, 0, 0, Stern); yield return .2; string narrow = Line(0);
            string third = Put(3, 0, 0, Wheel), before = Put(3, 0, 0, Iron), beside = Put(1, 0, 1, Iron), free = Is(3, 0, 0) + " " + Is(1, 0, 1); for (int x = 2; x >= 1; x--) Put(x, 0, 6, Iron); Put(0, 0, 6, Stern); yield return .2; string runners = Line(6), onRunners = Put(3, 0, 6, Wheel);
            Check("two beds on wheels are the longest cart, and none of them goes together with one on runners", narrow == "sledhandlebar-lowroll-east sledbed-wheel-bed-east sledbed-wheel-bow-east" && third == "cartlong" && before == "sledmixed" && beside == "sledmixed" && onRunners == "sledmixed" && free == "air air" && runners == "sledhandlebar-low-east sledbed-iron-bed-east sledbed-iron-bow-east", $"{narrow}; a third '{third}', on runners before it '{before}' and beside it '{beside}'; before a sled on runners '{onRunners}'; that sled is {runners}");
            bool ready = sleds.LaunchSled(man.Player, new BlockPos(ox, y, oz, 0), out var cart), other = sleds.LaunchSled(man.Player, new BlockPos(ox, y, oz + 6, 0), out var iron); yield return .5; if (!ready || !other) { Check("both are readied", false, string.Join(" ", man.Told)); yield break; }
            double top = cart.GetBlockPositions().Max(c => c.Y + sapi.World.GetBlock(new AssetLocation(cart.GetBlockCode(c.X, c.Y, c.Z))).CollisionBoxes.Max(q => q.Y2)), deck = sapi.World.GetBlock(new AssetLocation("sledwerks:sledbed-wheel-bow-east")).CollisionBoxes.Max(q => q.Y2);
            Check("a cart weighs 78 kg and is as low as a sled", cart.BlockCount == 3 && Math.Abs(cart.Mass - 78) < 1 && Math.Abs(iron.Mass - 50) < 1 && deck < .5 && top <= 1.01, $"{cart.Mass:0.0} kg in {cart.BlockCount} parts, the bed {deck:0.00} high, the bar {top:0.00}; a sled on iron {iron.Mass:0.0} kg");
            atlas.RemoveBody(iron.Id); atlas.RemoveBody(cart.Id); var open = MakeSled("open", new Vec3d(ox + 40, ty + 2, oz + 2), "wheel", kg: 128); yield return .5; var gap = atlas.LivePos(open.Id, 1, 0, 0);
            ba.SetBlock(0, gap); ba.TriggerNeighbourBlockUpdate(gap); yield return .4; int without = open.BlockCount; string foot = open.GetBlockCode(0, 0, 0), wrong = PutAt(gap, Iron), right = PutAt(gap, Wheel); yield return .4; string back = open.GetBlockCode(1, 0, 0);
            Check("a bed that is taken out of a cart goes back only on wheels, and the stern keeps its roller meanwhile", without == 5 && foot == "sledwerks:sledhandlebar-lowrollleft-east" && wrong == "sledmixed" && right == "" && open.BlockCount == 6 && back == "sledwerks:sledbed-wheel-bedleft-east", $"{without} of 6 parts left with {foot}, one on runners '{wrong}', one on wheels '{right}', then {open.BlockCount} parts with {back}"); atlas.RemoveBody(open.Id);

            // set down by a command, where no red line keeps anybody from it: a bed on runners before one on wheels, three on wheels, a row of each. They are not readied, and the driver is told why
            string Try(int z) { man.Told.Clear(); return sleds.LaunchSled(man.Player, new BlockPos(ox, y, oz + z, 0), out _) ? "readied" : man.Told.LastOrDefault() ?? "nothing said"; } void Set(int x, int z, string code) => ba.SetBlock(Id("sledwerks:" + code + "-east"), new BlockPos(ox + x, y, oz + z, 0));
            foreach (var (z, beds) in new[] { (20, new[] { "wheel", "iron" }), (26, new[] { "wheel", "wheel", "wheel" }), (32, new[] { "wheel", "wheel" }) }) { Set(0, z, "sledhandlebar-low"); for (int k = 0; k < beds.Length; k++) Set(k + 1, z, $"sledbed-{beds[k]}-bed"); }
            Set(0, 38, "sledhandlebar-low"); Set(0, 39, "sledhandlebar-low"); foreach (int x in new[] { 1, 2 }) { Set(x, 38, "sledbed-wheel-bed"); Set(x, 39, "sledbed-iron-bed"); } yield return .2; string mix = Try(20), three = Try(26), two = Try(32), rows = Try(38);
            Check("a mixed or a too long cart is not readied, however it was set down", mix == "sledwerks-sled-mixed" && three == "sledwerks-sled-long-wheels" && rows == "sledwerks-sled-mixed" && two == "readied", $"one of each: {mix}; three on wheels: {three}; a row of each: {rows}; two on wheels: {two}"); ClearWorld(); BuildPad(ox - 14, ox + 104, ty, oz - 8, oz + 96, Soil); yield return .2;

            // ---- a wide one with bags and iron in it, readied, turned and parked: everything is still there
            for (int x = 2; x >= 1; x--) Put(x, 0, 12, Wheel); Put(0, 0, 12, Stern); for (int x = 2; x >= 1; x--) Put(x, 0, 13, Wheel); Put(0, 0, 13, Stern); yield return .2; string left = Line(12), rightRow = Line(13), hung = Put(1, 1, 12, Side, .05), lies = Put(2, 1, 12, Back); string bags = Is(1, 0, 11) + " " + Is(2, 1, 12);
            Check("two rows make a wide cart, and the bags of the sled fit on it", left == "sledhandlebar-lowrollleft-east sledbed-wheel-bedleft-east sledbed-wheel-bowleft-east" && rightRow == left.Replace("left", "right") && hung == "" && lies == "" && bags == "sledbag-side-on-south sledbag-back-on-east", $"left {left}; right {rightRow}; bags '{hung}' '{lies}' {bags}");
            void Fill(int x, int z, int much) { var box = (BlockEntityContainer)ba.GetBlockEntity(new BlockPos(ox + x, y, oz + z, 0)); box.Inventory[0].Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("game:ingot-iron")), much); box.Inventory[0].MarkDirty(); box.MarkDirty(true); }
            Fill(1, 12, 7); Fill(1, 13, 3); var bar = new BlockPos(ox, y, oz + 12, 0); string kept = ""; bool same = true;
            foreach (int k in new[] { 1, 2 })
            {
                same &= sleds.LaunchSled(man.Player, bar, out var t4); if (!same) { kept += " not readied"; break; } yield return .6; double half = k * Math.PI / 4; t4.SetPose(t4.Position.AddCopy(0, .1, 0), new AtlasQuatD(0, Math.Sin(half), 0, Math.Cos(half))); yield return 1.5; same &= sleds.ParkSled(man.Player, t4); yield return .4;
                BlockPos l = null; int around = 0; ba.WalkBlocks(new BlockPos(ox - 6, y - 1, oz + 4, 0), new BlockPos(ox + 10, y + 2, oz + 22, 0), (b, x, yy, z) => { if (b.Code?.Path.StartsWith("sledhandlebar-lowrollleft-") == true) l = new BlockPos(x, yy, z, 0); if (b.Code?.Path.StartsWith("sledbag-") == true) around++; }); if (l == null) { kept += " no stern on a roller found"; same = false; break; }
                var to = ((BlockSledHandlebar)ba.GetBlock(l)).Side; int In(BlockPos p) => ba.GetBlockEntity(p.AddCopy(to)) is BlockEntityContainer box ? box.Inventory[0].StackSize : -1; string Codes(BlockPos p) => string.Join(" ", Enumerable.Range(0, 3).Select(n => ba.GetBlock(p.AddCopy(to.Normali.X * n, 0, to.Normali.Z * n)).Code.Path)); var r = l.AddCopy(to.GetCW());
                same &= to != BlockFacing.EAST && around == 2 && In(l) == 7 && In(r) == 3 && Codes(l) == $"sledhandlebar-lowrollleft-{to.Code} sledbed-wheel-bedleft-{to.Code} sledbed-wheel-bowleft-{to.Code}" && Codes(r) == Codes(l).Replace("left", "right"); kept += $" {to.Code} {In(l)}/{In(r)} and {around} bags"; bar = l;
            }
            Check("turned and parked, a cart has everything that was in it", same && kept.Contains(" and "), $"iron in the left and the right bed:{kept}");
            string sternThen = "none", sternLast = "none"; if (same) { var to = ((BlockSledHandlebar)ba.GetBlock(bar)).Side; foreach (var p in new[] { bar, bar.AddCopy(to.GetCW()) }) for (int n = 2; n >= 1; n--) { var at = p.AddCopy(to.Normali.X * n, 0, to.Normali.Z * n); ba.SetBlock(0, at.UpCopy()); ba.SetBlock(0, at); ba.TriggerNeighbourBlockUpdate(at); } yield return .3; sternThen = ba.GetBlock(bar).Code.Path; var on = bar.AddCopy(to); ba.SetBlock(Id($"sledwerks:sledbed-iron-bed-{to.Code}"), on); ba.TriggerNeighbourBlockUpdate(on); yield return .3; sternLast = ba.GetBlock(bar).Code.Path; }
            Check("a stern stands on runners again as soon as a bed on runners is before it", sternThen.StartsWith("sledhandlebar-lowrollleft-") && sternLast.StartsWith("sledhandlebar-lowleft-"), $"without a bed {sternThen}, then {sternLast}"); ClearWorld(); BuildPad(ox - 14, ox + 104, ty, oz - 8, oz + 96, Soil);

            // ---- what the ground takes from it. From the speed that it loses on its way, so that it does not matter how fast the server's clock runs. 362 kg each, as much as a cart, its driver and 200 kg
            BuildPad(ox - 14, ox + 104, ty, oz + 9, oz + 16, "game:stonepath-free"); BuildPad(ox - 14, ox + 104, ty, oz + 33, oz + 40, "game:snowblock"); yield return .2; const double Kg = 362; double Weight = Kg * 9.81;
            var lanes = new[] { ("soil", 2, "wheel"), ("road", 12, "wheel"), ("iron on soil", 24, "iron"), ("snow", 36, "wheel") }.Select(l => (Name: l.Item1, Body: MakeSled("roll-" + l.Item2, new Vec3d(ox - 8, ty + 2, oz + l.Item2), l.Item3, kg: Kg))).ToArray(); yield return 1;
            foreach (var l in lanes) { l.Body.Wake(); l.Body.LinearVelocity = new Vec3d(5, 0, 0); } yield return .3; var v0 = lanes.Select(l => Along(l.Body)).ToArray(); var s0 = lanes.Select(l => l.Body.Position.X).ToArray(); var pull = new double[lanes.Length]; var stood = new double[lanes.Length];
            for (int k = 0; k < 440 && pull.Any(p => p == 0); k++) { yield return .05; for (int n = 0; n < lanes.Length; n++) { double way = lanes[n].Body.Position.X - s0[n], v = Along(lanes[n].Body); if (pull[n] == 0 && (way >= 25 || v < .3)) { pull[n] = Kg * (v0[n] * v0[n] - v * v) / 2 / Math.Max(.01, way); stood[n] = way; } } }
            Check("on soil the ground takes 107 N from it, on a road 59, and from iron runners on soil 2,060", pull[0] is > 95 and < 140 && pull[1] is > 50 and < 90 && pull[1] < pull[0] * .75 && pull[2] is > 1700 and < 2500 && stood[0] >= 25 && stood[1] >= 25 && stood[2] < 4, string.Join(", ", lanes.Select((l, n) => $"{l.Name} {pull[n]:0} N or {pull[n] / Weight:0.0000} of the weight over {stood[n]:0.0} blocks")) + "; up to 30 N of it is air. Snow is not judged here, that is a number of Atlas Core");

            // ---- the claw, a cart that is left alone, and a wall
            var soil = lanes[0].Body; soil.SetPose(new Vec3d(ox, soil.Position.Y + .02, oz + 2), new AtlasQuatD(0, 0, 0, 1)); yield return .4; sleds.CommandTeam(soil.Id, pace: 0, braked: true); soil.Wake(); soil.LinearVelocity = new Vec3d(5, 0, 0); double c0 = soil.Position.X; yield return 2.5; double claw = soil.Position.X - c0, after = Along(soil);
            soil.Wake(); soil.LinearVelocity = new Vec3d(1.2, 0, 0); double p0 = soil.Position.X; yield return 2; double pushed = soil.Position.X - p0; for (int k = 0; k < 60 && !soil.IsSleeping; k++) yield return .1;
            Check("the claw stops it from 5 blocks a second in less than 3, a push does not send it off, and it goes to sleep", claw is > 1 and < 3 && after < .1 && pushed < .3 && soil.IsSleeping, $"{claw:0.00} blocks, worked out 2.3; after a push {pushed:0.00}; asleep {soil.IsSleeping}");
            var road = lanes[1].Body; road.SetPose(new Vec3d(ox, road.Position.Y + .02, oz + 12), new AtlasQuatD(0, 0, 0, 1)); int wx = ox + 10; for (int z = 8; z <= 16; z++) ba.SetBlock(Id("game:rock-granite"), new BlockPos(wx, y, oz + z, 0)); yield return .4; road.Wake(); road.LinearVelocity = new Vec3d(3, 0, 0); double r0 = road.Position.X; yield return 5; double nose = road.LocalToWorld(new Vec3d(3, .2, 1)).X;
            Check("a wall stops it", road.Position.X - r0 > 5 && nose < wx + .15 && nose > wx - 3 && Along(road) < 1, $"{road.Position.X - r0:0.0} blocks to the wall, its front {wx - nose:0.00} before it, {Along(road):0.0} blocks/s"); ClearWorld(); BuildPad(ox - 14, ox + 104, ty, oz - 8, oz + 96, Soil); yield return .2;

            // ---- two wolves on bare ground. The control pulls the same load on iron runners
            var pair = Team("pair-cart", ox - 8, ty, oz + 4, 5, shoe: "wheel", kg: Kg); var drag = Team("pair-iron", ox - 8, ty, oz + 16, 5, kg: Kg); yield return 1; var a0 = pair.Sled.Position.Clone(); var b0 = drag.Sled.Position.Clone(); foreach (var t in new[] { pair, drag }) sleds.CommandTeam(t.Sled.Id, pace: 2, headingRad: 0, braked: false);
            for (int k = 0; k < 60; k++) { yield return .1; if (k % 10 == 9) { Trace(pair.Sled, pair.Wolves, "cart"); Trace(drag.Sled, drag.Wolves, "iron"); } } double mid = pair.Sled.Position.X, most = 0; for (int k = 0; k < 40; k++) { yield return .1; most = Math.Max(most, Along(drag.Sled)); } double trot = Along(pair.Sled), far = pair.Sled.Position.X - a0.X;
            Check("two wolves trot with a cart, a driver and 200 kg on soil, and cannot do it on iron runners", trot >= 4.5 && pair.Sled.Position.X - mid > 14 && pair.Team.Traces.Count == 2 && most < 1 && drag.Sled.Position.DistanceTo(b0) < 6, $"the cart at {trot:0.0} blocks/s after 10 s and {far:0} blocks, {pair.Team.Traces.Count} of 2 wolves before it; on iron {most:0.0} blocks/s at most and {drag.Sled.Position.DistanceTo(b0):0.0} blocks"); Despawn(pair.Wolves); Despawn(drag.Wolves); foreach (var b in atlas.GetAllBodies().ToList()) atlas.RemoveBody(b.Id); yield return .3;

            // ---- a quarter circle to either side with four and a driver at the bar
            {
                var t = Team("bend", ox + 10, ty, oz + 40, 5, pairs: 2, shoe: "wheel", kg: Kg); yield return .5; void On() => man.Body.Pos.SetPos(t.Sled.LocalToWorld(AtBar)); On(); sleds.UseHandlebarAboard(man.Player, t.Sled, Bar, false); for (int k = 0; k < 2; k++) sleds.HandleInput(man.Player, new SledInputPacket { PaceStep = 1 }); for (int k = 0; k < 160 && Along(t.Sled) < 4; k++) { On(); yield return .05; }
                double went = Along(t.Sled), upright = 1, slowest = 99; string bends = ""; bool round = went >= 4; double Course() { var f = t.Sled.DirectionToWorld(new Vec3d(1, 0, 0)); return Math.Atan2(f.Z, f.X); }
                foreach (int dir in new[] { 1, -1 })
                {
                    double was = Course(), by = 0, secs = 0; sleds.HandleInput(man.Player, new SledInputPacket { SteerDir = dir }); for (; secs < 12 && Math.Abs(by) < Math.PI / 2; secs += .05) { On(); yield return .05; double now = Course(); by += GameMath.AngleRadDistance((float)was, (float)now); was = now; upright = Math.Min(upright, t.Sled.DirectionToWorld(new Vec3d(0, 1, 0)).Y); slowest = Math.Min(slowest, Along(t.Sled)); }
                    sleds.HandleInput(man.Player, new SledInputPacket { SteerDir = 0 }); round &= Math.Abs(by) >= Math.PI / 2; bends += $" {by * GameMath.RAD2DEG:0} degrees in {secs:0.0} s,"; Trace(t.Sled, t.Wolves, "bend " + dir); for (int k = 0; k < 30; k++) { On(); yield return .05; upright = Math.Min(upright, t.Sled.DirectionToWorld(new Vec3d(0, 1, 0)).Y); }
                }
                Check("it turns a quarter circle to both sides and stays on its wheels", round && upright > .97 && slowest > 1 && t.Team.Traces.Count == 4 && t.Wolves.All(q => Hale(q) > 14.9), $"from {went:0.0} blocks/s:{bends} never slower than {slowest:0.0}, tilted by {Math.Acos(Math.Min(1, upright)) * GameMath.RAD2DEG:0.0} degrees at most, {t.Team.Traces.Count} of 4 wolves before it"); sleds.HandleInput(man.Player, new SledInputPacket { LetGo = true }); Despawn(t.Wolves);
            }

            // ---- the picture of the wheel: once round in 1.79 blocks, back again when it goes back, and no turn sideways or in a jump
            var turn = typeof(BlockSledBed).GetMethod("Rolled", BindingFlags.NonPublic | BindingFlags.Static); double Turns(double x, double z) => (double)turn.Invoke(null, new object[] { new Vec3d(5, 1, 5), new Vec3d(5 + x, 1, 5 + z), new Vec3d(1, 0, 0) }) / (Math.PI * 2);
            // and the way round, whichever way the cart points
            var draw = typeof(BlockSledBed).GetMethod("Turn", BindingFlags.NonPublic | BindingFlags.Static); double least = 9; foreach (var f in BlockFacing.HORIZONTALS) { var m = Mat4f.Create(); draw.Invoke(null, new object[] { m, new Vec3d(3.5, .28, 2.5), new float[] { f.GetCCW().Normali.X, 0, f.GetCCW().Normali.Z }, .1 }); var p = Mat4f.MulWithVec4(m, new float[] { 3.5f, .56f, 2.5f, 1 }); least = Math.Min(least, (p[0] - 3.5) * f.Normali.X + (p[2] - 2.5) * f.Normali.Z); }
            Check("the top of a wheel goes the way the cart goes, to all four sides", least > .025 && least < .03, $"{least:0.000} blocks ahead for a tenth of a radian, worked out 0.028");
            Check("a wheel turns once in 1.79 blocks, forwards and backwards, and not sideways", Math.Abs(Turns(1.787, 0) - 1) < .01 && Math.Abs(Turns(-1.787, 0) + 1) < .01 && Turns(0, 1) == 0 && Turns(40, 0) == 0, $"{Turns(1.787, 0):0.000} ahead, {Turns(-1.787, 0):0.000} back, {Turns(0, 1):0.000} sideways, {Turns(40, 0):0.000} in a jump of 40 blocks");
            // and only on the world's own ground: not on a deck, not on a crane, not over water
            var bears = typeof(BlockSledBed).GetMethod("Bears", BindingFlags.NonPublic | BindingFlags.Static); bool Bears(double up) => bears != null && (bool)bears.Invoke(null, new object[] { ba, new BlockPos(0), new Vec3d(ox + 60.5, y + up + 4.55 / 16, oz + 60.5) }); var well = new BlockPos(ox + 60, y - 1, oz + 60, 0); bool onSoil = Bears(0), jolted = Bears(.2), carried = Bears(1); ba.SetBlock(0, well); bool overHole = Bears(0); ba.SetBlock(Id("game:water-still-7"), well, BlockLayersAccess.Fluid); bool wet = ba.GetBlock(well, BlockLayersAccess.Fluid).IsLiquid(), onWater = Bears(0); ba.SetBlock(0, well, BlockLayersAccess.Fluid); ba.SetBlock(Id(Soil), well);
            Check("a wheel turns on the ground, and not on a deck, on a crane or over water", bears != null && onSoil && jolted && !carried && !overHole && wet && !onWater, $"asked {bears != null}: on soil {onSoil}, a fifth of a block above it {jolted}, a block above it {carried}, over a hole {overHole}, on water (there {wet}) {onWater}"); ClearWorld(); yield return .3;
        }

        /// <summary>Ten carts beside ten sleds, all with four wolves. They run in turns, so that whatever else the computer does falls on both. What it costs when all of them stand is taken off, else the ten that wait would thin out the difference. It is the work of SledWerks that is timed here, not that of Atlas Core.</summary>
        IEnumerable<double> TestTenCarts()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int x0 = sp.X - 10, x1 = sp.X + 110, z0 = sp.Z + 16, z1 = z0 + 124; foreach (var w in EnsureChunks(x0, x1, 10, z0, z1)) yield return w; int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0))); BuildPad(x0, x1, ty, z0, z0 + 61, "game:snowblock"); BuildPad(x0, x1, ty, z0 + 62, z1, "game:soil-medium-none"); yield return .3;
            var kinds = new[] { "iron", "wheel" }.Select((shoe, k) => new List<(ISubGridBody Sled, EntityAgent[] Wolves, SledTeamSystem.SledTeam Team)>()).ToArray(); for (int n = 0; n < 20; n++) { kinds[n / 10].Add(Team("ten-" + n, x0 + 6, ty, z0 + 4 + n * 6 + n / 10 * 2, 10, pairs: 2, shoe: n < 10 ? "iron" : "wheel")); yield return .15; } yield return 1;
            var slow = typeof(SledTeamSystem).GetMethod("TickSlow", BindingFlags.NonPublic | BindingFlags.Instance); var slowly = new Work(); int ticks = 0; long count = sapi.Event.RegisterGameTickListener(_ => ticks++, 0); var timed = new Timed { Real = sleds }; var ms = new double[2]; var over = new int[2]; var way = new double[2]; double stand = 0;
            try
            {
                atlas.RegisterForceProvider(timed); foreach (var t in kinds.SelectMany(k => k)) sleds.CommandTeam(t.Sled.Id, pace: 0, braked: true); yield return 2;
                ticks = 0; timed.Work.Reset(); slowly.Reset(); for (int n = 0; n < 20; n++) { yield return .2; slowly.Start(); slow.Invoke(sleds, new object[] { 0f }); slowly.Stop(); } stand = (timed.Work.Ms + slowly.Ms) / Math.Max(1, ticks);
                for (int turn = 0; turn < 4; turn++)
                {
                    int k = turn is 0 or 3 ? 0 : 1; var from = kinds[k].Select(t => t.Sled.Position.Clone()).ToArray(); foreach (var t in kinds[k]) sleds.CommandTeam(t.Sled.Id, pace: 2, headingRad: 0, braked: false); yield return 1.5;
                    ticks = timed.Calls = 0; timed.Work.Reset(); slowly.Reset(); for (int n = 0; n < 20; n++) { yield return .2; slowly.Start(); slow.Invoke(sleds, new object[] { 0f }); slowly.Stop(); } ms[k] += timed.Work.Ms + slowly.Ms; over[k] += ticks; way[k] += kinds[k].Select((t, i) => t.Sled.Position.DistanceTo(from[i])).Min();
                    foreach (var t in kinds[k]) sleds.CommandTeam(t.Sled.Id, pace: 0, braked: true); yield return 2;
                }
            }
            finally { atlas.RegisterForceProvider(sleds); sapi.Event.UnregisterGameTickListener(count); }
            double sled = ms[0] / Math.Max(1, over[0]) - stand / 2, cart = ms[1] / Math.Max(1, over[1]) - stand / 2;
            Check("ten carts cost no more than ten sleds", way.All(w => w > 25) && over.All(n => n > 80) && kinds.All(k => k.All(t => t.Team.Traces.Count == 4)) && sled > stand && cart < sled * 1.1 + .02 && cart < .5, $"{cart:0.000} ms a tick for ten carts with 40 wolves, {sled:0.000} for ten sleds, {stand:0.000} for all twenty standing, over {over[1]} and {over[0]} ticks; the slowest cart came {way[1]:0} blocks far, the slowest sled {way[0]:0}");
            foreach (var t in kinds.SelectMany(k => k)) Despawn(t.Wolves); ClearWorld(); yield return .3;
        }

        /// <summary>From full speed to slow, in four ways: the driver steps down to a halt, or to a walk, puts the claw down, or there is suddenly a wall. The sled must not run into its team in any of them, and the team pulls away again afterwards.</summary>
        IEnumerable<double> TestTeamStops()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; var ba = sapi.World.BlockAccessor;
            int x0 = sp.X - 24, x1 = sp.X + 168, z0 = sp.Z + 16, z1 = sp.Z + 76;
            foreach (var w in EnsureChunks(x0, x1, 10, z0, z1)) yield return w;
            int ty = Math.Max(4, ba.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0)));
            BuildPad(x0, x1, ty, z0, z1, "game:snowblock"); yield return 0.15;
            string[] how = { "halt", "walk", "claw", "wall" }; int Four = how.Length; var all = how.Select((h, n) => Team(h, x0 + 10, ty, z0 + 8 + n * 14, 5, pairs: 2)).ToArray(); var cell = Bar;
            // somebody at each bar, who stays there
            var crewAt = how.Select((h, n) => Person("driver-" + h, 995210 + n)).ToArray(); void Stand() { for (int n = 0; n < Four; n++) crewAt[n].Body.Pos.SetPos(all[n].Sled.LocalToWorld(AtBar)); } void Step(int n, int by) { for (int k = 0; k < Math.Abs(by); k++) sleds.HandleInput(crewAt[n].Player, new SledInputPacket { PaceStep = Math.Sign(by) }); } void Claw(int n) => sleds.HandleInput(crewAt[n].Player, new SledInputPacket { HasSetBrake = true, SetBrake = true });
            yield return 0.3; Stand(); for (int n = 0; n < Four; n++) { sleds.UseHandlebarAboard(crewAt[n].Player, all[n].Sled, cell, false); Step(n, 3); }
            for (int i = 0; i < 160 && all.Any(t => Along(t.Sled) < 7); i++) { Stand(); yield return 0.05; }
            var v = all.Select(t => Along(t.Sled)).ToArray(); var from = all.Select(t => t.Sled.Position.Clone()).ToArray(); var close = all.Select(_ => 99.0).ToArray(); var closeSlow = close.ToArray(); var underSlow = new int[Four]; var when = new string[Four]; var ticks = new Queue<double>(); long was = sapi.World.ElapsedMilliseconds; int since = 99, calm = 0; double slowest = 0; var most = new double[Four]; var took = new double[Four]; double Goal(int n) => n == 1 ? 3.2 : 0.4;
            Step(0, -3); Step(1, -2); Claw(2); int wx = (int)Math.Floor(all[3].Wolves.Max(q => q.Pos.X)) + 9, wz = (int)Math.Floor(all[3].Sled.Position.Z); void Wall(int id) { for (int z = wz - 4; z <= wz + 4; z++) for (int y = ty + 1; y <= ty + 3; y++) ba.SetBlock(id, new BlockPos(wx, y, z, 0)); } Wall(Id("game:rock-granite"));
            for (int i = 0; i < 320; i++)
            {
                Stand(); yield return 0.05; if (i % 20 == 0) for (int n = 0; n < 2; n++) Trace(all[n].Sled, all[n].Wolves, $"{how[n]} {i * .05:0.0}");
                // the second after a tick of more than 0.15 s counts by itself, as in the long run; both numbers are told
                double tick = (sapi.World.ElapsedMilliseconds - was) / 1000.0; was = sapi.World.ElapsedMilliseconds; slowest = Math.Max(slowest, tick); since = tick > 0.15 ? 0 : since + 1; if (since >= 20) calm++; ticks.Enqueue(tick); if (ticks.Count > 12) ticks.Dequeue();
                for (int n = 0; n < Four; n++) { most[n] = Math.Max(most[n], Along(all[n].Sled)); foreach (var q in all[n].Wolves) { var at = all[n].Sled.WorldToLocal(q.Pos.XYZ); if (at.Z > -0.3 && at.Z < 2.3) { double d = at.X - 3.0; if (d < Math.Min(close[n], closeSlow[n])) when[n] = FormattableString.Invariant($"{i * .05:0.0} s: ") + string.Join(" ", ticks.Select(q => FormattableString.Invariant($"{q:0.00}"))); if (since >= 20) close[n] = Math.Min(close[n], d); else { closeSlow[n] = Math.Min(closeSlow[n], d); if (d < 0) underSlow[n]++; } } } if (took[n] == 0 && Along(all[n].Sled) < Goal(n)) took[n] = (i + 1) * 0.05; }
                if (all[3].Team.BlockedGap && !all[3].Team.Braked) Claw(3);          // whoever drives sees the wall as well
                if (took.All(q => q > 0) && i > 60) break;
            }
            for (int n = 0; n < Four; n++) Check($"{how[n]} from full speed: the sled does not run into its team", v[n] > 6.5 && took[n] > 0 && (n > 0 || took[n] < 11) && (n > 1 || most[n] < v[n] + 1.2) && close[n] > 0.3 && calm > 40 && underSlow[n] <= 5 && all[n].Wolves.All(q => all[n].Sled.WorldToLocal(q.Pos.XYZ).X - 3 > 0.3) && all[n].Team.Traces.Count == 4 && all[n].Wolves.All(q => Hale(q) > 14.9), $"from {v[n]:0.0} to {Goal(n):0.0} blocks/s in {took[n]:0.0} s, {most[n]:0.0} at most, and {all[n].Sled.Position.DistanceTo(from[n]):0.0} blocks, {all[n].Sled.Mass:0} kg, nearest wolf {close[n]:0.0} before the bow in {calm * .05:0} s{(closeSlow[n] < 90 ? $", {closeSlow[n]:0.0} in the second after a slow tick, the slowest took {slowest:0.00} s" : "")} (nearest at {when[n]}), health {string.Join("/", all[n].Wolves.Select(q => $"{Hale(q):0.0}"))}");
            foreach (var g in crewAt) sleds.HandleInput(g.Player, new SledInputPacket { LetGo = true }); yield return 1.5; Wall(0);

            // and off again from where that left them, twice
            var again = new double[2, Four]; for (int go = 0; go < 2; go++)
            {
                from = all.Select(t => t.Sled.Position.Clone()).ToArray(); foreach (var t in all) sleds.CommandTeam(t.Sled.Id, pace: 2, headingRad: 0.0, braked: false); for (int i = 0; i < 200 && !(i >= 80 && Enumerable.Range(0, Four).All(n => again[go, n] > 0)); i++) { yield return .05; if (go == 0 && i % 20 == 0) Trace(all[3].Sled, all[3].Wolves, $"off from the wall {i * .05:0.0}"); for (int n = 0; n < Four; n++) if (again[go, n] == 0 && all[n].Sled.Position.X - from[n].X > 5) again[go, n] = (i + 1) * .05; }
                foreach (var t in all) sleds.CommandTeam(t.Sled.Id, pace: 0, braked: true); yield return 2;
            }
            Check("after each of these stops the team pulls away again, twice", again.Cast<double>().All(q => q > 0 && q < 5) && all.All(t => t.Team.Traces.Count == 4 && t.Wolves.All(q => Hale(q) > 14.9)), $"five blocks away after: {string.Join(", ", how.Select((h, n) => $"{h} {again[0, n]:0.0} and {again[1, n]:0.0} s"))}, health {string.Join(" ", all.Select(t => string.Join("/", t.Wolves.Select(q => $"{Hale(q):0.0}"))))}");
            foreach (var t in all) Despawn(t.Wolves); ClearWorld(); yield return 0.2;
        }

        /// <summary>At full speed one of the rear pair is suddenly right behind the stern, where its rope runs under the sled. With a coil it has rope enough to get round, with an old towline too. A rope of three and a half blocks is just enough round a sled two beds wide and three long: the driver is told, and the others hold back until it is past.</summary>
        IEnumerable<double> TestTeamBehind()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int x0 = sp.X - 24, x1 = sp.X + 232, z0 = sp.Z + 16, z1 = sp.Z + 90;
            foreach (var w in EnsureChunks(x0, x1, 10, z0, z1 + 32)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0))); BuildPad(x0, x1, ty, z0, z1, "game:snowblock"); yield return 0.15;
            var names = new[] { "a coil of ten blocks", "an old towline", "a rope of three and a half blocks" }; var crews = names.Select((h, n) => Team(h, x0 + 10, ty, z0 + 8 + n * 18, 5, pairs: 2, old: n == 1)).ToArray(); var cell = Bar;
            var men = names.Select((h, n) => Person("musher-" + n, 995260 + n)).ToArray(); void Stand() { for (int n = 0; n < 3; n++) men[n].Body.Pos.SetPos(crews[n].Sled.LocalToWorld(AtBar)); }
            double Front(int n, EntityAgent q) => crews[n].Sled.WorldToLocal(q.Pos.XYZ).X - 3; yield return 0.3; Stand(); for (int n = 0; n < 3; n++) { sleds.UseHandlebarAboard(men[n].Player, crews[n].Sled, cell, false); for (int k = 0; k < 3; k++) sleds.HandleInput(men[n].Player, new SledInputPacket { PaceStep = 1 }); }
            for (int i = 0; i < 200 && crews.Any(c => Along(c.Sled) < 7); i++) { Stand(); yield return 0.05; }
            var speed = crews.Select(c => Along(c.Sled)).ToArray(); var most = new double[3]; var least = new double[] { 99, 99, 99 }; var round = new double[] { -1, -1, -1 }; var third = atlas.GetRope(crews[2].Team.Traces.First(l => l.EntityId == crews[2].Wolves[0].EntityId).RopeId); atlas.SetRopeLength(third.Id, 3.5, 3.5); bool told = false;
            void Fall()
            {
                foreach (var c in crews) { var at = c.Sled.LocalToWorld(new Vec3d(-0.8, 0, 0.9)); c.Wolves[0].Pos.SetPos(at.X, ty + 1.05, at.Z); c.Wolves[0].Pos.Motion.Set(0, 0, 0); }
            } Fall(); int again = 0;
            long was = sapi.World.ElapsedMilliseconds; double slowest = 0;
            for (int i = 0; i < 400; i++)
            {
                Stand(); yield return 0.05; double tick = (sapi.World.ElapsedMilliseconds - was) / 1000.0; was = sapi.World.ElapsedMilliseconds;
                // a slow tick right after the fall throws the wolf anywhere, also through the sled: then it does not count, and all three fall once more
                if (tick > .15 && i < 30 && again < 6) { again++; Fall(); i = -1; Array.Fill(round, -1); Array.Fill(least, 99); slowest = 0; continue; }
                slowest = Math.Max(slowest, tick);
                if (i < 160 && i % 5 == 0) for (int n = 0; n < 3; n++) if (n == 0 || i % 20 == 0) sapi.Logger.Notification("[sledtest]   behind {0} {1:0.00} (tick {2:0.00}): {3:0.0} b/s, foot {4:0} N, {5}", n, i * .05, tick, Along(crews[n].Sled), crews[n].Team.FootN, string.Join(" | ", crews[n].Wolves.Select(q => { var at = crews[n].Sled.WorldToLocal(q.Pos.XYZ); var r = atlas.GetRope(crews[n].Team.Traces.First(l => l.EntityId == q.EntityId).RopeId); return FormattableString.Invariant($"{at.X - 3:0.0}/{at.Z - 1.0:0.0} v{q.Pos.Motion.X * 60:0.0} rope {r.Length:0.0} {r.Tension:0}N"); })));
                for (int n = 0; n < 3; n++) { most[n] = Math.Max(most[n], Along(crews[n].Sled)); if (round[n] < 0) least[n] = Math.Min(least[n], Along(crews[n].Sled)); if (round[n] < 0 && Front(n, crews[n].Wolves[0]) > 1 && Along(crews[n].Sled) > 5) round[n] = (i + 1) * 0.05; }
                told |= (bool)crews[2].Team.GetType().GetField("ToldStuck", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(crews[2].Team);
                if (round.All(q => q > 0)) break;
            }
            foreach (int n in new[] { 0, 1 }) Check($"a wolf that ends up behind the stern gets round and the team goes on, with {names[n]}", speed[n] > 6.5 && round[n] > 0 && round[n] < 10 && most[n] < 9.7 && crews[n].Team.Traces.Count == 4 && crews[n].Wolves.All(q => Hale(q) > 14.9), $"from {speed[n]:0.0} blocks/s, {most[n]:0.0} at most, in front again and above 5 blocks/s after {round[n]:0.0} s, the slowest tick {slowest:0.00} s, health {string.Join("/", crews[n].Wolves.Select(q => $"{Hale(q):0.0}"))}");
            Check($"behind the stern on {names[2]}: the driver is told, the others hold back, and it just gets round", speed[2] > 6.5 && told && least[2] < 5 && round[2] > 0 && round[2] < 10 && Math.Abs((crews[2].Team.Traces.FirstOrDefault(l => l.EntityId == crews[2].Wolves[0].EntityId) is { } now2 ? atlas.GetRope(now2.RopeId)?.Full ?? 0 : 0) - 3.5) < .01 && most[2] < 9.7 && crews[2].Team.Traces.Count == 4 && crews[2].Wolves.All(q => Hale(q) > 14.9), $"from {speed[2]:0.0} blocks/s, {most[2]:0.0} at most, told {told}, {least[2]:0.0} at the lowest, in front again and above 5 blocks/s after {round[2]:0.0} s, health {string.Join("/", crews[2].Wolves.Select(q => $"{Hale(q):0.0}"))}");
            // the same with one of the leaders, who has the longest way back. Every rope is there once, with its place.
            // It is only drawn in while it hangs loose, so whoever comes round gives way until it is in, all but a tenth of a block. That takes two seconds for the whole block it can be ahead, and is looked at after four, at full speed
            int ropes = atlas.Ropes.Count; { var at = crews[0].Sled.LocalToWorld(new Vec3d(-0.8, 0, 0.9)); crews[0].Wolves[2].Pos.SetPos(at.X, ty + 1.05, at.Z); crews[0].Wolves[2].Pos.Motion.Set(0, 0, 0); } double led = -1; for (int i = 0; i < 240 && led < 0; i++) { Stand(); yield return 0.05; if (i % 20 == 0) Trace(crews[0].Sled, crews[0].Wolves, $"leader {i * .05:0.0}"); if (i > 20 && Front(0, crews[0].Wolves[2]) > 4) led = (i + 1) * 0.05; }
            for (int i = 0; i < 40; i++) { Stand(); yield return 0.05; }
            double Over() => crews[0].Team.Traces.Max(l => Math.Abs((atlas.GetRope(l.RopeId)?.Length ?? 99) - (2.8 + l.GangRow * 2.2)));
            double over = Over(); for (int i = 0; i < 40; i++) { Stand(); yield return 0.05; } double kept = Over(), quick = Along(crews[0].Sled);
            var left = crews[0].Team.Traces.Select(l => (R: atlas.GetRope(l.RopeId), l.GangRow, l.GangSide)).ToArray(); bool sound = left.Length == 4 && left.All(q => q.R != null && Math.Abs(q.R.Full - 10) < .01 && q.R.Note == FormattableString.Invariant($"gang:row={q.GangRow};side={q.GangSide}")) && left.Select(q => (q.GangRow, q.GangSide)).Distinct().Count() == 4;
            Check("one of the leaders gets back to the front as well, every rope is there once, and four seconds later each is as long as its place needs, at full speed", led > 0 && sound && atlas.Ropes.Count == ropes && kept < .15 && quick > 5, $"after {led:0.0} s; the longest {over:0.0} too long after two seconds and {kept:0.0} after four, at {quick:0.0} blocks/s; ropes {string.Join(" ", left.Select(q => $"{q.R?.Length:0.0}/{q.R?.Full:0}"))}, {atlas.Ropes.Count} of {ropes}");
            foreach (var g in men) sleds.HandleInput(g.Player, new SledInputPacket { LetGo = true }); foreach (var c in crews) Despawn(c.Wolves);
            // Ropes that are too long and do not come in. A pair that is roped on 4.5 blocks ahead of a sled that stands has its place at 2.8: it pulls all the same, and she sets off. And ropes that are caught, here held at a block too long: whoever gives way for them does so for three seconds and then pulls on
            foreach (var c in crews) atlas.RemoveBody(c.Sled.Id); yield return .2; var far = Team("too long", x0 + 10, ty, z0 + 8, 5); var stuck = Team("caught", x0 + 10, ty, z0 + 26, 5); yield return .5;
            void Long((ISubGridBody Sled, EntityAgent[] Wolves, SledTeamSystem.SledTeam Team) t, double much) { foreach (var l in t.Team.Traces) atlas.SetRopeLength(l.RopeId, much, 10); }
            // And one that stands right behind the stern of a sled that stands, on a rope of four blocks, which is less than the way round: the others wait, and it takes the step to the side by itself. Nobody has to help it, however the sled came to stand.
            // It is untied, set down there and tied anew, with the rope over the bar. Set there with its old rope still lying before the sled it was torn forward with up to 12,000 N, and turned the sled over
            var shy = Team("behind and standing", x0 + 10, ty, z0 + 44, 5); sleds.CommandTeam(shy.Sled.Id, pace: 0, braked: true); yield return 2; var last = shy.Wolves[0]; double Upright() => shy.Sled.DirectionToWorld(new Vec3d(0, 1, 0)).Y;
            { var coil = atlas.GetRope(shy.Team.Traces.First(l => l.EntityId == last.EntityId).RopeId); var spec = coil.Spec; string note = coil.Note; atlas.RemoveRope(coil.Id); Refresh(); var at = shy.Sled.LocalToWorld(new Vec3d(-.6, 0, .9)); last.Pos.SetPos(at.X, ty + 1.05, at.Z); last.Pos.Motion.Set(0, 0, 0); yield return .5;
              var crest = shy.Sled.LocalToWorld(new Vec3d(.2, 0, .95)); crest.Y = ty + 2.25; var anew = atlas.AddRope(spec, RopeEnd.ToEntity(last.EntityId, new Vec3d(0, .65, 0), 0), RopeEnd.ToBody(shy.Sled.Id, Bridle, BowCell), 4, 4, new List<Vec3d> { last.Pos.XYZ.Add(0, .65, 0), crest, shy.Sled.LocalToWorld(Bridle) }); if (anew != null) anew.Note = note; Refresh(); yield return 1; }
            foreach (var q in far.Wolves) { var at = far.Sled.LocalToWorld(new Vec3d(3 + 4.5, 0, 1 + (q == far.Wolves[0] ? -.7 : .7))); q.Pos.SetPos(at.X, ty + 1.05, at.Z); q.Pos.Motion.Set(0, 0, 0); } Long(far, 4.5); yield return .1; double tooLong = far.Team.Traces.Min(l => atlas.GetRope(l.RopeId).Length) - 2.8, fx = far.Sled.Position.X, sx = stuck.Sled.Position.X; foreach (var t in new[] { far, stuck }) sleds.CommandTeam(t.Sled.Id, pace: 2, headingRad: 0, braked: false);
            double Ahead() => shy.Sled.WorldToLocal(last.Pos.XYZ).X - 3; double Aside() => shy.Sled.WorldToLocal(last.Pos.XYZ).Z - 1; var stuckField = shy.Team.GetType().GetField("Stuck", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance); var caughtField = shy.Team.Traces[0].GetType().GetField("Caught", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance); IRope Its(Entity q) => shy.Team.Traces.FirstOrDefault(l => l.EntityId == q.EntityId) is { } l0 ? atlas.GetRope(l0.RopeId) : null; bool waited = false; double aside = Aside(), began = Ahead(), hx = shy.Sled.Position.X, rounded = -1; bool stood = Math.Abs(Along(shy.Sled)) < .1 && Upright() > .95 && Its(last) != null; sleds.CommandTeam(shy.Sled.Id, pace: 2, headingRad: 0, braked: false);
            double pulls = 0; int looks = 0; for (int i = 0; i < 320; i++) { yield return .05; waited |= (bool)stuckField.GetValue(shy.Team); if (rounded < 0 && Ahead() > 1) rounded = (i + 1) * .05; if (i < 200 && i % 10 == 0) { Trace(shy.Sled, shy.Wolves, $"standing {i * .05:0.0}"); var link = shy.Team.Traces.FirstOrDefault(l => l.EntityId == last.EntityId); var its = link == null ? null : atlas.GetRope(link.RopeId); sapi.Logger.Notification("[sledtest]     the one behind: {0}", link == null || its == null ? "has no rope" : FormattableString.Invariant($"{Ahead():0.0}/{Aside():0.0}, {last.Pos.Motion.X * 60:0.0}/{last.Pos.Motion.Z * 60:0.0} b/s, on the ground {last.OnGround}, against something {last.CollidedHorizontally}, rope {its.Length:0.0} of {its.Full:0.0} with {its.Tension:0} N, farthest back {Enumerable.Range(1, 7).Min(k => shy.Sled.WorldToLocal(its.PointAt(its.Length * k / 8)).X - 3):0.0}, caught {caughtField.GetValue(link)}, sled upright {Upright():0.00}, pace {shy.Team.Pace}, breath {link.Stamina:0.00}")); } if (i > 60) Long(stuck, 3.8); if (i >= 240) { looks++; if (stuck.Team.Traces.Sum(l => atlas.GetRope(l.RopeId)?.Tension ?? 0) > 20) pulls++; } if (i % 20 == 0) { Trace(far.Sled, far.Wolves, $"too long {i * .05:0}"); Trace(stuck.Sled, stuck.Wolves, $"caught {i * .05:0}"); } }
            Check("a pair on ropes that are far too long sets off with the sled", tooLong > 1 && far.Sled.Position.X - fx > 30 && Along(far.Sled) > 4 && far.Team.Traces.Count == 2, $"{tooLong:0.0} blocks too long, {far.Sled.Position.X - fx:0} blocks in 16 s, {Along(far.Sled):0.0} blocks/s, the ropes now {string.Join(" ", far.Team.Traces.Select(l => $"{atlas.GetRope(l.RopeId)?.Length:0.0}"))}");
            Check("a rope that does not come in keeps no wolf from pulling", pulls > looks * .5 && Along(stuck.Sled) > 4 && stuck.Sled.Position.X - sx > 30 && stuck.Team.Traces.All(l => atlas.GetRope(l.RopeId)?.Length > 3.6), $"held a block too long for 13 s, ropes tight in {pulls} of the last {looks} looks, {Along(stuck.Sled):0.0} blocks/s, {stuck.Sled.Position.X - sx:0} blocks in 16 s"); 
            Check("behind the stern of a sled that stands, on a rope of four blocks, a wolf comes round by itself and keeps its place", stood && began < -2.7 && Math.Abs(aside) < .5 && waited && rounded > 0 && rounded < 10 && Along(shy.Sled) > 4 && shy.Sled.Position.X - hx > 20 && Math.Abs((Its(last)?.Full ?? 0) - 4) < .01 && Ahead() > 1.5 && Upright() > .95 && shy.Team.Traces.Count == 2 && shy.Wolves.All(q => Hale(q) > 14.9), $"began {began:0.0}/{aside:0.0} from the bow after a second with the team told to stand, the sled standing upright {stood}, the others waited for it {waited}, before it after {rounded:0.0} s and {Ahead():0.0} ahead at the end, the sled upright {Upright():0.00}, {shy.Sled.Position.X - hx:0} blocks in 16 s, {Along(shy.Sled):0.0} blocks/s, health {string.Join("/", shy.Wolves.Select(q => $"{Hale(q):0.0}"))}");
            Despawn(far.Wolves); Despawn(stuck.Wolves); Despawn(shy.Wolves);
            ClearWorld(); yield return 0.2;
        }

        /// <summary>Long turns, and turning away from a wall that stays where it is.</summary>
        IEnumerable<double> TestTeamTurns()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int x0 = sp.X - 24, x1 = sp.X + 104, z0 = sp.Z + 16, z1 = sp.Z + 104;
            foreach (var w in EnsureChunks(x0, x1, 10, z0, z1)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0))); BuildPad(x0, x1, ty, z0, z1, "game:snowblock"); yield return 0.15;
            var ba = sapi.World.BlockAccessor; int rock = ba.GetBlock(new AssetLocation("game:rock-granite")).Id; var cell = Bar; var one = Person("musher-turns", 995264);
            void On(ISubGridBody s) => one.Body.Pos.SetPos(s.LocalToWorld(AtBar));

            // Two full circles at speed with eight: the leaders swing round far beside the bow, and that is no falling behind. The second one shows whether they keep up.
            var big = Team("circle", x0 + 50, ty, z0 + 13, 5, pairs: 4, cargo: true); yield return .3; On(big.Sled); sleds.UseHandlebarAboard(one.Player, big.Sled, cell, false); for (int k = 0; k < 3; k++) sleds.HandleInput(one.Player, new SledInputPacket { PaceStep = 1 });
            for (int i = 0; i < 200 && Along(big.Sled) < 7; i++) { On(big.Sled); yield return 0.05; }
            double into = Along(big.Sled), turned = 0, z8 = big.Sled.Position.Z, wide8 = 0, was8 = big.Team.HeadingRad, slowestRun = 99, near8 = 99, secs = 0, lead8 = 99; int foot = 0, lines = 0, n8 = 0, quiet = 99; long ms = sapi.World.ElapsedMilliseconds; sleds.HandleInput(one.Player, new SledInputPacket { SteerDir = -1 });
            for (int i = 0; i < 900 && Math.Abs(turned) < Math.PI * 4; i++)
            {
                On(big.Sled); yield return 0.05; double tick = (sapi.World.ElapsedMilliseconds - ms) / 1000.0; ms = sapi.World.ElapsedMilliseconds; quiet = tick > .15 ? 0 : quiet + 1; secs += tick; n8++;
                turned += GameMath.AngleRadDistance((float)was8, (float)big.Team.HeadingRad); was8 = big.Team.HeadingRad; var v3 = big.Sled.LinearVelocity; slowestRun = Math.Min(slowestRun, Math.Sqrt(v3.X * v3.X + v3.Z * v3.Z)); wide8 = Math.Max(wide8, Math.Abs(big.Sled.Position.Z - z8)); if (big.Team.FootN > 0) foot++; if (big.Team.LiningOut) lines++;
                if (quiet >= 20) foreach (var q in big.Wolves) { var at = big.Sled.WorldToLocal(q.Pos.XYZ); if (at.Z > 0 && at.Z < 2) near8 = Math.Min(near8, at.X - 3); if (big.Team.Traces.Any(l => l.EntityId == q.EntityId && l.GangRow == 3)) lead8 = Math.Min(lead8, at.X - 3); }
                if (i % 20 == 0) Trace(big.Sled, big.Wolves, $"circle {turned * GameMath.RAD2DEG:0} deg");
            }
            Check("two full circles at speed with eight: nobody counts as fallen behind, and nobody drags a foot", into > 6.5 && Math.Abs(turned) >= Math.PI * 4 && secs < 36 && wide8 < 40 && slowestRun > 3.5 && lines <= n8 / 20 && foot <= n8 / 20 && near8 > 0.3 && lead8 > 0.3 && big.Team.Traces.Count == 8 && big.Wolves.All(q => Hale(q) > 14.9), $"from {into:0.0} blocks/s, round in {secs:0.0} s, {wide8:0} blocks across, {slowestRun:0.0} at the lowest, waiting for one {lines} of {n8} ticks, a foot down {foot}, nearest wolf {near8:0.0} before the bow, the leaders never less than {lead8:0.0}");
            sleds.HandleInput(one.Player, new SledInputPacket { LetGo = true }); Despawn(big.Wolves); foreach (var b in atlas.GetAllBodies().ToList()) atlas.RemoveBody(b.Id); yield return 0.2;

            // A wall right before the leaders that nobody takes away, and a dead end with walls on both sides as well. The driver holds the key until the team looks the other way, and drives off.
            foreach (bool dead in new[] { false, true })
            {
                var name = dead ? "dead end" : "wall"; double turn = dead ? 2.95 : 2.4; var shut = Team(name, x0 + 50, ty, z0 + 40, 5, pairs: 2); yield return .3; On(shut.Sled); sleds.UseHandlebarAboard(one.Player, shut.Sled, cell, false);
                int wx = (int)Math.Floor(shut.Wolves.Max(q => q.Pos.X)) + 2, wz = (int)Math.Floor(shut.Sled.Position.Z); void Walls(int id) { for (int y = ty + 1; y <= ty + 3; y++) { for (int z = wz - 12; z <= wz + 12; z++) ba.SetBlock(id, new BlockPos(wx, y, z, 0)); if (dead) for (int x = wx - 14; x < wx; x++) foreach (int z in new[] { wz - 4, wz + 4 }) ba.SetBlock(id, new BlockPos(x, y, z, 0)); } } Walls(rock);
                sleds.HandleInput(one.Player, new SledInputPacket { PaceStep = 1 }); sleds.HandleInput(one.Player, new SledInputPacket { PaceStep = 1 });
                for (int i = 0; i < 40; i++) { On(shut.Sled); yield return 0.05; }
                bool held = shut.Team.BlockedGap; double stand = Along(shut.Sled), round = 0, prev = shut.Team.HeadingRad, holdS = 0, free = -1; sleds.HandleInput(one.Player, new SledInputPacket { SteerDir = -1 });
                for (int i = 0; i < 600 && Math.Abs(round) < turn; i++) { On(shut.Sled); yield return 0.05; holdS += .05; round += GameMath.AngleRadDistance((float)prev, (float)shut.Team.HeadingRad); prev = shut.Team.HeadingRad; if (free < 0 && !shut.Team.BlockedGap) free = Math.Abs(round) * GameMath.RAD2DEG; if (i % 20 == 0) Trace(shut.Sled, shut.Wolves, $"{name} {round * GameMath.RAD2DEG:0} deg"); }
                sleds.HandleInput(one.Player, new SledInputPacket { SteerDir = 0 }); var left = shut.Sled.Position.Clone();
                for (int i = 0; i < 160; i++) { On(shut.Sled); yield return 0.05; if (i % 20 == 0) Trace(shut.Sled, shut.Wolves, $"out of it {i * .05:0.0}"); }
                Check(dead ? "out of a dead end nine blocks wide the team turns round, sled and all" : "before a wall that stays the team is steered right round and drives off", held && Math.Abs(round) >= turn && shut.Sled.Position.DistanceTo(left) > 8 && wx - shut.Sled.Position.X > 12 && shut.Team.Traces.Count == 4 && shut.Wolves.All(q => Hale(q) > 14.9 && q.Pos.X < wx), $"stopped by it {held}, {stand:0.0} blocks/s, free at {free:0} degrees, round by {round * GameMath.RAD2DEG:0} in {holdS:0.0} s, then {shut.Sled.Position.DistanceTo(left):0.0} blocks in 8 s, {wx - shut.Sled.Position.X:0.0} from the wall, {shut.Team.Traces.Count} of 4 in the team, health {string.Join("/", shut.Wolves.Select(q => $"{Hale(q):0.0}"))}");
                sleds.HandleInput(one.Player, new SledInputPacket { LetGo = true }); Despawn(shut.Wolves); atlas.RemoveBody(shut.Sled.Id); Walls(0); yield return 0.2;
            }
            ClearWorld(); yield return 0.2;
        }

        /// <summary>Things that go wrong at full speed.</summary>
        IEnumerable<double> TestTeamStumbles()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int x0 = sp.X - 24, x1 = sp.X + 360, z0 = sp.Z + 16, z1 = sp.Z + 72;
            foreach (var w in EnsureChunks(x0, x1, 10, z0, z1)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0)));
            BuildPad(x0, x1, ty, z0, z1, "game:snowblock"); yield return 0.15;
            // Full speed with eight. One of the rear pair stumbles and is suddenly beside the sled; it has to get past again, and the others must not wait for it right before the runners. The same when the computer hangs for a moment, and the sled is then ahead of where the wolves saw it last.
            // Six blocks before another sled stands a wolf that has nothing to do with it and is never reached.
            var team = Team("hang", x0 + 10, ty, z0 + 10, 5, pairs: 4, cargo: true); var lone = MakeSled("lone", new Vec3d(x0 + 40, ty + 2, z0 + 46)); var by = SpawnAnimal("game:wolf-eurasian-adult-male", x0 + 40 + 8, ty + 1.05, z0 + 46, 5); sleds.TryHarness(null, by, null); sleds.CommandTeam(lone.Id, pace: 0, braked: true);
            double Before(EntityAgent q) => team.Sled.WorldToLocal(q.Pos.XYZ).X - 3;
            var man = Person("musher-storm", 995270); void Stand() => man.Body.Pos.SetPos(team.Sled.LocalToWorld(AtBar)); yield return 0.3; Stand(); sleds.UseHandlebarAboard(man.Player, team.Sled, Bar, false); for (int k = 0; k < 3; k++) sleds.HandleInput(man.Player, new SledInputPacket { PaceStep = 1 });
            foreach (string what in new[] { "a wolf stumbles beside the sled", "the server hangs for 1.4 s" })
            {
                for (int i = 0; i < 160 && Along(team.Sled) < 7.3; i++) { Stand(); yield return 0.05; }
                double fast = Along(team.Sled), low = fast, near = 99; int skip = what[0] == 'a' ? 1 : 2;
                if (skip == 1) { var side = team.Sled.LocalToWorld(new Vec3d(1.2, 0, -0.9)); team.Wolves[0].Pos.SetPos(side.X, ty + 1.05, side.Z); team.Wolves[0].Pos.Motion.Set(0, 0, 0); }
                else
                {
                    sleds.CommandTeam(lone.Id, pace: 0, braked: false); lone.Wake(); lone.LinearVelocity = new Vec3d(8, 0, 0); var lay = lone.Position.Clone(); System.Threading.Thread.Sleep(1400); yield return 0.02;
                    double came = lone.Position.DistanceTo(lay), left = by.Pos.X - lone.Position.X; atlas.RemoveBody(lone.Id);
                    Check("a sled strikes nobody it has not reached", Hale(by) > 14.9 && left > 3, $"it came {came:0.0} blocks closer in that tick, the wolf stood {left:0.0} blocks from its middle and has {Hale(by):0.0} of 15");
                }
                double back = -1; for (int i = 0; i < 80; i++) { Stand(); yield return 0.05; if (i % 10 == 0) Trace(team.Sled, team.Wolves, $"{what[..8]} {(i + 1) * .05:0.00}"); low = Math.Min(low, Along(team.Sled)); near = Math.Min(near, team.Wolves.Skip(skip).Min(Before)); if (back < 0 && team.Wolves.Take(skip).All(q => Before(q) > 1)) back = (i + 1) * 0.05; }
                Check($"{what} at full speed: it gets past, and the sled does not run into the others", fast > 7 && near > 0.3 && back > 0 && team.Team.Traces.Count == 8 && Along(team.Sled) > 5 && team.Wolves.All(q => Hale(q) > 14.9),
                    $"{fast:0.0} blocks/s before, {low:0.0} at the lowest, {Along(team.Sled):0.0} after 4 s, in front again after {back:0.0} s, the others never nearer than {near:0.0} to the bow, health {string.Join("/", team.Wolves.Select(q => $"{Hale(q):0.0}"))}");
            }
            // two of one side have changed places: each finds its own again
            for (int i = 0; i < 160 && Along(team.Sled) < 7.3; i++) { Stand(); yield return 0.05; }
            {
                var (a, b) = (team.Wolves[3], team.Wolves[5]); var pa = a.Pos.XYZ; var pb = b.Pos.XYZ; a.Pos.SetPos(pb); b.Pos.SetPos(pa); double fast = Along(team.Sled), low = fast, right = -1;
                for (int i = 0; i < 200 && right < 0; i++) { Stand(); yield return 0.05; if (i % 20 == 0) Trace(team.Sled, team.Wolves, $"swapped {i * .05:0.0}"); low = Math.Min(low, Along(team.Sled)); if (Before(a) < 5.6 && Before(b) > 6.2) right = (i + 1) * 0.05; }
                Check("two that have changed places find their own again at full speed", right > 0 && low > 5 && team.Team.Traces.Count == 8 && team.Wolves.All(q => Hale(q) > 14.9), $"{fast:0.0} blocks/s before, {low:0.0} at the lowest, in order after {right:0.0} s: {Before(a):0.0} and {Before(b):0.0} before the bow");
            }
            // a storm from behind pushes her on faster than they run
            for (int i = 0; i < 160 && Along(team.Sled) < 7.3; i++) { Stand(); yield return 0.05; }
            {
                Wind("storm"); double from = team.Sled.Position.X, top = 0, near = 99, blows = 0, slowest = 0; int calm = 0, since = 99; long was = sapi.World.ElapsedMilliseconds; for (int i = 0; i < 240 && team.Sled.Position.X < x1 - 30; i++) { Stand(); yield return 0.05; if (i % 40 == 0) Trace(team.Sled, team.Wolves, $"storm {i * .05:0.0}"); top = Math.Max(top, Along(team.Sled)); double tick = (sapi.World.ElapsedMilliseconds - was) / 1000.0; was = sapi.World.ElapsedMilliseconds; slowest = Math.Max(slowest, tick); since = tick > 0.15 ? 0 : since + 1; if (since >= 20) { calm++; near = Math.Min(near, team.Wolves.Min(Before)); } blows = Math.Max(blows, team.Sled.Wind.X); }
                Check("a storm from behind does not drive her into the team", blows > 12 && top > 7 && near > 0.3 && calm > 60 && team.Wolves.Min(Before) > 0.3 && team.Team.Traces.Count == 8, $"wind {blows:0} blocks/s, {top:0.0} blocks/s at most, {team.Sled.Position.X - from:0} blocks, the nearest wolf {near:0.0} before the bow in {calm * .05:0} s without a tick of more than 0.15 s, the slowest took {slowest:0.00} s"); Wind("still");
            }
            sleds.HandleInput(man.Player, new SledInputPacket { LetGo = true }); Despawn(team.Wolves.Append(by)); ClearWorld(); yield return 0.2;
        }

        IEnumerable<double> TestTeamRun()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos;
            int sx0 = sp.X - 24, sx1 = sp.X + 124;
            int sz0 = sp.Z + 16, sz1 = sp.Z + 96;
            foreach (var w in EnsureChunks(sx0, sx1, 10, sz0, sz1)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(sp.X, 0, sp.Z + 20, 0)));
            BuildPad(sx0, sx1, ty, sz0, sz1, "game:snowblock");
            yield return 0.15;
            var owner = Person("musher", 995201);
            var spawned = new List<Entity>();

            // Check B: Flagship 8-wolf 500-block winter run (>=540 kg cargo+driver mass, driven via real UseHandlebarAboard/HandleInput, >=2 turns, >6.2 b/s, brake <10 b, <1 ms/tick)
            {
                var sled8 = MakeSled("sld-8wolf", new Vec3d(sx0 + 28, ty + 2, sz0 + 20), kg: 580);
                double sledMass = 0;
                var barAt0 = sled8.LocalToWorld(AtBar);
                owner.Body.Pos.SetPos(barAt0);

                var wolves = new List<EntityAgent>(8);
                int hitched = 0;
                for (int row = 0; row < 4; row++)
                {
                    int gen = row == 3 ? 5 : 2 + row;
                    double wx = sx0 + 28 + 1.5 + 2.4 + row * 2.2;
                    for (int sIdx = 0; sIdx < 2; sIdx++)
                    {
                        int side = sIdx == 0 ? -1 : 1;
                        var wolf = SpawnAnimal("game:wolf-eurasian-adult-male", wx, ty + 1.05, sz0 + 20 + side * 0.72, generation: gen);
                        wolves.Add(wolf);
                        spawned.Add(wolf);
                        sleds.TryHarness(null, wolf, null);
                        if (Coil(wolf, sled8, row, side) != null) hitched++;
                    }
                }
                Refresh();
                var extra = SpawnAnimal("game:wolf-eurasian-adult-male", sx0 + 32, ty + 1.05, sz0 + 24, generation: 2);
                spawned.Add(extra);
                sleds.TryHarness(null, extra, null);
                bool ninthRej = sleds.HitchGangline(null, extra, sled8, Bridle) == null;
                Despawn(new[] { extra }); spawned.Remove(extra);
                yield return 0.25; sledMass = sled8.Mass;

                var team8 = sleds.GetTeam(sled8.Id);
                bool formOk = hitched == 8 && ninthRej && team8 != null && team8.Traces.Count == 8 && team8.LeadGeneration == 5;

                // Drive through the real player handlebar & HandleInput flow (zero CommandTeam bypass)
                barAt0 = sled8.LocalToWorld(AtBar);
                owner.Body.Pos.SetPos(barAt0);
                sleds.UseHandlebarAboard(owner.Player, sled8, Bar, false);
                bool tookBar = team8.DriverUid == owner.Player.PlayerUID;
                for (int p = 0; p < 3; p++) sleds.HandleInput(owner.Player, new SledInputPacket { PaceStep = 1 });
                for (int a = 0; a < 30; a++)
                {
                    var baPos = sled8.LocalToWorld(AtBar);
                    owner.Body.Pos.SetPos(baPos);
                    yield return 0.05;
                }

                int leg = 0, turns = 0;
                double[] legHead = { 0.0, Math.PI * 0.5, Math.PI, -Math.PI * 0.5 };
                double totalDist = 0, maxJump = 0, maxExcessJump = 0, maxSledJump = 0, maxWolfJump = 0;
                var prevSled = sled8.Position.Clone();
                var prevWolves = wolves.Select(w => w.Pos.XYZ.Clone()).ToArray();
                bool turning = false;
                long startMs = sapi.World.ElapsedMilliseconds;
                long prevMs = startMs;
                int gapLogs = 0, under = 0, underHang = 0, hangs = 0, calm = 0, since = 99; double nearest = 99, longest = 0, lastStepDt = 0; var ticks = new Queue<double>();

                for (int step = 0; step < 2200 && (totalDist < 505.0 || turns < 2); step++)
                {
                    double px = sled8.Position.X, pz = sled8.Position.Z;
                    if (!turning)
                    {
                        bool hitCorner = leg == 0 ? px >= sx1 - 32 : leg == 1 ? pz >= sz1 - 24 : leg == 2 ? px <= sx0 + 32 : pz <= sz0 + 24;
                        if (hitCorner) { leg = (leg + 1) & 3; turning = true; sleds.HandleInput(owner.Player, new SledInputPacket { SteerDir = -1 }); }
                    }
                    if (turning)
                    {
                        double err = GameMath.AngleRadDistance((float)team8.HeadingRad, (float)legHead[leg]);
                        if (Math.Abs(err) < 0.08)
                        {
                            turning = false; turns++;
                            sleds.HandleInput(owner.Player, new SledInputPacket { SteerDir = 0 });
                        }
                        else sleds.HandleInput(owner.Player, new SledInputPacket { SteerDir = -1 });
                    }
                    else
                    {
                        // Realistic musher course-keeping on straightaways via HandleInput (keeps sled centered on the snow track)
                        double err = GameMath.AngleRadDistance((float)team8.HeadingRad, (float)legHead[leg]);
                        int trimSteer = Math.Abs(err) > 0.03 ? (err > 0 ? -1 : 1) : 0;
                        if (trimSteer != team8.SteerDir)
                            sleds.HandleInput(owner.Player, new SledInputPacket { SteerDir = trimSteer });
                    }
                    var baPos = sled8.LocalToWorld(AtBar);
                    owner.Body.Pos.SetPos(baPos);

                    yield return 0.05;
                    long nowMs = sapi.World.ElapsedMilliseconds;
                    double realStepDt = Math.Max(0.05, (nowMs - prevMs) * 0.001);
                    prevMs = nowMs;
                    double curSpd = Math.Sqrt(sled8.LinearVelocity.X * sled8.LinearVelocity.X + sled8.LinearVelocity.Z * sled8.LinearVelocity.Z);
                    double ds = sled8.Position.DistanceTo(prevSled);
                    totalDist += ds;
                    double simWindow = Math.Max(0.105, Math.Max(realStepDt, lastStepDt) * 2.1); lastStepDt = realStepDt;          // what one tick holds up is made up for in the next
                    // On a busy computer the server hangs now and then, and what it holds up is made up for in the next ticks. "stumbles" asks what a hang does. Here it is about driving: the second after a tick of more than 0.15 s counts by itself. In one of 0.3 s she goes on by 2.4 blocks, which is as far as the rear pair runs before her, but nobody may stay there.
                    if (realStepDt > 0.15) { hangs++; since = 0; } else since++; bool drives = since >= 20; if (drives) calm++;
                    double allowStep = Math.Max(9.5, curSpd * 1.15) * simWindow;
                    if (ds > maxSledJump) maxSledJump = ds;
                    if (ds > maxJump) maxJump = ds;
                    if (drives && ds - allowStep > maxExcessJump) maxExcessJump = ds - allowStep;
                    prevSled.Set(sled8.Position);
                    // Atlas Core lets a sled strike none of its own team, so whole wolves alone prove nothing: none may get under it either.
                    ticks.Enqueue(realStepDt); if (ticks.Count > 25) ticks.Dequeue();
                    foreach (var q in wolves) { var at = sled8.WorldToLocal(q.Pos.XYZ); if (at.Z > 0 && at.Z < 2) { if (drives) nearest = Math.Min(nearest, at.X - 3.0); if (at.X < 3.0) { if (drives) under++; else underHang++; if (under + underHang <= 6) sapi.Logger.Notification("[sledtest] UNDER at {0:0.0}/{1:0.0}, {2:0.0} b/s, turning {3}, the last ticks {4}", at.X - 3, at.Z - 1.0, curSpd, turning, string.Join(" ", ticks.Select(q => FormattableString.Invariant($"{q:0.00}")))); } } }
                    longest = Math.Max(longest, realStepDt);
                    for (int wi = 0; wi < wolves.Count; wi++)
                    {
                        double dw = wolves[wi].Pos.XYZ.DistanceTo(prevWolves[wi]);
                        if (dw > maxWolfJump) maxWolfJump = dw;
                        if (dw > maxJump) maxJump = dw;
                        if (drives && dw - allowStep > maxExcessJump) maxExcessJump = dw - allowStep;
                        prevWolves[wi].Set(wolves[wi].Pos.XYZ);
                    }
                    if (team8.BlockedGap && gapLogs < 3)
                    {
                        gapLogs++;
                        double lx = wolves.Average(w => w.Pos.X), ly = wolves.Average(w => w.Pos.Y), lz = wolves.Average(w => w.Pos.Z);
                        sapi.Logger.Notification("[sledtest] GAP step={0} lead=({1:0.0},{2:0.00},{3:0.0}) ty={4}", step, lx, ly, lz, ty);
                    }
                    if (step > 0 && step % 200 == 0)
                    {
                        var bw = sled8.DirectionToWorld(new Vec3d(1, 0, 0));
                        double bowDeg = Math.Atan2(bw.Z, bw.X) * GameMath.RAD2DEG;
                        sapi.Logger.Notification("[sledtest] progress step={0} dist={1:0.0}b turns={2} leg={3} turn={4} spd={5:0.0}b/s bow={6:0}deg/h={7:0}deg stam={8:0.00} gap={9} tr={10}",
                            step, totalDist, turns, leg, turning, curSpd, bowDeg, team8.HeadingRad * GameMath.RAD2DEG, team8.MinStamina, team8.BlockedGap, team8.Traces.Count);
                        if (curSpd < 1.0)
                        {
                            sapi.Logger.Notification("[sledtest] STALL pos={0} wind={1} drag={2} onGround={3} aliveWolves={4}",
                                sled8.Position, sled8.Wind, sled8.Drag, sled8.OnGround, wolves.Count(w => w.Alive)); Trace(sled8, wolves.ToArray(), "stalled" + (team8.LiningOut ? ", one has to get past" : ""));
                        }
                    }
                }
                double avgSpeed = totalDist / Math.Max(0.1, (sapi.World.ElapsedMilliseconds - startMs) * 0.001);
                int liveAfter = team8.Traces.Count, whole = wolves.Count(q => Hale(q) >= q.GetBehavior<EntityBehaviorHealth>().MaxHealth - 0.01);

                // Server performance benchmark: active 8-wolf team (80 ticks x 2 substeps)
                var perf = new List<double>(80);
                var sw = new Stopwatch();
                for (int tick = 0; tick < 80; tick++)
                {
                    sw.Restart();
                    for (int sub = 0; sub < 2; sub++) sleds.ApplyForces(sled8, 0.025, sapi);
                    sw.Stop();
                    perf.Add(sw.Elapsed.TotalMilliseconds);
                }
                perf.Sort();
                double medMs = perf[perf.Count / 2];

                // Shift claw brake stop < 10 blocks via HandleInput
                double preSpd = Math.Sqrt(sled8.LinearVelocity.X * sled8.LinearVelocity.X + sled8.LinearVelocity.Z * sled8.LinearVelocity.Z);
                var bStart = sled8.Position.Clone();
                sleds.HandleInput(owner.Player, new SledInputPacket { SetBrake = true, HasSetBrake = true, SteerDir = 0 });
                double brakeDist = 0, postSpd = preSpd;
                for (int step = 0; step < 60; step++)
                {
                    yield return 0.05;
                    brakeDist = sled8.Position.DistanceTo(bStart);
                    postSpd = Math.Sqrt(sled8.LinearVelocity.X * sled8.LinearVelocity.X + sled8.LinearVelocity.Z * sled8.LinearVelocity.Z);
                    if (postSpd < 0.25) break;
                }
                sleds.HandleInput(owner.Player, new SledInputPacket { LetGo = true });
                bool letGoOk = team8.DriverUid == null;

                // Idle parked server cost (should be ~0.000 ms/tick)
                var idlePerf = new List<double>(80);
                for (int tick = 0; tick < 80; tick++)
                {
                    sw.Restart();
                    for (int sub = 0; sub < 2; sub++) sleds.ApplyForces(sled8, 0.025, sapi);
                    sw.Stop();
                    idlePerf.Add(sw.Elapsed.TotalMilliseconds);
                }
                idlePerf.Sort();
                double idleMs = idlePerf[idlePerf.Count / 2];

                Despawn(spawned); spawned.Clear();
                ClearWorld();

                Check("8 wolves pull 580 kg loaded sled via real handlebar/HandleInput >=500 b on snow with >=2 turns at >6.2 b/s, brake <10 b, smooth & <1 ms/tick",
                    formOk && tookBar && letGoOk && sledMass >= 540 && totalDist >= 500.0 && turns >= 2 && avgSpeed > 6.2
                    && liveAfter == 8 && preSpd > 4.0 && brakeDist < 10.0 && postSpd < 0.25
                    && maxExcessJump < 0.35 && medMs < 1.0 && idleMs < 0.02,
                    $"mass={sledMass:0}kg, form={formOk}, bar={tookBar}/{letGoOk}, dist={totalDist:0.0}b, turns={turns}, avgV={avgSpeed:0.00}b/s, traces={liveAfter}/8, brake({preSpd:0.0}->{postSpd:0.00} in {brakeDist:0.00}b), jump={maxJump:0.00}b(sled={maxSledJump:0.00},wolf={maxWolfJump:0.00},excess={maxExcessJump:0.00}b, longest tick {longest:0.00} s), cost={medMs:0.0000}ms/tick(idle={idleMs:0.0000}ms)");
                Check("after 500 blocks all eight are whole, and none was ever under the sled", totalDist >= 500.0 && whole == 8 && under == 0 && calm > 500 && underHang <= 10, $"{totalDist:0} blocks, {whole} of 8 whole, the nearest ran {nearest:0.0} before the bow, {under} times one was under it in {calm * .05:0} s of driving; {hangs} ticks took more than 0.15 s, {longest:0.00} s at most, and {underHang} times one was under it in the second after that");
            }
        }

        // ============================================================
        // P03 Restart Persistence (restart_a / restart_b)
        // ============================================================
        IEnumerable<double> TestRestartBefore()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos;
            int tx = sp.X + 24, tz = sp.Z + 24;
            foreach (var w in EnsureChunks(tx - 16, tx + 32, 10, tz - 16, tz + 24)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(tx, 0, tz, 0)));
            BuildPad(tx - 4, tx + 24, ty, tz - 6, tz + 14, "game:snowblock");
            yield return 0.1;

            var ba = sapi.World.BlockAccessor;
            int sx = tx + 4, sy = ty + 1, sz = tz;
            var barPos = new BlockPos(sx, sy, sz - 1, 0);
            foreach (var (z, half) in new[] { (sz - 1, "left"), (sz, "right") }) foreach (var (x, part) in new[] { (0, "sledhandlebar-low"), (1, "sledbed-iron-bed"), (2, "sledbed-iron-bow") }) ba.SetBlock(Id($"sledwerks:{part}{half}-east"), new BlockPos(sx + x, sy, z, 0));
            bool launched = sleds.LaunchSled(null, barPos, out var sled);
            yield return 0.15;

            int hitched = 0;
            for (int row = 0; row < 2; row++)
                for (int sIdx = 0; sIdx < 2; sIdx++)
                {
                    int side = sIdx == 0 ? -1 : 1;
                    var wolf = SpawnAnimal("game:wolf-eurasian-adult-male", sx + 5.2 + row * 2.2, ty + 1.05, sz + side * 0.72, generation: 2 + row);
                    sleds.TryHarness(null, wolf, null);
                    if (sleds.HitchGangline(null, wolf, sled, Bridle, forceRow: row, forceSide: side) != null) hitched++;
                }
            var hook = sleds.StakeSnowHook(null, null, new BlockPos(sx - 1, ty, sz, 0), explicitBody: sled);

            // Also test a 0-wolf snow-hooked sled surviving restart
            var solo = MakeSled("sld-solo-hook", new Vec3d(sx + 2, ty + 2, sz + 8));
            solo.SetTag("sld.solo", "1");
            yield return 0.25;
            var soloHook = sleds.StakeSnowHook(null, null, new BlockPos(sx, ty, sz + 8, 0), explicitBody: solo);
            yield return 0.25;
            // a small loaded sled with a rope over its bag
            int bz = sz + 12; foreach (var (code, x, y, z) in new[] { ("sledhandlebar-low-east", 0, 0, 0), ("sledbed-iron-bed-east", 1, 0, 0), ("sledbed-iron-bow-east", 2, 0, 0), ("sledbag-side-on-north", 1, 0, 1), ("sledbag-back-on-east", 1, 1, 0) }) ba.SetBlock(Id("sledwerks:" + code), new BlockPos(sx + x, sy + y, bz + z, 0));
            sleds.LaunchSled(null, new BlockPos(sx, sy, bz, 0), out var loaded); yield return .5;
            if (loaded != null)
            {
                foreach (var c in loaded.GetBlockPositions().Where(c => loaded.GetBlockCode(c.X, c.Y, c.Z).StartsWith("sledwerks:sledbag")).ToList()) { var box = ba.GetBlockEntity(atlas.LivePos(loaded.Id, c.X, c.Y, c.Z)) as BlockEntityContainer; box.Inventory[0].Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("game:ingot-iron")), c.Y > 0 ? 16 : 6); box.Inventory[0].MarkDirty(); box.MarkDirty(true); }
                var on = loaded.GetBlockPositions().First(c => loaded.GetBlockCode(c.X, c.Y, c.Z).StartsWith("sledwerks:sledbag-back")).Copy(); RopeEnd At(double up, double z, BlockPos cell) { var e = RopeEnd.ToBody(loaded.Id, new Vec3d(on.X + .5, on.Y + up, on.Z + z), cell); e.KnotFactor = .65; return e; }
                var over = atlas.AddRope(new RopeSpec { Kind = "ropewerks:coil-flax", Texture = "ropewerks:rope/flax", Thickness = .07, KgPerBlock = .35, Breaks = 39240, Stretch = .08, Grip = RopeGrip.Rope }, At(-.62, .02, on.DownCopy()), At(-.62, .98, on.DownCopy()), 6, 10); foreach (double z in new[] { .13, .87 }) atlas.AddRopeGuide(over.Id, new RopeGuide { At = At(.06, z, on), Friction = .25 }); atlas.SetRopeLength(over.Id, 2.15, 10); yield return 1.5;
                loaded.SetTag("sld.bags", FormattableString.Invariant($"{loaded.Mass:R}")); Check("a loaded sled with a rope over its bag is there to be saved", sleds.BagsOf(loaded.Id).Count() == 2 && sleds.BagsOf(loaded.Id).Sum(b => b.Straps) == 1, $"{sleds.BagsOf(loaded.Id).Count()} bags, {sleds.BagsOf(loaded.Id).Sum(b => b.Straps)} strap, {loaded.Mass:0} kg");
            }
            else Check("a loaded sled with a rope over its bag is there to be saved", false, "no sled");
            // and a cart with something in it
            foreach (var (code, x) in new[] { ("sledhandlebar-lowroll-east", 0), ("sledbed-wheel-bed-east", 1), ("sledbed-wheel-bow-east", 2) }) ba.SetBlock(Id("sledwerks:" + code), new BlockPos(sx + 12 + x, sy, sz + 6, 0));
            sleds.LaunchSled(null, new BlockPos(sx + 12, sy, sz + 6, 0), out var cart); yield return .5; if (cart != null) { var box = (BlockEntityContainer)ba.GetBlockEntity(atlas.LivePos(cart.Id, 1, 0, 0)); box.Inventory[0].Itemstack = new ItemStack(sapi.World.GetItem(new AssetLocation("game:ingot-iron")), 5); box.Inventory[0].MarkDirty(); box.MarkDirty(true); yield return .3; cart.SetTag("sld.cart", FormattableString.Invariant($"{cart.Mass:R}")); }
            Check("a loaded cart is there to be saved", cart != null && cart.BlockCount == 3 && cart.Mass > 79, $"{cart?.BlockCount} parts, {cart?.Mass:0.0} kg");
            sled.SetTag("sld.savepose", FormattableString.Invariant($"{sled.Position.X:R};{sled.Position.Y:R};{sled.Position.Z:R}"));

            Check("sled restart setup saved 4-wolf sled, brake tag, snow hook & 0-wolf hooked sled",
                launched && hitched == 4 && hook != null && soloHook != null,
                $"launch={launched}, gang={hitched}/4, hook={hook != null}, soloHook={soloHook != null}, brakeTag={sled?.Tags.GetValueOrDefault(SledTeamSystem.SledBrakeTag)}");
        }

        /// <summary>A world that an older version has saved, with one of its high sleds, four wolves on old towlines, its claw down, and two snow hooks. This version opens it.</summary>
        IEnumerable<double> TestOldWorld()
        {
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; int tx = sp.X + 24, tz = sp.Z + 24;
            foreach (var w in EnsureChunks(tx - 16, tx + 120, 10, tz - 16, tz + 24)) yield return w; for (int w = 0; w < 50 && atlas.GetAllBodies().Count == 0; w++) yield return .1; yield return 1.2;
            ISubGridBody Of(string tag) => atlas.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey(tag)); ISubGridBody sled = Of("sld.savepose"), solo = Of("sld.solo");
            double off = sled?.Tags["sld.savepose"].Split(';') is { Length: 3 } s ? sled.Position.DistanceTo(double.Parse(s[0], CultureInfo.InvariantCulture), double.Parse(s[1], CultureInfo.InvariantCulture), double.Parse(s[2], CultureInfo.InvariantCulture)) : 999;
            Check("both sleds of the old world are there, where they were left", sled != null && solo != null && off < .4 && sled.BlockCount == 16, $"sled {sled != null}, the one without a team {solo != null}, {off:0.00} blocks off, {sled?.BlockCount} of 16 blocks"); if (sled == null) yield break;
            // its team was tied to it when the old version was last closed
            bool Tied(Entity e) => atlas.Ropes.Any(r => r.A.Tie == RopeTie.Entity && r.A.EntityId == e.EntityId || r.B.Tie == RopeTie.Entity && r.B.EntityId == e.EntityId); List<EntityAgent> wolves = new(); for (int k = 0; k < 50 && (wolves.Count < 4 || wolves.Any(Tied)); k++) { yield return .1; wolves = sapi.World.GetEntitiesAround(sled.Position, 40, 20, e => e.Alive && e.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed)).OfType<EntityAgent>().ToList(); } foreach (var w in wolves) Drive(w);
            string unknown = string.Join(" ", new[] { "gangline", "sledharness", "snowhook" }.Where(c => sapi.World.GetItem(new AssetLocation("sledwerks", c)) == null)); var team = sleds.GetTeam(sled.Id);
            Check("the four wolves of the high sled are let go and still wear their harness, the claw is down, both hooks hold", wolves.Count == 4 && !wolves.Any(Tied) && (team == null || team.Traces.Count == 0) && sled.GetSignal("brake") > .5 && team?.SnowHooked == true && sleds.GetTeam(solo?.Id ?? default)?.SnowHooked == true && unknown == "", $"{wolves.Count} of 4 wolves, {wolves.Count(Tied)} still tied, claw {sled.GetSignal("brake"):0}, hook {team?.SnowHooked}, the other hook {sleds.GetTeam(solo?.Id ?? default)?.SnowHooked}, items that are gone: '{unknown}'"); if (wolves.Count < 4) yield break;
            var lines = atlas.Ropes.Where(r => r.Spec?.Kind == SledTeamSystem.SnowHookKind).ToList(); int At(ISubGridBody b) => lines.Count(r => b != null && (r.A.Tie == RopeTie.Body ? r.A.BodyId : r.B.BodyId) == b.Id);
            Check("the hooks of the old world have one straight line each, from the stern of their own sled", lines.Count == 2 && lines.All(r => r.Spec.Straight) && At(sled) == 1 && At(solo) == 1, $"{lines.Count} lines, {lines.Count(r => r.Spec.Straight)} of them straight, {At(sled)} at the one sled and {At(solo)} at the other");
            BuildPad(tx + 25, tx + 110, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(tx + 22, 0, tz, 0)), tz - 6, tz + 14, "game:snowblock"); yield return .2;
            Check("and no darkness makes them vanish any more", wolves.All(e => e.GetBehavior<EntityBehaviorDespawn>()?.DespawnSeconds > 1e6), string.Join("/", wolves.Select(e => $"{e.GetBehavior<EntityBehaviorDespawn>()?.DespawnSeconds:0}")));

            // nobody drives the high sled any more. It turns back into blocks, and those into what they were made of
            var man = Person("finder", 995310); var ba = sapi.World.BlockAccessor; BlockPos bar = sled.GetBlockPositions().First(c => sled.GetBlockCode(c.X, c.Y, c.Z).StartsWith("sledwerks:sledhandlebar")).Copy(); man.Body.Pos.SetPos(sled.LocalToWorld(new Vec3d(bar.X, bar.Y, bar.Z + .5)));
            sleds.UseHandlebarAboard(man.Player, sled, bar, false); bool refused = sleds.GetTeam(sled.Id)?.DriverUid == null && man.Told.Contains("sledwerks-sled-old-ready");
            // tied to it once more, with the old towline and with a coil: neither holds a wolf there. Its harness comes off by hand, and the others go before a new sled
            bool noLine = sleds.HitchGangline(man.Player, wolves[0], sled, new Vec3d(3, 1, 1.5)) == null; var coil = atlas.AddRope(new RopeSpec { Kind = "ropewerks:coil-flax", Texture = "ropewerks:rope/flax", Thickness = .07, KgPerBlock = .35, Breaks = 39240, Stretch = .08, Grip = RopeGrip.Rope }, RopeEnd.ToBody(sled.Id, new Vec3d(3, 1.4, 1.5), new BlockPos(2, 1, 1, 0)), RopeEnd.ToEntity(wolves[0].EntityId, new Vec3d(0, .65, 0), 0), 9, 10); yield return 1.5; var left = atlas.GetRope(coil.Id); bool loose = left != null && left.A.Tie == RopeTie.Loose && left.B.Tie == RopeTie.Entity;
            bool bare = sleds.Unharness(man.Player, wolves[0]) && man.Bar.Any(q => q.Itemstack?.Collectible?.Code?.ToString() == "sledwerks:sledharness"); atlas.RemoveRope(coil.Id); var fresh = MakeSled("fresh", new Vec3d(tx + 34, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(tx + 34, 0, tz + 4, 0)) + 2, tz + 4)); for (int n = 1; n < 4; n++) { wolves[n].TeleportToDouble(tx + 37 + n, fresh.Position.Y + .2, tz + 4 + (n % 2 == 0 ? -.8 : .8)); yield return .2; sleds.HitchGangline(man.Player, wolves[n], fresh, Bridle, BowCell); } yield return 1.5; int before = sleds.GetTeam(fresh.Id)?.Traces.Count ?? 0;
            Check("a wolf of the old team cannot be tied to the high sled again, gives its harness back, and the others go before a new sled", noLine && loose && bare && before == 3, $"towline refused {noLine}, the coil has let go of the sled {loose}, harness in the hand {bare}, {before} of 3 before the new sled"); Despawn(wolves); atlas.RemoveBody(fresh.Id);
            sleds.PullSnowHook(man.Player, sled); var at = sled.Position.Clone(); sleds.UseHandlebarAboard(man.Player, sled, bar, true); yield return .5;
            var parts = new List<BlockPos>(); ba.WalkBlocks(new BlockPos((int)at.X - 6, (int)at.Y - 4, (int)at.Z - 6, 0), new BlockPos((int)at.X + 6, (int)at.Y + 5, (int)at.Z + 6, 0), (b, x, y, z) => { if (b.Code?.Domain == "sledwerks") parts.Add(new BlockPos(x, y, z, 0)); }); var top = parts.FirstOrDefault(q => ba.GetBlock(q).Code.Path.StartsWith("sledhandlebar"));
            bool again = top != null && sleds.LaunchSled(man.Player, top, out _); Check("the high sled of the old world cannot be driven, turns back into blocks, and cannot be readied again", refused && atlas.GetBody(sled.Id) == null && parts.Count == 16 && !again && man.Told.Contains("sledwerks-sled-old"), $"the bar refused {refused}, {parts.Count} of 16 blocks on the snow, readied again {again}");
            foreach (var q in parts) ba.BreakBlock(q, null); yield return .6; int Lying(string item) => sapi.World.GetEntitiesAround(at, 14, 10, e => e is EntityItem i && i.Itemstack?.Collectible?.Code?.ToString() == item).Sum(e => ((EntityItem)e).Itemstack.StackSize);
            int planks = Lying("game:plank-oak"), rods = Lying("game:rod-iron"), hide = Lying("game:leather-normal-plain"), copper = Lying("game:rod-copper"); Check("and its parts give back what they were made of", planks == 25 && rods == 6 && hide == 1 && copper == 1, $"{planks} of 25 planks, {rods} of 6 iron rods, {hide} of 1 leather, {copper} of 1 copper rod");
            ClearWorld();
        }

        IEnumerable<double> TestRestartAfter()
        {
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos;
            int tx = sp.X + 24, tz = sp.Z + 24;
            foreach (var w in EnsureChunks(tx - 16, tx + 32, 10, tz - 16, tz + 24)) yield return w;
            for (int w = 0; w < 50 && atlas.GetAllBodies().Count == 0; w++) yield return 0.1;
            yield return 1.2;

            var sled = atlas.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey("sld.savepose"));
            var solo = atlas.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey("sld.solo"));
            double posDelta = 999;
            if (sled != null && sled.Tags.TryGetValue("sld.savepose", out var saved) && saved.Split(';') is { Length: 3 } sp3
                && double.TryParse(sp3[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double sx)
                && double.TryParse(sp3[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sy)
                && double.TryParse(sp3[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double sz))
                posDelta = sled.Position.DistanceTo(sx, sy, sz);

            var gangRopes = atlas.Ropes.Where(r => r.Spec?.Kind == SledTeamSystem.GanglineKind && !string.IsNullOrEmpty(r.Note) && r.Note.StartsWith("gang:row=")).ToList();
            var hookRopes = atlas.Ropes.Where(r => r.Spec?.Kind == SledTeamSystem.SnowHookKind && (r.A.Tie == RopeTie.World || r.B.Tie == RopeTie.World)).ToList();
            var team = sled != null ? sleds.GetTeam(sled.Id) : null;
            var soloTeam = solo != null ? sleds.GetTeam(solo.Id) : null;
            bool brakeRestored = team != null && team.Braked && sled.GetSignal("brake") > 0.5;
            bool soloRestored = soloTeam != null && soloTeam.SnowHooked && soloTeam.Braked;

            Check("sled restart preserves pose, 4-wolf paired gangline, lead gen, brake signal, staked snow hook & 0-wolf hooked team",
                sled != null && posDelta < 0.4 && gangRopes.Count == 4 && team != null && team.Traces.Count == 4 && team.LeadGeneration >= 3
                && hookRopes.Count == 2 && team.SnowHooked && brakeRestored && soloRestored,
                $"sled={sled != null}, posDelta={posDelta:0.000}b, gang={gangRopes.Count}/4(traces={team?.Traces.Count},leadGen={team?.LeadGeneration}), hooks={hookRopes.Count}/2(hooked={team?.SnowHooked},solo={soloRestored}), brake={brakeRestored}");
            var load = atlas.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey("sld.bags")); double kg = load != null ? double.Parse(load.Tags["sld.bags"], CultureInfo.InvariantCulture) : 0; int iron = 0;
            if (load != null) foreach (var c in load.GetBlockPositions().Where(c => load.GetBlockCode(c.X, c.Y, c.Z).StartsWith("sledwerks:sledbag")).ToList()) iron += (sapi.World.BlockAccessor.GetBlockEntity(atlas.LivePos(load.Id, c.X, c.Y, c.Z)) as BlockEntityContainer)?.Inventory.Sum(q => q.StackSize) ?? 0;
            Check("bags, what is in them and the rope over them are the same after a restart", load != null && sleds.BagsOf(load.Id).Count() == 2 && sleds.BagsOf(load.Id).Sum(b => b.Straps) == 1 && iron == 22 && Math.Abs(load.Mass - kg) < 1, load == null ? "no sled" : $"{sleds.BagsOf(load.Id).Count()} bags with {iron} of 22 ingots, {sleds.BagsOf(load.Id).Sum(b => b.Straps)} strap, {load.Mass:0} kg, before {kg:0}");
            var cart = atlas.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey("sld.cart")); double was = cart != null ? double.Parse(cart.Tags["sld.cart"], CultureInfo.InvariantCulture) : 0; string parts = cart == null ? "no cart" : string.Join(" ", cart.GetBlockPositions().OrderBy(c => c.X).Select(c => cart.GetBlockCode(c.X, c.Y, c.Z))); int bars = cart == null ? 0 : (sapi.World.BlockAccessor.GetBlockEntity(atlas.LivePos(cart.Id, 1, 0, 0)) as BlockEntityContainer)?.Inventory.Sum(q => q.StackSize) ?? 0;
            Check("a cart is the same after a restart, with what is in it", parts == "sledwerks:sledhandlebar-lowroll-east sledwerks:sledbed-wheel-bed-east sledwerks:sledbed-wheel-bow-east" && bars == 5 && Math.Abs(cart.Mass - was) < .5, $"{parts}, {bars} of 5 ingots, {cart?.Mass:0.0} kg, before {was:0.0}");
            ClearWorld();
        }

        // ============================================================
        // P05: Cross-Mod Interop (SledWerks + freshly built Horizons & Hulls + RopeWerks)
        // ============================================================
        IEnumerable<double> TestInterop()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos;
            int ox = sp.X + 16, oz = sp.Z + 16;
            foreach (var w in EnsureChunks(ox - 16, ox + 56, 10, oz - 16, oz + 36)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0)));
            BuildPad(ox - 6, ox + 48, ty, oz - 6, oz + 28, "game:snowblock");
            yield return 0.1;

            bool hhLoaded = sapi.ModLoader.IsModEnabled("horizonshulls");

            // 1. Real hitched 2-wolf SledWerks snow pull WITH Horizons & Hulls DraftSystem loaded (must NOT clobber SledWerks pull!)
            var pullSled = MakeSled("interop-pull", new Vec3d(ox + 2, ty + 2, oz + 16));
            yield return 0.25;
            var pwL = SpawnAnimal("game:wolf-eurasian-adult-male", ox + 7.2, ty + 1.05, oz + 15.3, generation: 3);
            var pwR = SpawnAnimal("game:wolf-eurasian-adult-male", ox + 7.2, ty + 1.05, oz + 16.7, generation: 3);
            yield return 0.1;
            sleds.TryHarness(null, pwL, null);
            sleds.TryHarness(null, pwR, null);
            sleds.HitchGangline(null, pwL, pullSled, Bridle);
            sleds.HitchGangline(null, pwR, pullSled, Bridle);
            double pullX0 = pullSled.Position.X;
            sleds.CommandTeam(pullSled.Id, pace: 2, headingRad: 0.0, braked: false);
            for (int i = 0; i < 90; i++) yield return 0.05;
            double interopPull = pullSled.Position.X - pullX0;
            Despawn(new Entity[] { pwL, pwR });
            ClearWorld();

            // 2. Runner sled grips a Horizons & Hulls plank ship deck without skating off
            var deck = atlas.CreateBody("interop-deck", new Vec3d(ox + 4, ty + 2, oz + 4));
            for (int x = -3; x <= 3; x++) for (int z = -3; z <= 3; z++) deck.SetBlock(x, 0, z, "horizonshulls:planking-oak");
            deck.IsAnchored = true;
            var sled = MakeSled("interop-sled", new Vec3d(ox + 4, ty + 4, oz + 4));
            yield return 0.5;
            double x0 = sled.Position.X;
            sled.Wake();
            sled.LinearVelocity = new Vec3d(2.0, 0, 0);
            for (int i = 0; i < 40; i++) yield return 0.05;
            double deckSlide = Math.Abs(sled.Position.X - x0);
            double endV = Math.Sqrt(sled.LinearVelocity.X * sled.LinearVelocity.X + sled.LinearVelocity.Z * sled.LinearVelocity.Z);

            // 3. Cross-mod unharness fidelity (zero harness transmutation in EITHER direction)
            var p1 = Person("interop-p1", 995301);
            var p2 = Person("interop-p2", 995302);
            var wSled = SpawnAnimal("game:wolf-eurasian-adult-male", ox + 10, ty + 1.05, oz + 4, generation: 2);
            var wHh = SpawnAnimal("game:wolf-eurasian-adult-male", ox + 12, ty + 1.05, oz + 4, generation: 2);
            yield return 0.1;
            bool sledHar = sleds.TryHarness(null, wSled, null)
                && wSled.WatchedAttributes.GetString(SledTeamSystem.AttrHarnessItem, "") == "sledwerks:sledharness";

            var draftSys = sapi.ModLoader.Systems.FirstOrDefault(s => s.GetType().FullName == "HorizonsHulls.DraftSystem");
            bool noTransmute = false;
            if (draftSys != null)
            {
                var eqM = draftSys.GetType().GetMethod("EquipHarness");
                var unM = draftSys.GetType().GetMethod("Unharness");
                bool hhHar = eqM != null && (bool)eqM.Invoke(draftSys, new object[] { null, null, wHh });
                bool hhTagged = wHh.WatchedAttributes.GetString(SledTeamSystem.AttrHarnessItem, "") == "horizonshulls:harness";
                // SledWerks leaves the harness of Horizons & Hulls to that mod, which gives back what it was
                bool left = !sleds.Unharness(p1.Player, wHh) && wHh.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed) && wHh.WatchedAttributes.GetString(SledTeamSystem.AttrHarnessItem, "") == "horizonshulls:harness";
                bool un1 = unM != null && (bool)unM.Invoke(draftSys, new object[] { p1.Player, wHh });
                string got1 = p1.Bar.FirstOrDefault(s => !s.Empty)?.Itemstack?.Collectible?.Code?.ToString() ?? "";
                // H&H DraftSystem unharnessing a SledWerks-harnessed wolf must return sledwerks:sledharness
                bool un2 = unM != null && (bool)unM.Invoke(draftSys, new object[] { p2.Player, wSled });
                string got2 = p2.Bar.FirstOrDefault(s => !s.Empty)?.Itemstack?.Collectible?.Code?.ToString() ?? "";
                noTransmute = hhHar && hhTagged && left && un1 && got1 == "horizonshulls:harness" && un2 && got2 == "sledwerks:sledharness";
            }

            // 4. Foreign-body handlebar guard: ParkSled must refuse a foreign Horizons & Hulls body even if it holds a sledhandlebar block
            deck.SetBlock(0, 1, 0, "sledwerks:sledhandlebar-low-east");
            bool foreignParkRefused = !sleds.ParkSled(p1.Player, deck) && atlas.GetBody(deck.Id) != null;

            Despawn(new Entity[] { wSled, wHh });
            ClearWorld();

            Check("cross-mod interop with Horizons & Hulls: active 2-wolf sled pull unblocked, zero harness transmutation both ways, foreign-body handlebar guard, and ship-deck grip holds",
                hhLoaded && interopPull > 6.0 && sledHar && noTransmute && foreignParkRefused && deckSlide < 1.5 && endV < 0.25,
                $"hhLoaded={hhLoaded}, pull2W={interopPull:0.00}b, sledHar={sledHar}, noTransmute={noTransmute}, foreignGuard={foreignParkRefused}, deckSlide={deckSlide:0.00}b, endV={endV:0.00}");
        }

        // ============================================================
        // P04 Live-Client Visual Showcase Scene (isolated scratch capture)
        // ============================================================
        Guid visualSledId;

        IEnumerable<double> SetupVisualScene()
        {
            ClearWorld();
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos;
            int ox = sp.X, oz = sp.Z;
            foreach (var w in EnsureChunks(ox - 16, ox + 72, 10, oz - 16, oz + 24)) yield return w;
            int ty = Math.Max(4, sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0)));
            BuildPad(ox - 10, ox + 64, ty, oz - 12, oz + 16, "game:snowblock", sync: true);
            var ba = sapi.World.BlockAccessor;
            // Showcase parts row ashore along z = oz - 5
            int px = ox + 2; foreach (string part in new[] { "sledbed-wood-bow", "sledbed-bone-bow", "sledbed-iron-bow", "sledhandlebar-low" }) { ba.SetBlock(Id($"sledwerks:{part}-east"), new BlockPos(px, ty + 1, oz - 5, 0)); px += 2; }
            yield return 0.15;

            var sled = MakeSled("visual-sled", new Vec3d(ox + 4, ty + 2, oz + 2));
            visualSledId = sled.Id;
            yield return 0.25;
            for (int row = 0; row < 2; row++)
                for (int sIdx = 0; sIdx < 2; sIdx++)
                {
                    int side = sIdx == 0 ? -1 : 1;
                    var wolf = SpawnAnimal("game:wolf-eurasian-adult-male", ox + 8.5 + row * 2.2, ty + 1.05, oz + 2 + side * 0.72, generation: 3 + row);
                    sleds.TryHarness(null, wolf, null);
                    sleds.HitchGangline(null, wolf, sled, Bridle, forceRow: row, forceSide: side);
                }
            sleds.StakeSnowHook(null, null, new BlockPos(ox + 2, ty, oz + 2, 0), explicitBody: sled);
            yield return 0.2;
            Check("visual showcase scene ready", true, $"origin=({ox},{ty},{oz}) sled={sled.Position}");
        }

        IEnumerable<double> RunVisualScene()
        {
            var sled = atlas.GetBody(visualSledId) ?? atlas.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey(SledTeamSystem.SledTag));
            if (sled == null) { Check("visual run", false, "no sled"); yield break; }
            sleds.PullSnowHook(null, sled);
            var player = sapi.World.AllOnlinePlayers.FirstOrDefault() as IServerPlayer;
            if (player != null)
            {
                var barAt = sled.LocalToWorld(AtBar);
                player.Entity.TeleportToDouble(barAt.X, barAt.Y, barAt.Z);
                yield return 0.7;
                sleds.UseHandlebarAboard(player, sled, Bar, false);
                sleds.HandleInput(player, new SledInputPacket { PaceStep = 1 });
                sleds.HandleInput(player, new SledInputPacket { PaceStep = 1 });
            }
            else sleds.CommandTeam(sled.Id, pace: 2, headingRad: 0.0, braked: false);
            for (int i = 0; i < 120; i++) yield return 0.05;
            var team = sleds.GetTeam(sled.Id);
            Check("visual run active", team != null && team.Pace >= 2, $"pos={sled.Position} spd={sled.LinearVelocity.Length():0.0} driver={team?.DriverUid}");
        }
    }
}
