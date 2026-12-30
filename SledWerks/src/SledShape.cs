using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace SledWerks
{
    /// <summary>
    /// What a sled can look like. It is long and low: one or two rows of beds, a stern behind each row, and bags on and beside the beds.
    /// Nothing else stands on it, so whatever its width, the handlebar is all that rises above knee height.
    /// </summary>
    public static class SledShape
    {
        /// <summary>Rows of beds side by side, and beds one behind the other. Wheels do not steer, so of those only two.</summary>
        public const int MostRows = 2, MostBeds = 5, MostOnWheels = 2;

        static Block At(IBlockAccessor ba, BlockPos pos) => ba.GetBlock(pos, BlockLayersAccess.Solid);
        static BlockFacing Points(Block b) => b is BlockSledBed bed ? bed.Side : b is BlockSledHandlebar { Low: true } stern ? stern.Side : null;

        static bool Rolls(Block b) => b is BlockSledBed { Rolls: true };

        /// <summary>A bed beside a bed of its kind and a stern beside a stern, both pointing the same way, are the two halves of one wide sled.</summary>
        static bool Beside(Block one, Block other) => one != null && other != null && one.GetType() == other.GetType() && Rolls(one) == Rolls(other) && Points(one) is { } way && Points(other) == way;

        /// <summary>The half that stands here: "left" or "right" of a wide sled, or nothing for a narrow one.</summary>
        internal static string Half(IBlockAccessor ba, BlockPos pos, Block here)
        {
            var right = Points(here).GetCW(); bool r = Beside(here, At(ba, pos.AddCopy(right))), l = Beside(here, At(ba, pos.AddCopy(right.Opposite)));
            return r == l ? "" : r ? "left" : "right";
        }

        /// <summary>The way a part has to point here: as the sled it is put to, or else the way the player looks.</summary>
        internal static BlockFacing Way(IWorldAccessor world, IPlayer by, BlockPos at)
        {
            foreach (bool inLine in new[] { true, false })
                foreach (var f in BlockFacing.HORIZONTALS)
                    if (Points(At(world.BlockAccessor, at.AddCopy(f))) is { } way && (way.Axis == f.Axis) == inLine) return way;
            return SledModSystem.FacingFromLook(by?.Entity);
        }

        /// <summary>Whether a part put here makes the sled wider or longer than a sled gets. Then the reason, for the red line.</summary>
        internal static string TooMuch(IBlockAccessor ba, BlockPos at, Block part, BlockFacing way)
        {
            int Run(BlockFacing to, System.Func<Block, bool> same) { int n = 0; for (var p = at.AddCopy(to); n <= MostBeds && same(At(ba, p)); p.Add(to)) n++; return n; }
            bool Same(Block b) => b?.GetType() == part.GetType() && Points(b) == way;
            if (part is BlockSledBed) foreach (var f in BlockFacing.HORIZONTALS) if (At(ba, at.AddCopy(f)) is BlockSledBed next && next.Side == way && Rolls(next) != Rolls(part)) return "sledmixed";
            if (1 + Run(way.GetCW(), Same) + Run(way.GetCCW(), Same) > MostRows) return "sledwide";
            return part is BlockSledBed && 1 + Run(way, Same) + Run(way.Opposite, Same) is var beds && beds > (Rolls(part) ? MostOnWheels : MostBeds) ? Rolls(part) ? "cartlong" : "sledlong" : null;
        }

        /// <summary>
        /// All blocks of the sled that this stern belongs to, the stern first. Nothing else is taken along, whatever stands next to it.
        /// Null when this is no sled, with the message that says why.
        /// </summary>
        public static List<BlockPos> Find(IWorldAccessor world, BlockPos stern, out string why, out object[] with)
        {
            var ba = world.BlockAccessor; why = null; with = Array.Empty<object>();
            if (At(ba, stern) is not BlockSledHandlebar bar) { why = "sled-nostern"; return null; }
            if (!bar.Low) { why = "sled-old"; return null; }
            var ahead = bar.Side; var right = ahead.GetCW(); var found = new List<BlockPos> { stern.Copy() };
            foreach (var side in new[] { right, right.Opposite }) for (var p = stern.AddCopy(side); Beside(bar, At(ba, p)); p.Add(side)) found.Add(p.Copy());
            if (found.Count > MostRows) { why = "sled-uneven"; return null; }
            var back = found.ToList(); int beds = 0;
            for (int k = 1; ; k++)
            {
                var row = back.Select(p => p.AddCopy(ahead.Normali.X * k, 0, ahead.Normali.Z * k)).ToList(); int have = row.Count(p => At(ba, p) is BlockSledBed b && b.Side == ahead);
                if (have == 0) break;
                if (have < row.Count) { why = "sled-uneven"; return null; }
                if (row.Concat(found.Skip(back.Count).Take(1)).Select(p => Rolls(At(ba, p))).Distinct().Count() > 1) { why = "sled-mixed"; return null; }
                if (++beds > (Rolls(At(ba, row[0])) ? MostOnWheels : MostBeds)) { why = Rolls(At(ba, row[0])) ? "sled-long-wheels" : "sled-long"; with = new object[] { beds - 1 }; return null; }
                found.AddRange(row);
            }
            if (beds == 0) { why = "sled-nobed"; return null; }
            foreach (var p in found.ToList())
            {
                var here = At(ba, p); var over = p.UpCopy(); var top = At(ba, over);
                if (here is BlockSledBed && top is BlockSledBag { Big: true, Hangs: true }) { found.Add(over); over = over.UpCopy(); top = At(ba, over); }
                if (top != null && top.Id != 0 && top.Replaceable < 6000) { why = "sled-ontop"; with = new object[] { top.GetPlacedBlockName(world, over) }; return null; }
                foreach (var side in new[] { right, right.Opposite })
                {
                    var next = p.AddCopy(side); if (found.Contains(next)) continue; var b = At(ba, next);
                    if (Points(b) == ahead) { why = "sled-uneven"; return null; }          // a bed too many, or somebody else's sled
                    if (here is BlockSledBed && b is BlockSledBag { Big: false, Hangs: true } bag && bag.Side == side.Opposite) found.Add(next);
                }
            }
            return found;
        }

        /// <summary>Whether this is the high sled of an older version: its handlebar stands on a deck and is no stern.</summary>
        internal static bool Old(ISubGridBody sled) => sled.GetBlockPositions().Any(c => sled.GetBlockCode(c.X, c.Y, c.Z) is { } code && code.StartsWith("sledwerks:sledhandlebar-", StringComparison.Ordinal) && !code.StartsWith("sledwerks:sledhandlebar-low", StringComparison.Ordinal));

        /// <summary>The bow of a wide sled has its bridle in the middle of its front edge, and every rope that is tied to one of its halves comes to it. Null where the knot is right as it is.</summary>
        internal static RopeEnd Bridle(ISubGridBody sled, RopeEnd knot)
        {
            if (knot.Cell is not { } c || sled.GetBlockCode(c.X, c.Y, c.Z)?.Split('-') is not { Length: 4 } code || code[0] != "sledwerks:sledbed" || code[2] is not ("bowleft" or "bowright") || BlockFacing.FromCode(code[3]) is not { } ahead) return null;
            var seam = (code[2] == "bowleft" ? ahead.GetCW() : ahead.GetCCW()).Normali; var at = new Vec3d(c.X + .5 + (seam.X + ahead.Normali.X) * .5, c.Y + GameMath.Clamp(knot.At.Y - c.Y, .35, .65), c.Z + .5 + (seam.Z + ahead.Normali.Z) * .5);
            if (at.DistanceTo(knot.At) < .05) return null; var end = RopeEnd.ToBody(sled.Id, at, c); end.KnotFactor = knot.KnotFactor; return end;
        }

        /// <summary>
        /// The last word on every block that a player puts down. On top of a sled lies the big bag and nothing else, on the snow and under way alike.
        /// A readied sled takes bags, and a bed or a stern where one has been taken out, as long as its row still has another part or it lies between two rows. It does not grow under way.
        /// </summary>
        internal static bool Fits(IWorldAccessor world, Block block, BlockPos pos, out string why)
        {
            why = null; var ba = world.BlockAccessor; var under = At(ba, pos.DownCopy());
            if (under is BlockSledBed or BlockSledHandlebar { Low: true } or BlockSledBag { Hangs: true } && !(under is BlockSledBed && block is BlockSledBag { Big: true })) { why = "sledtop"; return false; }
            var atlas = world.Api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (atlas == null || !atlas.TryFindAboard(pos, out var sled, out var cell) || !sled.Tags.ContainsKey(SledTeamSystem.SledTag) || block is BlockSledBag) return true;
            if (block is not (BlockSledBed or BlockSledHandlebar { Low: true })) { why = "sledpart"; return false; }
            var ahead = (sled.Tags.TryGetValue(SledTeamSystem.SledBowTag, out var bow) ? BlockFacing.FromCode(bow) : null)?.Normali ?? BlockFacing.NORTH.Normali;
            int Along(BlockPos p) => p.X * ahead.X + p.Z * ahead.Z; int Across(BlockPos p) => p.Z * ahead.X - p.X * ahead.Z;
            var beds = new List<BlockPos>(); var sterns = new List<BlockPos>();
            foreach (var c in sled.GetBlockPositions())
                if (sled.GetBlockCode(c.X, c.Y, c.Z) is not { } code) continue;
                else if (code.StartsWith("sledwerks:sledbed-", StringComparison.Ordinal)) beds.Add(c.Copy());
                else if (code.StartsWith("sledwerks:sledhandlebar-", StringComparison.Ordinal)) sterns.Add(c.Copy());
            var all = beds.Concat(sterns).ToList(); int at = Along(cell), row = Across(cell);
            bool goes = all.All(p => p.Y == cell.Y) && beds.Count > 0 && (block is BlockSledBed
                ? at <= all.Max(Along) && at >= all.Min(Along) && row <= all.Max(Across) && row >= all.Min(Across) && sterns.All(p => Along(p) < at)
                : at == (sterns.Count > 0 ? sterns.Min(Along) : beds.Min(Along) - 1) && row <= beds.Max(Across) && row >= beds.Min(Across) && sterns.All(p => Across(p) != row));
            if (!goes) why = "sledpart"; else if (block is BlockSledBed && beds.Any(p => sled.GetBlockCode(p.X, p.Y, p.Z).StartsWith("sledwerks:sledbed-wheel-", StringComparison.Ordinal) != Rolls(block))) why = "sledmixed";
            return why == null;
        }
    }

    /// <summary>Asks <see cref="SledShape.Fits"/> about every block that is put down, on the server and in the player's own game.</summary>
    public sealed class SledShapeSystem : ModSystem
    {
        static Harmony harmony; static int users;
        public override void Start(ICoreAPI api)
        {
            if (users++ > 0) return;       // one game can be server and player at once
            harmony = new Harmony("sledwerks.shape");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Block), nameof(Block.CanPlaceBlock)), postfix: new HarmonyMethod(typeof(SledShapeSystem), nameof(StaysLow)));
        }
        public override void Dispose() { if (users == 0 || --users > 0) return; harmony?.UnpatchAll("sledwerks.shape"); harmony = null; }
        static void StaysLow(Block __instance, IWorldAccessor __0, BlockSelection __2, ref string __3, ref bool __result)
        {
            if (!__result || __0 == null || __2?.Position == null || SledShape.Fits(__0, __instance, __2.Position, out var why)) return;
            __result = false; __3 = why;
        }
    }
}
