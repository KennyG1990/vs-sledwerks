using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SledWerks
{
    /// <summary>
    /// How thick the ice of a lake is, what it carries, and what happens under a sled that is too heavy for it.
    /// The thickness follows from the temperatures of the past year. The game works those out from the date alone, so nothing has to be saved and a restart changes nothing.
    /// Ice that no sled stands on costs nothing.
    /// </summary>
    public sealed class LakeIce
    {
        /// <summary>Stefan: centimetres for the root of one degree day of frost. Under snow the frost gets through more slowly.</summary>
        public const double GrowsCm = 2.7, UnderSnow = 0.4;
        /// <summary>What a day of thaw takes away for each degree, and the skin a lake has that froze over last night.</summary>
        public const double MeltsCm = 0.5, SkinCm = 3, MostCm = 200;
        /// <summary>Gold: kilograms for the square of the thickness in centimetres, the careful value.</summary>
        public const double CarriesKg = 3.5;
        /// <summary>A load counts in full where it stands and not at all this many blocks away.</summary>
        public const double Reach = 6;
        /// <summary>From these shares of the limit on it can be heard, and seen.</summary>
        public const double Heard = 2.0 / 3, Seen = 0.9;
        /// <summary>A whole block of snow has lain for this many days, one layer of it for an eighth of them. The frost of the days before went into bare ice.</summary>
        public const double SnowDays = 24;
        const double PersonKg = 80;
        const int KeepMs = 300000, FailsAfterMs = 1500, SleepersMs = 3000, RestMs = 60000, MostSamples = 432;

        readonly ICoreServerAPI sapi;
        readonly IAtlasPhysicsApi atlas;
        readonly System.Func<Guid, SledTeamSystem.SledTeam> teamOf;
        readonly IServerNetworkChannel net;
        readonly System.Func<Guid, IPlayer> driver;
        readonly HashSet<int> ice;
        readonly Dictionary<(int, int, int), (double Cm, long Until)> known = new();
        readonly Dictionary<(int, int, int), Winter> winters = new();
        readonly Dictionary<Guid, State> sleds = new();
        sealed class State { public long Crack = -RestMs * 2, Seen = -RestMs * 2, FailsAt, Last, Holds; public double Most, Pause = 1; }
        /// <summary>The ice of a wide piece of lake as the frost alone made it. Cm[n] is its thickness before the last n days, Celsius the days themselves, the last one at the end.</summary>
        sealed class Winter { public double[] Cm, Celsius; public double Scale; public long Until; }
        readonly BlockPos at = new(0);
        readonly AssetLocation crack = new("game:sounds/block/ice"), deep = new("game:sounds/block/heavyice"), splash = new("game:sounds/environment/largesplash1");
        readonly int water;

        public LakeIce(ICoreServerAPI sapi, IAtlasPhysicsApi atlas, System.Func<Guid, SledTeamSystem.SledTeam> teamOf, System.Func<Guid, IPlayer> driver = null, IServerNetworkChannel net = null)
        {
            this.sapi = sapi; this.atlas = atlas; this.teamOf = teamOf; this.driver = driver; this.net = net;
            water = sapi.World.GetBlock(new AssetLocation("game:water-still-7"))?.Id ?? 0;
            // glaciers are of the same class in the game, but no lake
            ice = sapi.World.Blocks.Where(b => b is BlockLakeIce && b.Code?.Path.StartsWith("lakeice") == true).Select(b => b.Id).ToHashSet();
        }

        /// <summary>Centimetres of ice after these days, each with its mean temperature. "scale" is how many days of a year of 365 one of them stands for.</summary>
        public static double Thickness(IEnumerable<double> celsius, double scale, bool snow)
        {
            double cm = 0;
            foreach (double t in celsius) cm = Day(cm, t, scale, snow ? UnderSnow : 1);
            return cm;
        }
        static double Day(double cm, double celsius, double scale, double through) =>
            celsius < 0 ? Math.Min(MostCm, Math.Sqrt(cm * cm + GrowsCm * GrowsCm * -celsius * scale * through)) : Math.Max(0, cm - MeltsCm * celsius * scale);

        /// <summary>What ice of this thickness carries on one point.</summary>
        public static double Carries(double cm) => CarriesKg * cm * cm;

        bool IsIce(BlockPos p) => ice.Contains(sapi.World.BlockAccessor.GetBlock(p, BlockLayersAccess.Fluid).Id);

        /// <summary>The ice of this lake here and now, or 0 where there is none. Worked out once for a piece of sixteen blocks and then kept for some minutes.</summary>
        public double At(BlockPos p)
        {
            if (!IsIce(p)) return 0;
            var key = (p.X >> 4, p.Y, p.Z >> 4); long now = sapi.World.ElapsedMilliseconds;
            if (known.TryGetValue(key, out var k) && k.Until > now) return k.Cm;
            if (known.Count > 400) foreach (var old in known.Where(q => q.Value.Until <= now).Select(q => q.Key).ToList()) known.Remove(old);
            var w = WinterAt(p); if (w.Celsius.Length == 0) return MostCm;          // no weather known here: then nothing breaks
            double days = Snow(p) * SnowDays / w.Scale; int from = Math.Min((int)Math.Ceiling(days), w.Celsius.Length); double cm = w.Cm[from];
            for (int n = from; n > 0; n--) { double under = GameMath.Clamp(days - (n - 1), 0, 1); cm = Day(cm, w.Celsius[^n], w.Scale, 1 - under * (1 - UnderSnow)); }
            known[key] = (cm = Math.Max(SkinCm, cm), now + KeepMs); return cm;
        }

        /// <summary>How deep the snow lies on the ice of this piece, in blocks. Always read at the same four places, so that it does not matter who asks first.</summary>
        double Snow(BlockPos p)
        {
            double sum = 0; int n = 0;
            for (int i = 0; i < 4; i++)
            {
                at.Set((p.X & ~15) + 4 + (i & 1) * 8, p.Y, (p.Z & ~15) + 4 + (i >> 1) * 8); if (!IsIce(at)) continue;
                at.Y++; n++; sum += Deep(sapi.World.BlockAccessor.GetBlock(at, BlockLayersAccess.Solid));
            }
            // a narrow river may miss all four: then all of its ice is looked at
            for (int i = 0; n < 1 && i < 256; i++) { at.Set((p.X & ~15) + (i & 15), p.Y, (p.Z & ~15) + (i >> 4)); if (!IsIce(at)) continue; at.Y++; n++; sum += Deep(sapi.World.BlockAccessor.GetBlock(at, BlockLayersAccess.Solid)); }
            return n == 0 ? 0 : sum / n;
        }
        static double Deep(Block b) => b.BlockMaterial != EnumBlockMaterial.Snow ? 0 : int.TryParse(b.Variant?["height"], out int layers) ? layers / 8.0 : 1;

        /// <summary>The frost is much the same over sixty-four blocks, and to work it out is what costs.</summary>
        Winter WinterAt(BlockPos p)
        {
            var key = (p.X >> 6, p.Y, p.Z >> 6); long now = sapi.World.ElapsedMilliseconds;
            if (winters.TryGetValue(key, out var w) && w.Until > now) return w;
            if (winters.Count > 200) foreach (var old in winters.Where(q => q.Value.Until <= now).Select(q => q.Key).ToList()) winters.Remove(old);
            var days = PastYear(new BlockPos((p.X & ~63) + 32, p.Y, (p.Z & ~63) + 32, p.dimension), out double scale); int last = Math.Min(days.Count, (int)Math.Ceiling(SnowDays / scale));
            w = new Winter { Cm = new double[last + 1], Celsius = days.Skip(days.Count - last).ToArray(), Scale = scale, Until = now + KeepMs }; double cm = 0;
            for (int i = 0; i <= days.Count; i++) { if (days.Count - i <= last) w.Cm[days.Count - i] = cm; if (i < days.Count) cm = Day(cm, days[i], scale, 1); }
            return winters[key] = w;
        }

        /// <summary>The mean temperature of the days of the past year, the oldest first. "scale" is how many days of a year of 365 each of them stands for. A long year is looked at less closely, so that it costs no more than a short one.</summary>
        public List<double> PastYear(BlockPos p, out double scale)
        {
            var cal = sapi.World.Calendar; int year = Math.Max(1, cal.DaysPerYear), step = (year + MostSamples - 1) / MostSamples, per = GameMath.Clamp(MostSamples / year, 1, 4) switch { 3 => 2, var q => q }; double today = cal.TotalDays;
            var list = new List<double>(year / step + 1); scale = 365.0 / year * step; if (sapi.World.BlockAccessor.GetClimateAt(p, EnumGetClimateMode.WorldGenValues) is not { } here) return list;
            for (int d = year / step * step; d >= step; d -= step)
            {
                double sum = 0;
                for (int q = 0; q < per; q++)
                {
                    // Ten in the morning is as warm as the whole day is on average.
                    double day = per == 1 ? Math.Floor(today) - d + 10.0 / 24 : today - d + (q + 0.5) / per; if (day < 0) day += year;          // before the world began: the same season
                    sum += sapi.World.BlockAccessor.GetClimateAt(p, here, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, day)?.Temperature ?? 0;
                }
                list.Add(sum / per);
            }
            return list;
        }

        /// <summary>The ice a sled stands on: a cell of it, or nothing.</summary>
        public BlockPos Under(ISubGridBody sled)
        {
            var com = sled.LocalCenterOfMass; var w = sled.LocalToWorld(new Vec3d(com.X, SledModSystem.MinLocalY(sled), com.Z));
            return Below(w.X, w.Y, w.Z);
        }

        /// <summary>The ice somebody stands on here, also through planks or a block of snow that lies on it.</summary>
        BlockPos Below(double x, double y, double z)
        {
            var p = new BlockPos((int)Math.Floor(x), Math.Max(1, (int)Math.Floor(y - 0.15)), (int)Math.Floor(z), 0); if (IsIce(p)) return p;
            if (p.Y < 2 || sapi.World.BlockAccessor.GetBlock(p, BlockLayersAccess.Solid) is not { Id: not 0 } lies || !(lies.CollisionBoxes?.Length > 0)) return null;
            p.Y--; return IsIce(p) ? p : null;
        }

        /// <summary>Kilograms that count at this place. Two sleds side by side count together, and one that spreads its weight over its length counts for less than a point.</summary>
        public double Load(Vec3d where)
        {
            double kg = 0; Span<(double X, double Z, double R)> stand = stackalloc (double, double, double)[24]; int n = 0;
            double Counts(double x, double z) => Math.Max(0, 1 - Math.Sqrt((x - where.X) * (x - where.X) + (z - where.Z) * (z - where.Z)) / Reach);
            foreach (var b in atlas.GetAllBodies())
            {
                var team = Near(b, where); if (team.Far || Under(b) == null) continue;          // on the bank it weighs nothing here
                if (n < stand.Length) stand[n++] = (b.Position.X, b.Position.Z, b.BoundingRadius); double part = 0; var (_, x0, x1, z0, z1) = Span(b);
                Vec3d o = b.LocalToWorld(new Vec3d(x0, 0, z0)), l1 = b.LocalToWorld(new Vec3d(x1, 0, z0)), w1 = b.LocalToWorld(new Vec3d(x0, 0, z1));
                foreach (double u in stations) foreach (double v in stations) part += Counts(o.X + (l1.X - o.X) * u + (w1.X - o.X) * v, o.Z + (l1.Z - o.Z) * u + (w1.Z - o.Z) * v);
                kg += b.Mass * part / (stations.Length * stations.Length);
                if (team.Wolves != null) foreach (var l in team.Wolves.Traces) if (sapi.World.GetEntityById(l.EntityId) is { } a && Counts(a.Pos.X, a.Pos.Z) is var near && near > 0 && Below(a.Pos.X, a.Pos.Y, a.Pos.Z) != null) kg += l.Spec.MassKg * near;
            }
            foreach (var p in sapi.World.AllOnlinePlayers)
            {
                if (p.Entity is not { Alive: true } e || Math.Abs(e.Pos.Y - where.Y) > 4 || Counts(e.Pos.X, e.Pos.Z) is var part && part <= 0) continue;
                bool on = false; for (int i = 0; i < n && !on; i++) { double dx = e.Pos.X - stand[i].X, dz = e.Pos.Z - stand[i].Z; on = dx * dx + dz * dz < stand[i].R * stand[i].R; }          // on a sled, or on their own feet
                if (on || Below(e.Pos.X, e.Pos.Y, e.Pos.Z) != null) kg += PersonKg * part;
            }
            return kg;
        }
        static readonly double[] stations = { 1.0 / 6, 0.5, 5.0 / 6 };

        /// <summary>The team of this sled, and whether both are too far away to count here. A team runs up to ten blocks before the bow.</summary>
        (bool Far, SledTeamSystem.SledTeam Wolves) Near(ISubGridBody b, Vec3d where)
        {
            if (!b.Tags.ContainsKey(SledTeamSystem.SledTag)) return (true, null);
            var at = b.Position; if (Math.Abs(at.Y - where.Y) > 4) return (true, null);
            var team = teamOf(b.Id); double far = Reach + b.BoundingRadius + (team == null || team.Traces.Count == 0 ? 0 : 11);
            return (at.SquareDistanceTo(where) > far * far, team);
        }

        /// <summary>How far the blocks of a sled reach in its own directions. Looked up again when it has more or fewer of them.</summary>
        (int Blocks, double X0, double X1, double Z0, double Z1) Span(ISubGridBody b)
        {
            if (spans.TryGetValue(b.Id, out var s) && s.Blocks == b.BlockCount) return s;
            var cells = b.GetBlockPositions(); s = (b.BlockCount, 0, 0, 0, 0);
            if (cells is { Count: > 0 }) s = (b.BlockCount, cells.Min(c => c.X), cells.Max(c => c.X) + 1, cells.Min(c => c.Z), cells.Max(c => c.Z) + 1);
            if (spans.Count > 200) spans.Clear();
            return spans[b.Id] = s;
        }
        readonly Dictionary<Guid, (int Blocks, double X0, double X1, double Z0, double Z1)> spans = new();

        /// <summary>Would the ice carry it in silence even if everything near stood on one point? Most of the time it would, and then nothing has to be worked out.</summary>
        bool Plenty(ISubGridBody sled, BlockPos p)
        {
            double left = Carries(At(p)) * Heard; var where = sled.Position;
            foreach (var b in atlas.GetAllBodies())
            {
                var team = Near(b, where); if (team.Far) continue;
                left -= b.Mass; if (team.Wolves != null) foreach (var l in team.Wolves.Traces) left -= l.Spec.MassKg;
                if (left <= 0) return false;
            }
            foreach (var q in sapi.World.AllOnlinePlayers) if (q.Entity is { } e && e.Pos.SquareDistanceTo(where) < 20 * 20) left -= PersonKg;
            return left > 0;
        }

        /// <summary>A sled was heard, seen or broke through: "heard", "seen", "broke".</summary>
        public event Action<Guid, string> Told;

        /// <summary>How much of what the ice carries is used up under this sled: 1 is the limit, 0 where it stands on something else.</summary>
        public double Share(ISubGridBody sled) => Under(sled) is { } p ? Load(sled.LocalToWorld(sled.LocalCenterOfMass)) / Carries(At(p)) : 0;

        /// <summary>Five times a second for the sleds that are awake, and every three seconds for those that sleep: the thaw does not wait for them.</summary>
        public void Check(IEnumerable<ISubGridBody> all)
        {
            long now = sapi.World.ElapsedMilliseconds; bool sleepers = now >= nextSleepers; if (sleepers) nextSleepers = now + SleepersMs;
            foreach (var b in all)
            {
                if (b.IsSleeping && !sleepers) continue;
                double share = Under(b) is { } p && !Plenty(b, p) ? Share(b) : 0; sleds.TryGetValue(b.Id, out var s);
                if (share < Heard) { if (s != null) { s.FailsAt = 0; if (now - s.Crack > RestMs) sleds.Remove(b.Id); } continue; }
                if (s == null) sleds[b.Id] = s = new State();
                if (now - s.Last > SleepersMs * 2) s.FailsAt = 0;          // what was counted before it was forgotten does not count
                s.Last = now;
                // Ice works while something moves over it. Under a sled that stands it only does when the load grows, and now and then.
                bool stands = b.IsSleeping || b.LinearVelocity.LengthSq() < 0.01, more = share > s.Most + 0.05, warn = false; if (!stands) s.Most = share;
                if (share < 1) s.FailsAt = 0; else if (s.FailsAt == 0 && (now >= s.Holds || more)) { s.FailsAt = now + FailsAfterMs; warn = now - s.Seen > FailsAfterMs; }          // never without a warning
                if (warn || stands && more || now - s.Crack > s.Pause * (stands ? RestMs : share < Seen ? 2600 : 900))
                {
                    var here = b.LocalToWorld(b.LocalCenterOfMass);
                    sapi.World.PlaySoundAt(share < Seen ? crack : deep, here.X, here.Y, here.Z, null, 0.6f + (float)sapi.World.Rand.NextDouble() * 0.3f, 48, share < Seen ? 0.7f : 1f);
                    if (share >= Seen) { var on = Under(b); Cracks(here, on.Y + 1.01 + Deep(sapi.World.BlockAccessor.GetBlock(on.UpCopy(), BlockLayersAccess.Solid))); s.Seen = now; }          // on top of the snow, or nobody would see them
                    Told?.Invoke(b.Id, share < Seen ? "heard" : "seen");
                    s.Crack = now; s.Pause = 0.7 + 0.6 * sapi.World.Rand.NextDouble(); s.Most = Math.Max(s.Most, share);
                }
                if (s.FailsAt > 0 && now >= s.FailsAt) { if (!Break(b)) s.Holds = now + RestMs; s.FailsAt = 0; }
            }
            if (sleds.Count > 0 && now - swept > 10000) { swept = now; foreach (var id in sleds.Keys.Where(id => atlas.GetBody(id) == null).ToList()) sleds.Remove(id); }
        }
        long swept, nextSleepers;

        /// <summary>White lines that run out from under the sled and fade again. Whoever is near enough to see them draws them.</summary>
        void Cracks(Vec3d from, double y)
        {
            if (net == null) return; var what = new IceCrackPacket { X = from.X, Y = y, Z = from.Z, Seed = sapi.World.Rand.Next() };
            foreach (var p in sapi.World.AllOnlinePlayers) if (p is IServerPlayer { ConnectionState: EnumClientState.Playing } sp && sp.Entity?.Pos.SquareDistanceTo(from) < 64 * 64) net.SendPacket(what, sp);
        }

        /// <summary>The same three lines for everybody who sees them.</summary>
        public static void Draw(IWorldAccessor world, IceCrackPacket c)
        {
            var rnd = new Random(c.Seed);
            for (int n = 0; n < 3; n++)
            {
                double dir = rnd.NextDouble() * GameMath.TWOPI, x = c.X, z = c.Z;
                for (int i = 0; i < 26; i++)
                {
                    dir += (rnd.NextDouble() - 0.5) * 0.9; x += Math.Cos(dir) * 0.16; z += Math.Sin(dir) * 0.16; var p = new Vec3d(x, c.Y, z);
                    world.SpawnParticles(1, ColorUtil.ToRgba(230, 255, 255, 255), p, p, Vec3f.Zero, Vec3f.Zero, 5f, 0f, 0.35f, EnumParticleModel.Quad);
                }
            }
        }

        /// <summary>The ice under a sled gives way, and a block around it. False where it may not.</summary>
        bool Break(ISubGridBody b)
        {
            if (Under(b) is not { } p || water == 0) return false;
            var cells = b.GetBlockPositions(); double x0 = cells.Min(c => c.X) - 0.5, x1 = cells.Max(c => c.X) + 1.5, z0 = cells.Min(c => c.Z) - 0.5, z1 = cells.Max(c => c.Z) + 1.5;
            var hole = new HashSet<(int, int)>();
            for (double x = x0; x <= x1; x += 0.5) for (double z = z0; z <= z1; z += 0.5) { var w = b.LocalToWorld(new Vec3d(x, 0, z)); hole.Add(((int)Math.Floor(w.X), (int)Math.Floor(w.Z))); }
            var ba = sapi.World.BlockAccessor; var who = driver?.Invoke(b.Id); int gone = 0;
            // In somebody's claim the ice only gives way under those who may break it by hand as well.
            bool May(BlockPos q) => sapi.World.Claims?.Get(q) is not { Length: > 0 } || who != null && sapi.World.Claims.TestAccess(who, q, EnumBlockAccessFlags.BuildOrBreak) == EnumWorldAccessResponse.Granted;
            foreach (var (x, z) in hole)
            {
                var q = new BlockPos(x, p.Y, z, 0); if (!IsIce(q) || !May(q)) continue; gone++;
                ba.SetBlock(water, q, BlockLayersAccess.Fluid); var over = q.UpCopy(); if (ba.GetBlock(over, BlockLayersAccess.Solid).BlockMaterial == EnumBlockMaterial.Snow) ba.SetBlock(0, over); ba.TriggerNeighbourBlockUpdate(q);
                sapi.World.SpawnParticles(6, ColorUtil.ToRgba(220, 235, 245, 255), new Vec3d(x, p.Y + 0.9, z), new Vec3d(x + 1, p.Y + 1.1, z + 1), new Vec3f(-1.5f, 1.5f, -1.5f), new Vec3f(1.5f, 4f, 1.5f), 1.4f, 1f, 0.35f, EnumParticleModel.Cube);
            }
            if (gone == 0) return false; var c = b.LocalToWorld(b.LocalCenterOfMass);
            sapi.World.PlaySoundAt(deep, c.X, c.Y, c.Z, null, 0.6f, 64, 1f); sapi.World.PlaySoundAt(splash, c.X, c.Y, c.Z, null, true, 64, 1f);
            b.Wake(); Told?.Invoke(b.Id, "broke"); return true;
        }

        /// <summary>Whoever chops a hole into the ice sees how thick it is.</summary>
        public double Chopped(BlockPos p, int oldBlockId)
        {
            if (!ice.Contains(oldBlockId)) return 0;
            var key = (p.X >> 4, p.Y, p.Z >> 4);
            if (known.TryGetValue(key, out var k) && k.Until > sapi.World.ElapsedMilliseconds) return k.Cm;
            for (int d = 0; d < 4; d++) { var q = p.AddCopy(d == 0 ? 1 : d == 1 ? -1 : 0, 0, d == 2 ? 1 : d == 3 ? -1 : 0); double cm = At(q); if (cm > 0) return cm; }
            return SkinCm;
        }
    }
}
