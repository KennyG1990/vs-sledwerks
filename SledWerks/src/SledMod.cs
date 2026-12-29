using System;
using System.Collections.Generic;
using AtlasCore.Api;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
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
            api.RegisterBlockClass("SledWerks.SledRunner", typeof(BlockSledRunner));
            api.RegisterBlockClass("SledWerks.SledHandlebar", typeof(BlockSledHandlebar));
            api.RegisterItemClass("SledWerks.SledHarness", typeof(ItemSledHarness));
            api.RegisterItemClass("SledWerks.Gangline", typeof(ItemGangline));
            api.RegisterItemClass("SledWerks.SnowHook", typeof(ItemSnowHook));

            api.Network.RegisterChannel(ChannelName)
                .RegisterMessageType<SledInputPacket>()
                .RegisterMessageType<SledStatusPacket>()
                .RegisterMessageType<SledUseAboardPacket>();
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
    /// Directional winter sled runner (<c>sledwerks:sledrunner-{wood|bone|iron}-{north|east|south|west}</c>).
    /// Attributes carry <c>atlasRunner</c> ("wood", "bone", or "iron"), which Atlas Core translates into
    /// anisotropic terrain-dependent sliding friction (swift on snow, faster with drift on ice, heavy drag on bare soil).
    /// </summary>
    public sealed class BlockSledRunner : Block
    {
        public BlockFacing Side => BlockFacing.FromCode(Variant["side"]) ?? BlockFacing.NORTH;

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer by, ItemStack stack, BlockSelection sel, ref string failure)
        {
            if (!CanPlaceBlock(world, by, sel, ref failure)) return false;
            var best = SledModSystem.FacingFromLook(by?.Entity);
            if (world.GetBlock(CodeWithVariant("side", best.Code)) is not { } b) { failure = "__ignore__"; return false; }
            world.BlockAccessor.SetBlock(b.Id, sel.Position, stack);
            return true;
        }

        public override AssetLocation GetRotatedBlockCode(int angle) =>
            CodeWithVariant("side", SledModSystem.RotatedFacing(Side, angle / 90).Code);

        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer by, float much = 1) =>
            new[] { OnPickBlock(world, pos) };

        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) =>
            new(world.GetBlock(CodeWithVariant("side", "north")) ?? this);
    }

    /// <summary>
    /// Rear musher handlebar with standing footboard and foot-operated iron claw brake
    /// (<c>sledwerks:sledhandlebar-{north|east|south|west}</c>).
    /// Sneak + right-click ashore readies connected blocks as a sled; right-click aboard takes the handlebar;
    /// Shift engages the claw brake; Sneak + right-click aboard when stopped parks back into world blocks.
    /// </summary>
    public sealed class BlockSledHandlebar : Block
    {
        public BlockFacing Side => BlockFacing.FromCode(Variant["side"]) ?? BlockFacing.NORTH;

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer by, ItemStack stack, BlockSelection sel, ref string failure)
        {
            if (!CanPlaceBlock(world, by, sel, ref failure)) return false;
            var best = SledModSystem.FacingFromLook(by?.Entity);
            if (world.GetBlock(CodeWithVariant("side", best.Code)) is not { } b) { failure = "__ignore__"; return false; }
            world.BlockAccessor.SetBlock(b.Id, sel.Position, stack);
            return true;
        }

        public override AssetLocation GetRotatedBlockCode(int angle) =>
            CodeWithVariant("side", SledModSystem.RotatedFacing(Side, angle / 90).Code);

        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer by, float much = 1) =>
            new[] { OnPickBlock(world, pos) };

        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) =>
            new(world.GetBlock(CodeWithVariant("side", "north")) ?? this);

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            if (blockSel?.Position == null) return false;
            var atlas = world.Api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            bool sneak = byPlayer?.Entity?.Controls.Sneak == true;
            if (atlas != null && atlas.TryFindAboard(blockSel.Position, out var body, out var cell))
            {
                if (byPlayer is IServerPlayer sp) world.Api.ModLoader.GetModSystem<SledTeamSystem>()?.UseHandlebarAboard(sp, body, cell, sneak);
                return true;
            }
            if (!sneak && byPlayer?.InventoryManager?.ActiveHotbarSlot?.Itemstack?.Block != null) return false;
            if (world.Side != EnumAppSide.Server) return true;
            if (byPlayer is IServerPlayer serverPlayer)
                world.Api.ModLoader.GetModSystem<SledTeamSystem>()?.UseHandlebarAshore(serverPlayer, blockSel.Position, sneak);
            return true;
        }

        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer) =>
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
            handling = EnumHandHandling.PreventDefault;
            if (!firstEvent || !byEntity.Alive || (byEntity as EntityPlayer)?.Player is not IServerPlayer sp) return;
            var sys = (api as ICoreServerAPI)?.ModLoader.GetModSystem<SledTeamSystem>();
            var atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (sys == null || atlas == null) return;
            if (entitySel?.Entity is not { Alive: true } target || target is EntityPlayer) return;
            var eye = atlas.PosInWorld(byEntity).XYZ.AddCopy(0, byEntity.LocalEyePos?.Y ?? 1.6, 0);
            if (target.ServerPos.XYZ.AddCopy(0, 0.7, 0).DistanceTo(eye) > 6.5) return;

            if (byEntity.Controls.Sneak) sys.Unharness(sp, target);
            else sys.TryHarness(sp, target, slot);
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) =>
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
            handling = EnumHandHandling.PreventDefault;
            if (!firstEvent || !byEntity.Alive || (byEntity as EntityPlayer)?.Player is not IServerPlayer sp) return;
            var sys = (api as ICoreServerAPI)?.ModLoader.GetModSystem<SledTeamSystem>();
            var atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (sys == null || atlas == null) return;

            var eye = atlas.PosInWorld(byEntity).XYZ.AddCopy(0, byEntity.LocalEyePos?.Y ?? 1.6, 0);
            if (entitySel?.Entity is { Alive: true } target && !(target is EntityPlayer))
            {
                if (target.ServerPos.XYZ.AddCopy(0, 0.7, 0).DistanceTo(eye) > 6.5) return;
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
            new[]
            {
                new WorldInteraction { ActionLangCode = "sledwerks:help-snowhook-stake", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "sledwerks:help-snowhook-pull", MouseButton = EnumMouseButton.Right, HotKeyCode = "sneak" }
            };
    }

    /// <summary>
    /// Client-side musher controls, aboard handlebar interaction, snow-runner spray particles,
    /// cold-air muzzle breath puffs on harnessed animals, and snow-glide / claw-brake audio.
    /// </summary>
    public sealed class SledClient : ModSystem
    {
        ICoreClientAPI capi;
        IAtlasPhysicsApi atlas;
        IClientNetworkChannel net;
        SledStatusPacket status;
        long fxListenerId;
        long inputListenerId;
        readonly BlockPos probe = new(0);
        readonly Dictionary<Guid, double> soundCooldown = new();
        double breathTimer;
        bool prevFwd, prevBack, prevSneak;
        int prevSteer;

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            net = api.Network.GetChannel(SledModSystem.ChannelName);
            net?.SetMessageHandler<SledStatusPacket>(s => status = s?.Driving == true ? s : null);

            api.Event.MouseDown += OnMouseDown;
            fxListenerId = api.Event.RegisterGameTickListener(TickFx, 150);
            inputListenerId = api.Event.RegisterGameTickListener(TickInput, 50);
        }

        public override void Dispose()
        {
            if (capi != null)
            {
                capi.Event.MouseDown -= OnMouseDown;
                if (fxListenerId != 0) capi.Event.UnregisterGameTickListener(fxListenerId);
                if (inputListenerId != 0) capi.Event.UnregisterGameTickListener(inputListenerId);
            }
            fxListenerId = 0;
            inputListenerId = 0;
            status = null;
            soundCooldown.Clear();
            base.Dispose();
        }

        void OnMouseDown(MouseEvent e)
        {
            if (e.Button != EnumMouseButton.Right || capi?.World?.Player?.Entity == null || atlas == null || net == null) return;
            var sel = capi.World.Player.CurrentBlockSelection;
            if (sel?.Position == null) return;
            if (!atlas.TryFindAboard(sel.Position, out var body, out var cell)) return;
            string code = body.GetBlockCode(cell.X, cell.Y, cell.Z);
            if (code == null || !code.StartsWith("sledwerks:sledhandlebar-", StringComparison.Ordinal)) return;

            string held = capi.World.Player.InventoryManager.ActiveHotbarSlot?.Itemstack?.Collectible?.Code?.ToString();
            if (held != null && (held.StartsWith("ropewerks:coil-", StringComparison.Ordinal) || held == "sledwerks:gangline" || held == "sledwerks:snowhook" || held == "sledwerks:sledharness"))
                return;

            net.SendPacket(new SledUseAboardPacket
            {
                BodyId = body.Id.ToString(),
                X = cell.X,
                Y = cell.Y,
                Z = cell.Z,
                Sneak = capi.World.Player.Entity.Controls.Sneak
            });
            e.Handled = true;
        }

        void TickInput(float dt)
        {
            if (status == null || !status.Driving || capi?.World?.Player?.Entity == null || net == null)
            {
                prevFwd = prevBack = prevSneak = false;
                prevSteer = 0;
                return;
            }
            var c = capi.World.Player.Entity.Controls;
            bool fwd = c.Forward, back = c.Backward, sneak = c.Sneak;
            int steer = (c.Left ? 1 : 0) - (c.Right ? 1 : 0);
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

        void TickFx(float dt)
        {
            var me = capi?.World?.Player?.Entity;
            if (me == null || atlas == null) return;
            var ba = capi.World.BlockAccessor;
            var myPos = me.Pos.XYZ;

            foreach (var b in atlas.GetAllBodies())
            {
                if (!b.Tags.ContainsKey(SledTeamSystem.SledTag) || b.IsSleeping) continue;
                if (b.Position.SquareDistanceTo(myPos) > 48.0 * 48.0) continue;
                double speed = Math.Sqrt(b.LinearVelocity.X * b.LinearVelocity.X + b.LinearVelocity.Z * b.LinearVelocity.Z);
                if (speed < 1.2 || !b.OnGround) continue;
                bool braked = b.GetSignal("brake") > 0.5;
                int bx = (int)Math.Floor(b.Position.X), by = Math.Max(1, (int)Math.Floor(b.Position.Y - 1.1)), bz = (int)Math.Floor(b.Position.Z);
                probe.Set(bx, by, bz);
                var under = ba.GetBlock(probe, BlockLayersAccess.MostSolid);
                probe.Set(bx, by + 1, bz);
                var top = ba.GetBlock(probe, BlockLayersAccess.MostSolid);
                bool snowy = under?.BlockMaterial == EnumBlockMaterial.Snow || under?.BlockMaterial == EnumBlockMaterial.Ice
                    || (under?.snowLevel ?? 0f) > 0.05f || top?.BlockMaterial == EnumBlockMaterial.Snow || (top?.snowLevel ?? 0f) > 0.05f;
                if (!snowy) continue;

                var spray = new SimpleParticleProperties(
                    braked ? 5f : 2f, braked ? 9f : 4f,
                    ColorUtil.ToRgba(170, 235, 245, 255),
                    new Vec3d(b.Position.X - 0.6, b.Position.Y - 0.4, b.Position.Z - 0.6),
                    new Vec3d(b.Position.X + 0.6, b.Position.Y - 0.1, b.Position.Z + 0.6),
                    new Vec3f((float)(-b.LinearVelocity.X * 0.25), braked ? 1.1f : 0.45f, (float)(-b.LinearVelocity.Z * 0.25)),
                    new Vec3f((float)(-b.LinearVelocity.X * 0.10), braked ? 1.8f : 0.9f, (float)(-b.LinearVelocity.Z * 0.10)),
                    0.45f, 0.55f, 0.18f, 0.35f, EnumParticleModel.Cube);
                capi.World.SpawnParticles(spray);

                double nextAt = soundCooldown.TryGetValue(b.Id, out var t) ? t : 0;
                double now = capi.World.ElapsedMilliseconds * 0.001;
                if (now >= nextAt)
                {
                    soundCooldown[b.Id] = now + (braked ? 0.45 : 0.95);
                    capi.World.PlaySoundAt(new AssetLocation(braked ? "game:sounds/block/snow" : "game:sounds/walk/snow"), b.Position.X, b.Position.Y, b.Position.Z, null, true, 16, braked ? 0.55f : 0.28f);
                }
            }

            breathTimer += dt;
            if (breathTimer < 1.6) return;
            breathTimer = 0;
            var nearEnts = capi.World.GetEntitiesAround(myPos, 32f, 12f, e => e != null && e.Alive && e.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed));
            if (nearEnts == null) return;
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
