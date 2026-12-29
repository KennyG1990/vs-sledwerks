using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AtlasCore.Api;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace SledWerks
{
    public sealed class SledAnimalSpec
    {
        public string Id { get; set; } = "";
        public string[] CodePrefixes { get; set; } = Array.Empty<string>();
        public string[] ExcludeSubstrings { get; set; } = Array.Empty<string>();
        public bool RequireTamed { get; set; }
        public int MinGeneration { get; set; }
        public double MassKg { get; set; } = 76;
        public double SustainedPullN { get; set; } = 120;
        public double BurstPullN { get; set; } = 450;
        public double WalkSpeed { get; set; } = 2.6;
        public double TrotSpeed { get; set; } = 5.2;
        public double CanterSpeed { get; set; } = 8.2;
        public double TurnRadius { get; set; } = 2.4;
        public double MinGapWidth { get; set; } = 1.2;
        public double HitchY { get; set; } = 0.65;
        public double StaminaSec { get; set; } = 36.0;
        public double RecoverySec { get; set; } = 16.0;
    }

    public sealed class SledAnimalRegistry
    {
        readonly List<SledAnimalSpec> specs = new();
        readonly Dictionary<string, SledAnimalSpec> byId = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<SledAnimalSpec> Specs => specs;

        public void Load(ICoreAPI api)
        {
            specs.Clear();
            byId.Clear();
            try
            {
                var asset = api?.Assets?.TryGet(new AssetLocation("sledwerks:config/sledanimals.json"));
                if (asset != null)
                {
                    var loaded = JsonSerializer.Deserialize<List<SledAnimalSpec>>(asset.ToText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (loaded != null)
                    {
                        foreach (var s in loaded)
                        {
                            if (s == null || string.IsNullOrWhiteSpace(s.Id) || s.CodePrefixes == null || s.CodePrefixes.Length == 0) continue;
                            Sanitize(s);
                            specs.Add(s);
                            byId[s.Id] = s;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                api?.Logger?.Warning("[sledwerks] could not parse config/sledanimals.json: " + ex.Message);
            }
            if (specs.Count == 0)
            {
                var wolf = new SledAnimalSpec { Id = "wolf", CodePrefixes = new[] { "wolf-" }, ExcludeSubstrings = new[] { "pup", "baby" }, MinGeneration = 2 };
                Sanitize(wolf);
                specs.Add(wolf);
                byId[wolf.Id] = wolf;
            }
        }

        static void Sanitize(SledAnimalSpec s)
        {
            s.MassKg = Math.Clamp(s.MassKg > 0 ? s.MassKg : 76, 10, 5000);
            s.SustainedPullN = Math.Clamp(s.SustainedPullN > 0 ? s.SustainedPullN : s.MassKg * 1.5, 20, 20000);
            s.BurstPullN = Math.Clamp(s.BurstPullN >= s.SustainedPullN ? s.BurstPullN : s.SustainedPullN * 3, s.SustainedPullN, 50000);
            s.WalkSpeed = Math.Clamp(s.WalkSpeed > 0 ? s.WalkSpeed : 2.6, 0.5, 10);
            s.TrotSpeed = Math.Clamp(s.TrotSpeed >= s.WalkSpeed ? s.TrotSpeed : s.WalkSpeed * 1.8, s.WalkSpeed, 14);
            s.CanterSpeed = Math.Clamp(s.CanterSpeed >= s.TrotSpeed ? s.CanterSpeed : s.TrotSpeed * 1.5, s.TrotSpeed, 18);
            s.TurnRadius = Math.Clamp(s.TurnRadius > 0 ? s.TurnRadius : 2.4, 1.2, 16);
            s.MinGapWidth = Math.Clamp(s.MinGapWidth > 0 ? s.MinGapWidth : 1.2, 0.9, 6);
            s.HitchY = Math.Clamp(s.HitchY > 0 ? s.HitchY : 0.65, 0.25, 3.0);
            s.StaminaSec = Math.Clamp(s.StaminaSec > 0 ? s.StaminaSec : 36, 5, 600);
            s.RecoverySec = Math.Clamp(s.RecoverySec > 0 ? s.RecoverySec : 16, 4, 600);
            s.ExcludeSubstrings ??= Array.Empty<string>();
        }

        public SledAnimalSpec GetById(string id) => !string.IsNullOrEmpty(id) && byId.TryGetValue(id, out var s) ? s : null;

        public bool Match(Entity e, out SledAnimalSpec spec, out string failKey, out int minGen)
        {
            spec = null;
            failKey = "harness-ineligible";
            minGen = 0;
            if (e == null || !e.Alive || e is EntityPlayer || e is EntityItem || e.Code?.Path == null) return false;
            string path = e.Code.Path.ToLowerInvariant();
            if (path.Contains("baby") || path.Contains("pup") || path.Contains("fawn") || path.Contains("calf") || path.Contains("foal") || path.Contains("chick"))
            {
                failKey = "harness-young";
                return false;
            }
            for (int i = 0; i < specs.Count; i++)
            {
                var cand = specs[i];
                bool hit = false;
                for (int p = 0; p < cand.CodePrefixes.Length; p++)
                    if (path.StartsWith(cand.CodePrefixes[p], StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                if (!hit) continue;
                bool excl = false;
                for (int x = 0; x < cand.ExcludeSubstrings.Length; x++)
                    if (path.Contains(cand.ExcludeSubstrings[x], StringComparison.OrdinalIgnoreCase)) { excl = true; break; }
                if (excl) { failKey = "harness-young"; return false; }

                int gen = e.WatchedAttributes.GetInt("generation", 0);
                if (gen < cand.MinGeneration)
                {
                    failKey = "harness-wild-gen";
                    minGen = cand.MinGeneration;
                    return false;
                }
                spec = cand;
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Standalone server-side sled and paired wolf/dog team simulation on top of Atlas Core and RopeWerks.
    /// Drives only <c>sledwerks.sled</c> bodies while sharing standard <c>atlasHarnessed</c> entity attributes
    /// for seamless compatibility alongside other Atlas Core mods.
    /// </summary>
    public sealed class SledTeamSystem : ModSystem, IForceProvider
    {
        public string ProviderId => "sledwerks.teams";

        // Shared cross-mod entity harness attribute contract
        public const string AttrHarnessed = "atlasHarnessed";
        public const string AttrDraftId = "atlasHarnessSpec";
        public const string AttrHitchY = "atlasHitchY";
        public const string AttrStamina = "atlasStamina";
        public const string AttrOwner = "atlasHarnessOwner";

        // SledWerks-owned body tags and rope kinds
        public const string SledTag = "sledwerks.sled";
        public const string SledBowTag = "sledwerks.bow";
        public const string SledBrakeTag = "sledwerks.brake";
        public const string SnowHookTag = "sledwerks.snowhook";
        public const string GanglineKind = "sledwerks:gangline";
        public const string SnowHookKind = "sledwerks:snowhook";
        public const int MaxGanglineAnimals = 8;
        const int MaxSledBlocks = 128;
        const int MaxSledRadius = 12;

        public sealed class TraceLink
        {
            public Guid RopeId;
            public long EntityId;
            public bool EntityIsA;
            public SledAnimalSpec Spec;
            public double LastSyncedStamina = 1.0;
            public int GangRow = -1;
            public int GangSide;
            public int Generation;
        }

        public sealed class SledTeam
        {
            public Guid BodyId;
            public readonly List<TraceLink> Traces = new();
            public string DriverUid;
            public IServerPlayer Driver;
            public bool DriverWasOnline;
            public BlockPos HandlebarCell;
            public int Pace;
            public int SteerDir;
            public double HeadingRad;
            public bool HeadingSet;
            public bool Braked;
            public bool SnowHooked;
            public bool BlockedGap;
            public double LastPullN;
            public double MinStamina = 1.0;
            public bool NeedsRecovery;
            public bool SignalDirty = true;
            public int LeadGeneration;
            public double DistractRad;
            public double DistractCooldown;
        }

        ICoreServerAPI sapi;
        IAtlasPhysicsApi atlas;
        IServerNetworkChannel net;
        long slowTickId;
        public SledAnimalRegistry Registry { get; } = new();
        readonly Dictionary<Guid, SledTeam> teams = new();
        readonly Dictionary<string, (Guid BodyId, Vec3d LocalAt, BlockPos Cell, long AtMs)> pendingGanglines = new();
        readonly HashSet<long> hitchedEntities = new();
        readonly Dictionary<Guid, List<TraceLink>> rebuildBuf = new();
        readonly List<Guid> orphanBuf = new();
        readonly BlockPos gapProbe = new(0);
        int lastRopeCount = -1;
        int lastBodyCount = -1;
        bool topologyDirty = true;
        double refreshCooldown;

        public static RopeSpec GanglineSpec => new()
        {
            Kind = GanglineKind,
            Texture = "game:block/cloth/reedrope",
            Thickness = 0.05,
            KgPerBlock = 0.30,
            Breaks = 14715,
            Stretch = 0.05,
            Grip = RopeGrip.None
        };

        public static RopeSpec SnowHookSpec => new()
        {
            Kind = SnowHookKind,
            Texture = "game:block/cloth/reedrope",
            Thickness = 0.06,
            KgPerBlock = 0.45,
            Breaks = 29430,
            Stretch = 0.03,
            Grip = RopeGrip.None
        };

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            Registry.Load(api);
            atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            atlas?.RegisterForceProvider(this);

            net = api.Network.GetChannel(SledModSystem.ChannelName);
            net?.SetMessageHandler<SledInputPacket>(HandleInput);
            net?.SetMessageHandler<SledUseAboardPacket>(HandleUseAboard);

            slowTickId = api.Event.RegisterGameTickListener(TickSlow, 200);
            api.Event.PlayerDisconnect += OnPlayerDisconnect;
        }

        public override void Dispose()
        {
            if (sapi != null)
            {
                sapi.Event.PlayerDisconnect -= OnPlayerDisconnect;
                if (slowTickId != 0) sapi.Event.UnregisterGameTickListener(slowTickId);
            }
            slowTickId = 0;
            teams.Clear();
            pendingGanglines.Clear();
            base.Dispose();
        }

        void OnPlayerDisconnect(IServerPlayer p)
        {
            if (p == null) return;
            pendingGanglines.Remove(p.PlayerUID);
            foreach (var t in teams.Values) if (t.DriverUid == p.PlayerUID) ReleaseHandlebar(t, null);
        }

        public void Tell(IServerPlayer p, string key, params object[] args)
        {
            if (p == null) return;
            p.SendIngameError("sledwerks-" + key, Lang.Get("sledwerks:" + key, args));
        }

        void Sound(string path, Vec3d at)
        {
            if (sapi == null || at == null) return;
            sapi.World.PlaySoundAt(new AssetLocation("game:sounds/" + path), at.X, at.Y, at.Z, null, true, 16, 0.7f);
        }

        // ------------------------------------------------------------ Harnessing

        public bool TryHarness(IServerPlayer by, Entity target, ItemSlot slot)
        {
            if (sapi == null || target == null || !target.Alive) return false;
            if (by != null && !sapi.World.Claims.TryAccess(by, target.ServerPos.AsBlockPos, EnumBlockAccessFlags.Use)) return false;
            if (target.WatchedAttributes.GetBool(AttrHarnessed))
            {
                Tell(by, "harness-already");
                return false;
            }
            if (!Registry.Match(target, out var spec, out var failKey, out int minGen))
            {
                if (failKey == "harness-wild-gen") Tell(by, failKey, minGen);
                else Tell(by, failKey);
                return false;
            }
            target.WatchedAttributes.SetBool(AttrHarnessed, true);
            target.WatchedAttributes.SetString(AttrDraftId, spec.Id);
            target.WatchedAttributes.SetDouble(AttrHitchY, spec.HitchY);
            target.WatchedAttributes.SetDouble(AttrStamina, 1.0);
            if (by != null) target.WatchedAttributes.SetString(AttrOwner, by.PlayerUID);
            target.WatchedAttributes.MarkPathDirty(AttrHarnessed);
            target.WatchedAttributes.MarkPathDirty(AttrDraftId);
            target.WatchedAttributes.MarkPathDirty(AttrHitchY);
            target.WatchedAttributes.MarkPathDirty(AttrStamina);

            if (slot != null && (by == null || by.WorldData.CurrentGameMode != EnumGameMode.Creative))
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }
            Sound("block/leather", target.ServerPos.XYZ);
            Tell(by, "harness-fitted");
            return true;
        }

        public bool Unharness(IServerPlayer by, Entity target)
        {
            if (sapi == null || target == null || !target.Alive) return false;
            if (!target.WatchedAttributes.GetBool(AttrHarnessed)) return false;
            if (by != null && !sapi.World.Claims.TryAccess(by, target.ServerPos.AsBlockPos, EnumBlockAccessFlags.Use)) return false;

            if (atlas != null)
            {
                foreach (var r in atlas.Ropes.ToList())
                {
                    bool aHere = r.A.Tie == RopeTie.Entity && r.A.EntityId == target.EntityId;
                    bool bHere = r.B.Tie == RopeTie.Entity && r.B.EntityId == target.EntityId;
                    if (!aHere && !bHere) continue;
                    if (r.Spec?.Kind == GanglineKind) atlas.RemoveRope(r.Id);
                    else
                    {
                        if (aHere) atlas.TieRope(r.Id, false, RopeEnd.Loose());
                        if (bHere) atlas.TieRope(r.Id, true, RopeEnd.Loose());
                    }
                }
            }

            target.WatchedAttributes.RemoveAttribute(AttrHarnessed);
            target.WatchedAttributes.RemoveAttribute(AttrDraftId);
            target.WatchedAttributes.RemoveAttribute(AttrHitchY);
            target.WatchedAttributes.RemoveAttribute(AttrOwner);
            target.WatchedAttributes.MarkPathDirty(AttrHarnessed);
            target.Attributes?.SetBool("atlasSimValid", false);
            target.Attributes?.SetDouble("atlasPullFx", 0);
            target.Attributes?.SetDouble("atlasPullFz", 0);
            topologyDirty = true;

            if (sapi.World.GetItem(new AssetLocation("sledwerks:sledharness")) is { } hItem)
            {
                var stack = new ItemStack(hItem, 1);
                if (by == null || !by.InventoryManager.TryGiveItemstack(stack, true))
                    sapi.World.SpawnItemEntity(stack, target.ServerPos.XYZ.AddCopy(0, 0.5, 0));
            }
            Sound("block/leather", target.ServerPos.XYZ);
            Tell(by, "harness-removed");
            return true;
        }

        // ------------------------------------------------------------ Paired Gangline (2..8 animals)

        static bool TryParseGangNote(string note, out int row, out int side)
        {
            row = -1; side = 0;
            if (string.IsNullOrEmpty(note) || !note.StartsWith("gang:", StringComparison.Ordinal)) return false;
            var parts = note.Substring(5).Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("row=", StringComparison.Ordinal) && int.TryParse(parts[i].Substring(4), out int r)) row = r;
                else if (parts[i].StartsWith("side=", StringComparison.Ordinal) && int.TryParse(parts[i].Substring(5), out int s)) side = s < 0 ? -1 : 1;
            }
            return row >= 0 && row < MaxGanglineAnimals / 2 && side != 0;
        }

        public void BeginGangline(IServerPlayer by, ISubGridBody body, Vec3d localAt, BlockPos cell = null)
        {
            if (by == null || body == null || localAt == null) return;
            pendingGanglines[by.PlayerUID] = (body.Id, localAt.Clone(), cell?.Copy(), sapi.World.ElapsedMilliseconds);
            int cur = CountGanglineOnBody(body.Id);
            Sound("effect/ropestretch", body.LocalToWorld(localAt));
            Tell(by, "gangline-clipped", cur);
        }

        int CountGanglineOnBody(Guid bodyId)
        {
            if (atlas == null) return 0;
            int n = 0;
            foreach (var r in atlas.Ropes)
            {
                if (r.Spec?.Kind != GanglineKind) continue;
                if ((r.A.Tie == RopeTie.Body && r.A.BodyId == bodyId) || (r.B.Tie == RopeTie.Body && r.B.BodyId == bodyId)) n++;
            }
            return n;
        }

        bool IsHitchedToAnyBody(long entityId)
        {
            if (atlas == null) return false;
            foreach (var r in atlas.Ropes)
            {
                if (r.A.Tie == RopeTie.Entity && r.A.EntityId == entityId && r.B.Tie == RopeTie.Body) return true;
                if (r.B.Tie == RopeTie.Entity && r.B.EntityId == entityId && r.A.Tie == RopeTie.Body) return true;
            }
            return false;
        }

        public IRope HitchGanglineFromPending(IServerPlayer by, Entity animal)
        {
            if (by == null || animal == null || !animal.Alive || atlas == null) return null;
            if (!animal.WatchedAttributes.GetBool(AttrHarnessed))
            {
                Tell(by, "gangline-not-harnessed");
                return null;
            }
            ISubGridBody body = null;
            Vec3d localAt = null;
            BlockPos cell = null;
            if (pendingGanglines.TryGetValue(by.PlayerUID, out var pend) && sapi.World.ElapsedMilliseconds - pend.AtMs < 60000)
            {
                body = atlas.GetBody(pend.BodyId);
                localAt = pend.LocalAt;
                cell = pend.Cell;
            }
            if (body == null)
            {
                double bestD = 14.0;
                foreach (var b in atlas.GetAllBodies())
                {
                    if (!b.Tags.ContainsKey(SledTag)) continue;
                    double d = b.Position.DistanceTo(animal.ServerPos.XYZ);
                    if (d < bestD) { bestD = d; body = b; }
                }
                if (body == null) { Tell(by, "gangline-need-sled"); return null; }
                localAt = DefaultFrontBridle(body);
            }
            return HitchGangline(by, animal, body, localAt, cell);
        }

        static Vec3d DefaultFrontBridle(ISubGridBody body)
        {
            BlockFacing bow = body.Tags.TryGetValue(SledBowTag, out var code) ? (BlockFacing.FromCode(code) ?? BlockFacing.NORTH) : BlockFacing.NORTH;
            var cells = body.GetBlockPositions();
            if (cells.Count == 0) return new Vec3d(0.5, 0.5, 0.5);
            double bestDot = double.NegativeInfinity, sx = 0, sy = 0, sz = 0;
            int n = 0;
            foreach (var p in cells)
            {
                double d = p.X * bow.Normali.X + p.Z * bow.Normali.Z;
                if (d > bestDot + 0.01) { bestDot = d; sx = p.X + 0.5; sy = p.Y + 0.5; sz = p.Z + 0.5; n = 1; }
                else if (Math.Abs(d - bestDot) <= 0.01) { sx += p.X + 0.5; sy += p.Y + 0.5; sz += p.Z + 0.5; n++; }
            }
            return new Vec3d(sx / n + bow.Normali.X * 0.5, sy / n, sz / n + bow.Normali.Z * 0.5);
        }

        public IRope HitchGangline(IServerPlayer by, Entity animal, ISubGridBody body, Vec3d localAt, BlockPos cell = null, int? forceRow = null, int? forceSide = null)
        {
            if (atlas == null || animal == null || !animal.Alive || body == null) return null;
            if (!animal.WatchedAttributes.GetBool(AttrHarnessed))
            {
                Tell(by, "gangline-not-harnessed");
                return null;
            }
            if (by != null && !sapi.World.Claims.TryAccess(by, animal.ServerPos.AsBlockPos, EnumBlockAccessFlags.Use)) return null;
            if (IsHitchedToAnyBody(animal.EntityId))
            {
                Tell(by, "gangline-already-hitched");
                return null;
            }
            localAt ??= DefaultFrontBridle(body);
            double hy = GameMath.Clamp(animal.WatchedAttributes.GetDouble(AttrHitchY, 0.65), 0.25, 3.0);
            var pA = animal.ServerPos.XYZ.AddCopy(0, hy, 0);
            var pB = body.LocalToWorld(localAt);
            double dist = pA.DistanceTo(pB);
            if (dist > 14.5)
            {
                Tell(by, "gangline-too-far");
                return null;
            }

            var used = new bool[MaxGanglineAnimals];
            int count = 0;
            foreach (var er in atlas.Ropes)
            {
                if (er.Spec?.Kind != GanglineKind) continue;
                bool onBody = (er.A.Tie == RopeTie.Body && er.A.BodyId == body.Id) || (er.B.Tie == RopeTie.Body && er.B.BodyId == body.Id);
                if (!onBody) continue;
                count++;
                if (TryParseGangNote(er.Note, out int ur, out int us))
                {
                    int si = ur * 2 + (us < 0 ? 0 : 1);
                    if (si >= 0 && si < used.Length) used[si] = true;
                }
            }
            if (count >= MaxGanglineAnimals) { Tell(by, "gangline-full"); return null; }

            int row = -1, side = 0;
            if (forceRow.HasValue && forceSide.HasValue && forceRow.Value >= 0 && forceRow.Value < MaxGanglineAnimals / 2)
            {
                int s = forceSide.Value < 0 ? -1 : 1;
                int si = forceRow.Value * 2 + (s < 0 ? 0 : 1);
                if (!used[si]) { row = forceRow.Value; side = s; }
            }
            if (row < 0)
            {
                for (int si = 0; si < used.Length; si++)
                {
                    if (used[si]) continue;
                    row = si / 2;
                    side = (si & 1) == 0 ? -1 : 1;
                    break;
                }
            }
            if (row < 0) { Tell(by, "gangline-full"); return null; }

            double rowLen = Math.Max(2.8 + row * 2.2, dist + 0.15);
            var r = atlas.AddRope(GanglineSpec, RopeEnd.ToEntity(animal.EntityId, new Vec3d(0, hy, 0), 0), RopeEnd.ToBody(body.Id, localAt, cell), rowLen, rowLen + 0.5);
            if (r == null) return null;
            r.Note = FormattableString.Invariant($"gang:row={row};side={side}");
            topologyDirty = true;
            RefreshTopology();
            Sound("effect/ropestretch", pB);
            Tell(by, "gangline-hitched", row + 1, side < 0 ? "left" : "right", count + 1);
            return r;
        }

        public bool UnhitchGangline(IServerPlayer by, Entity animal)
        {
            if (atlas == null || animal == null || !animal.Alive) return false;
            if (by != null && !sapi.World.Claims.TryAccess(by, animal.ServerPos.AsBlockPos, EnumBlockAccessFlags.Use)) return false;
            bool removed = false;
            foreach (var r in atlas.Ropes.ToList())
            {
                if (r.Spec?.Kind != GanglineKind) continue;
                if ((r.A.Tie == RopeTie.Entity && r.A.EntityId == animal.EntityId) || (r.B.Tie == RopeTie.Entity && r.B.EntityId == animal.EntityId))
                {
                    atlas.RemoveRope(r.Id);
                    removed = true;
                }
            }
            if (removed)
            {
                animal.Attributes?.SetBool("atlasSimValid", false);
                animal.Attributes?.SetDouble("atlasPullFx", 0);
                animal.Attributes?.SetDouble("atlasPullFz", 0);
                topologyDirty = true;
                RefreshTopology();
                Sound("block/leather", animal.ServerPos.XYZ);
                Tell(by, "gangline-released");
            }
            return removed;
        }

        // ------------------------------------------------------------ Twin-fluke snow hook

        static bool CanSnowHookBite(IBlockAccessor ba, BlockPos pos)
        {
            if (ba == null || pos == null || pos.Y < 1 || pos.Y >= ba.MapSizeY) return false;
            var b = ba.GetBlock(pos, BlockLayersAccess.MostSolid);
            if (b == null || b.Id == 0 || b.IsLiquid()) return false;
            if (b.BlockMaterial is EnumBlockMaterial.Snow or EnumBlockMaterial.Soil or EnumBlockMaterial.Gravel or EnumBlockMaterial.Sand)
                return true;
            if (b.snowLevel > 0.05f) return true;
            if (pos.Y + 1 < ba.MapSizeY)
            {
                var above = ba.GetBlock(pos.UpCopy(), BlockLayersAccess.MostSolid);
                if (above != null && (above.BlockMaterial == EnumBlockMaterial.Snow || above.snowLevel > 0.05f)) return true;
            }
            return false;
        }

        public IRope StakeSnowHook(IServerPlayer by, ItemSlot slot, BlockPos groundPos, Vec3d hitOffset = null, ISubGridBody explicitBody = null)
        {
            if (sapi == null || atlas == null || groundPos == null) return null;
            if (by != null && !sapi.World.Claims.TryAccess(by, groundPos, EnumBlockAccessFlags.Use)) return null;
            if (!CanSnowHookBite(sapi.World.BlockAccessor, groundPos))
            {
                Tell(by, "snowhook-hard");
                return null;
            }
            var hit = hitOffset ?? new Vec3d(0.5, 1.0, 0.5);
            var stakeWorld = new Vec3d(groundPos.X + hit.X, groundPos.InternalY + hit.Y, groundPos.Z + hit.Z);

            ISubGridBody body = explicitBody;
            if (body == null && by != null)
            {
                var driving = teams.Values.FirstOrDefault(t => t.DriverUid == by.PlayerUID);
                if (driving != null && atlas.GetBody(driving.BodyId) is { } db && db.Position.DistanceTo(stakeWorld) <= 8.5)
                    body = db;
            }
            if (body == null)
            {
                double bestD = 8.5;
                foreach (var b in atlas.GetAllBodies())
                {
                    if (!b.Tags.ContainsKey(SledTag) && !teams.ContainsKey(b.Id)) continue;
                    double d = b.Position.DistanceTo(stakeWorld);
                    if (d < bestD) { bestD = d; body = b; }
                }
            }
            if (body == null) { Tell(by, "snowhook-no-sled"); return null; }
            if (body.Tags.TryGetValue(SnowHookTag, out var oldIdStr) && Guid.TryParse(oldIdStr, out var oldId) && atlas.GetRope(oldId) != null)
            {
                Tell(by, "snowhook-already");
                return null;
            }
            var attachLocal = body.WorldToLocal(body.Position);
            double dist = body.LocalToWorld(attachLocal).DistanceTo(stakeWorld);
            double useLen = GameMath.Clamp(dist + 0.10, 1.0, 8.8);
            var r = atlas.AddRope(SnowHookSpec, RopeEnd.ToWorld(stakeWorld, groundPos.Copy()), RopeEnd.ToBody(body.Id, attachLocal, null), useLen, useLen + 0.4);
            if (r == null) return null;
            body.SetTag(SnowHookTag, r.Id.ToString("N"));
            var team = GetOrCreateTeam(body);
            team.SnowHooked = true;
            team.Pace = 0;
            SetBrake(team, body, true);
            if (slot != null && (by == null || by.WorldData.CurrentGameMode != EnumGameMode.Creative))
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }
            topologyDirty = true;
            RefreshTopology();
            Sound("block/snow", stakeWorld);
            Tell(by, "snowhook-staked");
            return r;
        }

        public bool PullSnowHookAt(IServerPlayer by, BlockPos pos)
        {
            if (atlas == null || pos == null) return false;
            var center = pos.ToVec3d().Add(0.5, 0.5, 0.5);
            foreach (var r in atlas.Ropes.ToList())
            {
                if (r.Spec?.Kind != SnowHookKind) continue;
                bool matchA = r.A.Tie == RopeTie.World && (r.A.Cell?.Equals(pos) == true || r.A.At.DistanceTo(center) < 1.6);
                bool matchB = r.B.Tie == RopeTie.World && (r.B.Cell?.Equals(pos) == true || r.B.At.DistanceTo(center) < 1.6);
                if (!matchA && !matchB) continue;
                if (by != null && !sapi.World.Claims.TryAccess(by, pos, EnumBlockAccessFlags.Use)) return false;
                Guid bid = r.A.Tie == RopeTie.Body ? r.A.BodyId : r.B.Tie == RopeTie.Body ? r.B.BodyId : Guid.Empty;
                return PullSnowHookInternal(by, r, bid != Guid.Empty ? atlas.GetBody(bid) : null, true);
            }
            return false;
        }

        public bool PullNearbySnowHook(IServerPlayer by)
        {
            if (by?.Entity == null || atlas == null) return false;
            var whoAt = atlas.PosInWorld(by.Entity).XYZ;
            foreach (var r in atlas.Ropes.ToList())
            {
                if (r.Spec?.Kind != SnowHookKind) continue;
                Vec3d wAt = r.A.Tie == RopeTie.World ? r.A.At : r.B.Tie == RopeTie.World ? r.B.At : null;
                BlockPos wCell = r.A.Tie == RopeTie.World ? r.A.Cell : r.B.Tie == RopeTie.World ? r.B.Cell : null;
                Guid bid = r.A.Tie == RopeTie.Body ? r.A.BodyId : r.B.Tie == RopeTie.Body ? r.B.BodyId : Guid.Empty;
                var body = bid != Guid.Empty ? atlas.GetBody(bid) : null;
                if ((wAt != null && wAt.DistanceTo(whoAt) <= 8.5) || (body != null && body.Position.DistanceTo(whoAt) <= 8.5))
                {
                    if (wCell != null && !sapi.World.Claims.TryAccess(by, wCell, EnumBlockAccessFlags.Use)) return false;
                    return PullSnowHookInternal(by, r, body, true);
                }
            }
            return false;
        }

        public bool PullSnowHook(IServerPlayer by, ISubGridBody body)
        {
            if (atlas == null || body == null) return false;
            if (!body.Tags.TryGetValue(SnowHookTag, out var idStr) || !Guid.TryParse(idStr, out var id)) return false;
            var r = atlas.GetRope(id);
            if (r == null)
            {
                body.SetTag(SnowHookTag, null);
                if (teams.TryGetValue(body.Id, out var t0)) t0.SnowHooked = false;
                return false;
            }
            BlockPos wCell = r.A.Tie == RopeTie.World ? r.A.Cell : r.B.Tie == RopeTie.World ? r.B.Cell : null;
            if (by != null && wCell != null && !sapi.World.Claims.TryAccess(by, wCell, EnumBlockAccessFlags.Use)) return false;
            return PullSnowHookInternal(by, r, body, true);
        }

        bool PullSnowHookInternal(IServerPlayer by, IRope r, ISubGridBody body, bool giveItem)
        {
            var dropAt = body?.Position ?? (r.A.Tie == RopeTie.World ? r.A.At : r.B.At);
            atlas.RemoveRope(r.Id);
            if (body != null)
            {
                body.SetTag(SnowHookTag, null);
                if (teams.TryGetValue(body.Id, out var t))
                {
                    t.SnowHooked = false;
                    SetBrake(t, body, false);
                }
            }
            if (giveItem && sapi.World.GetItem(new AssetLocation("sledwerks:snowhook")) is { } item)
            {
                var stack = new ItemStack(item, 1);
                if (by == null || !by.InventoryManager.TryGiveItemstack(stack, true))
                    sapi.World.SpawnItemEntity(stack, (dropAt ?? new Vec3d()).AddCopy(0, 0.5, 0));
            }
            topologyDirty = true;
            Sound("block/snow", dropAt ?? new Vec3d());
            Tell(by, "snowhook-pulled");
            return true;
        }

        // ------------------------------------------------------------ Handlebar: ready, drive, park

        public void UseHandlebarAshore(IServerPlayer by, BlockPos pos, bool sneak)
        {
            if (sapi == null || atlas == null || by?.Entity is { Alive: false } || pos == null) return;
            if (by != null && !sapi.World.Claims.TryAccess(by, pos, EnumBlockAccessFlags.Use)) return;
            if (!sneak) { Tell(by, "sled-ashore"); return; }
            LaunchSled(by, pos, out _);
        }

        public bool LaunchSled(IServerPlayer by, BlockPos handlebarPos, out ISubGridBody body)
        {
            body = null;
            if (sapi == null || atlas == null || handlebarPos == null) return false;
            var ba = sapi.World.BlockAccessor;
            if (ba.GetBlock(handlebarPos) is not BlockSledHandlebar bar) return false;
            if (!atlas.TryScanBuild(handlebarPos, MaxSledRadius, out var blocks, out var why))
            {
                by?.SendIngameError("sledwerks-scan", why);
                return false;
            }
            if (blocks.Count == 0 || blocks.Count > MaxSledBlocks)
            {
                Tell(by, "sled-toobig", blocks.Count, MaxSledBlocks);
                return false;
            }
            if (by != null && blocks.Any(p => !sapi.World.Claims.TryAccess(by, p, EnumBlockAccessFlags.BuildOrBreak))) return false;
            var assembled = atlas.Assemble("sled", blocks);
            if (assembled == null) return false;
            assembled.SetTag(SledTag, "1");
            assembled.SetTag(SledBowTag, bar.Side.Code);
            body = assembled;
            topologyDirty = true;
            RefreshTopology();
            Sound("effect/latch", body.Position);
            Tell(by, "sled-launched");
            return true;
        }

        void HandleUseAboard(IServerPlayer p, SledUseAboardPacket m)
        {
            if (p == null || m == null || atlas == null || !Guid.TryParse(m.BodyId, out var id)) return;
            if (atlas.GetBody(id) is not { } body) return;
            string code = body.GetBlockCode(m.X, m.Y, m.Z);
            if (code == null || !code.StartsWith("sledwerks:sledhandlebar-", StringComparison.Ordinal)) return;
            UseHandlebarAboard(p, body, new BlockPos(m.X, m.Y, m.Z, 0), m.Sneak);
        }

        public void UseHandlebarAboard(IServerPlayer by, ISubGridBody body, BlockPos cell, bool sneak)
        {
            if (sapi == null || atlas == null || by?.Entity == null || !by.Entity.Alive || body == null || cell == null) return;
            var at = body.LocalToWorld(new Vec3d(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5));
            var where = atlas.WhereAboard(by.Entity.EntityId, body.Id) ?? body.WorldToLocal(atlas.PosInWorld(by.Entity).XYZ);
            if (where.DistanceTo(new Vec3d(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5)) > by.WorldData.PickingRange + 3.0) return;

            if (sneak) { ParkSled(by, body); return; }
            RefreshTopology();
            var team = GetOrCreateTeam(body);
            if (team.DriverUid == by.PlayerUID) { ReleaseHandlebar(team, by); return; }
            if (team.DriverUid != null) { Tell(by, "sled-taken"); return; }
            foreach (var other in teams.Values) if (other.DriverUid == by.PlayerUID) ReleaseHandlebar(other, by);
            team.DriverUid = by.PlayerUID;
            team.Driver = by;
            team.DriverWasOnline = sapi.World.PlayerByUid(by.PlayerUID) != null;
            team.HandlebarCell = cell.Copy();
            EnsureHeadingInitialized(team, body);
            Sound("block/leather", at);
            SendStatus(by, team, body);
        }

        static bool BlockGivesWay(Block b) => b == null || b.Id == 0 || b.IsLiquid() || b.Replaceable >= 6000;

        public bool ParkSled(IServerPlayer by, ISubGridBody body)
        {
            if (sapi == null || atlas == null || body == null) return false;
            double hSpeed = Math.Sqrt(body.LinearVelocity.X * body.LinearVelocity.X + body.LinearVelocity.Z * body.LinearVelocity.Z);
            if (hSpeed > 0.8) { Tell(by, "sled-too-fast"); return false; }
            if (!body.OnGround || Math.Abs(body.LinearVelocity.Y) > 0.4) { Tell(by, "sled-land-first"); return false; }

            var ba = sapi.World.BlockAccessor;
            var east = body.DirectionToWorld(new Vec3d(1, 0, 0));
            int turns = GameMath.Mod((int)Math.Round(Math.Atan2(east.Z, east.X) / (Math.PI / 2)), 4);
            var origin = body.LocalToWorld(new Vec3d(0.5, 0.5, 0.5));
            int ox = (int)Math.Floor(origin.X), oy = (int)Math.Floor(origin.Y), oz = (int)Math.Floor(origin.Z);
            BlockPos Cell(BlockPos p) { int x = p.X, z = p.Z; for (int i = 0; i < turns; i++) (x, z) = (-z, x); return new BlockPos(ox + x, oy + p.Y, oz + z, 0); }
            Vec3d Knot(Vec3d p) { double x = p.X - 0.5, z = p.Z - 0.5; for (int i = 0; i < turns; i++) (x, z) = (-z, x); return new Vec3d(ox + 0.5 + x, oy + p.Y, oz + 0.5 + z); }

            var plan = new List<(BlockPos To, Block Block, byte[] Data)>();
            foreach (var p in body.GetBlockPositions())
            {
                var to = Cell(p);
                var blk = sapi.World.GetBlock(new AssetLocation(body.GetBlockCode(p.X, p.Y, p.Z)));
                if (blk == null) continue;
                if (turns != 0) blk = sapi.World.GetBlock(blk.GetRotatedBlockCode(turns * 90)) ?? blk;
                plan.Add((to, blk, body.GetBlockEntityData(p.X, p.Y, p.Z)));
            }
            if (plan.Count == 0) return false;

            Vec3i shift = null;
            var offsets = new List<Vec3i>(50);
            for (int dy = 0; dy <= 1; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    for (int dz = -2; dz <= 2; dz++) offsets.Add(new Vec3i(dx, dy, dz));
            offsets.Sort((a, b) => (a.Y * 100 + a.X * a.X + a.Z * a.Z).CompareTo(b.Y * 100 + b.X * b.X + b.Z * b.Z));
            var probe = new BlockPos(0);
            foreach (var d in offsets)
            {
                bool ok = true;
                for (int i = 0; i < plan.Count && ok; i++)
                {
                    var p = plan[i].To;
                    int tx = p.X + d.X, ty = p.Y + d.Y, tz = p.Z + d.Z;
                    if (ty < 1 || ty >= ba.MapSizeY || ba.GetChunk(tx >> 5, ty >> 5, tz >> 5) == null) { ok = false; break; }
                    probe.Set(tx, ty, tz);
                    if (!BlockGivesWay(ba.GetBlock(probe, BlockLayersAccess.Solid))) { ok = false; break; }
                    if (by != null && sapi.World.Claims.TestAccess(by, probe, EnumBlockAccessFlags.BuildOrBreak) != EnumWorldAccessResponse.Granted) { ok = false; break; }
                }
                if (ok) { shift = d; break; }
            }
            if (shift == null) { Tell(by, "sled-no-room", 1); return false; }

            ox += shift.X; oy += shift.Y; oz += shift.Z;
            plan = plan.Select(item => (item.To.AddCopy(shift.X, shift.Y, shift.Z), item.Block, item.Data)).ToList();
            if (by != null && plan.Any(item => !sapi.World.Claims.TryAccess(by, item.To, EnumBlockAccessFlags.BuildOrBreak))) return false;

            var aboard = new List<(Entity Who, Vec3d To)>();
            float search = (float)Math.Max(20, body.BoundingRadius + 8);
            foreach (var e in sapi.World.GetEntitiesAround(body.Position, search, search, ent => ent != null && ent.Alive))
            {
                if (e is EntityAgent { MountedOn.Entity: not null }) continue;
                bool tracked = atlas.Aboard(e)?.Id == body.Id || atlas.WhereAboard(e.EntityId, body.Id) != null;
                if (!tracked) continue;
                var l = atlas.WhereAboard(e.EntityId, body.Id) ?? body.WorldToLocal(atlas.PosInWorld(e).XYZ);
                double x = l.X - 0.5, z = l.Z - 0.5;
                for (int i = 0; i < turns; i++) (x, z) = (-z, x);
                aboard.Add((e, new Vec3d(ox + 0.5 + x, oy + l.Y + 0.05, oz + 0.5 + z)));
            }

            if (teams.TryGetValue(body.Id, out var t))
            {
                if (t.DriverUid != null) ReleaseHandlebar(t, sapi.World.PlayerByUid(t.DriverUid) as IServerPlayer ?? t.Driver);
                ClearTeamSimState(t);
                teams.Remove(body.Id);
            }
            if (body.Tags.ContainsKey(SnowHookTag)) PullSnowHook(by, body);
            foreach (var (to, block, data) in plan)
            {
                ba.SetBlock(block.Id, to);
                if (data == null || ba.GetBlockEntity(to) is not { } be) continue;
                var tree = new TreeAttribute();
                tree.FromBytes(data);
                tree.SetInt("posx", to.X); tree.SetInt("posy", to.InternalY); tree.SetInt("posz", to.Z);
                if (turns != 0 && be is IRotatable rot) rot.OnTransformed(sapi.World, tree, turns * 90, new Dictionary<int, AssetLocation>(), new Dictionary<int, AssetLocation>(), null);
                be.FromTreeAttributes(tree, sapi.World);
                be.MarkDirty(true);
            }
            atlas.MoveRopesAshore(body.Id, Knot, Cell);
            atlas.RemoveBody(body.Id);
            foreach (var (who, to) in aboard) { who.TeleportToDouble(to.X, to.Y, to.Z); who.Pos.SetPos(to.X, to.Y, to.Z); who.ServerPos.SetPos(to.X, to.Y, to.Z); }
            topologyDirty = true;
            Sound("effect/latch", origin);
            return true;
        }

        void ClearTeamSimState(SledTeam team)
        {
            if (team == null || sapi == null) return;
            for (int i = 0; i < team.Traces.Count; i++)
            {
                if (sapi.World.GetEntityById(team.Traces[i].EntityId) is not { } ent) continue;
                ent.Attributes?.SetBool("atlasSimValid", false);
                ent.Attributes?.SetDouble("atlasPullFx", 0);
                ent.Attributes?.SetDouble("atlasPullFz", 0);
            }
        }

        void ReleaseHandlebar(SledTeam team, IServerPlayer p)
        {
            var notify = p ?? (team.DriverUid != null ? sapi.World.PlayerByUid(team.DriverUid) as IServerPlayer ?? team.Driver : null);
            team.DriverUid = null;
            team.Driver = null;
            team.DriverWasOnline = false;
            team.SteerDir = 0;
            if (notify?.ConnectionState == EnumClientState.Playing) net?.SendPacket(new SledStatusPacket { Driving = false }, notify);
        }

        public void HandleInput(IServerPlayer by, SledInputPacket m)
        {
            if (by?.Entity == null || !by.Entity.Alive || m == null) return;
            if (m.UnharnessEntityId != 0)
            {
                var whoAt = atlas != null ? atlas.PosInWorld(by.Entity).XYZ : by.Entity.ServerPos.XYZ;
                if (sapi.World.GetEntityById(m.UnharnessEntityId) is { Alive: true } target && target.ServerPos.XYZ.DistanceTo(whoAt) < 6.5)
                    Unharness(by, target);
                return;
            }
            var team = teams.Values.FirstOrDefault(t => t.DriverUid == by.PlayerUID);
            if (team == null) return;
            var body = atlas.GetBody(team.BodyId);
            if (body == null) { ReleaseHandlebar(team, by); return; }
            if (m.LetGo) { ReleaseHandlebar(team, by); return; }

            if (m.ToggleBrake) SetBrake(team, body, !team.Braked);
            else if (m.HasSetBrake) SetBrake(team, body, m.SetBrake);

            if (m.PaceStep != 0)
            {
                if (team.Braked && m.PaceStep > 0) SetBrake(team, body, false);
                team.Pace = GameMath.Clamp(team.Pace + Math.Sign(m.PaceStep), 0, 3);
                if (team.Pace > 0) body.Wake();
                Sound("effect/ropestretch", body.Position);
            }
            team.SteerDir = Math.Sign(m.SteerDir);
            SendStatus(by, team, body);
        }

        public SledTeam CommandTeam(Guid bodyId, int pace, double? headingRad = null, int steerDir = 0, bool? braked = null)
        {
            RefreshTopology();
            var body = atlas?.GetBody(bodyId);
            if (body == null) return null;
            var team = GetOrCreateTeam(body);
            if (braked.HasValue) SetBrake(team, body, braked.Value);
            team.Pace = team.Braked ? 0 : GameMath.Clamp(pace, 0, 3);
            team.SteerDir = Math.Sign(steerDir);
            if (headingRad.HasValue && double.IsFinite(headingRad.Value))
            {
                team.HeadingRad = WrapRad(headingRad.Value);
                team.HeadingSet = true;
            }
            else EnsureHeadingInitialized(team, body);
            if (team.Pace > 0) body.Wake();
            return team;
        }

        public SledTeam GetTeam(Guid bodyId) => teams.TryGetValue(bodyId, out var t) ? t : null;

        void SetBrake(SledTeam team, ISubGridBody body, bool braked)
        {
            if (team.Braked == braked && !team.SignalDirty) return;
            team.Braked = braked;
            if (braked) team.Pace = 0;
            team.SignalDirty = false;
            body.SetTag(SledBrakeTag, braked ? "1" : "0");
            body.SetSignal("brake", braked ? 1.0 : 0.0);
            Sound("effect/latch", body.Position);
        }

        void SendStatus(IServerPlayer p, SledTeam team, ISubGridBody body)
        {
            if (p?.ConnectionState != EnumClientState.Playing || net == null) return;
            double spd = Math.Sqrt(body.LinearVelocity.X * body.LinearVelocity.X + body.LinearVelocity.Z * body.LinearVelocity.Z);
            net.SendPacket(new SledStatusPacket
            {
                Driving = team.DriverUid == p.PlayerUID,
                SledId = body.Id.ToString(),
                Pace = team.Pace,
                Braked = team.Braked,
                TeamCount = team.Traces.Count,
                MinStamina = (float)team.MinStamina,
                Speed = (float)spd,
                PullKg = (float)(team.LastPullN / 9.81),
                BlockedGap = team.BlockedGap
            }, p);
        }

        SledTeam GetOrCreateTeam(ISubGridBody body)
        {
            if (!teams.TryGetValue(body.Id, out var t))
            {
                t = new SledTeam { BodyId = body.Id };
                if (body.GetSignal("brake") > 0.5) { t.Braked = true; t.SignalDirty = false; }
                teams[body.Id] = t;
            }
            return t;
        }

        // ------------------------------------------------------------ AI task stop & topology refresh

        static FieldInfo aiTaskMgrField;
        static PropertyInfo aiActiveSlotsProp;
        static MethodInfo aiStopTasksMethod;
        static FieldInfo aiPathField;
        static FieldInfo aiPathActiveField;
        static MethodInfo aiPathStopMethod;
        static bool aiLookupDone;

        static void StopAiTasks(EntityAgent agent)
        {
            var beh = agent?.GetBehavior("taskai");
            if (beh == null) return;
            if (!aiLookupDone)
            {
                aiLookupDone = true;
                var bt = beh.GetType();
                aiTaskMgrField = bt.GetField("TaskManager");
                aiActiveSlotsProp = aiTaskMgrField?.FieldType.GetProperty("ActiveTasksBySlot");
                aiStopTasksMethod = aiTaskMgrField?.FieldType.GetMethod("StopTasks", Type.EmptyTypes);
                aiPathField = bt.GetField("PathTraverser");
                aiPathActiveField = aiPathField?.FieldType.GetField("Active");
                aiPathStopMethod = aiPathField?.FieldType.GetMethod("Stop", Type.EmptyTypes);
            }
            var mgr = aiTaskMgrField?.GetValue(beh);
            if (mgr != null && aiStopTasksMethod != null)
            {
                if (aiActiveSlotsProp?.GetValue(mgr) is object[] slots)
                {
                    for (int i = 0; i < slots.Length; i++)
                        if (slots[i] != null) { aiStopTasksMethod.Invoke(mgr, null); break; }
                }
                else aiStopTasksMethod.Invoke(mgr, null);
            }
            var trav = aiPathField?.GetValue(beh);
            if (trav != null && aiPathStopMethod != null && (aiPathActiveField == null || (bool)aiPathActiveField.GetValue(trav)))
                aiPathStopMethod.Invoke(trav, null);
        }

        void CleanOrphans()
        {
            if (atlas == null || sapi == null) return;
            orphanBuf.Clear();
            foreach (var r in atlas.Ropes)
            {
                string kind = r.Spec?.Kind;
                if (kind == SnowHookKind)
                {
                    bool bad = r.A.Tie == RopeTie.Loose || r.B.Tie == RopeTie.Loose
                        || !((r.A.Tie == RopeTie.World && r.B.Tie == RopeTie.Body) || (r.B.Tie == RopeTie.World && r.A.Tie == RopeTie.Body));
                    if (bad)
                    {
                        Guid bid = r.A.Tie == RopeTie.Body ? r.A.BodyId : r.B.Tie == RopeTie.Body ? r.B.BodyId : Guid.Empty;
                        var b = bid != Guid.Empty ? atlas.GetBody(bid) : null;
                        b?.SetTag(SnowHookTag, null);
                        if (sapi.World.GetItem(new AssetLocation("sledwerks:snowhook")) is { } shItem)
                        {
                            var at = b?.Position ?? (r.A.Tie == RopeTie.World ? r.A.At : r.B.At);
                            if (at != null) sapi.World.SpawnItemEntity(new ItemStack(shItem, 1), at.AddCopy(0, 0.5, 0));
                        }
                        orphanBuf.Add(r.Id);
                    }
                    continue;
                }
                if (kind != GanglineKind) continue;
                bool broken = r.A.Tie == RopeTie.Loose || r.B.Tie == RopeTie.Loose;
                if (!broken)
                {
                    bool aEnt = r.A.Tie == RopeTie.Entity, bEnt = r.B.Tie == RopeTie.Entity;
                    if (!aEnt && !bEnt) broken = true;
                    else
                    {
                        long eid = aEnt ? r.A.EntityId : r.B.EntityId;
                        if (sapi.World.GetEntityById(eid) is { } e && (!e.Alive || !e.WatchedAttributes.GetBool(AttrHarnessed)))
                            broken = true;
                    }
                }
                if (broken) orphanBuf.Add(r.Id);
            }
            for (int i = 0; i < orphanBuf.Count; i++) atlas.RemoveRope(orphanBuf[i]);
        }

        void RefreshTopology()
        {
            if (atlas == null || sapi == null) return;
            topologyDirty = false;
            CleanOrphans();
            var ropes = atlas.Ropes;
            var bodies = atlas.GetAllBodies();
            lastRopeCount = ropes.Count;
            lastBodyCount = bodies.Count;

            rebuildBuf.Clear();
            hitchedEntities.Clear();
            var hookedBodies = new HashSet<Guid>();
            foreach (var r in ropes)
            {
                if (r.Spec?.Kind == SnowHookKind)
                {
                    if (r.A.Tie == RopeTie.World && r.B.Tie == RopeTie.Body) hookedBodies.Add(r.B.BodyId);
                    else if (r.B.Tie == RopeTie.World && r.A.Tie == RopeTie.Body) hookedBodies.Add(r.A.BodyId);
                    continue;
                }
                bool aEnt = r.A.Tie == RopeTie.Entity && r.B.Tie == RopeTie.Body;
                bool bEnt = r.B.Tie == RopeTie.Entity && r.A.Tie == RopeTie.Body;
                if (!aEnt && !bEnt) continue;
                Guid bid = aEnt ? r.B.BodyId : r.A.BodyId;
                var body = atlas.GetBody(bid);
                if (body == null || !body.Tags.ContainsKey(SledTag)) continue;
                long eid = aEnt ? r.A.EntityId : r.B.EntityId;
                if (sapi.World.GetEntityById(eid) is not { Alive: true } ent) continue;
                if (!ent.WatchedAttributes.GetBool(AttrHarnessed)) continue;
                var spec = Registry.GetById(ent.WatchedAttributes.GetString(AttrDraftId, ""));
                if (spec == null && !Registry.Match(ent, out spec, out _, out _)) continue;
                if (!hitchedEntities.Add(eid)) continue;
                if (!rebuildBuf.TryGetValue(bid, out var list)) rebuildBuf[bid] = list = new List<TraceLink>(4);
                TryParseGangNote(r.Note, out int gRow, out int gSide);
                list.Add(new TraceLink
                {
                    RopeId = r.Id,
                    EntityId = eid,
                    EntityIsA = aEnt,
                    Spec = spec,
                    LastSyncedStamina = ent.WatchedAttributes.GetDouble(AttrStamina, 1.0),
                    GangRow = gRow,
                    GangSide = gSide,
                    Generation = ent.WatchedAttributes.GetInt("generation", 0)
                });
            }

            void FinalizeTeam(SledTeam t, ISubGridBody body)
            {
                t.Traces.Sort((x, y) => x.GangRow != y.GangRow ? x.GangRow.CompareTo(y.GangRow) : x.GangSide.CompareTo(y.GangSide));
                t.SnowHooked = hookedBodies.Contains(body.Id);
                if (!t.SnowHooked && body.Tags.ContainsKey(SnowHookTag)) body.SetTag(SnowHookTag, null);
                int maxRow = -1, leadGen = 0;
                for (int i = 0; i < t.Traces.Count; i++) if (t.Traces[i].GangRow > maxRow) maxRow = t.Traces[i].GangRow;
                for (int i = 0; i < t.Traces.Count; i++)
                    if (t.Traces[i].GangRow == maxRow && t.Traces[i].Generation > leadGen) leadGen = t.Traces[i].Generation;
                t.LeadGeneration = leadGen;
            }

            foreach (var bid in teams.Keys.ToList())
            {
                var body = atlas.GetBody(bid);
                var t = teams[bid];
                if (body == null || !body.Tags.ContainsKey(SledTag))
                {
                    if (t.DriverUid != null) ReleaseHandlebar(t, null);
                    ClearTeamSimState(t);
                    teams.Remove(bid);
                    continue;
                }
                t.Traces.Clear();
                if (rebuildBuf.TryGetValue(bid, out var links)) t.Traces.AddRange(links);
                FinalizeTeam(t, body);
            }
            foreach (var (bid, links) in rebuildBuf)
            {
                if (teams.ContainsKey(bid)) continue;
                var body = atlas.GetBody(bid);
                if (body == null) continue;
                var t = GetOrCreateTeam(body);
                t.Traces.AddRange(links);
                FinalizeTeam(t, body);
            }
        }

        static bool IsWildDistraction(Entity e)
        {
            if (e == null || !e.Alive || e is not EntityAgent || e is EntityPlayer) return false;
            if (e.WatchedAttributes.GetBool(AttrHarnessed)) return false;
            if (e.WatchedAttributes.GetInt("generation", 0) > 0) return false;
            string p = e.Code?.Path;
            if (string.IsNullOrEmpty(p)) return false;
            return p.StartsWith("hare-", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("chicken-", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("pig-", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("deer-", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("fox-", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("wolf-", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("raccoon-", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("sheep-", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("goat-", StringComparison.OrdinalIgnoreCase);
        }

        static double HungerFactor(Entity ent, double dt)
        {
            if (ent == null) return 1.0;
            double sat = ent.Attributes?.GetDouble("atlasHunger", -1.0) ?? -1.0;
            if (sat < 0 && ent.WatchedAttributes?.GetTreeAttribute("hunger") is { } ht)
            {
                float cur = ht.GetFloat("currentsaturation", -1f);
                float max = ht.GetFloat("maxsaturation", 1500f);
                if (cur >= 0 && max > 1f)
                {
                    sat = cur / max;
                    if (dt > 0 && cur > max * 0.05f) ht.SetFloat("currentsaturation", Math.Max(0f, cur - (float)(0.8 * dt)));
                }
            }
            return sat >= 0 && sat < 0.15 ? 0.75 : 1.0;
        }

        void TickSlow(float dt)
        {
            if (atlas == null || sapi == null) return;
            refreshCooldown -= dt;
            if (topologyDirty || refreshCooldown <= 0 || atlas.Ropes.Count != lastRopeCount || atlas.GetAllBodies().Count != lastBodyCount)
            {
                refreshCooldown = 1.0;
                RefreshTopology();
            }
            if (teams.Count == 0) return;

            foreach (var t in teams.Values.ToList())
            {
                var body = atlas.GetBody(t.BodyId);
                if (body == null) continue;
                if (t.Pace == 0 && t.Traces.Count > 0)
                {
                    bool anyRecover = false;
                    double minS = 1.0;
                    for (int i = 0; i < t.Traces.Count; i++)
                    {
                        var link = t.Traces[i];
                        if (sapi.World.GetEntityById(link.EntityId) is not { Alive: true } ent) continue;
                        if (ent is EntityAgent agent)
                        {
                            StopAiTasks(agent);
                            agent.Controls.WalkVector.Set(0, 0, 0);
                            agent.Controls.Forward = false;
                            agent.Controls.Backward = false;
                            agent.Controls.Left = false;
                            agent.Controls.Right = false;
                        }
                        double s = ent.WatchedAttributes.GetDouble(AttrStamina, 1.0);
                        if (s < 0.999)
                        {
                            s = Math.Min(1.0, s + dt / Math.Max(5.0, link.Spec.RecoverySec));
                            WriteStamina(ent, link, s);
                            if (s < 0.999) anyRecover = true;
                        }
                        if (s < minS) minS = s;
                    }
                    t.NeedsRecovery = anyRecover;
                    t.MinStamina = minS;
                    t.DistractRad = 0;
                }
                else if (t.Pace > 0 && !t.Braked && t.Traces.Count > 0)
                {
                    t.DistractCooldown -= dt;
                    if (t.DistractCooldown <= 0)
                    {
                        t.DistractCooldown = 0.5;
                        t.DistractRad = 0;
                        if (t.LeadGeneration < 5)
                        {
                            var leadLink = t.Traces[^1];
                            if (sapi.World.GetEntityById(leadLink.EntityId) is { Alive: true } leadEnt)
                            {
                                var prey = sapi.World.GetEntitiesAround(leadEnt.ServerPos.XYZ, 14f, 5f, IsWildDistraction);
                                if (prey is { Length: > 0 })
                                {
                                    Entity nearest = null;
                                    double bestSq = double.MaxValue;
                                    for (int pi = 0; pi < prey.Length; pi++)
                                    {
                                        double sq = prey[pi].ServerPos.SquareDistanceTo(leadEnt.ServerPos);
                                        if (sq < bestSq) { bestSq = sq; nearest = prey[pi]; }
                                    }
                                    if (nearest != null && bestSq > 0.25)
                                    {
                                        double toPrey = Math.Atan2(nearest.ServerPos.Z - leadEnt.ServerPos.Z, nearest.ServerPos.X - leadEnt.ServerPos.X);
                                        double diff = WrapRad(toPrey - t.HeadingRad);
                                        double scale = t.LeadGeneration <= 2 ? 0.55 : t.LeadGeneration == 3 ? 0.25 : 0.10;
                                        t.DistractRad = GameMath.Clamp(diff * scale, -0.35, 0.35);
                                    }
                                }
                            }
                        }
                    }
                }
                if (t.DriverUid == null) continue;
                var liveDriver = sapi.World.PlayerByUid(t.DriverUid) as IServerPlayer;
                if (t.DriverWasOnline && liveDriver == null) { ReleaseHandlebar(t, null); continue; }
                var p = liveDriver ?? t.Driver;
                if (p?.Entity == null || !p.Entity.Alive) { ReleaseHandlebar(t, null); continue; }
                var where = atlas.WhereAboard(p.Entity.EntityId, body.Id) ?? body.WorldToLocal(atlas.PosInWorld(p.Entity).XYZ);
                if (t.HandlebarCell != null && where.DistanceTo(new Vec3d(t.HandlebarCell.X + 0.5, t.HandlebarCell.Y + 0.5, t.HandlebarCell.Z + 0.5)) > 4.5)
                {
                    ReleaseHandlebar(t, p);
                    continue;
                }
                SendStatus(p, t, body);
            }
        }

        // ------------------------------------------------------------ ForceProvider physics substep

        public void ApplyForces(ISubGridBody body, double dt, ICoreServerAPI api)
        {
            if (body == null || dt <= 0) return;
            if (topologyDirty) RefreshTopology();
            if (!teams.TryGetValue(body.Id, out var team)) return;
            if (team.SignalDirty)
            {
                team.SignalDirty = false;
                body.SetTag(SledBrakeTag, team.Braked ? "1" : "0");
                body.SetSignal("brake", team.Braked ? 1.0 : 0.0);
            }
            else if (team.Braked && body.GetSignal("brake") < 0.5)
            {
                body.SetSignal("brake", 1.0);
            }
            if (team.Pace == 0 && team.SteerDir == 0 && (body.IsSleeping || body.LinearVelocity.LengthSq() < 0.04))
                return;
            if (team.Traces.Count == 0) { team.LastPullN = 0; team.BlockedGap = false; return; }
            StepTeam(team, body, dt);
        }

        void EnsureHeadingInitialized(SledTeam team, ISubGridBody body)
        {
            if (team.HeadingSet) return;
            if (body.Tags.TryGetValue(SledBowTag, out var code) && BlockFacing.FromCode(code) is { } bow)
            {
                var fwd = body.DirectionToWorld(new Vec3d(bow.Normali.X, 0, bow.Normali.Z));
                if (fwd.X * fwd.X + fwd.Z * fwd.Z > 1e-4)
                {
                    team.HeadingRad = Math.Atan2(fwd.Z, fwd.X);
                    team.HeadingSet = true;
                    return;
                }
            }
            double sx = 0, sz = 0;
            int n = 0;
            for (int i = 0; i < team.Traces.Count; i++)
            {
                if (sapi.World.GetEntityById(team.Traces[i].EntityId) is not { Alive: true } e) continue;
                sx += e.ServerPos.X - body.Position.X;
                sz += e.ServerPos.Z - body.Position.Z;
                n++;
            }
            if (n > 0 && sx * sx + sz * sz > 1e-4) { team.HeadingRad = Math.Atan2(sz, sx); team.HeadingSet = true; }
        }

        static double WrapRad(double a)
        {
            while (a > Math.PI) a -= 2.0 * Math.PI;
            while (a < -Math.PI) a += 2.0 * Math.PI;
            return a;
        }

        void StepTeam(SledTeam team, ISubGridBody body, double dt)
        {
            EnsureHeadingInitialized(team, body);

            double minTurnRadius = 2.0, needWidth = 1.2;
            int liveCount = 0;
            double leadX = 0, leadY = 0, leadZ = 0;
            for (int i = team.Traces.Count - 1; i >= 0; i--)
            {
                var link = team.Traces[i];
                var r = atlas.GetRope(link.RopeId);
                var ent = sapi.World.GetEntityById(link.EntityId);
                if (r == null || ent == null || !ent.Alive || !ent.WatchedAttributes.GetBool(AttrHarnessed)
                    || (link.EntityIsA ? (r.A.Tie != RopeTie.Entity || r.A.EntityId != link.EntityId || r.B.Tie != RopeTie.Body || r.B.BodyId != body.Id)
                                       : (r.B.Tie != RopeTie.Entity || r.B.EntityId != link.EntityId || r.A.Tie != RopeTie.Body || r.A.BodyId != body.Id)))
                {
                    team.Traces.RemoveAt(i);
                    continue;
                }
                if (link.Spec.TurnRadius > minTurnRadius) minTurnRadius = link.Spec.TurnRadius;
                if (link.Spec.MinGapWidth > needWidth) needWidth = link.Spec.MinGapWidth;
                leadX += ent.ServerPos.X; leadY += ent.ServerPos.Y; leadZ += ent.ServerPos.Z;
                liveCount++;
            }
            if (liveCount == 0) { team.LastPullN = 0; team.BlockedGap = false; return; }
            leadX /= liveCount; leadY /= liveCount; leadZ /= liveCount;
            if (liveCount >= 2) needWidth = Math.Max(needWidth, 2.0);
            needWidth = Math.Max(needWidth, Math.Min(2.4, Math.Max(1.0, body.BoundingRadius * 0.85)));

            double horizSpeed = Math.Sqrt(body.LinearVelocity.X * body.LinearVelocity.X + body.LinearVelocity.Z * body.LinearVelocity.Z);
            var ba = sapi.World.BlockAccessor;

            team.BlockedGap = false;
            double obey = team.LeadGeneration >= 5 ? 1.0 : team.LeadGeneration == 4 ? 0.94 : team.LeadGeneration == 3 ? 0.86 : 0.74;
            if (team.SteerDir != 0 && !team.Braked)
            {
                double vTurn = GameMath.Clamp(horizSpeed, 0.9, 4.8);
                double maxOmega = (vTurn / Math.Max(1.5, minTurnRadius)) * obey;
                double cand = WrapRad(team.HeadingRad - team.SteerDir * maxOmega * dt);
                if (IsPathTooNarrow(ba, leadX, leadY, leadZ, cand, needWidth) && !IsPathTooNarrow(ba, leadX, leadY, leadZ, team.HeadingRad, needWidth))
                    team.BlockedGap = true;
                else
                    team.HeadingRad = cand;
            }
            else if (team.Pace > 0 && !team.Braked && Math.Abs(team.DistractRad) > 0.01)
            {
                double cand = WrapRad(team.HeadingRad + GameMath.Clamp(team.DistractRad, -0.35, 0.35) * dt);
                if (!IsPathTooNarrow(ba, leadX, leadY, leadZ, cand, needWidth))
                    team.HeadingRad = cand;
            }

            int effPace = team.Braked ? 0 : team.Pace;
            if (effPace > 0 && IsPathTooNarrow(ba, leadX, leadY, leadZ, team.HeadingRad, needWidth))
            {
                team.BlockedGap = true;
                effPace = 0;
            }

            double dirX = Math.Cos(team.HeadingRad), dirZ = Math.Sin(team.HeadingRad);
            double perpX = -dirZ, perpZ = dirX;
            double vBodyAlong = body.LinearVelocity.X * dirX + body.LinearVelocity.Z * dirZ;
            double totalPullN = 0, minStam = 1.0;
            bool anyRecover = false;

            for (int idx = 0; idx < team.Traces.Count; idx++)
            {
                var link = team.Traces[idx];
                var r = atlas.GetRope(link.RopeId);
                var ent = sapi.World.GetEntityById(link.EntityId);
                if (r == null || ent == null || !ent.Alive) continue;
                var spec = link.Spec;
                var bodyEnd = link.EntityIsA ? r.B : r.A;
                var pBody = body.LocalToWorld(bodyEnd.At);
                double animX = ent.ServerPos.X, animY = ent.ServerPos.Y, animZ = ent.ServerPos.Z;
                double pAnimY = animY + spec.HitchY;

                var agent = ent as EntityAgent;
                if (agent != null)
                {
                    StopAiTasks(agent);
                    agent.Controls.Forward = false;
                    agent.Controls.Backward = false;
                    agent.Controls.Left = false;
                    agent.Controls.Right = false;
                    if (effPace == 0) agent.Controls.WalkVector.Set(0, 0, 0);
                }

                double dxH = animX - pBody.X, dyH = pAnimY - pBody.Y, dzH = animZ - pBody.Z;
                double dist = Math.Sqrt(dxH * dxH + dyH * dyH + dzH * dzH);
                bool grounded = ent.OnGround && !ent.Swimming;
                double stam = ent.WatchedAttributes.GetDouble(AttrStamina, 1.0);
                double ropeN = Math.Max(r.Tension, ent.WatchedAttributes.GetDouble("atlasTetherN", 0.0));
                totalPullN += ropeN;

                if (effPace == 0 || !grounded)
                {
                    if (effPace == 0)
                    {
                        double damp = Math.Max(0.0, 1.0 - 10.0 * dt);
                        ent.ServerPos.Motion.X *= damp;
                        ent.ServerPos.Motion.Z *= damp;
                        ent.Pos.Motion.Set(ent.ServerPos.Motion);
                    }
                    else if (agent != null) agent.Controls.WalkVector.Set(0, 0, 0);
                    ent.Attributes?.SetDouble("atlasPullFx", 0);
                    ent.Attributes?.SetDouble("atlasPullFz", 0);
                    ent.Attributes?.SetBool("atlasSimValid", false);
                    if (stam < 0.999) anyRecover = true;
                    if (stam < minStam) minStam = stam;
                    continue;
                }

                double targetSpeed = effPace == 1 ? spec.WalkSpeed : effPace == 2 ? spec.TrotSpeed : spec.CanterSpeed;
                double burstShare = GameMath.Clamp((stam - 0.05) / 0.25, 0.0, 1.0);
                double hungerMul = HungerFactor(ent, dt);
                double maxPullN = (spec.SustainedPullN + (spec.BurstPullN - spec.SustainedPullN) * burstShare) * hungerMul;
                if (stam < 0.20) targetSpeed *= 0.60 + 0.40 * (stam / 0.20);
                targetSpeed *= hungerMul;

                float faceYaw = (float)Math.Atan2(dirX, dirZ);
                ent.ServerPos.Yaw = faceYaw;
                ent.Pos.Yaw = faceYaw;

                double laneOffset = link.GangRow >= 0 ? link.GangSide * 0.72 : (liveCount >= 2 ? (idx - (liveCount - 1) * 0.5) * 1.35 : 0.0);
                double refX = link.GangRow >= 0 ? pBody.X : body.Position.X;
                double refZ = link.GangRow >= 0 ? pBody.Z : body.Position.Z;
                double curLat = (animX - refX) * perpX + (animZ - refZ) * perpZ;
                double latV = GameMath.Clamp((laneOffset - curLat) * (link.GangRow >= 0 ? 2.2 : 1.4), -1.8, 1.8);

                double vAnimX = ent.ServerPos.Motion.X * 60.0, vAnimZ = ent.ServerPos.Motion.Z * 60.0;
                double slackLeft = r.Length - dist;
                gapProbe.Set((int)Math.Floor(animX), Math.Max(1, (int)Math.Floor(animY - 0.1)), (int)Math.Floor(animZ));
                double surfWalk = GameMath.Clamp(ba.GetBlock(gapProbe)?.WalkSpeedMultiplier ?? 1.0, 0.5, 2.0);
                double gaitDiv = 135.0 * surfWalk;
                if (slackLeft > 0.05 && ropeN < 20.0)
                {
                    double closing = GameMath.Clamp(slackLeft * 1.5, 0.30, 1.2);
                    double takeupSpeed = Math.Min(targetSpeed, Math.Max(0.0, vBodyAlong) + closing);
                    double wantVx = dirX * takeupSpeed + perpX * latV;
                    double wantVz = dirZ * takeupSpeed + perpZ * latV;
                    if (agent != null) agent.Controls.WalkVector.Set(wantVx / gaitDiv, 0, wantVz / gaitDiv);
                    double blend = Math.Min(1.0, 10.0 * dt);
                    ent.ServerPos.Motion.X = (vAnimX + (wantVx - vAnimX) * blend) / 60.0;
                    ent.ServerPos.Motion.Z = (vAnimZ + (wantVz - vAnimZ) * blend) / 60.0;
                    ent.Pos.Motion.Set(ent.ServerPos.Motion);
                    ent.Attributes?.SetDouble("atlasPullFx", 0);
                    ent.Attributes?.SetDouble("atlasPullFz", 0);
                    ent.Attributes?.SetBool("atlasSimValid", false);
                    if (stam < 1.0)
                    {
                        stam = Math.Min(1.0, stam + 0.25 * dt / Math.Max(5.0, spec.RecoverySec));
                        WriteStamina(ent, link, stam);
                        if (stam < 0.999) anyRecover = true;
                    }
                }
                else
                {
                    if (body.IsSleeping) body.Wake();
                    if (ent.Attributes?.GetBool("atlasSimValid", false) == true)
                    {
                        ent.Attributes.SetBool("atlasSimValid", false);
                        if (!ent.CollidedHorizontally)
                        {
                            double svx = ent.Attributes.GetDouble("atlasSimVx", vAnimX);
                            double svz = ent.Attributes.GetDouble("atlasSimVz", vAnimZ);
                            if (double.IsFinite(svx) && double.IsFinite(svz))
                            {
                                double mildDamp = Math.Max(0.0, 1.0 - 0.35 * dt);
                                vAnimX = svx * mildDamp;
                                vAnimZ = svz * mildDamp;
                            }
                        }
                    }
                    double vCurAlong = vAnimX * dirX + vAnimZ * dirZ;
                    double over = dist - r.Length;
                    if (vCurAlong > targetSpeed)
                    {
                        double trim = vCurAlong - targetSpeed;
                        vAnimX -= dirX * trim;
                        vAnimZ -= dirZ * trim;
                        vCurAlong = targetSpeed;
                    }
                    else if (over > 0.04 && vCurAlong > Math.Max(0.0, vBodyAlong))
                    {
                        double trim = vCurAlong - Math.Max(0.0, vBodyAlong);
                        vAnimX -= dirX * trim;
                        vAnimZ -= dirZ * trim;
                        vCurAlong = Math.Max(0.0, vBodyAlong);
                    }
                    double vCurLat = vAnimX * perpX + vAnimZ * perpZ;
                    double wantLat = vBodyAlong > 0.15 ? latV : 0.0;
                    double latDelta = GameMath.Clamp(wantLat - vCurLat, -6.0 * dt, 6.0 * dt);
                    vAnimX += perpX * latDelta;
                    vAnimZ += perpZ * latDelta;
                    ent.ServerPos.Motion.X = vAnimX / 60.0;
                    ent.ServerPos.Motion.Z = vAnimZ / 60.0;
                    ent.Pos.Motion.Set(ent.ServerPos.Motion);

                    double stretchFactor = over > 0.04 ? GameMath.Clamp(1.0 - (over - 0.04) / 0.05, 0.0, 1.0) : 1.0;
                    double walkAlong = vCurAlong > 0.02 ? vCurAlong * stretchFactor : 0.0;
                    if (agent != null)
                    {
                        if (walkAlong > 0.01)
                            agent.Controls.WalkVector.Set((dirX * walkAlong + perpX * wantLat) / gaitDiv, 0, (dirZ * walkAlong + perpZ * wantLat) / gaitDiv);
                        else
                            agent.Controls.WalkVector.Set(0, 0, 0);
                    }

                    double vForward = Math.Max(0.0, vBodyAlong);
                    double hillCap = maxPullN * GameMath.Clamp(1.0 - 0.72 * (vForward / Math.Max(0.5, targetSpeed)), 0.0, 1.0);
                    double pullN;
                    if (vForward >= targetSpeed) pullN = 1e-3;
                    else
                    {
                        double speedGap = targetSpeed - vForward;
                        double needN = ((body.Mass / Math.Max(1, liveCount)) + spec.MassKg) * (speedGap / Math.Max(0.05, dt * 3.0)) + Math.Max(0.0, ropeN);
                        pullN = GameMath.Clamp(needN, 1e-3, hillCap);
                    }
                    ent.Attributes.SetDouble("atlasPullFx", dirX * pullN);
                    ent.Attributes.SetDouble("atlasPullFz", dirZ * pullN);

                    double effortN = Math.Max(pullN, ropeN);
                    if (effortN > spec.SustainedPullN * 1.05)
                    {
                        double overload = (effortN - spec.SustainedPullN) / Math.Max(1.0, spec.BurstPullN - spec.SustainedPullN);
                        double drain = (0.35 + 0.65 * Math.Min(1.5, overload)) / Math.Max(5.0, spec.StaminaSec);
                        stam = Math.Max(0.0, stam - drain * dt);
                        WriteStamina(ent, link, stam);
                        anyRecover = true;
                    }
                    else if (effPace >= 3)
                    {
                        stam = Math.Max(0.0, stam - 0.25 / Math.Max(5.0, spec.StaminaSec) * dt);
                        WriteStamina(ent, link, stam);
                        anyRecover = true;
                    }
                    else if (stam < 1.0)
                    {
                        stam = Math.Min(1.0, stam + 0.25 * dt / Math.Max(5.0, spec.RecoverySec));
                        WriteStamina(ent, link, stam);
                        if (stam < 0.999) anyRecover = true;
                    }
                }
                if (stam < minStam) minStam = stam;
            }
            team.LastPullN = totalPullN;
            team.MinStamina = minStam;
            team.NeedsRecovery = anyRecover;
        }

        static void WriteStamina(Entity ent, TraceLink link, double stam)
        {
            ent.WatchedAttributes.SetDouble(AttrStamina, stam);
            if (Math.Abs(stam - link.LastSyncedStamina) >= 0.02 || stam <= 0.001 || stam >= 0.999)
            {
                link.LastSyncedStamina = stam;
                ent.WatchedAttributes.MarkPathDirty(AttrStamina);
            }
        }

        bool IsPathTooNarrow(IBlockAccessor ba, double x, double y, double z, double headingRad, double needWidth)
        {
            double dirX = Math.Cos(headingRad), dirZ = Math.Sin(headingRad);
            double perpX = -dirZ, perpZ = dirX;
            double maxProbe = Math.Max(1.0, needWidth);
            for (int s = 0; s < 3; s++)
            {
                double ahead = 1.1 + s * 0.85;
                double cx = x + dirX * ahead, cz = z + dirZ * ahead;
                if (SolidAt(ba, cx, y + 0.65, cz) || SolidAt(ba, cx, y + 1.45, cz)) return true;

                double leftClear = maxProbe, rightClear = maxProbe;
                for (double d = 0.25; d <= maxProbe + 0.01; d += 0.25)
                {
                    if (leftClear >= maxProbe && (SolidAt(ba, cx + perpX * d, y + 0.65, cz + perpZ * d) || SolidAt(ba, cx + perpX * d, y + 1.45, cz + perpZ * d)))
                        leftClear = d;
                    if (rightClear >= maxProbe && (SolidAt(ba, cx - perpX * d, y + 0.65, cz - perpZ * d) || SolidAt(ba, cx - perpX * d, y + 1.45, cz - perpZ * d)))
                        rightClear = d;
                    if (leftClear < maxProbe && rightClear < maxProbe) break;
                }
                if (leftClear + rightClear < needWidth) return true;
            }
            return false;
        }

        bool SolidAt(IBlockAccessor ba, double wx, double wy, double wz)
        {
            int bx = (int)Math.Floor(wx), by = (int)Math.Floor(wy), bz = (int)Math.Floor(wz);
            if (by < 1 || by >= ba.MapSizeY) return false;
            gapProbe.Set(bx, by, bz);
            var b = ba.GetBlock(gapProbe, BlockLayersAccess.MostSolid);
            if (b == null || b.Id == 0 || b.IsLiquid() || b.Replaceable >= 6000) return false;
            var boxes = b.GetCollisionBoxes(ba, gapProbe);
            return boxes is { Length: > 0 };
        }
    }
}
