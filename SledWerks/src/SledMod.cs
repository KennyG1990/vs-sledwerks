using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Vintagestory.API.Server;

namespace SledWerks
{
    [ProtoContract]
    public sealed class SledInputPacket
    {
        [ProtoMember(1)] public int PaceStep;
        [ProtoMember(2)] public int SteerDir;
        [ProtoMember(3)] public bool ToggleBrake;
        [ProtoMember(4)] public bool SetBrake;
        [ProtoMember(5)] public bool HasSetBrake;
        [ProtoMember(6)] public bool LetGo;
        [ProtoMember(7)] public long UnharnessEntityId;
        [ProtoMember(8)] public long FeedEntityId;
    }

    [ProtoContract]
    public sealed class SledStatusPacket
    {
        [ProtoMember(1)] public bool Driving;
        [ProtoMember(2)] public string SledId = "";
        [ProtoMember(3)] public int Pace;
        [ProtoMember(4)] public bool Braked;
        [ProtoMember(5)] public int TeamCount;
        [ProtoMember(6)] public float MinStamina = 1f;
        [ProtoMember(7)] public float Speed;
        [ProtoMember(8)] public float PullKg;
        [ProtoMember(9)] public bool BlockedGap;
    }

    [ProtoContract]
    public sealed class SledUseAboardPacket
    {
        [ProtoMember(1)] public string BodyId = "";
        [ProtoMember(2)] public int X;
        [ProtoMember(3)] public int Y;
        [ProtoMember(4)] public int Z;
        [ProtoMember(5)] public bool Sneak;
    }

    public sealed class SledModSystem : ModSystem
    {
        public const string ChannelName = "sledwerks";

        public override void Start(ICoreAPI api)
        {
            api.RegisterBlockClass("SledWerks.SledRunner", typeof(BlockOldSledPart));
            api.RegisterBlockClass("SledWerks.SledDeck", typeof(BlockOldSledPart));
            api.RegisterBlockClass("SledWerks.SledBed", typeof(BlockSledBed));
            api.RegisterBlockClass("SledWerks.SledBag", typeof(BlockSledBag));
            api.RegisterBlockClass("SledWerks.SledHandlebar", typeof(BlockSledHandlebar));
            api.RegisterItemClass("SledWerks.SledHarness", typeof(ItemSledHarness));
            api.RegisterItemClass("SledWerks.Gangline", typeof(ItemGangline));
            api.RegisterItemClass("SledWerks.SnowHook", typeof(ItemSnowHook));

            api.Network.RegisterChannel(ChannelName)
                .RegisterMessageType<SledInputPacket>()
                .RegisterMessageType<SledStatusPacket>()
                .RegisterMessageType<SledUseAboardPacket>();
        }

        /// <summary>
        /// May they use this block, ashore or aboard a sled? A readied sled stands on somebody's land as a chest does. Whoever readied it or drove it last may always use it,
        /// or a guest who lets go of the bar in a town would never get it back.
        /// </summary>
        public static bool MayUse(IWorldAccessor world, IPlayer by, BlockPos pos)
        {
            var atlas = world.Api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            return atlas != null && atlas.TryFindAboard(pos, out var sled, out var cell) ? MayUse(world, by, sled, cell) : world.Claims.TryAccess(by, pos, EnumBlockAccessFlags.Use);
        }
        /// <summary>Whether they readied this sled or drove it last.</summary>
        public static bool Theirs(IPlayer by, ISubGridBody sled) => new[] { SledTeamSystem.ReadiedByTag, SledTeamSystem.DrivenByTag }.Any(tag => sled.Tags.TryGetValue(tag, out var who) && who == by.PlayerUID);
        public static bool MayUse(IWorldAccessor world, IPlayer by, ISubGridBody sled, BlockPos cell)
        {
            if (Theirs(by, sled)) return true;
            if (by != null && sled.Tags.TryGetValue(SledTeamSystem.ClaimGroupsTag, out var raw) && !string.IsNullOrEmpty(raw))
            {
                var sapi = world.Api as ICoreServerAPI;
                foreach (var part in raw.Split(','))
                    if (int.TryParse(part.Trim(), out int gid) && gid != 0 && by.GetGroup(gid) is { Level: not EnumPlayerGroupMemberShip.None } && (sapi == null || !Whose.IsOpen(sapi, gid)))
                        return true;
            }
            var at = sled.LocalToWorld(new Vec3d(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5));
            return world.Claims.TryAccess(by, new BlockPos((int)Math.Floor(at.X), (int)Math.Floor(at.Y), (int)Math.Floor(at.Z), 0), EnumBlockAccessFlags.Use);
        }

        public static bool Rests(ICoreAPI api) => Off(api, "sledwerks");
        /// <summary>Whether Kin &amp; Craft has switched this mod off.</summary>
        public static bool Off(ICoreAPI api, string mod)
        {
            if (api?.ObjectCache == null || !api.ObjectCache.TryGetValue("villagers.off", out var raw)) return false;
            if (raw is IEnumerable<string> list)
            {
                foreach (var s in list)
                    if (string.Equals(s, mod, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public static bool IsSledFeedItem(ItemStack stack)
        {
            // The game marks what is meat, and mods with food do the same. By its name alone a fisherman's coat would be a meal, a stuffed trout and copper sulfate too.
            if (stack?.Collectible is not { Code.Path: { } path } what) return false;
            return path is "fat" or "bone" || path.StartsWith("fishraw-", StringComparison.Ordinal)
                || what.Attributes?["foodTags"]?.AsArray<string>(null)?.Contains("meat") == true;
        }

        public static double MinLocalY(ISubGridBody body)
        {
            if (body == null) return 0.0;
            var cells = body.GetBlockPositions();
            if (cells == null || cells.Count == 0) return 0.0;
            int minY = int.MaxValue;
            for (int i = 0; i < cells.Count; i++) if (cells[i].Y < minY) minY = cells[i].Y;
            return minY == int.MaxValue ? 0.0 : minY;
        }

        public static BlockFacing FacingFromLook(Entity by)
        {
            var look = by?.Pos.GetViewVector() ?? new Vec3f(0, 0, -1);
            BlockFacing best = BlockFacing.NORTH;
            double bestDot = double.NegativeInfinity;
            foreach (var h in BlockFacing.HORIZONTALS)
            {
                double d = h.Normali.X * look.X + h.Normali.Z * look.Z;
                if (d > bestDot) { bestDot = d; best = h; }
            }
            return best;
        }

        public static BlockFacing RotatedFacing(BlockFacing side, int quarterTurns)
        {
            int idx = side switch
            {
                _ when side == BlockFacing.NORTH => 0,
                _ when side == BlockFacing.EAST => 1,
                _ when side == BlockFacing.SOUTH => 2,
                _ when side == BlockFacing.WEST => 3,
                _ => 0
            };
            return ((idx + GameMath.Mod(quarterTurns, 4)) & 3) switch
            {
                0 => BlockFacing.NORTH,
                1 => BlockFacing.EAST,
                2 => BlockFacing.SOUTH,
                _ => BlockFacing.WEST
            };
        }
    }

    /// <summary>
    /// A runner or a deck of the old sled, which was as high as a house. Nobody can make one or ready a sled with it any more. The code stays, so that a world of an older version
    /// loads with nothing missing. A sled of that kind that was readied there can still be parked, and whoever breaks a part has its wood and metal back.
    /// </summary>
    public sealed class BlockOldSledPart : Block
    {
        public override AssetLocation GetRotatedBlockCode(int angle) =>
            CodeWithVariant("side", SledModSystem.RotatedFacing(BlockFacing.FromCode(Variant["side"]) ?? BlockFacing.NORTH, angle / 90).Code);
    }

    /// <summary>
    /// The sled in one block: runners, a low bed and rails, with room for eight stacks
    /// (<c>sledwerks:sledbed-{wood|bone|iron|wheel}-{bed|bow}{|left|right}-{north|east|south|west}</c>). Beds stand one behind the other, and the first one grows the bow by itself.
    /// Two beds side by side become the halves of one wide bed, with a runner and a rail on the outside only.
    /// </summary>
    public sealed class BlockSledBed : Block, IGridParts
    {
        public BlockFacing Side => BlockFacing.FromCode(Variant["side"]) ?? BlockFacing.NORTH;
        /// <summary>It has an axle and wheels where the others have runners.</summary>
        public bool Rolls => Variant["shoe"] == "wheel";

        // A bed on wheels under way is drawn by Atlas Core in two parts, and one of them turns. They are made once for every kind and way round, and copied from then on.
        MeshData frame, wheels;
        public bool ReplacesBlock => Rolls;
        public IEnumerable<GridPart> CreateParts(ICoreClientAPI capi, IGridView grid, int x, int y, int z)
        {
            if (!Rolls) yield break;
            if (wheels == null)
            {
                if (Vintagestory.API.Common.Shape.TryGet(capi, Shape.Base.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json")) is not { } shape) { capi.Logger.Error("[SledWerks] The shape {0} of {1} is missing, so it is not to be seen under way.", Shape.Base, Code); yield break; }
                MeshData Only(string part) { capi.Tesselator.TesselateShape(this, shape, out var mesh, new Vec3f(0, Shape.rotateY, 0), null, new[] { part + "/*" }); return mesh; }
                frame = Only("frame"); wheels = Only("wheels");
            }
            yield return new GridPart { Mesh = frame.Clone().Translate(x, y, z) };
            var axle = new Vec3d(x + .5, y + WheelRadius, z + .5); var ahead = new Vec3d(Side.Normali.X, 0, Side.Normali.Z); var left = new float[] { Side.GetCCW().Normali.X, 0, Side.GetCCW().Normali.Z };
            Vec3d was = null; double turned = 0; var below = new BlockPos(0);
            yield return new GridPart
            {
                Mesh = wheels.Clone().Translate(x, y, z),
                Update = (part, body, dt) =>
                {
                    if (was != null && body.IsSleeping) return;          // it stands, and its wheels are as they were
                    var now = body.LocalToWorld(axle);
                    if (was != null && Bears(capi.World.BlockAccessor, below, now)) turned = (turned + Rolled(was, now, body.DirectionToWorld(ahead))) % (Math.PI * 2);
                    was = now; Turn(part.Matrix, axle, left, turned);
                }
            };
        }
        /// <summary>From the axle to the ground, in blocks.</summary>
        internal const double WheelRadius = 4.55 / 16;
        /// <summary>Turns a wheel round its axle, the way it does when it rolls ahead. The axle is given as the way to its left end.</summary>
        internal static void Turn(float[] m, Vec3d axle, float[] left, double turned)
        {
            Mat4f.Identity(m); Mat4f.Translate(m, m, (float)axle.X, (float)axle.Y, (float)axle.Z);
            Mat4f.Rotate(m, m, (float)turned, left); Mat4f.Translate(m, m, (float)-axle.X, (float)-axle.Y, (float)-axle.Z);
        }
        /// <summary>Whether the world's own ground is right under this axle. On the deck of a ship or on a crane a wheel is carried, however far that is, and does not turn.</summary>
        internal static bool Bears(IBlockAccessor ba, BlockPos below, Vec3d axle) => ba.GetBlock(below.Set((int)Math.Floor(axle.X), (int)Math.Floor(axle.Y - WheelRadius - .3), (int)Math.Floor(axle.Z)), BlockLayersAccess.MostSolid) is { Id: not 0 } under && !under.IsLiquid();
        /// <summary>How far a wheel turns between two pictures, in radians: as far as its axle has come the way it points. Sideways it slides, and a jump is no rolling.</summary>
        internal static double Rolled(Vec3d was, Vec3d now, Vec3d ahead) => now.SquareDistanceTo(was) > 4 ? 0 : ((now.X - was.X) * ahead.X + (now.Y - was.Y) * ahead.Y + (now.Z - was.Z) * ahead.Z) / WheelRadius;

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer by, ItemStack stack, BlockSelection sel, ref string failure)
        {
            if (!CanPlaceBlock(world, by, sel, ref failure)) return false;
            var way = SledShape.Way(world, by, sel.Position); if (SledShape.TooMuch(world.BlockAccessor, sel.Position, this, way) is { } much) { failure = much; return false; }
            if (world.GetBlock(CodeWithVariants(new[] { "part", "side" }, new[] { "bow", way.Code })) is not { } b) { failure = "__ignore__"; return false; }
            world.BlockAccessor.SetBlock(b.Id, sel.Position, stack);
            (world.BlockAccessor.GetBlock(sel.Position) as BlockSledBed)?.TakeShape(world, sel.Position);
            return true;
        }

        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)
        {
            base.OnNeighbourBlockChange(world, pos, neibpos);
            TakeShape(world, pos);
        }

        /// <summary>Only the foremost one carries the bow, and in a wide sled each half has its own side.</summary>
        internal void TakeShape(IWorldAccessor world, BlockPos pos)
        {
            string part = (world.BlockAccessor.GetBlock(pos.AddCopy(Side)) is BlockSledBed ahead && ahead.Side == Side ? "bed" : "bow") + SledShape.Half(world.BlockAccessor, pos, this);
            if (Variant["part"] == part || world.GetBlock(CodeWithVariant("part", part)) is not { } b) return;
            world.BlockAccessor.ExchangeBlock(b.Id, pos);
        }

        // The big bag reaches down onto the bed, into the bed's own place. Whoever points at it there means the bag.
        Cuboidf[] withBag;
        public override Cuboidf[] GetSelectionBoxes(IBlockAccessor ba, BlockPos pos)
        {
            var own = base.GetSelectionBoxes(ba, pos); if (own is not { Length: 1 } || ba.GetBlock(pos.UpCopy()) is not BlockSledBag { Big: true, CollisionBoxes: { Length: > 0 } low }) return own;
            return withBag ??= new[] { own[0], new Cuboidf(low.Min(b => b.X1), own[0].Y2 - .1f, low.Min(b => b.Z1), low.Max(b => b.X2), 1, low.Max(b => b.Z2)) };          // with the roll behind it
        }
        static bool MeansTheBag(BlockSelection sel, BlockPos pos) => sel is { SelectionBoxIndex: 1 } && pos.Equals(sel.Position);

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            if (blockSel is { SelectionBoxIndex: 1 }) { blockSel = blockSel.Clone(); blockSel.Position = blockSel.Position.UpCopy(); blockSel.SelectionBoxIndex = 0; }
            return Open(world, byPlayer, blockSel);
        }
        public override void OnBlockBroken(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1)
        {
            if (MeansTheBag(byPlayer?.CurrentBlockSelection, pos) && world.BlockAccessor.GetBlock(pos.UpCopy()) is BlockSledBag bag) bag.OnBlockBroken(world, pos.UpCopy(), byPlayer, dropQuantityMultiplier);
            else base.OnBlockBroken(world, pos, byPlayer, dropQuantityMultiplier);
        }
        public override string GetPlacedBlockName(IWorldAccessor world, BlockPos pos) =>
            world is IClientWorldAccessor c && MeansTheBag(c.Player?.CurrentBlockSelection, pos) && world.BlockAccessor.GetBlock(pos.UpCopy()) is BlockSledBag bag ? bag.GetPlacedBlockName(world, pos.UpCopy()) : base.GetPlacedBlockName(world, pos);

        public static bool Open(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            // Rope, harness, bags and snow hook are meant for the sled itself, not for what lies in it.
            string held = byPlayer?.InventoryManager?.ActiveHotbarSlot?.Itemstack?.Collectible?.Code?.Domain;
            if (held is "ropewerks" or "sledwerks") return false;
            // Whoever sneaks with a block in the hand wants to put it there. The game then says why it does not go, but only when nothing opens.
            if (byPlayer?.Entity?.Controls.Sneak == true && byPlayer.InventoryManager?.ActiveHotbarSlot?.Itemstack?.Block != null) return false;
            if (blockSel?.Position == null || !SledModSystem.MayUse(world, byPlayer, blockSel.Position)) return false;
            return world.BlockAccessor.GetBlockEntity(blockSel.Position) is BlockEntityOpenableContainer box && box.OnPlayerRightClick(byPlayer, blockSel);
        }

        public override AssetLocation GetRotatedBlockCode(int angle) =>
            CodeWithVariant("side", SledModSystem.RotatedFacing(Side, angle / 90).Code);

        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer by, float much = 1) =>
            new[] { OnPickBlock(world, pos) };

        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) =>
            new(world.GetBlock(CodeWithVariants(new[] { "part", "side" }, new[] { "bed", "north" })) ?? this);

        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer) =>
            new[] { new WorldInteraction { ActionLangCode = "sledwerks:use-sledbed", MouseButton = EnumMouseButton.Right } };
    }

    /// <summary>
    /// The stern of a sled: runners with footboards, the handlebar and a claw brake worked by foot
    /// (<c>sledwerks:sledhandlebar-low{|roll}{|left|right}-{north|east|south|west}</c>). Without "low" it is the bar of the old high sled, see <see cref="BlockOldSledPart"/>.
    /// Sneak + right-click ashore readies connected blocks as a sled; right-click aboard takes the handlebar;
    /// Shift engages the claw brake; Sneak + right-click aboard when stopped parks back into world blocks.
    /// </summary>
    public sealed class BlockSledHandlebar : Block
    {
        public BlockFacing Side => BlockFacing.FromCode(Variant["side"]) ?? BlockFacing.NORTH;
        public bool Low => Variant["build"]?.StartsWith("low", StringComparison.Ordinal) == true;

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer by, ItemStack stack, BlockSelection sel, ref string failure)
        {
            if (!CanPlaceBlock(world, by, sel, ref failure)) return false;
            var way = SledShape.Way(world, by, sel.Position); if (Low && SledShape.TooMuch(world.BlockAccessor, sel.Position, this, way) is { } much) { failure = much; return false; }
            if (world.GetBlock(CodeWithVariant("side", way.Code)) is not { } b) { failure = "__ignore__"; return false; }
            world.BlockAccessor.SetBlock(b.Id, sel.Position, stack);
            (world.BlockAccessor.GetBlock(sel.Position) as BlockSledHandlebar)?.TakeShape(world, sel.Position);
            return true;
        }

        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)
        {
            base.OnNeighbourBlockChange(world, pos, neibpos);
            TakeShape(world, pos);
        }

        /// <summary>Two sterns side by side have one long bar. Behind a bed on wheels a stern stands on a roller, behind one on runners on runners. While none is before it, it stays as it is: a bed that is taken out of a readied cart does not set its stern on iron.</summary>
        internal void TakeShape(IWorldAccessor world, BlockPos pos)
        {
            if (!Low) return; bool rolls = world.BlockAccessor.GetBlock(pos.AddCopy(Side)) is BlockSledBed bed && bed.Side == Side ? bed.Rolls : Variant["build"].StartsWith("lowroll", StringComparison.Ordinal);
            string build = (rolls ? "lowroll" : "low") + SledShape.Half(world.BlockAccessor, pos, this);
            if (Variant["build"] == build || world.GetBlock(CodeWithVariant("build", build)) is not { } b) return;
            world.BlockAccessor.ExchangeBlock(b.Id, pos);
        }

        public override AssetLocation GetRotatedBlockCode(int angle) =>
            CodeWithVariant("side", SledModSystem.RotatedFacing(Side, angle / 90).Code);

        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer by, float much = 1) =>
            Low ? new[] { OnPickBlock(world, pos) } : base.GetDrops(world, pos, by, much);

        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) =>
            new(world.GetBlock(Low ? CodeWithVariants(new[] { "build", "side" }, new[] { "low", "north" }) : CodeWithVariant("side", "north")) ?? this);

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            if (blockSel?.Position == null || SledModSystem.Rests(world.Api)) return false;
            var atlas = world.Api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            bool sneak = byPlayer?.Entity?.Controls.Sneak == true;
            if (atlas != null && atlas.TryFindAboard(blockSel.Position, out var body, out var cell))
            {
                if (byPlayer is IServerPlayer sp) world.Api.ModLoader.GetModSystem<SledTeamSystem>()?.UseHandlebarAboard(sp, body, cell, sneak);
                return true;
            }
            // Sneaking readies the sled whatever is in the hand: after the last part is laid, the next one is often still held.
            if (!sneak && byPlayer?.InventoryManager?.ActiveHotbarSlot?.Itemstack?.Block != null) return false;
            if (world.Side != EnumAppSide.Server) return true;
            if (byPlayer is IServerPlayer serverPlayer)
                world.Api.ModLoader.GetModSystem<SledTeamSystem>()?.UseHandlebarAshore(serverPlayer, blockSel.Position, sneak);
            return true;
        }

        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer) =>
            SledModSystem.Rests(world?.Api) || !Low ? Array.Empty<WorldInteraction>() :
            new[]
            {
                new WorldInteraction { ActionLangCode = "sledwerks:use-sledhandlebar-reins", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "sledwerks:use-sledhandlebar-ready", MouseButton = EnumMouseButton.Right, HotKeyCode = "sneak" }
            };
    }

    /// <summary>
    /// Standalone leather sled harness (<c>sledwerks:sledharness</c>) for gen-2+ wolves and sled dogs.
    /// Uses the shared <c>atlasHarnessed</c> entity attribute protocol so RopeWerks coils and optional sibling mods interoperate cleanly.
    /// </summary>
    public sealed class ItemSledHarness : Item
    {
        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            if (SledModSystem.Rests(api)) return;
            handling = EnumHandHandling.PreventDefault;
            if (!firstEvent || !byEntity.Alive || (byEntity as EntityPlayer)?.Player is not IServerPlayer sp) return;
            var sys = (api as ICoreServerAPI)?.ModLoader.GetModSystem<SledTeamSystem>();
            var atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (sys == null || atlas == null) return;
            if (entitySel?.Entity is not { Alive: true } target || target is EntityPlayer) return;
            var eye = atlas.PosInWorld(byEntity).XYZ.AddCopy(0, byEntity.LocalEyePos?.Y ?? 1.6, 0);
            if (target.Pos.XYZ.AddCopy(0, 0.7, 0).DistanceTo(eye) > 6.5) return;

            if (byEntity.Controls.Sneak) sys.Unharness(sp, target);
            else sys.TryHarness(sp, target, slot);
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) =>
            SledModSystem.Rests(api) ? Array.Empty<WorldInteraction>() :
            new[]
            {
                new WorldInteraction { ActionLangCode = "sledwerks:help-sledharness-fit", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "sledwerks:help-sledharness-remove", MouseButton = EnumMouseButton.Right, HotKeyCode = "sneak" }
            };
    }

    /// <summary>
    /// Paired sled gangline (<c>sledwerks:gangline</c>). Right-click the front of a readied sled to clip the bridle,
    /// then right-click 2 to 8 harnessed gen-2+ wolves (or sled dogs) to hitch them cleanly two-by-two in staggered pairs.
    /// Sneak + right-click a hitched animal to release its tugline.
    /// </summary>
    public sealed class ItemGangline : Item
    {
        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            if (SledModSystem.Rests(api)) return;
            handling = EnumHandHandling.PreventDefault;
            if (!firstEvent || !byEntity.Alive || (byEntity as EntityPlayer)?.Player is not IServerPlayer sp) return;
            var sys = (api as ICoreServerAPI)?.ModLoader.GetModSystem<SledTeamSystem>();
            var atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (sys == null || atlas == null) return;

            var eye = atlas.PosInWorld(byEntity).XYZ.AddCopy(0, byEntity.LocalEyePos?.Y ?? 1.6, 0);
            if (entitySel?.Entity is { Alive: true } target && !(target is EntityPlayer))
            {
                if (target.Pos.XYZ.AddCopy(0, 0.7, 0).DistanceTo(eye) > 6.5) return;
                if (byEntity.Controls.Sneak) sys.UnhitchGangline(sp, target);
                else sys.HitchGanglineFromPending(sp, target);
                return;
            }
            if (blockSel?.Position != null && atlas.TryFindAboard(blockSel.Position, out var body, out var cell))
            {
                var hit = blockSel.HitPosition ?? new Vec3d(0.5, 0.5, 0.5);
                var localAt = new Vec3d(cell.X + hit.X, cell.Y + hit.Y, cell.Z + hit.Z);
                double reach = Math.Max(6.5, sp.WorldData.PickingRange + 2.5);
                if (body.LocalToWorld(localAt).DistanceTo(eye) > reach) return;
                sys.BeginGangline(sp, body, localAt, cell);
                return;
            }
            sys.Tell(sp, "gangline-need-sled");
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) =>
            SledModSystem.Rests(api) ? Array.Empty<WorldInteraction>() :
            new[]
            {
                new WorldInteraction { ActionLangCode = "sledwerks:help-gangline-clip", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "sledwerks:help-gangline-release", MouseButton = EnumMouseButton.Right, HotKeyCode = "sneak" }
            };
    }

    /// <summary>
    /// Twin-fluke iron snow hook (<c>sledwerks:snowhook</c>) on a short towline.
    /// Right-click snow or soft earth within 8 blocks of a sled to stake the team fast;
    /// right-click the staked spot (or Sneak + right-click nearby) to pull the hook back cleanly.
    /// </summary>
    public sealed class ItemSnowHook : Item
    {
        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            if (SledModSystem.Rests(api)) return;
            handling = EnumHandHandling.PreventDefault;
            if (!firstEvent || !byEntity.Alive || (byEntity as EntityPlayer)?.Player is not IServerPlayer sp) return;
            var sys = (api as ICoreServerAPI)?.ModLoader.GetModSystem<SledTeamSystem>();
            var atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (sys == null || atlas == null) return;

            if (byEntity.Controls.Sneak)
            {
                sys.PullNearbySnowHook(sp);
                return;
            }
            if (blockSel?.Position == null) return;
            var eye = atlas.PosInWorld(byEntity).XYZ.AddCopy(0, byEntity.LocalEyePos?.Y ?? 1.6, 0);
            var hit = blockSel.HitPosition ?? new Vec3d(0.5, 1.0, 0.5);
            var worldAt = new Vec3d(blockSel.Position.X + hit.X, blockSel.Position.InternalY + hit.Y, blockSel.Position.Z + hit.Z);
            double reach = Math.Max(6.5, sp.WorldData.PickingRange + 2.5);
            if (worldAt.DistanceTo(eye) > reach) return;

            if (sys.PullSnowHookAt(sp, blockSel.Position)) return;
            sys.StakeSnowHook(sp, slot, blockSel.Position, hit);
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) =>
            SledModSystem.Rests(api) ? Array.Empty<WorldInteraction>() :
            new[]
            {
                new WorldInteraction { ActionLangCode = "sledwerks:help-snowhook-stake", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "sledwerks:help-snowhook-pull", MouseButton = EnumMouseButton.Right, HotKeyCode = "sneak" }
            };
    }

    /// <summary>
    /// Renders the stitched leather-and-brass sled harness collar on nearby harnessed wolves and sled dogs
    /// without patching vanilla entity shapes (zero server cost, cleanly disposed on exit/reload).
    /// </summary>
    sealed class WornHarnessRenderer : IRenderer
    {
        readonly ICoreClientAPI capi;
        readonly List<Entity> targets = new();
        readonly float[] model = Mat4f.Create();
        MultiTextureMeshRef mesh;
        bool meshAttempted;

        public double RenderOrder => 0.5;
        public int RenderRange => 36;

        public WornHarnessRenderer(ICoreClientAPI capi) => this.capi = capi;

        public void SetTargets(Entity[] entities)
        {
            targets.Clear();
            if (entities == null) return;
            for (int i = 0; i < entities.Length; i++)
                if (entities[i] is { Alive: true } e) targets.Add(e);
        }

        bool EnsureMesh()
        {
            if (mesh != null && !mesh.Disposed) return true;
            if (meshAttempted || capi?.World == null) return false;
            meshAttempted = true;
            var item = capi.World.GetItem(new AssetLocation("sledwerks:sledharness"));
            if (item == null) return false;
            capi.Tesselator.TesselateItem(item, out var md);
            if (md == null || md.VerticesCount == 0) return false;
            mesh = capi.Render.UploadMultiTextureMesh(md);
            return mesh != null && !mesh.Disposed;
        }

        public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
        {
            if (SledModSystem.Rests(capi) || targets.Count == 0 || capi?.World?.Player?.Entity == null || !EnsureMesh()) return;
            var rpi = capi.Render;
            var ba = capi.World.BlockAccessor;
            var cam = capi.World.Player.Entity.CameraPos;
            var prog = rpi.PreparedStandardShader((int)cam.X, (int)cam.Y, (int)cam.Z);
            prog.ViewMatrix = rpi.CameraMatrixOriginf;
            prog.ProjectionMatrix = rpi.CurrentProjectionMatrix;
            prog.RgbaTint = ColorUtil.WhiteArgbVec;
            prog.AlphaTest = 0.05f;
            prog.TempGlowMode = 0;
            prog.RgbaGlowIn = new Vec4f();
            prog.SsaoAttn = 0;

            for (int i = 0; i < targets.Count; i++)
            {
                var e = targets[i];
                if (e == null || !e.Alive) continue;
                double hy = GameMath.Clamp(e.WatchedAttributes.GetDouble(SledTeamSystem.AttrHitchY, 0.65), 0.25, 3.0);
                // Vanilla quadruped entities drive model orientation from Pos.Yaw (EntityAgent.BodyYaw remains 0 on wolves).
                float yaw = e.Pos.Yaw;
                double wx = e.Pos.X + Math.Sin(yaw) * 0.28;
                double wy = e.Pos.Y + hy + 0.02;
                double wz = e.Pos.Z + Math.Cos(yaw) * 0.28;

                // sledharness.json places the rear trace strap along local +Z, so rotate by yaw + PI to trail rearward along the spine.
                Mat4f.Identity(model);
                Mat4f.Translate(model, model, (float)(wx - cam.X), (float)(wy - cam.Y), (float)(wz - cam.Z));
                Mat4f.RotateY(model, model, yaw + MathF.PI);
                Mat4f.Scale(model, model, 0.88f, 0.88f, 0.88f);
                Mat4f.Translate(model, model, -0.5f, -0.5f, -0.5f);

                prog.RgbaLightIn = ba.GetLightRGBs((int)Math.Floor(wx), Math.Max(1, (int)Math.Floor(wy)), (int)Math.Floor(wz));
                prog.ModelMatrix = model;
                rpi.RenderMultiTextureMesh(mesh, "tex");
            }
            prog.Stop();
        }

        public void Dispose()
        {
            mesh?.Dispose();
            mesh = null;
            targets.Clear();
        }
    }

    /// <summary>Compact bottom-center diegetic musher status banner shown only while holding a sled handlebar.</summary>
    sealed class SledHudDialog : HudElement
    {
        string lastMain = "";
        string lastSub = "";

        public SledHudDialog(ICoreClientAPI capi) : base(capi) { }
        public override string ToggleKeyCombinationCode => null;
        public override bool Focusable => false;
        public override bool ShouldReceiveKeyboardEvents() => false;
        public override bool ShouldReceiveMouseEvents() => false;
        public override double InputOrder => 1.0;

        void Compose()
        {
            SingleComposer?.Dispose();
            var bg = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterBottom).WithFixedAlignmentOffset(0, -108);
            var mainB = ElementBounds.Fixed(14, 8, 540, 22);
            var subB = ElementBounds.Fixed(14, 30, 540, 18);
            SingleComposer = capi.Gui.CreateCompo("sledwerks-hud", bg)
                .AddShadedDialogBG(ElementStdBounds.DialogBackground().WithFixedPadding(6), false)
                .BeginChildElements()
                .AddDynamicText("", CairoFont.WhiteSmallishText().WithOrientation(EnumTextOrientation.Center), mainB, "main")
                .AddDynamicText("", CairoFont.WhiteDetailText().WithOrientation(EnumTextOrientation.Center), subB, "sub")
                .EndChildElements()
                .Compose();
        }

        public void Update(SledStatusPacket s)
        {
            if (s == null || !s.Driving)
            {
                if (IsOpened()) TryClose();
                lastMain = lastSub = "";
                return;
            }
            if (!IsOpened())
            {
                Compose();
                TryOpen(false);
            }
            int paceIdx = GameMath.Clamp(s.Pace, 0, 3);
            string paceName = Lang.Get("sledwerks:sled-pace-" + paceIdx);
            int stamPct = GameMath.Clamp((int)Math.Round(s.MinStamina * 100f), 0, 100);
            string main = Lang.Get("sledwerks:hud-sled-line", paceName, s.Speed, s.TeamCount, stamPct);
            if (s.Braked) main += "  [" + Lang.Get("sledwerks:hud-sled-brake") + "]";
            if (s.BlockedGap) main += "  [" + Lang.Get("sledwerks:hud-sled-gap") + "]";
            string sub = Lang.Get("sledwerks:hud-sled-keys");

            if (main != lastMain)
            {
                lastMain = main;
                SingleComposer?.GetDynamicText("main")?.SetNewText(main);
            }
            if (sub != lastSub)
            {
                lastSub = sub;
                SingleComposer?.GetDynamicText("sub")?.SetNewText(sub);
            }
        }
    }

    /// <summary>
    /// Client-side musher controls, diegetic HUD, aboard handlebar interaction, 3D worn harness rendering,
    /// twin parallel snow runner tracks, snow-runner spray particles, cold-air muzzle breath puffs,
    /// and surface-distinct snow/ice/claw-brake audio.
    /// </summary>
    public sealed class SledClient : ModSystem
    {
        ICoreClientAPI capi;
        IAtlasPhysicsApi atlas;
        IClientNetworkChannel net;
        SledStatusPacket status;
        WornHarnessRenderer harnessRenderer;
        SledHudDialog hud;
        long fxListenerId;
        long inputListenerId;
        readonly BlockPos probe = new(0);
        readonly Dictionary<Guid, double> soundCooldown = new();
        readonly Dictionary<Guid, (long Ver, double MinY, bool Rolls)> minYCache = new();
        double breathTimer;
        bool prevFwd, prevBack, prevSneak;
        int prevSteer;
        bool freshPress;
        SledAnimalRegistry kinds;
        /// <summary>The same list the server keeps, so a click is only taken when it means something here.</summary>
        SledAnimalRegistry Kinds { get { if (kinds == null) { kinds = new SledAnimalRegistry(); kinds.Load(capi); } return kinds; } }

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;
        public override double ExecuteOrder() => 0.65;

        public override void StartClientSide(ICoreClientAPI api)
        {
            if (SledModSystem.Rests(api)) return;
            capi = api;
            atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (atlas == null) return;
            net = api.Network.GetChannel(SledModSystem.ChannelName);
            hud = new SledHudDialog(api);
            harnessRenderer = new WornHarnessRenderer(api);
            api.Event.RegisterRenderer(harnessRenderer, EnumRenderStage.Opaque, "sledwerks-wornharness");
            net?.SetMessageHandler<SledStatusPacket>(s =>
            {
                status = s?.Driving == true ? s : null;
                hud?.Update(status);
            });

            if (api.ModLoader.GetModSystem<RopeWerks.RopeTouch>() is { } touch) touch.HandsFull += () => status?.Driving == true;
            api.Input.InWorldAction += OnAction;
            api.Event.MouseDown += OnMouseDown;
            fxListenerId = api.Event.RegisterGameTickListener(TickFx, 150);
            inputListenerId = api.Event.RegisterGameTickListener(TickInput, 50);
        }

        public override void Dispose()
        {
            if (capi != null)
            {
                capi.Input.InWorldAction -= OnAction;
                capi.Event.MouseDown -= OnMouseDown;
                if (fxListenerId != 0) capi.Event.UnregisterGameTickListener(fxListenerId);
                if (inputListenerId != 0) capi.Event.UnregisterGameTickListener(inputListenerId);
                if (harnessRenderer != null) capi.Event.UnregisterRenderer(harnessRenderer, EnumRenderStage.Opaque);
            }
            harnessRenderer?.Dispose();
            harnessRenderer = null;
            hud?.TryClose();
            hud?.Dispose();
            hud = null;
            fxListenerId = 0;
            inputListenerId = 0;
            status = null;
            soundCooldown.Clear();
            minYCache.Clear();
            base.Dispose();
        }

        bool Held(string hotkey)
        {
            var hk = capi?.Input?.GetHotKeyByCode(hotkey);
            if (hk?.CurrentMapping == null) return false;
            int kc = hk.CurrentMapping.KeyCode;
            var ks = capi.Input.KeyboardKeyState;
            return kc >= 0 && ks != null && kc < ks.Length && ks[kc];
        }

        void OnMouseDown(MouseEvent e)
        {
            if (e.Button == EnumMouseButton.Right && capi?.Input?.MouseGrabbed == true && !SledModSystem.Rests(capi))
                freshPress = true;
        }

        void OnAction(EnumEntityAction action, bool on, ref EnumHandling handled)
        {
            if (!on || SledModSystem.Rests(capi) || capi?.World?.Player?.Entity == null || atlas == null || net == null) return;
            if (status?.Driving == true && action is (EnumEntityAction.Forward or EnumEntityAction.Backward or EnumEntityAction.Left or EnumEntityAction.Right or EnumEntityAction.Jump or EnumEntityAction.Sneak))
            {
                // Keep the musher planted on the footboard; raw keys drive pace, steering, and claw brake in TickInput.
                handled = EnumHandling.PreventDefault;
                return;
            }
            if (action != EnumEntityAction.InWorldRightMouseDown) return;
            bool fresh = freshPress;
            freshPress = false;
            if (!capi.Input.MouseGrabbed) return;

            var me = capi.World.Player.Entity;
            bool sneak = Held("sneak") || me.Controls.Sneak;

            if (status?.Driving == true)
            {
                handled = EnumHandling.PreventDefault;
                if (!fresh) return;
                // Sneak + right-click own handlebar attempts to park; any other right-click releases the handlebar cleanly.
                var selDrv = capi.World.Player.CurrentBlockSelection;
                if (sneak && selDrv?.Position != null && atlas.TryFindAboard(selDrv.Position, out var drvBody, out var drvCell)
                    && string.Equals(drvBody.Id.ToString(), status.SledId, StringComparison.OrdinalIgnoreCase)
                    && drvBody.GetBlockCode(drvCell.X, drvCell.Y, drvCell.Z)?.StartsWith("sledwerks:sledhandlebar-", StringComparison.Ordinal) == true)
                {
                    net.SendPacket(new SledUseAboardPacket { BodyId = drvBody.Id.ToString(), X = drvCell.X, Y = drvCell.Y, Z = drvCell.Z, Sneak = true });
                    return;
                }
                net.SendPacket(new SledInputPacket { LetGo = true });
                status = null;
                hud?.Update(null);
                return;
            }

            var activeSlot = capi.World.Player.InventoryManager.ActiveHotbarSlot;
            if (fresh && capi.World.Player.CurrentEntitySelection?.Entity is { Alive: true } pup && activeSlot?.Empty == false && SledModSystem.IsSledFeedItem(activeSlot.Itemstack)
                && Kinds.Young(pup) != null)
            {
                net.SendPacket(new SledInputPacket { FeedEntityId = pup.EntityId });
                capi.World.Player.TriggerFpAnimation(EnumHandInteract.HeldItemInteract);
                handled = EnumHandling.PreventDefault;
                return;
            }
            if (fresh && capi.World.Player.CurrentEntitySelection?.Entity is { Alive: true } target && !(target is EntityPlayer)
                && target.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed))
            {
                if (activeSlot?.Empty == true && sneak)
                {
                    if (!Whose.OfAnotherMod(capi, target))
                    {
                        net.SendPacket(new SledInputPacket { UnharnessEntityId = target.EntityId });
                        capi.World.Player.TriggerFpAnimation(EnumHandInteract.HeldItemInteract);
                        handled = EnumHandling.PreventDefault;
                        return;
                    }
                }
                else if (activeSlot?.Empty == false && SledModSystem.IsSledFeedItem(activeSlot.Itemstack))
                {
                    net.SendPacket(new SledInputPacket { FeedEntityId = target.EntityId });
                    capi.World.Player.TriggerFpAnimation(EnumHandInteract.HeldItemInteract);
                    handled = EnumHandling.PreventDefault;
                    return;
                }
            }

            var sel = capi.World.Player.CurrentBlockSelection;
            if (sel?.Position == null) return;
            if (!atlas.TryFindAboard(sel.Position, out var body, out var cell)) return;
            string code = body.GetBlockCode(cell.X, cell.Y, cell.Z);
            if (code == null || !code.StartsWith("sledwerks:sledhandlebar-", StringComparison.Ordinal)) return;

            string held = activeSlot?.Itemstack?.Collectible?.Code?.ToString();
            if (held != null && (held.StartsWith("ropewerks:coil-", StringComparison.Ordinal) || held == "sledwerks:gangline" || held == "sledwerks:snowhook" || held == "sledwerks:sledharness"))
                return;

            handled = EnumHandling.PreventDefault;
            if (!fresh) return;
            net.SendPacket(new SledUseAboardPacket
            {
                BodyId = body.Id.ToString(),
                X = cell.X,
                Y = cell.Y,
                Z = cell.Z,
                Sneak = sneak
            });
            capi.World.Player.TriggerFpAnimation(EnumHandInteract.HeldItemInteract);
        }

        void TickInput(float dt)
        {
            if (status == null || !status.Driving || capi?.World?.Player?.Entity == null || net == null || SledModSystem.Rests(capi))
            {
                prevFwd = prevBack = prevSneak = false;
                prevSteer = 0;
                return;
            }
            if (!capi.Input.MouseGrabbed)
            {
                if (prevSteer != 0) net.SendPacket(new SledInputPacket { SteerDir = 0 });
                prevFwd = prevBack = prevSneak = false;
                prevSteer = 0;
                return;
            }
            bool fwd = Held("walkforward"), back = Held("walkbackward"), left = Held("walkleft"), right = Held("walkright"), sneak = Held("sneak");
            int steer = (left ? 1 : 0) - (right ? 1 : 0);
            int paceStep = (fwd && !prevFwd ? 1 : 0) - (back && !prevBack ? 1 : 0);
            bool brakeToggle = sneak && !prevSneak;
            if (paceStep != 0 || steer != prevSteer || brakeToggle)
            {
                net.SendPacket(new SledInputPacket
                {
                    PaceStep = paceStep,
                    SteerDir = steer,
                    ToggleBrake = brakeToggle
                });
            }
            prevFwd = fwd;
            prevBack = back;
            prevSneak = sneak;
            prevSteer = steer;
        }

        Vec3d RunnerBottomWorld(ISubGridBody b)
        {
            if (!minYCache.TryGetValue(b.Id, out var c) || c.Ver != b.BlocksVersion)
            {
                if (minYCache.Count > 32) minYCache.Clear();
                c = (b.BlocksVersion, SledModSystem.MinLocalY(b), b.GetBlockPositions().Any(p => b.GetBlockCode(p.X, p.Y, p.Z)?.StartsWith("sledwerks:sledbed-wheel-", StringComparison.Ordinal) == true));
                minYCache[b.Id] = c;
            }
            var com = b.LocalCenterOfMass;
            return b.LocalToWorld(new Vec3d(com.X, c.MinY, com.Z));
        }

        void TickFx(float dt)
        {
            if (SledModSystem.Rests(capi)) return;
            var me = capi?.World?.Player?.Entity;
            if (me == null || atlas == null) return;
            var ba = capi.World.BlockAccessor;
            var myPos = me.Pos.XYZ;

            foreach (var b in atlas.GetAllBodies())
            {
                if (!b.Tags.ContainsKey(SledTeamSystem.SledTag) || b.IsSleeping) continue;
                if (b.Position.SquareDistanceTo(myPos) > 48.0 * 48.0) continue;
                double speed = Math.Sqrt(b.LinearVelocity.X * b.LinearVelocity.X + b.LinearVelocity.Z * b.LinearVelocity.Z);
                // Atlas Core syncs LinearVelocity, IsSleeping, and signals to clients (OnGround is server-only), so verify contact directly beneath runnerAt.
                if (speed < 0.7 || Math.Abs(b.LinearVelocity.Y) > 1.2) continue;
                bool braked = b.GetSignal("brake") > 0.5;
                var runnerAt = RunnerBottomWorld(b);
                int bx = (int)Math.Floor(runnerAt.X), by = Math.Max(1, (int)Math.Floor(runnerAt.Y - 0.15)), bz = (int)Math.Floor(runnerAt.Z);
                probe.Set(bx, by, bz);
                var under = ba.GetBlock(probe, BlockLayersAccess.MostSolid);
                if (under == null || under.Id == 0 || under.IsLiquid()) continue;
                probe.Set(bx, by + 1, bz);
                var top = ba.GetBlock(probe, BlockLayersAccess.MostSolid);
                bool icy = under.BlockMaterial == EnumBlockMaterial.Ice;
                bool snowy = icy || under.BlockMaterial == EnumBlockMaterial.Snow
                    || under.snowLevel > 0.05f || top?.BlockMaterial == EnumBlockMaterial.Snow || (top?.snowLevel ?? 0f) > 0.05f;
                bool rolls = minYCache.TryGetValue(b.Id, out var on) && on.Rolls;
                if (!snowy && !rolls) continue;

                // Twin parallel snow runner groove tracks behind the left & right runners
                if (!icy && snowy)
                {
                    var bowFace = b.Tags.TryGetValue(SledTeamSystem.SledBowTag, out var bc) ? (BlockFacing.FromCode(bc) ?? BlockFacing.NORTH) : BlockFacing.NORTH;
                    var fwd = b.DirectionToWorld(new Vec3d(bowFace.Normali.X, 0, bowFace.Normali.Z));
                    double fLen = Math.Sqrt(fwd.X * fwd.X + fwd.Z * fwd.Z);
                    if (fLen > 0.1)
                    {
                        double fx = fwd.X / fLen, fz = fwd.Z / fLen;
                        double rx = -fz, rz = fx;
                        double lane = b.GetBlockPositions().Any(c => b.GetBlockCode(c.X, c.Y, c.Z)is { } code && (code.Contains("-lowleft-") || code.Contains("-lowrollleft-"))) ? 0.81 : 0.31;          // where the runners or wheels are on a wide sled and on a narrow one
                        double trackY = Math.Floor(runnerAt.Y - 0.15) + 1.04;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            double tx = runnerAt.X - fx * 1.15 + rx * (side * lane);
                            double tz = runnerAt.Z - fz * 1.15 + rz * (side * lane);
                            var groove = new SimpleParticleProperties(
                                2f, 3f,
                                ColorUtil.ToRgba(185, 118, 146, 178),
                                new Vec3d(tx - 0.10, trackY, tz - 0.10),
                                new Vec3d(tx + 0.10, trackY + 0.03, tz + 0.10),
                                new Vec3f(0, 0, 0),
                                new Vec3f(0, 0, 0),
                                6.5f, 0f, 0.34f, 0.42f, EnumParticleModel.Quad);
                            capi.World.SpawnParticles(groove);
                        }
                    }
                }

                if (speed >= 1.2)
                {
                    if (snowy)
                    {
                        var spray = new SimpleParticleProperties(
                            braked ? 6f : 3f, braked ? 11f : 6f,
                            ColorUtil.ToRgba(210, 222, 238, 255),
                            new Vec3d(runnerAt.X - 0.7, runnerAt.Y + 0.05, runnerAt.Z - 0.7),
                            new Vec3d(runnerAt.X + 0.7, runnerAt.Y + 0.32, runnerAt.Z + 0.7),
                            new Vec3f((float)(-b.LinearVelocity.X * 0.25), braked ? 1.2f : 0.55f, (float)(-b.LinearVelocity.Z * 0.25)),
                            new Vec3f((float)(-b.LinearVelocity.X * 0.10), braked ? 2.0f : 1.1f, (float)(-b.LinearVelocity.Z * 0.10)),
                            0.55f, 0.55f, 0.22f, 0.38f, EnumParticleModel.Cube);
                        capi.World.SpawnParticles(spray);
                    }

                    double nextAt = soundCooldown.TryGetValue(b.Id, out var t) ? t : 0;
                    double now = capi.World.ElapsedMilliseconds * 0.001;
                    if (now >= nextAt)
                    {
                        if (soundCooldown.Count > 32) soundCooldown.Clear();
                        soundCooldown[b.Id] = now + (braked ? 0.45 : icy ? 0.75 : 0.95);
                        string snd = !snowy ? under.WalkSpeedMultiplier > 1.05f ? "game:sounds/walk/stone" : "game:sounds/walk/gravel" : braked ? "game:sounds/block/snow" : icy ? "game:sounds/walk/ice" : "game:sounds/walk/snow";
                        if (rolls && !braked && capi.World.Rand.NextDouble() < 0.35) capi.World.PlaySoundAt(new AssetLocation("game:sounds/block/woodcreak"), runnerAt.X, runnerAt.Y, runnerAt.Z, null, true, 12, 0.2f);
                        float vol = braked ? 0.58f : icy ? 0.36f : 0.28f;
                        capi.World.PlaySoundAt(new AssetLocation(snd), runnerAt.X, runnerAt.Y, runnerAt.Z, null, true, 16, vol);
                    }
                }
            }

            // Refresh nearby harnessed animal list for 3D worn-harness rendering (only SledWerks-harnessed animals)
            var nearEnts = capi.World.GetEntitiesAround(myPos, 32f, 12f, e =>
            {
                if (e == null || !e.Alive || !e.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed)) return false;
                string hi = e.WatchedAttributes.GetString(SledTeamSystem.AttrHarnessItem, "");
                return string.IsNullOrEmpty(hi) || string.Equals(hi, "sledwerks:sledharness", StringComparison.OrdinalIgnoreCase);
            });
            harnessRenderer?.SetTargets(nearEnts);

            breathTimer += dt;
            if (breathTimer < 1.6 || nearEnts == null) return;
            breathTimer = 0;
            for (int i = 0; i < nearEnts.Length; i++)
            {
                var e = nearEnts[i];
                probe.Set((int)Math.Floor(e.Pos.X), Math.Max(1, (int)Math.Floor(e.Pos.Y - 0.1)), (int)Math.Floor(e.Pos.Z));
                var bAt = ba.GetBlock(probe, BlockLayersAccess.MostSolid);
                float temp = ba.GetClimateAt(probe, EnumGetClimateMode.NowValues)?.Temperature ?? 10f;
                bool cold = temp < 4f || bAt?.BlockMaterial == EnumBlockMaterial.Snow || bAt?.BlockMaterial == EnumBlockMaterial.Ice;
                if (!cold) continue;
                double hy = e.WatchedAttributes.GetDouble(SledTeamSystem.AttrHitchY, 0.65);
                double fx = Math.Sin(e.Pos.Yaw) * 0.55, fz = Math.Cos(e.Pos.Yaw) * 0.55;
                var puff = new SimpleParticleProperties(
                    1f, 2f,
                    ColorUtil.ToRgba(90, 240, 248, 255),
                    new Vec3d(e.Pos.X + fx - 0.08, e.Pos.Y + hy + 0.15, e.Pos.Z + fz - 0.08),
                    new Vec3d(e.Pos.X + fx + 0.08, e.Pos.Y + hy + 0.25, e.Pos.Z + fz + 0.08),
                    new Vec3f((float)(fx * 0.3), 0.15f, (float)(fz * 0.3)),
                    new Vec3f((float)(fx * 0.6), 0.35f, (float)(fz * 0.6)),
                    0.7f, -0.05f, 0.16f, 0.28f, EnumParticleModel.Quad);
                capi.World.SpawnParticles(puff);
            }
        }
    }
}
