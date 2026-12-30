using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using AtlasCore.Physics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SledWerks
{
    /// <summary>
    /// A bag for the sled (<c>sledwerks:sledbag-{side|back}-{on|lying}-{north|east|south|west}</c>). The small one hangs on the side rail of a sled bed, the big one lies on the bed.
    /// Anywhere else it simply lies on the ground. It is a block with a chest's insides, so Atlas Core weighs it with all that is in it, right where it hangs.
    /// </summary>
    public sealed class BlockSledBag : Block
    {
        public BlockFacing Side => BlockFacing.FromCode(Variant["side"]) ?? BlockFacing.NORTH;
        public bool Big => Variant["size"] == "back";
        /// <summary>It hangs on a rail or lies on a bed. Otherwise it lies on the ground.</summary>
        public bool Hangs => Variant["lie"] == "on";

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer by, ItemStack stack, BlockSelection sel, ref string failure)
        {
            // The bed is low, and people look down on it: any click on it will do.
            var ba = world.BlockAccessor; if (sel.Face != null && ba.GetBlock(sel.Position.AddCopy(sel.Face.Opposite)) is BlockSledBed at)
            {
                var bed = sel.Position.AddCopy(sel.Face.Opposite); var right = at.Side.GetCW(); var hit = sel.HitPosition ?? new Vec3d(.5, .5, .5); string half = SledShape.Half(ba, bed, at);          // half of a wide bed has one rail
                var to = Big ? BlockFacing.UP : half == "right" ? right : half == "left" ? right.Opposite : sel.Face == right || sel.Face == right.Opposite ? sel.Face : (hit.X - .5) * right.Normali.X + (hit.Z - .5) * right.Normali.Z > 0 ? right : right.Opposite;
                if (to != sel.Face) { sel = sel.Clone(); sel.Position = bed.AddCopy(to); sel.Face = to; }
            }
            string lie = "lying"; var side = SledModSystem.FacingFromLook(by?.Entity);
            if (Big ? world.BlockAccessor.GetBlock(sel.Position.DownCopy()) is BlockSledBed under && (side = under.Side) != null : RailBeside(world, sel, ref side)) lie = "on";
            else if (!world.BlockAccessor.GetBlock(sel.Position.DownCopy()).CanAttachBlockAt(world.BlockAccessor, this, sel.Position.DownCopy(), BlockFacing.UP)) { failure = "requiresolidground"; return false; }
            if (!CanPlaceBlock(world, by, sel, ref failure)) return false;
            if (world.GetBlock(CodeWithVariants(new[] { "lie", "side" }, new[] { lie, side.Code })) is not { } b) { failure = "__ignore__"; return false; }
            world.BlockAccessor.SetBlock(b.Id, sel.Position, stack);
            return true;
        }

        /// <summary>The clicked rail first, then any other one next to this place.</summary>
        static bool RailBeside(IWorldAccessor world, BlockSelection sel, ref BlockFacing side)
        {
            foreach (var f in BlockFacing.HORIZONTALS.OrderBy(f => sel.Face != null && f == sel.Face.Opposite ? 0 : 1))
                if (world.BlockAccessor.GetBlock(sel.Position.AddCopy(f)) is BlockSledBed bed && bed.Side != f && bed.Side != f.Opposite) { side = f; return true; }
            return false;
        }

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel) => BlockSledBed.Open(world, byPlayer, blockSel);

        public override AssetLocation GetRotatedBlockCode(int angle) => CodeWithVariant("side", SledModSystem.RotatedFacing(Side, angle / 90).Code);
        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer by, float much = 1) => new[] { OnPickBlock(world, pos) };
        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) => new(world.GetBlock(CodeWithVariants(new[] { "lie", "side" }, new[] { "lying", "north" })) ?? this);
        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer) =>
            new[] { new WorldInteraction { ActionLangCode = "sledwerks:use-sledbag", MouseButton = EnumMouseButton.Right } };
    }

    /// <summary>
    /// What holds the bags on a sled. The motion of the sled pulls at every bag: its mass times what it feels in starts, stops, turns and on a slope.
    /// It holds by itself up to a point. What is above that goes into the ropes that are tied over it, and a rope bears what a rope of its kind bears in RopeWerks.
    /// </summary>
    sealed class BagHold
    {
        /// <summary>Cloth and leather on wood: part of what the bag presses down with.</summary>
        const double Rubs = 0.35;
        /// <summary>What the loops over the rail bear, and what the rails on both sides of the bed hold back, in newtons.</summary>
        const double Loops = 400, Rails = 220;
        /// <summary>A knock much shorter than this many seconds does not count, or every bump in the snow and every twitch of a tight rope would.</summary>
        const double Blink = 0.1;

        sealed class Bag { public BlockPos Cell; public bool Big; public Vec3d At, Was, Soft = new(0, -9.81, 0), Felt = new(0, -9.81, 0); public double Kg, Pull; public int Waits; public readonly List<(Guid Rope, double Breaks)> Straps = new(); }
        sealed class Load { public long Version = -1; public readonly List<Bag> Bags = new(); }

        readonly ICoreServerAPI sapi; readonly IAtlasPhysicsApi atlas; readonly Action<Guid, string, object[]> tell; readonly System.Func<Guid, IPlayer> driver; readonly Dictionary<Guid, Load> loads = new();
        public BagHold(ICoreServerAPI sapi, IAtlasPhysicsApi atlas, Action<Guid, string, object[]> tell, System.Func<Guid, IPlayer> driver) { this.sapi = sapi; this.atlas = atlas; this.tell = tell; this.driver = driver; }

        /// <summary>What pulls at a bag right now in newtons, what it holds by itself, and how many ropes are over it. For checks.</summary>
        public IEnumerable<(BlockPos Cell, double Kg, double Pull, double Holds, int Straps)> Look(Guid sled) => loads.TryGetValue(sled, out var l) ? l.Bags.Select(b => (b.Cell, b.Kg, b.Pull, Holds(b), b.Straps.Count)) : Enumerable.Empty<(BlockPos, double, double, double, int)>();

        static double Holds(Bag b) => (b.Big ? Rails : Loops) + Rubs * b.Kg * Math.Max(0, -b.Felt.Y);

        /// <summary>Every step of the physics, for one sled. Without bags it costs one lookup.</summary>
        public void Feel(ISubGridBody sled, double dt)
        {
            if (dt <= 0 || !loads.TryGetValue(sled.Id, out var load)) return;
            foreach (var b in load.Bags)
            {
                var v = sled.VelocityAt(sled.LocalToWorld(b.At)); var was = b.Was ?? v; b.Was = v;
                var felt = sled.DirectionToLocal(new Vec3d((was.X - v.X) / dt, (was.Y - v.Y) / dt - 9.81, (was.Z - v.Z) / dt)); double k = dt / (dt + Blink);
                b.Soft.Add((felt.X - b.Soft.X) * k, (felt.Y - b.Soft.Y) * k, (felt.Z - b.Soft.Z) * k); b.Felt.Add((b.Soft.X - b.Felt.X) * k, (b.Soft.Y - b.Felt.Y) * k, (b.Soft.Z - b.Felt.Z) * k);
                b.Pull = Math.Max(b.Pull, b.Kg * Math.Sqrt(b.Felt.X * b.Felt.X + b.Felt.Z * b.Felt.Z + Math.Pow(Math.Max(0, b.Felt.Y), 2)));
            }
        }

        /// <summary>Five times a second: which bags there are, what is tied over them, and whether it all still holds.</summary>
        public void Check(IEnumerable<ISubGridBody> sleds, IReadOnlyCollection<IRope> ropes)
        {
            var seen = new HashSet<Guid>();
            foreach (var sled in sleds)
            {
                seen.Add(sled.Id); if (!loads.TryGetValue(sled.Id, out var load)) load = new Load();
                if (load.Version != sled.BlocksVersion) { load.Version = sled.BlocksVersion; Find(sled, load); }
                if (load.Bags.Count == 0) { loads.Remove(sled.Id); continue; }
                loads[sled.Id] = load; Straps(sled, load, ropes);
                foreach (var b in load.Bags.ToList())
                {
                    b.Kg = Paper.Weighs(sled, b.Cell.X, b.Cell.Y, b.Cell.Z); double pull = b.Pull, over = pull - Holds(b); b.Pull = 0; if (over <= 0) continue;
                    if (b.Straps.Count == 0 && b.Waits > 0) { b.Waits--; continue; }          // there was no place for it to lie. The search is long, so it comes again in three seconds and not at every look
                    sapi.Logger.Debug("[SledWerks] bag at {0}: {1:0} kg, {2:0} N pull at it, it holds {3:0} N, {4} straps, felt {5:0.0}/{6:0.0}/{7:0.0}", b.Cell, b.Kg, pull, Holds(b), b.Straps.Count, b.Felt.X, b.Felt.Y, b.Felt.Z);
                    if (b.Straps.Count == 0) { if (Fall(sled, b)) load.Version = -1; else b.Waits = 15; continue; }
                    // every rope goes up on one side and down on the other, so it holds twice
                    var weakest = b.Straps.OrderBy(s => s.Breaks).First(); if (over / (2 * b.Straps.Count) <= weakest.Breaks) continue;
                    atlas.TieRope(weakest.Rope, true, RopeEnd.Loose()); sapi.World.PlaySoundAt(new AssetLocation("game:sounds/effect/toolbreak"), sled.Position.X, sled.Position.Y, sled.Position.Z, null, true, 24); tell(sled.Id, "strap-broke", Array.Empty<object>());
                }
            }
            if (loads.Count > seen.Count) foreach (var id in loads.Keys.Where(k => !seen.Contains(k)).ToList()) loads.Remove(id);
        }

        void Find(ISubGridBody sled, Load load)
        {
            var old = load.Bags.ToList(); load.Bags.Clear();
            foreach (var c in sled.GetBlockPositions())
            {
                if (sled.GetBlockCode(c.X, c.Y, c.Z) is not { } code || !code.StartsWith("sledwerks:sledbag-", StringComparison.Ordinal)) continue;
                if (old.FirstOrDefault(o => o.Cell.Equals(c)) is { } same) { load.Bags.Add(same); continue; }
                bool big = code.StartsWith("sledwerks:sledbag-back-", StringComparison.Ordinal); var side = BlockFacing.FromCode(code[(code.LastIndexOf('-') + 1)..]) ?? BlockFacing.NORTH;
                var at = big ? new Vec3d(c.X + .5, c.Y - .28, c.Z + .5) : new Vec3d(c.X + .5 + side.Normali.X * .38, c.Y + .4, c.Z + .5 + side.Normali.Z * .38);
                load.Bags.Add(new Bag { Cell = c.Copy(), Big = big, At = at, Kg = Paper.Weighs(sled, c.X, c.Y, c.Z) });
            }
        }

        /// <summary>A tight rope with both ends on the sled holds a bag when it is tied to that bag or goes over it.</summary>
        static void Straps(ISubGridBody sled, Load load, IReadOnlyCollection<IRope> ropes)
        {
            foreach (var b in load.Bags) b.Straps.Clear();
            foreach (var r in ropes)
            {
                if (r.A.Tie != RopeTie.Body || r.B.Tie != RopeTie.Body || r.A.BodyId != sled.Id || r.B.BodyId != sled.Id || r.Spec == null) continue;
                double way = 0; var last = r.A.At; foreach (var g in r.Guides) { way += last.DistanceTo(g.At.At); last = g.At.At; } if (r.Length > (way + last.DistanceTo(r.B.At)) * 1.1 + .1) continue;          // it hangs loose
                foreach (var b in load.Bags)
                {
                    bool tied = b.Cell.Equals(r.A.Cell) || b.Cell.Equals(r.B.Cell);
                    if (tied || r.Guides.Any(g => b.Cell.Equals(g.At.Cell))) b.Straps.Add((r.Id, r.Spec.Breaks * Math.Min(r.A.KnotFactor, r.B.KnotFactor)));
                }
            }
        }

        /// <summary>It comes off and lies beside the track, with everything that was in it.</summary>
        bool Fall(ISubGridBody sled, Bag b)
        {
            var ba = sapi.World.BlockAccessor; string code = sled.GetBlockCode(b.Cell.X, b.Cell.Y, b.Cell.Z); if (code == null || atlas.LivePos(sled.Id, b.Cell.X, b.Cell.Y, b.Cell.Z) is not { } live) return false;
            var lying = sapi.World.GetBlock(new AssetLocation(code.Replace("-on-", "-lying-"))); if (lying == null) return false;
            var push = sled.DirectionToWorld(new Vec3d(b.Felt.X, 0, b.Felt.Z)); double far = Math.Sqrt(push.X * push.X + push.Z * push.Z); if (far > 1e-3) push.Mul(1.2 / far);
            var from = sled.LocalToWorld(b.At); BlockPos to = null; var who = driver(sled.Id);
            // On somebody else's land they could not pick it up again.
            bool Theirs(BlockPos p) => sapi.World.Claims?.Get(p) is not { Length: > 0 } || who != null && sapi.World.Claims.TestAccess(who, p, EnumBlockAccessFlags.BuildOrBreak) == EnumWorldAccessResponse.Granted;
            // Not under the sled, and not where it is about to slide: a bag in front of the bow is a kerb. In a stop it is thrown forward and rolls off to the side.
            var cells = sled.GetBlockPositions(); double x0 = cells.Min(c => c.X), x1 = cells.Max(c => c.X) + 1, z0 = cells.Min(c => c.Z), z1 = cells.Max(c => c.Z) + 1; var goes = sled.DirectionToLocal(sled.LinearVelocity); double Ahead(double v) => Math.Clamp(v, -8, 8) * .6;
            bool InTheWay(BlockPos p) { var l = sled.WorldToLocal(new Vec3d(p.X + .5, sled.Position.Y, p.Z + .5)); return l.X > x0 + Math.Min(0, Ahead(goes.X)) - .75 && l.X < x1 + Math.Max(0, Ahead(goes.X)) + .75 && l.Z > z0 + Math.Min(0, Ahead(goes.Z)) - .75 && l.Z < z1 + Math.Max(0, Ahead(goes.Z)) + .75; }
            var spots = new List<(double X, double Z, double Far)>(); for (int dx = -4; dx <= 4; dx++) for (int dz = -4; dz <= 4; dz++) { double ex = dx - push.X, ez = dz - push.Z; spots.Add((from.X + dx, from.Z + dz, ex * ex + ez * ez)); } spots.Sort((a, c) => a.Far.CompareTo(c.Far));
            foreach (var (sx, sz, _) in spots)
                for (int dy = 1; dy >= -4 && to == null; dy--)
                {
                    var p = new BlockPos((int)Math.Floor(sx), (int)Math.Floor(from.Y) + dy, (int)Math.Floor(sz), 0); if (p.Y < 1 || InTheWay(p)) break;
                    if (ba.GetBlock(p).IsReplacableBy(lying) && !ba.GetBlock(p, BlockLayersAccess.Fluid).IsLiquid() && ba.GetBlock(p.DownCopy()).CanAttachBlockAt(ba, lying, p.DownCopy(), BlockFacing.UP) && Theirs(p)) to = p;
                }
            if (to == null) return false;          // nowhere to lie, over water or on somebody else's land: then it stays where it is
            var inside = new TreeAttribute(); if (ba.GetBlockEntity(live) is BlockEntityContainer box) { foreach (var p in sapi.World.AllOnlinePlayers) p.InventoryManager?.CloseInventory(box.Inventory); box.ToTreeAttributes(inside); }
            else if (sled.GetBlockEntityData(b.Cell.X, b.Cell.Y, b.Cell.Z) is { Length: > 0 } kept) inside.FromBytes(kept); else return false;          // the container could not be made aboard: what it holds is kept, and without that the bag stays
            if (!sled.SetBlock(b.Cell.X, b.Cell.Y, b.Cell.Z, null)) return false;
            ba.SetBlock(lying.Id, to); inside.SetInt("posx", to.X); inside.SetInt("posy", to.Y); inside.SetInt("posz", to.Z); inside.SetInt("forBlockId", lying.Id);
            if (ba.GetBlockEntity(to) is { } be) { be.FromTreeAttributes(inside, sapi.World); be.MarkDirty(true); }
            sapi.World.PlaySoundAt(new AssetLocation("game:sounds/block/cloth"), to.X + .5, to.Y + .5, to.Z + .5, null, true, 24); tell(sled.Id, b.Big ? "bag-off-back" : "bag-off-side", new object[] { Math.Round(b.Kg) }); return true;
        }
    }
}
