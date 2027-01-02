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
        /// <summary>How many meals from the hand make a pup trust people, and how many hours pass until it is hungry again.</summary>
        public int RearMeals { get; set; } = 5;
        public double RearHours { get; set; } = 12.0;
    }

    public sealed class SledAnimalRegistry
    {
        readonly List<SledAnimalSpec> specs = new();
        readonly Dictionary<string, SledAnimalSpec> byId = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<SledAnimalSpec> Specs => specs;

        public void Load(ICoreAPI api)
        {
            string sledJson = null, draftJson = null;
            try
            {
                sledJson = api?.Assets?.TryGet(new AssetLocation("sledwerks:config/sledanimals.json"))?.ToText();
            }
            catch (Exception ex)
            {
                api?.Logger?.Warning("[sledwerks] could not read config/sledanimals.json: " + ex.Message);
            }
            try
            {
                draftJson = api?.Assets?.TryGet(new AssetLocation("horizonshulls:config/draftanimals.json"))?.ToText();
            }
            catch (Exception ex)
            {
                api?.Logger?.Warning("[sledwerks] could not read horizonshulls:config/draftanimals.json: " + ex.Message);
            }
            LoadFromJson(sledJson, draftJson, msg => api?.Logger?.Warning(msg));
        }

        /// <summary>
        /// Loads SledWerks species first (preserving SledWerks wolf/dog numbers), merges any additional species from
        /// <c>horizonshulls:config/draftanimals.json</c> (elk, horse, and third-party draft animals), and ensures built-in defaults exist.
        /// </summary>
        public void LoadFromJson(string sledJson, string draftJson = null, Action<string> warn = null)
        {
            specs.Clear();
            byId.Clear();
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            void AddSpec(SledAnimalSpec s, bool overwrite)
            {
                if (s == null || string.IsNullOrWhiteSpace(s.Id) || s.CodePrefixes == null || s.CodePrefixes.Length == 0) return;
                if (!overwrite && byId.ContainsKey(s.Id)) return;
                Sanitize(s);
                if (overwrite && byId.TryGetValue(s.Id, out var prev)) specs.Remove(prev);
                specs.Add(s);
                byId[s.Id] = s;
            }
            if (!string.IsNullOrWhiteSpace(sledJson))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<SledAnimalSpec>>(sledJson, opts);
                    if (loaded != null) foreach (var s in loaded) AddSpec(s, overwrite: true);
                }
                catch (Exception ex)
                {
                    warn?.Invoke("[sledwerks] could not parse config/sledanimals.json: " + ex.Message);
                }
            }
            if (!string.IsNullOrWhiteSpace(draftJson))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<SledAnimalSpec>>(draftJson, opts);
                    if (loaded != null) foreach (var s in loaded) AddSpec(s, overwrite: false);
                }
                catch (Exception ex)
                {
                    warn?.Invoke("[sledwerks] could not parse horizonshulls:config/draftanimals.json: " + ex.Message);
                }
            }
            // Built-in defaults keep SledWerks wolf numbers and Horizons & Hulls elk/horse numbers available even without JSON assets.
            AddSpec(new SledAnimalSpec
            {
                Id = "wolf", CodePrefixes = new[] { "wolf-" }, ExcludeSubstrings = new[] { "pup", "baby" },
                RequireTamed = false, MinGeneration = 2, MassKg = 76, SustainedPullN = 165, BurstPullN = 480,
                WalkSpeed = 2.6, TrotSpeed = 5.4, CanterSpeed = 8.6, TurnRadius = 2.4, MinGapWidth = 1.2,
                HitchY = 0.65, StaminaSec = 90.0, RecoverySec = 18.0
            }, overwrite: false);
            AddSpec(new SledAnimalSpec
            {
                Id = "elk", CodePrefixes = new[] { "tameddeer-elk", "tameddeer-albinoelk", "deer-elk-tamed" },
                ExcludeSubstrings = new[] { "baby", "fawn", "semitamed" },
                RequireTamed = true, MinGeneration = 0, MassKg = 450, SustainedPullN = 450, BurstPullN = 2250,
                WalkSpeed = 2.4, TrotSpeed = 4.8, CanterSpeed = 7.4, TurnRadius = 3.5, MinGapWidth = 1.6,
                HitchY = 1.15, StaminaSec = 28.0, RecoverySec = 18.0
            }, overwrite: false);
            AddSpec(new SledAnimalSpec
            {
                Id = "horse", CodePrefixes = new[] { "horse-", "tamedhorse-", "drafthorse-" },
                ExcludeSubstrings = new[] { "foal", "baby", "wild" },
                RequireTamed = true, MinGeneration = 0, MassKg = 600, SustainedPullN = 600, BurstPullN = 3000,
                WalkSpeed = 2.6, TrotSpeed = 5.4, CanterSpeed = 8.5, TurnRadius = 4.0, MinGapWidth = 1.8,
                HitchY = 1.25, StaminaSec = 34.0, RecoverySec = 20.0
            }, overwrite: false);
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
            s.RearMeals = Math.Clamp(s.RearMeals > 0 ? s.RearMeals : 5, 1, 100);
            s.RearHours = Math.Clamp(s.RearHours > 0 ? s.RearHours : 12, 0.5, 240);
            s.ExcludeSubstrings ??= Array.Empty<string>();
        }

        public SledAnimalSpec GetById(string id) => !string.IsNullOrEmpty(id) && byId.TryGetValue(id, out var s) ? s : null;

        /// <summary>The mark that Kin and Craft puts on the wolves that guard a village. It names the village, and is empty on one that the village gave away.</summary>
        public const string AttrVillage = "village:belongs";
        /// <summary>Lives in a village, so it is nobody's to raise or to harness.</summary>
        public static bool OfAVillage(Entity e) => !string.IsNullOrEmpty(e?.WatchedAttributes?.GetString(AttrVillage));

        /// <summary>The kind this pup will be when it is grown, if it is one that has to learn to trust people.</summary>
        public SledAnimalSpec Young(Entity e)
        {
            if (OfAVillage(e)) return null;
            string path = e is EntityAgent { Alive: true } and not EntityPlayer ? e.Code?.Path?.ToLowerInvariant() : null;
            if (path == null || !(path.Contains("baby") || path.Contains("pup"))) return null;
            foreach (var kind in specs) if (kind.MinGeneration > 0) foreach (string prefix in kind.CodePrefixes) if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return kind;
            return null;
        }

        public bool Match(Entity e, out SledAnimalSpec spec, out string failKey, out int minGen)
        {
            spec = null;
            failKey = "harness-ineligible";
            minGen = 0;
            if (e == null || !e.Alive || e is EntityPlayer || e is EntityItem || e.Code?.Path == null) return false;
            if (OfAVillage(e)) { failKey = "harness-village"; return false; }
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
                if (gen < cand.MinGeneration && !HandRearing.Trusts(e))
                {
                    failKey = "harness-wild-gen";
                    minGen = cand.MinGeneration;
                    return false;
                }
                if (cand.RequireTamed)
                {
                    bool tamed = gen >= 1
                        || path.StartsWith("tamed", StringComparison.OrdinalIgnoreCase)
                        || e.WatchedAttributes.GetBool("tamed", false)
                        || e.Properties?.Attributes?["tamed"]?.AsBool(false) == true
                        || !string.IsNullOrEmpty(e.WatchedAttributes.GetString("ownerUid", ""))
                        || !string.IsNullOrEmpty(e.WatchedAttributes.GetString("owner", ""))
                        || !string.IsNullOrEmpty(e.WatchedAttributes.GetTreeAttribute("ownedby")?.GetString("uid", ""));
                    if (!tamed)
                    {
                        failKey = "harness-untamed";
                        return false;
                    }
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

        // Shared cross-mod entity harness attribute contract (unified with Atlas Core & Horizons & Hulls)
        public const string AttrHarnessed = "atlasHarnessed";
        public const string AttrDraftId = "atlasDraftId";
        public const string AttrMassKg = "atlasMassKg";
        public const string AttrHitchY = "atlasHitchY";
        public const string AttrStamina = "atlasHarnessStamina";
        public const string AttrSatiety = "atlasSatiety";
        public const string AttrOwner = "atlasHarnessOwner";
        public const string AttrHarnessItem = "atlasHarnessItem";
        /// <summary>Other mods harness animals too, and with the same mark. This is about ours only.</summary>
        public static bool InSledHarness(Entity e) => e?.WatchedAttributes is { } w && w.GetBool(AttrHarnessed) && w.GetString(AttrHarnessItem) == "sledwerks:sledharness";
        public const string TeamOwnerTag = "atlasTeamOwner";
        const string LegacyAttrDraftId = "atlasHarnessSpec";
        const string LegacyAttrStamina = "atlasStamina";

        // SledWerks-owned body tags and rope kinds
        public const string SledTag = "sledwerks.sled";
        public const string SledBowTag = "sledwerks.bow";
        public const string SledBrakeTag = "sledwerks.brake";
        public const string SnowHookTag = "sledwerks.snowhook";
        /// <summary>Who readied a sled and who drove it last. On claimed land those two may use it like the people who live there.</summary>
        public const string ReadiedByTag = "sledwerks.readiedby", DrivenByTag = "sledwerks.drivenby";
        /// <summary>Atlas Core land-claim tags: who may break or open blocks aboard on claimed land, while still letting a hard crash break the sled.</summary>
        public const string ClaimOwnersTag = "atlasClaimOwners", ClaimGroupsTag = "atlasClaimGroups", ClaimWholeTag = "atlasWhole";
        public const string GanglineKind = "sledwerks:gangline";
        public const string SnowHookKind = "sledwerks:snowhook";
        public const int MaxGanglineAnimals = 8;

        // Shared cross-mod team coordination contract (#9: SledWerks <-> Horizons & Hulls)
        public const string Us = "sledwerks";
        public const string LeadKey = "atlas.teams";
        public const string ReinsKey = "sledwerks.reins";
        public const string WhoKey = "atlas.whopulls";
        public const string HullsMayHandleKey = "horizonshulls.mayhandle";
        public const string DraftTag = "horizonshulls.draft";
        public const string DraftBowTag = "horizonshulls.draftbow";
        public const string DraftBrakeTag = "horizonshulls.draftbrake";
        public const string DraftLastDriverTag = "horizonshulls.lastdriver";
        public const string HullsTraceKind = "horizonshulls:trace";

        public sealed class TraceLink
        {
            public Guid RopeId;
            public long EntityId;
            public bool EntityIsA;
            public SledAnimalSpec Spec;
            public double LastSyncedStamina = 1.0;
            public double LastSyncedSatiety = 1.0;
            /// <summary>How fresh and how well fed it is, to the last bit. The animal itself is told in steps of two percent: whatever is written there goes to every player near, each time.</summary>
            public double Stamina = 1.0, Satiety = 1.0;
            internal double HungerMul = 1.0;
            /// <summary>What players were last told of the game's own hunger of this animal, or below zero before the first look.</summary>
            internal double ToldHunger = -1;
            public int GangRow = -1;
            public int GangSide;
            public int Generation;
            /// <summary>Where the animal was in the last step of the physics, and for how long it has been standing there.</summary>
            internal double LastX, LastZ, Stood;
            /// <summary>Its rope is caught on the sled and runs round the bar or the load.</summary>
            internal bool Caught;
            /// <summary>For how long it has given way so that its rope can be drawn in, in seconds.</summary>
            internal double GaveWay;
            internal bool GivesWay;
        }

        public sealed class SledTeam
        {
            public Guid BodyId;
            public readonly List<TraceLink> Traces = new();
            public string DriverUid;
            public IServerPlayer Driver;
            public bool DriverWasOnline;
            /// <summary>Half of the sled's width, and whether some of its animals still have to get in front of it.</summary>
            public double HalfWidth = 0.5;
            /// <summary>It stands on wheels and not on runners.</summary>
            internal bool Rolls;
            /// <summary>How much rope it takes to get from behind the stern round to the front, and whether an animal stands there whose rope is shorter than that.</summary>
            internal double Long = 1, WayRound = 2;
            internal bool Stuck, ToldStuck;
            public bool LiningOut;
            public BlockPos HandlebarCell;
            public int Pace;
            public int SteerDir;
            public double HeadingRad;
            public bool HeadingSet;
            public bool Braked;
            public bool SnowHooked;
            public bool IsSled = true;
            public bool HasDraft;
            public bool HasSeat;
            public bool BlockedGap;
            internal bool GapHeld;
            /// <summary>Seconds until the way ahead is looked at again, once a tick and not in every step of the physics, and what was seen: too narrow straight on, too narrow where they are being steered.</summary>
            internal double LookIn, SinceLook;
            internal bool Narrow, NarrowThere;
            public double LastPullN;
            /// <summary>How hard the driver's foot drags in the snow right now, in newtons.</summary>
            public double FootN;
            public double MinStamina = 1.0;
            public bool NeedsRecovery;
            public bool SignalDirty = true;
            public int LeadGeneration;
            public double DistractRad;
            public double DistractCooldown;
            public long RunnerMinYVer = -1;
            public double RunnerMinY;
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
            Texture = "sledwerks:block/sledrope",
            Thickness = 0.05,
            KgPerBlock = 0.30,
            Breaks = 14715,
            Stretch = 0.05,
            Grip = RopeGrip.None
        };

        /// <summary>
        /// A short line that runs straight from the stern to the hook. A rope with loose pieces would bend round the edge of the very hull it is tied to when the hook is right at the sled.
        /// No pull makes that way shorter, so it pulls far harder than anything it is meant to hold, until it tears or throws the sled.
        /// </summary>
        public static RopeSpec SnowHookSpec => new()
        {
            Kind = SnowHookKind,
            Straight = true,
            Texture = "ropewerks:rope/flax",
            Thickness = 0.06,
            KgPerBlock = 0.45,
            Breaks = 29430,
            Stretch = 0.03,
            Grip = RopeGrip.None
        };

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
        public override double ExecuteOrder() => 0.56;

        public override void StartServerSide(ICoreServerAPI api)
        {
            if (SledModSystem.Rests(api)) return;
            sapi = api;
            Registry.Load(api);
            atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (atlas != null)
            {
                atlas.RegisterForceProvider(this);
                atlas.RopeBroke += OnRopeChanged;
                atlas.RopeCameOff += OnRopeDetached;
                api.ObjectCache[LeadKey] = Us;
                api.ObjectCache[ReinsKey] = (System.Func<IServerPlayer, Guid, BlockPos, bool>)UseReinsFromSeat;
            }

            net = api.Network.GetChannel(SledModSystem.ChannelName);
            net?.SetMessageHandler<SledInputPacket>(HandleInput);
            net?.SetMessageHandler<SledUseAboardPacket>(HandleUseAboard);

            slowTickId = api.Event.RegisterGameTickListener(TickSlow, 200);
            api.Event.PlayerDisconnect += OnPlayerDisconnect;
            api.Event.OnEntityLoaded += HandRearing.KeepLoaded;
            api.Event.OnEntityDeath += DropHarness;
        }

        /// <summary>A rope is in two. When it was one of a team, whoever drives hears of it: the ends hang there to be seen, but nobody looks at one rope among eight.</summary>
        void OnRopeChanged(IRope a, IRope b)
        {
            topologyDirty = true;
            foreach (var t in teams.Values)
            {
                var link = t.Traces.Find(l => l.RopeId == a.Id || l.RopeId == b.Id); if (link == null) continue;
                sapi.Logger.Debug("[SledWerks] the rope of {0} is in two: {1}, which bears {2:0} N", sapi.World.GetEntityById(link.EntityId)?.Code, a.Spec?.Kind, a.Spec?.Breaks);
                TellDriver(t.BodyId, "trace-broke", Array.Empty<object>()); return;
            }
        }
        void OnRopeDetached(IRope r, bool endB) => topologyDirty = true;

        public override void Dispose()
        {
            if (atlas != null)
            {
                atlas.RopeBroke -= OnRopeChanged;
                atlas.RopeCameOff -= OnRopeDetached;
                atlas.UnregisterForceProvider(ProviderId);
            }
            if (sapi != null)
            {
                if (sapi.ObjectCache != null)
                {
                    if (sapi.ObjectCache.TryGetValue(LeadKey, out var lead) && string.Equals(lead as string, Us, StringComparison.OrdinalIgnoreCase))
                        sapi.ObjectCache.Remove(LeadKey);
                    sapi.ObjectCache.Remove(ReinsKey);
                }
                sapi.Event.PlayerDisconnect -= OnPlayerDisconnect;
                sapi.Event.OnEntityLoaded -= HandRearing.KeepLoaded;
                sapi.Event.OnEntityDeath -= DropHarness;
                if (slowTickId != 0) sapi.Event.UnregisterGameTickListener(slowTickId);
            }
            slowTickId = 0;
            teams.Clear();
            pendingGanglines.Clear();
            base.Dispose();
        }

        /// <summary>The harness of an animal that dies lies beside it.</summary>
        void DropHarness(Entity e, DamageSource by)
        {
            if (!InSledHarness(e) || sapi.World.GetItem(new AssetLocation("sledwerks:sledharness")) is not { } harness) return;
            e.WatchedAttributes.RemoveAttribute(AttrHarnessed); e.WatchedAttributes.MarkPathDirty(AttrHarnessed); topologyDirty = true;
            sapi.World.SpawnItemEntity(new ItemStack(harness), e.Pos.XYZ.Add(0, 0.5, 0));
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
            string line = Lang.GetL(p.LanguageCode ?? "en", "sledwerks:" + key, args);
            // the red line is for what did not work
            if (key is "rear-fed" or "rear-done" or "harness-fitted" or "harness-removed" or "harness-fed" or "gangline-clipped" or "gangline-hitched" or "gangline-released" or "snowhook-staked" or "snowhook-pulled" or "sled-launched")
                sapi.SendIngameDiscovery(p, "sledwerks-" + key, line);
            else p.SendIngameError("sledwerks-" + key, line);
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
            if (by != null && !sapi.World.Claims.TryAccess(by, target.Pos.AsBlockPos, EnumBlockAccessFlags.Use)) return false;
            if (target.WatchedAttributes.GetBool(AttrHarnessed))
            {
                Tell(by, "harness-already");
                return false;
            }
            if (!Whose.MayFit(sapi, by, target, out string whose)) { Tell(by, "animal-not-yours", whose); return false; }
            if (!Registry.Match(target, out var spec, out var failKey, out int minGen))
            {
                if (failKey == "harness-wild-gen") Tell(by, failKey, minGen);
                else Tell(by, failKey);
                return false;
            }
            target.WatchedAttributes.SetBool(AttrHarnessed, true);
            if (target is EntityAgent at) StopAiTasks(at);
            HandRearing.Keep(target);
            target.WatchedAttributes.SetString(AttrDraftId, spec.Id);
            target.WatchedAttributes.SetDouble(AttrMassKg, spec.MassKg);
            target.WatchedAttributes.SetDouble(AttrHitchY, spec.HitchY);
            target.WatchedAttributes.SetDouble(AttrStamina, 1.0);
            target.WatchedAttributes.SetDouble(AttrSatiety, 1.0);
            target.WatchedAttributes.SetString(AttrHarnessItem, "sledwerks:sledharness");
            Whose.Sign(by, target);
            target.WatchedAttributes.MarkPathDirty(AttrHarnessed);
            target.WatchedAttributes.MarkPathDirty(AttrDraftId);
            target.WatchedAttributes.MarkPathDirty(AttrMassKg);
            target.WatchedAttributes.MarkPathDirty(AttrHitchY);
            target.WatchedAttributes.MarkPathDirty(AttrStamina);
            target.WatchedAttributes.MarkPathDirty(AttrSatiety);
            target.WatchedAttributes.MarkPathDirty(AttrHarnessItem);

            if (slot != null && (by == null || by.WorldData.CurrentGameMode != EnumGameMode.Creative))
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }
            Sound("block/leather", target.Pos.XYZ);
            Tell(by, "harness-fitted");
            return true;
        }

        public bool FeedAnimal(IServerPlayer by, Entity target, ItemSlot slot)
        {
            if (sapi == null || target == null || !target.Alive) return false;
            var young = Registry.Young(target);
            if (young == null && !target.WatchedAttributes.GetBool(AttrHarnessed)) return false;
            if (!Whose.LandAllows(sapi, by, target)) return false;
            if (slot != null && !SledModSystem.IsSledFeedItem(slot.Itemstack)) return false;
            if (young != null)
            {
                if (slot == null) return false;
                var (key, args) = HandRearing.Feed(sapi, target, young, slot, by == null || by.WorldData.CurrentGameMode == EnumGameMode.Creative);
                bool ate = key is "rear-fed" or "rear-done";
                if (ate) Sound("player/eat", target.Pos.XYZ);
                Tell(by, key, args);
                return ate;
            }

            target.WatchedAttributes.SetDouble(AttrSatiety, 1.0);
            target.WatchedAttributes.MarkPathDirty(AttrSatiety);
            if (target.WatchedAttributes.GetTreeAttribute("hunger") is { } ht)
            {
                float max = ht.GetFloat("maxsaturation", 1500f);
                ht.SetFloat("currentsaturation", max);
                target.WatchedAttributes.MarkPathDirty("hunger");
            }
            if (slot != null && (by == null || by.WorldData.CurrentGameMode != EnumGameMode.Creative))
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }
            Sound("player/eat", target.Pos.XYZ);
            Tell(by, "harness-fed");
            return true;
        }

        public bool Unharness(IServerPlayer by, Entity target)
        {
            if (sapi == null || target == null || !target.Alive) return false;
            if (!target.WatchedAttributes.GetBool(AttrHarnessed)) return false;
            if (!Whose.LandAllows(sapi, by, target)) return false;
            if (Whose.OfAnotherMod(sapi, target)) { Tell(by, "harness-other-mod"); return false; }
            if (!Whose.MayHandle(sapi, by, target, out string whose)) { Tell(by, "harness-not-yours", whose); return false; }

            string returnItemCode = target.WatchedAttributes.GetString(AttrHarnessItem, "sledwerks:sledharness");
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
            target.WatchedAttributes.RemoveAttribute(LegacyAttrDraftId);
            target.WatchedAttributes.RemoveAttribute(AttrMassKg);
            target.WatchedAttributes.RemoveAttribute(AttrHitchY);
            target.WatchedAttributes.RemoveAttribute(AttrStamina);
            target.WatchedAttributes.RemoveAttribute(LegacyAttrStamina);
            target.WatchedAttributes.RemoveAttribute(AttrSatiety);
            target.WatchedAttributes.RemoveAttribute(AttrHarnessItem);
            target.WatchedAttributes.RemoveAttribute(AttrOwner); target.WatchedAttributes.RemoveAttribute(Whose.AttrGroups);
            target.WatchedAttributes.MarkAllDirty();
            target.Attributes?.SetBool("atlasSimValid", false);
            target.Attributes?.SetDouble("atlasPullFx", 0);
            target.Attributes?.SetDouble("atlasPullFz", 0);
            topologyDirty = true;

            var hItem = (!string.IsNullOrEmpty(returnItemCode) ? sapi.World.GetItem(new AssetLocation(returnItemCode)) : null)
                ?? sapi.World.GetItem(new AssetLocation("sledwerks:sledharness"));
            if (hItem != null)
            {
                var stack = new ItemStack(hItem, 1);
                if (by == null || !by.InventoryManager.TryGiveItemstack(stack, true))
                    sapi.World.SpawnItemEntity(stack, target.Pos.XYZ.AddCopy(0, 0.5, 0));
            }
            Sound("block/leather", target.Pos.XYZ);
            Tell(by, "harness-removed");
            return true;
        }

        // ------------------------------------------------------------ Paired Gangline (2..8 animals)

        static string StripGangNote(string note)
        {
            if (string.IsNullOrEmpty(note)) return "";
            return string.Join(";", note.Split(';').Where(p => !p.StartsWith("gang:", StringComparison.Ordinal) && !p.StartsWith("side=", StringComparison.Ordinal)));
        }

        /// <summary>Ropes that carry a pulling animal (RopeWerks coils, Horizons &amp; Hulls traces, and legacy ganglines).</summary>
        public static bool IsManagedTraceRope(IRope r)
        {
            string kind = r?.Spec?.Kind;
            if (string.IsNullOrEmpty(kind) || kind == SnowHookKind) return false;
            return kind.StartsWith("ropewerks:coil-", StringComparison.Ordinal)
                || kind == HullsTraceKind
                || kind == GanglineKind;
        }

        System.Func<long, Guid, string> WhoPullsFn() =>
            sapi?.ObjectCache != null && sapi.ObjectCache.TryGetValue(WhoKey, out var raw) ? raw as System.Func<long, Guid, string> : null;

        System.Func<IServerPlayer, Guid, bool> HullsMayHandleFn() =>
            sapi?.ObjectCache != null && sapi.ObjectCache.TryGetValue(HullsMayHandleKey, out var raw) ? raw as System.Func<IServerPlayer, Guid, bool> : null;

        /// <summary>
        /// Decides whether SledWerks looks after this animal/body pair. When <c>atlas.whopulls</c> is published (Horizons &amp; Hulls &gt;= rc.11),
        /// both mods obey it so never two and never none drive a vehicle. Without it, SledWerks manages only its own <c>sledwerks.sled</c> bodies.
        /// </summary>
        public static bool BodyManagedByUs(ISubGridBody body, long animalId, System.Func<long, Guid, string> whoPulls)
        {
            if (body == null) return false;
            if (whoPulls != null) return string.Equals(whoPulls(animalId, body.Id), Us, StringComparison.OrdinalIgnoreCase);
            return body.Tags.ContainsKey(SledTag);
        }

        /// <summary>Reads vehicle bow orientation from <c>sledwerks.bow</c>, then <c>horizonshulls.draftbow</c>, or null for ships/boulders without one.</summary>
        public static BlockFacing ReadBowFacing(ISubGridBody body)
        {
            if (body?.Tags == null) return null;
            if (body.Tags.TryGetValue(SledBowTag, out var sledBow) && BlockFacing.FromCode(sledBow) is { IsVertical: false } sb) return sb;
            if (body.Tags.TryGetValue(DraftBowTag, out var draftBow) && BlockFacing.FromCode(draftBow) is { IsVertical: false } db) return db;
            return null;
        }

        /// <summary>
        /// A downhill holding pole applies on non-sled vehicles wherever <c>horizonshulls.draft</c> is set, somebody holds the reins,
        /// or the brake is engaged. Sleds use slack-rope coasting + foot drag/claw; bare boulders on a trace have no pole.
        /// </summary>
        public static bool HasDownhillPole(bool isSled, bool hasDraftTag, bool hasDriver, bool braked) =>
            !isSled && (hasDraftTag || hasDriver || braked);

        /// <summary>Downhill holding-pole bracing force (in newtons) when a cart/seated vehicle rolls downhill toward a grounded animal.</summary>
        public static double ComputePoleBraceN(
            bool hasPole, bool grounded, bool braked,
            double hDist, double dist, double ropeLength,
            double pBodyY, double pAnimY, double closingSpeed,
            double bodyMass, double sustainedPullN, double burstPullN)
        {
            if (!hasPole || !grounded) return 0.0;
            if (hDist <= 0.25 || dist >= ropeLength * 0.92) return 0.0;
            if (!(pBodyY > pAnimY + 0.15 || braked)) return 0.0;
            if (closingSpeed <= 0.20) return 0.0;
            double maxBrace = braked ? burstPullN : sustainedPullN * 0.9;
            return Math.Min(maxBrace, closingSpeed * bodyMass * 2.5);
        }

        /// <summary>Writes brake state to both <c>horizonshulls.draftbrake</c> and the <c>brake</c> signal (plus <c>sledwerks.brake</c> on sleds).</summary>
        public static void SyncBrakeState(ISubGridBody body, bool braked)
        {
            if (body == null) return;
            string flag = braked ? "1" : "0";
            body.SetTag(DraftBrakeTag, flag);
            if (body.Tags.ContainsKey(SledTag)) body.SetTag(SledBrakeTag, flag);
            body.SetSignal("brake", braked ? 1.0 : 0.0);
        }

        /// <summary>Reads initial brake state across <c>brake</c> signal, <c>horizonshulls.draftbrake</c>, and <c>sledwerks.brake</c>.</summary>
        public static bool ReadInitialBrake(ISubGridBody body)
        {
            if (body == null) return false;
            if (body.GetSignal("brake") > 0.5) return true;
            if (body.Tags != null)
            {
                if (body.Tags.TryGetValue(DraftBrakeTag, out var db) && db == "1") return true;
                if (body.Tags.TryGetValue(SledBrakeTag, out var sb) && sb == "1") return true;
            }
            return false;
        }

        /// <summary>
        /// Cross-mod reins entry point registered under <c>ObjectCache["sledwerks.reins"]</c> for Horizons &amp; Hulls driver's seats (#9).
        /// Returns true when reins were taken or let go; returns false on refusal (caller must not fall back).
        /// </summary>
        public bool UseReinsFromSeat(IServerPlayer by, Guid bodyId, BlockPos cell)
        {
            if (sapi == null || atlas == null || SledModSystem.Rests(sapi) || by?.Entity == null || !by.Entity.Alive || cell == null) return false;
            var body = atlas.GetBody(bodyId);
            if (body == null || !BodyManagedByUs(body, 0, WhoPullsFn())) return false;
            var where = atlas.WhereAboard(by.Entity.EntityId, body.Id) ?? body.WorldToLocal(atlas.PosInWorld(by.Entity).XYZ);
            if (where.DistanceTo(new Vec3d(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5)) > by.WorldData.PickingRange + 3.0) return false;

            RefreshTopology();
            if (teams.TryGetValue(body.Id, out var existing) && existing.DriverUid == by.PlayerUID)
            {
                ReleaseHandlebar(existing, by);
                return true;
            }

            bool isSled = body.Tags.ContainsKey(SledTag);
            if (isSled)
            {
                if (!SledModSystem.MayUse(sapi.World, by, body, cell)) return false;
            }
            else
            {
                // Non-sled bodies (carts/ships of Horizons & Hulls): consult horizonshulls.mayhandle before giving reins (#9/#13).
                if (HullsMayHandleFn() is { } mayHandle && !mayHandle(by, body.Id)) return false;
            }

            if (teams.TryGetValue(body.Id, out var cur) && cur.DriverUid != null)
            {
                Tell(by, "sled-taken");
                return false;
            }
            if (!MayHandleTeam(by, body.Id)) return false;

            foreach (var other in teams.Values) if (other.DriverUid == by.PlayerUID) ReleaseHandlebar(other, by);
            var team = GetOrCreateTeam(body);
            team.IsSled = isSled;
            team.HasDraft = body.Tags.ContainsKey(DraftTag);
            team.HasSeat = true;
            team.DriverUid = by.PlayerUID;
            if (isSled)
            {
                Drove(team, body, by);
            }
            else if (team.Traces.Count > 0
                || (!body.Tags.ContainsKey(DraftLastDriverTag)
                    && sapi.World.Claims.TestAccess(by, body.Position.AsBlockPos, EnumBlockAccessFlags.Use) == EnumWorldAccessResponse.Granted))
            {
                if (body.Tags.GetValueOrDefault(DraftLastDriverTag) != by.PlayerUID)
                    body.SetTag(DraftLastDriverTag, by.PlayerUID);
            }
            team.Driver = by;
            team.DriverWasOnline = sapi.World.PlayerByUid(by.PlayerUID) != null;
            team.HandlebarCell = cell.Copy();
            EnsureHeadingInitialized(team, body);
            Sound("block/leather", body.LocalToWorld(new Vec3d(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5)));
            SendStatus(by, team, body);
            return true;
        }

        public static bool TryParseGangNote(string note, out int row, out int side)
        {
            row = -1; side = 0;
            if (string.IsNullOrEmpty(note) || !note.Contains("gang:", StringComparison.Ordinal)) return false;
            var parts = note.Replace("gang:", "").Split(';');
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
            if (!body.Tags.ContainsKey(SledTag)) { Tell(by, "gangline-need-sled"); return; }
            if (!BodyManagedByUs(body, 0, WhoPullsFn())) return;
            var checkCell = cell ?? DefaultFrontBridle(body).Cell;
            if (!SledModSystem.MayUse(sapi.World, by, body, checkCell) || !MayHandleTeam(by, body.Id)) return;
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
                    double d = b.Position.DistanceTo(animal.Pos.XYZ);
                    if (d < bestD && !SledShape.Old(b)) { bestD = d; body = b; }
                }
                if (body == null) { Tell(by, "gangline-need-sled"); return null; }
                (localAt, cell) = DefaultFrontBridle(body);
            }
            return HitchGangline(by, animal, body, localAt, cell);
        }

        /// <summary>
        /// Whether this player may handle every harness on the ropes of this sled, and else tells them whose it is. A sled without animals is open to everybody.
        /// Asked by whoever takes the bar, and by whoever hitches one more: a stranger's wolf in the team would keep its people from the bar.
        /// </summary>
        bool MayHandleTeam(IServerPlayer by, Guid bodyId)
        {
            if (by == null) return true;
            foreach (var r in atlas.Ropes)
            {
                var (tied, sled) = r.A.Tie == RopeTie.Entity && r.B.Tie == RopeTie.Body ? (r.A, r.B) : r.B.Tie == RopeTie.Entity && r.A.Tie == RopeTie.Body ? (r.B, r.A) : (null, null);
                if (tied == null || sled.BodyId != bodyId || sapi.World.GetEntityById(tied.EntityId) is not { Alive: true } animal || !animal.WatchedAttributes.GetBool(AttrHarnessed)) continue;
                if (!Whose.MayHandle(sapi, by, animal, out string whose)) { Tell(by, "team-not-yours", whose); return false; }
            }
            return true;
        }

        static (Vec3d LocalAt, BlockPos Cell) DefaultFrontBridle(ISubGridBody body)
        {
            BlockFacing bow = body.Tags.TryGetValue(SledBowTag, out var code) ? (BlockFacing.FromCode(code) ?? BlockFacing.NORTH) : BlockFacing.NORTH;
            var cells = body.GetBlockPositions();
            if (cells.Count == 0) return (new Vec3d(0.5, 0.5, 0.5), new BlockPos(0, 0, 0, 0));
            double bestDot = double.NegativeInfinity, sx = 0, sy = 0, sz = 0;
            int n = 0;
            BlockPos bestCell = cells[0];
            foreach (var p in cells)
            {
                double d = p.X * bow.Normali.X + p.Z * bow.Normali.Z;
                if (d > bestDot + 0.01) { bestDot = d; sx = p.X + 0.5; sy = p.Y + 0.5; sz = p.Z + 0.5; n = 1; bestCell = p; }
                else if (Math.Abs(d - bestDot) <= 0.01) { sx += p.X + 0.5; sy += p.Y + 0.5; sz += p.Z + 0.5; n++; }
            }
            return (new Vec3d(sx / n + bow.Normali.X * 0.5, sy / n, sz / n + bow.Normali.Z * 0.5), bestCell.Copy());
        }

        public IRope HitchGangline(IServerPlayer by, Entity animal, ISubGridBody body, Vec3d localAt, BlockPos cell = null, int? forceRow = null, int? forceSide = null)
        {
            if (atlas == null || animal == null || !animal.Alive || body == null) return null;
            // Legacy sledwerks:gangline is strictly for sleds; carts/ships use RopeWerks coils or Horizons & Hulls traces with their own claim/ownership guards.
            if (!body.Tags.ContainsKey(SledTag)) { Tell(by, "gangline-need-sled"); return null; }
            if (!BodyManagedByUs(body, 0, WhoPullsFn())) return null;
            if (SledShape.Old(body)) { Tell(by, "sled-old-ready"); return null; }
            if (!animal.WatchedAttributes.GetBool(AttrHarnessed))
            {
                Tell(by, "gangline-not-harnessed");
                return null;
            }
            if (!Whose.LandAllows(sapi, by, animal)) return null;
            if (!Whose.MayHandle(sapi, by, animal, out string whose)) { Tell(by, "harness-not-yours", whose); return null; }
            if (IsHitchedToAnyBody(animal.EntityId))
            {
                Tell(by, "gangline-already-hitched");
                return null;
            }
            if (!MayHandleTeam(by, body.Id)) return null;
            if (localAt == null || cell == null)
            {
                var def = DefaultFrontBridle(body);
                localAt ??= def.LocalAt;
                cell ??= def.Cell;
            }
            // the animal may be their own, but the sled asks as its bar does: a wolf of theirs in front of it would keep its people from driving
            if (by != null && !SledModSystem.MayUse(sapi.World, by, body, cell)) return null;
            double hy = GameMath.Clamp(animal.WatchedAttributes.GetDouble(AttrHitchY, 0.65), 0.25, 3.0);
            var pA = animal.Pos.XYZ.AddCopy(0, hy, 0);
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
                if (er.Spec?.Kind != GanglineKind && !TryParseGangNote(er.Note, out _, out _)) continue;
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

            double baseRowLen = RowLength(row);
            double rowLen = GameMath.Clamp(Math.Max(baseRowLen, dist + 0.15), baseRowLen, baseRowLen + 1.4);
            var r = atlas.AddRope(GanglineSpec, RopeEnd.ToEntity(animal.EntityId, new Vec3d(0, hy, 0), 0), RopeEnd.ToBody(body.Id, localAt, cell), rowLen, rowLen + 0.5);
            if (r == null) return null;
            r.Note = FormattableString.Invariant($"gang:row={row};side={side}");
            topologyDirty = true;
            RefreshTopology();
            Sound("effect/ropestretch", pB);
            string sideText = Lang.GetL(by?.LanguageCode ?? "en", side < 0 ? "sledwerks:sled-side-left" : "sledwerks:sled-side-right");
            Tell(by, "gangline-hitched", row + 1, sideText, count + 1);
            return r;
        }

        public bool UnhitchGangline(IServerPlayer by, Entity animal)
        {
            if (atlas == null || animal == null || !animal.Alive) return false;
            if (!Whose.LandAllows(sapi, by, animal)) return false;
            if (!Whose.MayHandle(sapi, by, animal, out string whose)) { Tell(by, "harness-not-yours", whose); return false; }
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
                Sound("block/leather", animal.Pos.XYZ);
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
            if (body != null && !body.Tags.ContainsKey(SledTag)) { Tell(by, "snowhook-no-sled"); return null; }
            if (body == null && by != null)
            {
                var driving = teams.Values.FirstOrDefault(t => t.DriverUid == by.PlayerUID);
                if (driving != null && atlas.GetBody(driving.BodyId) is { } db && db.Tags.ContainsKey(SledTag) && db.Position.DistanceTo(stakeWorld) <= 8.5)
                    body = db;
            }
            if (body == null)
            {
                double bestD = 8.5;
                foreach (var b in atlas.GetAllBodies())
                {
                    if (!b.Tags.ContainsKey(SledTag)) continue;
                    double d = b.Position.DistanceTo(stakeWorld);
                    if (d < bestD) { bestD = d; body = b; }
                }
            }
            if (body == null) { Tell(by, "snowhook-no-sled"); return null; }
            if (!BodyManagedByUs(body, 0, WhoPullsFn())) return null;
            if (by != null)
            {
                var (_, sternCell) = BackEdge(body);
                if (!SledModSystem.MayUse(sapi.World, by, body, sternCell ?? new BlockPos(0, 0, 0, 0)) || !MayHandleTeam(by, body.Id)) return null;
            }
            if (body.Tags.TryGetValue(SnowHookTag, out var oldIdStr) && Guid.TryParse(oldIdStr, out var oldId) && atlas.GetRope(oldId) != null)
            {
                Tell(by, "snowhook-already");
                return null;
            }
            var r = HookLine(body, stakeWorld, groundPos.Copy(), 0.5);
            if (r == null) return null;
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

        /// <summary>The line from a hook in the ground to its sled, with a hand's breadth to spare.</summary>
        IRope HookLine(ISubGridBody body, Vec3d stake, BlockPos ground, double least)
        {
            var (at, cell) = BackEdge(body);
            double length = Math.Max(least, body.LocalToWorld(at).DistanceTo(stake) + 0.10);
            var r = atlas.AddRope(SnowHookSpec, RopeEnd.ToWorld(stake, ground), RopeEnd.ToBody(body.Id, at, cell), length, length + 0.4);
            if (r != null) body.SetTag(SnowHookTag, r.Id.ToString("N"));
            return r;
        }

        /// <summary>Low down in the middle of the stern's back edge, outside the hull.</summary>
        static (Vec3d LocalAt, BlockPos Cell) BackEdge(ISubGridBody body)
        {
            var ahead = ((body.Tags.TryGetValue(SledBowTag, out var code) ? BlockFacing.FromCode(code) : null) ?? BlockFacing.NORTH).Normali;
            int Along(BlockPos p) => p.X * ahead.X + p.Z * ahead.Z;
            var cells = body.GetBlockPositions();
            if (cells.Count == 0) return (body.WorldToLocal(body.Position), null);
            int back = cells.Min(Along);
            var low = cells.Where(p => Along(p) == back).GroupBy(p => p.Y).OrderBy(g => g.Key).First().ToList();
            return (new Vec3d(low.Average(p => p.X) + 0.5 - ahead.X * 0.5, low[0].Y + 0.3, low.Average(p => p.Z) + 0.5 - ahead.Z * 0.5), low[0].Copy());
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
                BlockPos stakeCell = (matchA ? r.A.Cell : r.B.Cell) ?? pos;
                if (by != null && !sapi.World.Claims.TryAccess(by, stakeCell, EnumBlockAccessFlags.Use)) return false;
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
                    BlockPos stakeCell = wCell ?? (wAt != null ? new BlockPos((int)Math.Floor(wAt.X), (int)Math.Floor(wAt.Y), (int)Math.Floor(wAt.Z), 0) : null);
                    if (stakeCell != null && !sapi.World.Claims.TryAccess(by, stakeCell, EnumBlockAccessFlags.Use)) continue;
                    if (PullSnowHookInternal(by, r, body, true)) return true;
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
            Vec3d wAt = r.A.Tie == RopeTie.World ? r.A.At : r.B.Tie == RopeTie.World ? r.B.At : null;
            BlockPos wCell = r.A.Tie == RopeTie.World ? r.A.Cell : r.B.Tie == RopeTie.World ? r.B.Cell : null;
            BlockPos stakeCell = wCell ?? (wAt != null ? new BlockPos((int)Math.Floor(wAt.X), (int)Math.Floor(wAt.Y), (int)Math.Floor(wAt.Z), 0) : null);
            if (by != null && stakeCell != null && !sapi.World.Claims.TryAccess(by, stakeCell, EnumBlockAccessFlags.Use)) return false;
            return PullSnowHookInternal(by, r, body, true);
        }

        bool PullSnowHookInternal(IServerPlayer by, IRope r, ISubGridBody body, bool giveItem)
        {
            if (by != null && body != null)
            {
                var (_, sternCell) = BackEdge(body);
                if (!SledModSystem.MayUse(sapi.World, by, body, sternCell ?? new BlockPos(0, 0, 0, 0)) || !MayHandleTeam(by, body.Id)) return false;
            }
            var dropAt = body?.Position ?? (r.A.Tie == RopeTie.World ? r.A.At : r.B.At);
            atlas.RemoveRope(r.Id);
            if (body != null)
            {
                body.SetTag(SnowHookTag, null);
                if (teams.TryGetValue(body.Id, out var t))
                {
                    t.SnowHooked = false;
                    if (t.DriverUid != null) SetBrake(t, body, false);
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
            if (!sneak) { Tell(by, sapi.World.BlockAccessor.GetBlock(pos) is BlockSledHandlebar { Low: false } ? "sled-old" : "sled-ashore"); return; }
            LaunchSled(by, pos, out _);
        }

        /// <summary>Whether this rope lets somebody ready the sled that these blocks are. If it holds a harnessed animal of somebody else to one of them, it does not, and they are told whose it is.</summary>
        bool MayReady(IServerPlayer by, ICollection<BlockPos> blocks, RopeEnd post, RopeEnd tied)
        {
            if (post.Tie != RopeTie.World || post.Cell == null || tied.Tie != RopeTie.Entity || !blocks.Contains(post.Cell) || sapi.World.GetEntityById(tied.EntityId) is not { Alive: true } animal || !animal.WatchedAttributes.GetBool(AttrHarnessed) || Whose.MayHandle(sapi, by, animal, out string whose)) return true;
            Tell(by, "team-not-yours", whose); return false;
        }

        public bool LaunchSled(IServerPlayer by, BlockPos handlebarPos, out ISubGridBody body)
        {
            body = null;
            if (sapi == null || atlas == null || handlebarPos == null) return false;
            if (sapi.World.BlockAccessor.GetBlock(handlebarPos) is not BlockSledHandlebar bar) return false;
            if (SledShape.Find(sapi.World, handlebarPos, out var why, out var with) is not { } blocks) { Tell(by, why, with); return false; }
            if (by != null && blocks.Any(p => !sapi.World.Claims.TryAccess(by, p, EnumBlockAccessFlags.BuildOrBreak))) return false;
            // With animals still tied to it, it asks whose they are, as the bar and parking do. Whoever finds a stranger's wolf on their own parked sled takes away the block that its rope is tied to.
            if (by != null && atlas.Ropes.Any(r => !MayReady(by, blocks, r.A, r.B) || !MayReady(by, blocks, r.B, r.A))) return false;
            foreach (var p in blocks) if (sapi.World.BlockAccessor.GetBlock(p) is BlockSledBed bed) bed.TakeShape(sapi.World, p); else if (sapi.World.BlockAccessor.GetBlock(p) is BlockSledHandlebar stern) stern.TakeShape(sapi.World, p);          // laid before there were wide ones
            var assembled = atlas.Assemble("sled", blocks);
            if (assembled == null) return false;
            assembled.SetTag(SledTag, "1");
            assembled.SetTag(TeamOwnerTag, "sledwerks");
            assembled.SetTag(SledBowTag, bar.Side.Code);
            if (by != null) assembled.SetTag(ReadiedByTag, by.PlayerUID);
            SyncClaimTags(assembled, by);
            body = assembled;
            topologyDirty = true;
            RefreshTopology();
            SyncClaimTags(body, by);
            // Nobody holds it yet, so its claw is down. Runners on snow give so little grip that a breeze would take it along.
            SetBrake(GetOrCreateTeam(body), body, true);
            Sound("effect/latch", body.Position);
            Tell(by, "sled-launched");
            return true;
        }

        void HandleUseAboard(IServerPlayer p, SledUseAboardPacket m)
        {
            if (p == null || m == null || atlas == null || SledModSystem.Rests(sapi) || !Guid.TryParse(m.BodyId, out var id)) return;
            if (atlas.GetBody(id) is not { } body || !body.Tags.ContainsKey(SledTag)) return;
            string code = body.GetBlockCode(m.X, m.Y, m.Z);
            if (code == null || !code.StartsWith("sledwerks:sledhandlebar-", StringComparison.Ordinal)) return;
            UseHandlebarAboard(p, body, new BlockPos(m.X, m.Y, m.Z, 0), m.Sneak);
        }

        public void UseHandlebarAboard(IServerPlayer by, ISubGridBody body, BlockPos cell, bool sneak)
        {
            if (sapi == null || atlas == null || by?.Entity == null || !by.Entity.Alive || body == null || cell == null || !body.Tags.ContainsKey(SledTag)) return;
            var at = body.LocalToWorld(new Vec3d(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5));
            var where = atlas.WhereAboard(by.Entity.EntityId, body.Id) ?? body.WorldToLocal(atlas.PosInWorld(by.Entity).XYZ);
            if (where.DistanceTo(new Vec3d(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5)) > by.WorldData.PickingRange + 3.0) return;

            if (!SledModSystem.MayUse(sapi.World, by, body, cell)) return;
            if (sneak) { ParkSled(by, body); return; }
            if (body.GetBlockCode(cell.X, cell.Y, cell.Z)?.StartsWith("sledwerks:sledhandlebar-low", StringComparison.Ordinal) != true) { Tell(by, "sled-old-ready"); return; }
            RefreshTopology();
            var team = GetOrCreateTeam(body);
            if (team.DriverUid == by.PlayerUID) { ReleaseHandlebar(team, by); return; }
            if (team.DriverUid != null) { Tell(by, "sled-taken"); return; }
            if (!MayHandleTeam(by, body.Id)) return;
            foreach (var other in teams.Values) if (other.DriverUid == by.PlayerUID) ReleaseHandlebar(other, by);
            team.DriverUid = by.PlayerUID;
            Drove(team, body, by);
            team.Driver = by;
            team.DriverWasOnline = sapi.World.PlayerByUid(by.PlayerUID) != null;
            team.HandlebarCell = cell.Copy();
            EnsureHeadingInitialized(team, body);
            StepOn(by, body, cell, where);
            Sound("block/leather", at);
            SendStatus(by, team, body);
        }

        /// <summary>
        /// Writes on the sled who drove it last. Only with a team before it, or when nobody readied it: whoever took the bar of somebody else's empty sled for a moment would else have a say over the wolves that come before it later.
        /// </summary>
        void Drove(SledTeam team, ISubGridBody body, IServerPlayer by = null)
        {
            if (team.DriverUid is { } uid && body.Tags.GetValueOrDefault(DrivenByTag) != uid && (team.Traces.Count > 0 || !body.Tags.ContainsKey(ReadiedByTag)))
            {
                body.SetTag(DrivenByTag, uid);
                SyncClaimTags(body, by);
            }
        }

        /// <summary>
        /// Writes Atlas Core's claim tags for a readied sled: who readied or last drove it, and the non-open groups that may handle its team (#10).
        /// Sets <see cref="ClaimWholeTag"/> to 0 so a sled striking a rock still breaks as before.
        /// </summary>
        void SyncClaimTags(ISubGridBody body, IServerPlayer by = null)
        {
            if (body == null || sapi == null) return;
            if (body.Tags.GetValueOrDefault(ClaimWholeTag) != "0") body.SetTag(ClaimWholeTag, "0");

            var owners = new List<string>(2);
            void AddOwner(string uid) { if (!string.IsNullOrEmpty(uid) && !owners.Contains(uid)) owners.Add(uid); }
            AddOwner(body.Tags.GetValueOrDefault(ReadiedByTag));
            AddOwner(body.Tags.GetValueOrDefault(DrivenByTag));
            if (owners.Count == 0)
            {
                if (body.Tags.ContainsKey(ClaimOwnersTag)) body.SetTag(ClaimOwnersTag, null);
                if (body.Tags.ContainsKey(ClaimGroupsTag)) body.SetTag(ClaimGroupsTag, null);
                return;
            }

            string ownersVal = string.Join(",", owners);
            if (body.Tags.GetValueOrDefault(ClaimOwnersTag) != ownersVal) body.SetTag(ClaimOwnersTag, ownersVal);

            // Preserve written non-open group ids only when the server knows nothing about an owner (neither online nor in PlayerData).
            string prior = by == null ? body.Tags.GetValueOrDefault(ClaimGroupsTag) : null;
            var groups = new HashSet<int>();
            foreach (string uid in owners)
                foreach (int gid in by != null && by.PlayerUID == uid ? Whose.PrivateGroups(sapi, by) : Whose.PrivateGroupsOf(sapi, uid, prior))
                    groups.Add(gid);

            if (groups.Count > 0 && teams.TryGetValue(body.Id, out var team) && team.Traces.Count > 0)
            {
                foreach (var link in team.Traces)
                {
                    if (sapi.World.GetEntityById(link.EntityId) is not { Alive: true } animal) continue;
                    string harnessOwner = animal.WatchedAttributes.GetString(AttrOwner);
                    if (string.IsNullOrEmpty(harnessOwner)) continue;
                    groups.IntersectWith(Whose.PrivateGroupsOf(sapi, harnessOwner, animal.WatchedAttributes.GetString(Whose.AttrGroups)));
                }
            }

            string groupsVal = groups.Count > 0 ? string.Join(",", groups.OrderBy(id => id)) : null;
            if (body.Tags.GetValueOrDefault(ClaimGroupsTag) != groupsVal) body.SetTag(ClaimGroupsTag, groupsVal);
        }

        /// <summary>Whoever takes the bar from the snow steps onto the footboard behind it, or the team would leave without them.</summary>
        static void StepOn(IServerPlayer by, ISubGridBody body, BlockPos cell, Vec3d where)
        {
            string code = body.GetBlockCode(cell.X, cell.Y, cell.Z) ?? "";
            var bow = BlockFacing.FromCode(code[(code.LastIndexOf('-') + 1)..]) ?? BlockFacing.NORTH;
            var stand = new Vec3d(cell.X + 0.5 - bow.Normali.X * 0.1, cell.Y + 0.24, cell.Z + 0.5 - bow.Normali.Z * 0.1);
            if (where.DistanceTo(stand) < 0.45) return;
            var to = body.LocalToWorld(stand);
            by.Entity.TeleportToDouble(to.X, to.Y, to.Z);
        }

        static bool BlockGivesWay(Block b) => b == null || b.Id == 0 || b.IsLiquid() || b.Replaceable >= 6000;

        public bool ParkSled(IServerPlayer by, ISubGridBody body)
        {
            if (sapi == null || atlas == null || body == null || !body.Tags.ContainsKey(SledTag)) return false;
            if (by != null && teams.TryGetValue(body.Id, out var held) && held.DriverUid != null && held.DriverUid != by.PlayerUID) { Tell(by, "sled-taken"); return false; }          // not from under whoever holds the bar
            // With a team before it, it asks as the bar does. Whoever parks a sled can ready it again, and then it is theirs, with a say over the ropes.
            if (by != null && !SledModSystem.Theirs(by, body) && !MayHandleTeam(by, body.Id)) return false;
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
                    // Right next to another sled the two would become one wide one.
                    if (plan[i].Block is BlockSledBed or BlockSledHandlebar) foreach (var f in BlockFacing.HORIZONTALS) if (ba.GetBlock(probe.Set(tx + f.Normali.X, ty, tz + f.Normali.Z)) is BlockSledBed or BlockSledHandlebar) ok = false;
                }
                if (ok) { shift = d; break; }
            }
            if (shift == null) { Tell(by, "sled-no-room", 1); return false; }

            ox += shift.X; oy += shift.Y; oz += shift.Z;
            plan = plan.Select(item => (item.To.AddCopy(shift.X, shift.Y, shift.Z), item.Block, item.Data)).ToList();
            if (by != null && plan.Any(item => !sapi.World.Claims.TryAccess(by, item.To, EnumBlockAccessFlags.BuildOrBreak))) return false;

            // It has to stand on the world's own ground. The deck of a ship bears it as well, but the ship sails on, and the sled with all its bags would stay behind in the air.
            int low = plan.Min(item => item.To.Y);
            if (!plan.Any(item => item.To.Y == low && item.Block is not BlockSledBag && ba.GetBlock(probe.Set(item.To.X, low - 1, item.To.Z)) is { } under && !under.IsLiquid() && under.GetCollisionBoxes(ba, probe) is { Length: > 0 })) { Tell(by, "sled-land-first"); return false; }

            // Validate & pull any staked snow hook BEFORE mutating team state or world blocks (prevents land-claim bypass).
            if (body.Tags.TryGetValue(SnowHookTag, out var hookIdStr) && Guid.TryParse(hookIdStr, out var hookId) && atlas.GetRope(hookId) != null)
            {
                if (!PullSnowHook(by, body)) return false;
            }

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
            foreach (var (who, to) in aboard) { who.TeleportToDouble(to.X, to.Y, to.Z); who.Pos.SetPos(to.X, to.Y, to.Z); }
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
            team.Pace = 0;
            if (atlas?.GetBody(team.BodyId) is { } sled && sled.Tags.ContainsKey(SledTag)) SetBrake(team, sled, true);
            if (notify?.ConnectionState == EnumClientState.Playing) net?.SendPacket(new SledStatusPacket { Driving = false }, notify);
        }

        public void HandleInput(IServerPlayer by, SledInputPacket m)
        {
            if (by?.Entity == null || !by.Entity.Alive || m == null) return;
            if (SledModSystem.Rests(sapi) && !m.LetGo) return;
            if (m.UnharnessEntityId != 0)
            {
                var whoAt = atlas != null ? atlas.PosInWorld(by.Entity).XYZ : by.Entity.Pos.XYZ;
                if (sapi.World.GetEntityById(m.UnharnessEntityId) is { Alive: true } target && target.Pos.XYZ.DistanceTo(whoAt) < 6.5)
                    Unharness(by, target);
                return;
            }
            if (m.FeedEntityId != 0)
            {
                var whoAt = atlas != null ? atlas.PosInWorld(by.Entity).XYZ : by.Entity.Pos.XYZ;
                var slot = by.InventoryManager?.ActiveHotbarSlot;
                if (slot?.Empty == false && sapi.World.GetEntityById(m.FeedEntityId) is { Alive: true } target && target.Pos.XYZ.DistanceTo(whoAt) < 6.5)
                    FeedAnimal(by, target, slot);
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
            if (body == null || !BodyManagedByUs(body, 0, WhoPullsFn())) return null;
            var team = GetOrCreateTeam(body);
            if (braked.HasValue) SetBrake(team, body, braked.Value);
            else if (pace > 0 && team.Braked && !team.SnowHooked) SetBrake(team, body, false);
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
            SyncBrakeState(body, braked);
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
                bool isSled = body.Tags.ContainsKey(SledTag);
                bool hasDraft = body.Tags.ContainsKey(DraftTag);
                t = new SledTeam { BodyId = body.Id, IsSled = isSled, HasDraft = hasDraft, HasSeat = hasDraft };
                if (ReadInitialBrake(body))
                {
                    t.Braked = true;
                    t.SignalDirty = true;
                    body.SetSignal("brake", 1.0);
                }
                teams[body.Id] = t;
            }
            return t;
        }

        // ------------------------------------------------------------ AI task stop & topology refresh

        static void StopAiTasks(EntityAgent agent)
        {
            if (agent?.GetBehavior<Vintagestory.GameContent.EntityBehaviorTaskAI>() is not { } ai) return;
            if (ai.TaskManager?.ActiveTasksBySlot is { } now && Array.Exists(now, task => task != null)) ai.TaskManager.StopTasks();
            if (ai.PathTraverser is { Active: true } legs) legs.Stop();
        }

        void CleanOrphans()
        {
            if (atlas == null || sapi == null) return;
            orphanBuf.Clear();
            static bool Off(IRope r) => !(r.A.Tie == RopeTie.World && r.B.Tie == RopeTie.Body || r.B.Tie == RopeTie.World && r.A.Tie == RopeTie.Body);
            static Vec3d Ground(IRope r) => r.A.Tie == RopeTie.World ? r.A.At : r.B.Tie == RopeTie.World ? r.B.At : null;
            // A line that snaps leaves two pieces and one hook. The hook is where the ground is, and the piece on the sled has none.
            var inGround = atlas.Ropes.Where(r => r.Spec?.Kind == SnowHookKind && Off(r) && Ground(r) != null).Select(Ground).ToList();
            foreach (var r in atlas.Ropes)
            {
                string kind = r.Spec?.Kind;
                if (kind == SnowHookKind)
                {
                    if (Off(r))
                    {
                        Guid bid = r.A.Tie == RopeTie.Body ? r.A.BodyId : r.B.Tie == RopeTie.Body ? r.B.BodyId : Guid.Empty;
                        var b = bid != Guid.Empty ? atlas.GetBody(bid) : null;
                        b?.SetTag(SnowHookTag, null);
                        var at = Ground(r) ?? b?.Position ?? r.PointAt(0); int other = Ground(r) != null ? -1 : inGround.FindIndex(g => g.DistanceTo(at) < 14);
                        if (other >= 0) inGround.RemoveAt(other);
                        else if (at != null && sapi.World.GetItem(new AssetLocation("sledwerks:snowhook")) is { } shItem) sapi.World.SpawnItemEntity(new ItemStack(shItem, 1), at.AddCopy(0, 0.5, 0));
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

        /// <summary>Generations after which there is nothing left to gain. From the tenth on the game itself calls a wolf tame.</summary>
        public const int BestGeneration = 10;

        /// <summary>From 0 for a wild one to 1 for the tenth generation.</summary>
        static double Bred(int generation) => GameMath.Clamp(generation / (double)BestGeneration, 0.0, 1.0);

        /// <summary>How well it pulls and lasts: 85 percent for a wild one raised by hand, 115 percent for the tenth generation.</summary>
        static double Vigour(int generation) => 0.85 + 0.30 * Bred(generation);

        /// <summary>How far ahead of the sled a pair runs. The first pair needs this much rope, every further pair 2.2 blocks more.</summary>
        static double RowLength(int row) => 2.8 + row * 2.2;

        /// <summary>
        /// A rope from RopeWerks between a harnessed animal and a sled is a towline like any other. The first free place in the team is its own,
        /// and as much of the rope is let out as that place needs. A rope that is too short leaves the animal running beside the pair behind.
        /// </summary>
        RopeWerks.RopeSystem hands;
        readonly HashSet<Guid> toldFull = new(), seenSleds = new();
        void GiveRopesTheirPlaces(System.Func<long, Guid, string> whoPulls)
        {
            // The ropes come in no order. When a sled is readied with several wolves tied to it, those of whoever readied it go first, or a stranger's among them would send them all away.
            int Stranger(IRope r)
            {
                if (!IsManagedTraceRope(r) || TryParseGangNote(r.Note, out _, out _)) return 0;
                var (tied, sled) = r.A.Tie == RopeTie.Entity && r.B.Tie == RopeTie.Body ? (r.A, r.B) : r.B.Tie == RopeTie.Entity && r.A.Tie == RopeTie.Body ? (r.B, r.A) : (null, null);
                return tied != null && atlas.GetBody(sled.BodyId)?.Tags.GetValueOrDefault(ReadiedByTag) is { } uid && sapi.World.GetEntityById(tied.EntityId) is { } animal && !Whose.IsOf(sapi, uid, animal) ? 1 : 0;
            }
            foreach (var r in atlas.Ropes.OrderBy(Stranger).ToList())
            {
                if (!IsManagedTraceRope(r)) continue;
                bool aEnt = r.A.Tie == RopeTie.Entity && r.B.Tie == RopeTie.Body, bEnt = r.B.Tie == RopeTie.Entity && r.A.Tie == RopeTie.Body;
                // The animal died, or one end was untied: the place is free for the next one.
                if (!aEnt && !bEnt)
                {
                    if (TryParseGangNote(r.Note, out _, out _)) r.Note = StripGangNote(r.Note);
                    continue;
                }
                Guid bid = aEnt ? r.B.BodyId : r.A.BodyId;
                long eid = aEnt ? r.A.EntityId : r.B.EntityId;
                var body = atlas.GetBody(bid);
                // If an animal is also tied to a higher-priority body (e.g. sled + cart), atlas.whopulls returns empty for the secondary body: strip any stale slot note.
                if (body == null || !BodyManagedByUs(body, eid, whoPulls))
                {
                    if (TryParseGangNote(r.Note, out _, out _)) r.Note = StripGangNote(r.Note);
                    continue;
                }
                if (TryParseGangNote(r.Note, out _, out _)) continue;
                if (sapi.World.GetEntityById(eid) is not { Alive: true } ent || !ent.WatchedAttributes.GetBool(AttrHarnessed)) continue;
                bool isSled = body.Tags.ContainsKey(SledTag);
                var near = sapi.World.NearestPlayer(ent.Pos.X, ent.Pos.Y, ent.Pos.Z) as IServerPlayer;
                if (near?.Entity == null || near.Entity.Pos.DistanceTo(ent.Pos) > 12) near = null;
                if (isSled && SledShape.Old(body)) { atlas.TieRope(r.Id, aEnt, RopeEnd.Loose()); Tell(near, "sled-old-ready"); continue; }
                var used = new bool[MaxGanglineAnimals]; int count = 0; string whose = null; bool elsewhere = false;
                foreach (var o in atlas.Ropes)
                {
                    if (!TryParseGangNote(o.Note, out int ur, out int us)) continue;
                    bool oaEnt = o.A.Tie == RopeTie.Entity && o.B.Tie == RopeTie.Body, obEnt = o.B.Tie == RopeTie.Entity && o.A.Tie == RopeTie.Body;
                    if (!oaEnt && !obEnt) continue;
                    long oEid = oaEnt ? o.A.EntityId : o.B.EntityId;
                    Guid oBid = oaEnt ? o.B.BodyId : o.A.BodyId;
                    if (oEid == ent.EntityId && (oBid == bid || atlas.GetBody(oBid) is { } ob && BodyManagedByUs(ob, oEid, whoPulls)))
                        elsewhere = true;
                    if (oBid != bid) continue;
                    used[ur * 2 + (us < 0 ? 0 : 1)] = true; count++;
                    if (whose == null && oEid > 0 && sapi.World.GetEntityById(oEid) is { Alive: true } there && there.WatchedAttributes.GetBool(AttrHarnessed)) Whose.Together(sapi, there, ent, out whose);
                }
                // A stranger's animal in the team would keep its people from the bar/reins, and nobody at all could drive it. So the rope comes off the vehicle again.
                if (whose != null) { atlas.TieRope(r.Id, aEnt, RopeEnd.Loose()); Tell(near, "team-not-yours", whose); continue; }
                // Nor is it driven away by somebody who holds the bar/reins already and could not take them of this animal.
                if (teams.TryGetValue(bid, out var held) && held.DriverUid != null && (sapi.World.PlayerByUid(held.DriverUid) as IServerPlayer ?? held.Driver) is { } driver && !Whose.MayHandle(sapi, driver, ent, out whose)) { atlas.TieRope(r.Id, aEnt, RopeEnd.Loose()); Tell(near, "harness-not-yours", whose); continue; }
                // One animal has one place. A second rope on it is only a rope, until the first one is gone.
                if (elsewhere) { if (toldFull.Add(r.Id)) Tell(near, "gangline-already-hitched"); continue; }
                int slot = Array.IndexOf(used, false);
                if (slot < 0) { if (toldFull.Add(r.Id)) Tell(near, "gangline-full"); continue; }
                toldFull.Remove(r.Id);
                int row = slot / 2, side = (slot & 1) == 0 ? -1 : 1;
                string place = FormattableString.Invariant($"gang:row={row};side={side}");
                r.Note = string.IsNullOrEmpty(r.Note) ? place : r.Note + ";" + place;
                bool isCoil = r.Spec?.Kind?.StartsWith("ropewerks:coil-", StringComparison.Ordinal) == true;
                if (isSled && isCoil)
                {
                    hands?.DrawIn(r.Id, Math.Min(RowLength(row), r.Full));
                    if (r.Full < RowLength(row) - 0.05) Tell(near, "towrope-short", r.Full.ToString("0.#"), RowLength(row).ToString("0.#"));
                    else Tell(near, "gangline-hitched", row + 1, Lang.GetL(near?.LanguageCode ?? "en", side < 0 ? "sledwerks:sled-side-left" : "sledwerks:sled-side-right"), count + 1);
                }
            }
        }

        void RefreshTopology()
        {
            if (atlas == null || sapi == null) return;
            topologyDirty = false;
            hands ??= sapi.ModLoader.GetModSystem<RopeWerks.RopeSystem>();
            var whoPulls = WhoPullsFn();
            CleanOrphans();
            GiveRopesTheirPlaces(whoPulls);
            var ropes = atlas.Ropes;
            var bodies = atlas.GetAllBodies();
            lastRopeCount = ropes.Count;
            lastBodyCount = bodies.Count;

            rebuildBuf.Clear();
            hitchedEntities.Clear();
            var hookedBodies = new HashSet<Guid>(); List<(IRope Rope, bool SledIsB, Entity Animal)> letGo = null; Dictionary<Guid, bool> old = null;
            foreach (var r in ropes)
            {
                if (r.Spec?.Kind == SnowHookKind)
                {
                    bool first = r.A.Tie == RopeTie.World;
                    if ((first ? r.B : r.A).Tie != RopeTie.Body || (first ? r.A : r.B).Tie != RopeTie.World) continue;
                    var (stake, tied) = first ? (r.A, r.B) : (r.B, r.A);
                    hookedBodies.Add(tied.BodyId);
                    // Older versions tied loose rope to the middle of the hull. It is changed for a straight line, no shorter than it was.
                    if (!r.Spec.Straight && atlas.GetBody(tied.BodyId) is { } held && HookLine(held, stake.At, stake.Cell, r.Length) != null) atlas.RemoveRope(r.Id);
                    continue;
                }
                bool aEnt = r.A.Tie == RopeTie.Entity && r.B.Tie == RopeTie.Body;
                bool bEnt = r.B.Tie == RopeTie.Entity && r.A.Tie == RopeTie.Body;
                if (!aEnt && !bEnt) continue;
                Guid bid = aEnt ? r.B.BodyId : r.A.BodyId;
                long eid = aEnt ? r.A.EntityId : r.B.EntityId;
                var body = atlas.GetBody(bid);
                if (body == null || !BodyManagedByUs(body, eid, whoPulls)) continue;
                bool isSled = body.Tags.ContainsKey(SledTag);
                if (isSled && SledShape.Bridle(body, aEnt ? r.B : r.A) is { } middle) atlas.TieRope(r.Id, aEnt, middle);
                if (r.Spec?.Kind != GanglineKind && !TryParseGangNote(r.Note, out _, out _)) continue;          // a ninth one has no place in the team
                if (isSled && !body.Tags.ContainsKey(TeamOwnerTag)) body.SetTag(TeamOwnerTag, Us);
                if (sapi.World.GetEntityById(eid) is not { Alive: true } ent) continue;
                if (!ent.WatchedAttributes.GetBool(AttrHarnessed)) continue;
                if (isSled)
                {
                    old ??= new(); if (!old.TryGetValue(bid, out bool pullsNoMore)) old[bid] = pullsNoMore = SledShape.Old(body);
                    if (pullsNoMore) { (letGo ??= new()).Add((r, aEnt, ent)); continue; }
                }
                string draftId = ent.WatchedAttributes.GetString(AttrDraftId, "");
                if (string.IsNullOrEmpty(draftId)) draftId = ent.WatchedAttributes.GetString(LegacyAttrDraftId, "");
                var spec = Registry.GetById(draftId);
                if (spec == null && !Registry.Match(ent, out spec, out _, out _)) continue;
                if (!rebuildBuf.TryGetValue(bid, out var list)) rebuildBuf[bid] = list = new List<TraceLink>(4);
                if (list.Count >= MaxGanglineAnimals) continue;
                if (!hitchedEntities.Add(eid)) continue;
                TryParseGangNote(r.Note, out int gRow, out int gSide);
                double stamVal = ent.WatchedAttributes.GetDouble(LegacyAttrStamina, 1.0), satVal = ent.WatchedAttributes.GetDouble(AttrSatiety, 1.0);
                if (ent.WatchedAttributes.HasAttribute(AttrStamina)) stamVal = ent.WatchedAttributes.GetDouble(AttrStamina, 1.0); else ent.WatchedAttributes.SetDouble(AttrStamina, stamVal);
                if (!ent.WatchedAttributes.HasAttribute(AttrSatiety)) ent.WatchedAttributes.SetDouble(AttrSatiety, satVal);
                // as exact as it was known, unless it has eaten or rested in the meantime
                var was = teams.TryGetValue(bid, out var its) ? its.Traces.Find(l => l.EntityId == eid) : null;
                list.Add(new TraceLink
                {
                    RopeId = r.Id,
                    EntityId = eid,
                    EntityIsA = aEnt,
                    Spec = spec,
                    LastSyncedStamina = stamVal,
                    LastSyncedSatiety = satVal,
                    Stamina = was != null && was.LastSyncedStamina == stamVal ? was.Stamina : stamVal,
                    Satiety = was != null && was.LastSyncedSatiety == satVal ? was.Satiety : satVal,
                    HungerMul = was?.HungerMul ?? 1.0,
                    ToldHunger = was?.ToldHunger ?? -1,
                    LastX = was?.LastX ?? 0, LastZ = was?.LastZ ?? 0, Stood = was?.Stood ?? 0,
                    GaveWay = was?.GaveWay ?? 0,
                    GivesWay = was?.GivesWay ?? false,
                    GangRow = gRow,
                    GangSide = gSide,
                    Generation = ent.WatchedAttributes.GetInt("generation", 0)
                });
            }

            // Nobody drives the old high sled any more, so its team is let go. An old towline never cost anything and is gone, a coil stays with the wolf until somebody takes it, and the harness stays on.
            foreach (var (rope, sledIsB, animal) in letGo ?? new())
            {
                if (rope.Spec?.Kind == GanglineKind) atlas.RemoveRope(rope.Id); else atlas.TieRope(rope.Id, sledIsB, RopeEnd.Loose());
                animal.Attributes?.SetBool("atlasSimValid", false); animal.Attributes?.SetDouble("atlasPullFx", 0); animal.Attributes?.SetDouble("atlasPullFz", 0); topologyDirty = true;
            }

            void FinalizeTeam(SledTeam t, ISubGridBody body)
            {
                t.IsSled = body.Tags.ContainsKey(SledTag);
                t.HasDraft = body.Tags.ContainsKey(DraftTag);
                t.HasSeat = t.HasDraft || t.DriverUid != null;
                t.Traces.Sort((x, y) => x.GangRow != y.GangRow ? x.GangRow.CompareTo(y.GangRow) : x.GangSide.CompareTo(y.GangSide));
                t.SnowHooked = hookedBodies.Contains(body.Id);
                if (!t.SnowHooked && body.Tags.ContainsKey(SnowHookTag)) body.SetTag(SnowHookTag, null);
                if (t.IsSled) Drove(t, body);          // somebody has the bar and hitches only then
                else if (t.DriverUid != null && t.Traces.Count > 0 && body.Tags.GetValueOrDefault(DraftLastDriverTag) != t.DriverUid)
                    body.SetTag(DraftLastDriverTag, t.DriverUid);
                int maxRow = -1, leadGen = 0;
                for (int i = 0; i < t.Traces.Count; i++) if (t.Traces[i].GangRow > maxRow) maxRow = t.Traces[i].GangRow;
                for (int i = 0; i < t.Traces.Count; i++)
                    if (t.Traces[i].GangRow == maxRow && t.Traces[i].Generation > leadGen) leadGen = t.Traces[i].Generation;
                t.LeadGeneration = leadGen;
                var bowFace = ReadBowFacing(body);
                bool alongX = bowFace == BlockFacing.EAST || bowFace == BlockFacing.WEST;
                var cells = body.GetBlockPositions();
                t.Rolls = t.IsSled && cells?.Any(c => body.GetBlockCode(c.X, c.Y, c.Z)?.StartsWith("sledwerks:sledbed-wheel-", StringComparison.Ordinal) == true) == true;
                if (t.IsSled)
                {
                    // a side bag sticks out by a quarter of a block, not by the whole place it takes up
                    var wide = cells?.Where(c => body.GetBlockCode(c.X, c.Y, c.Z)?.StartsWith("sledwerks:sledbag-side-", StringComparison.Ordinal) != true).ToList();
                    if (wide is { Count: > 0 }) t.HalfWidth = (wide.Max(c => alongX ? c.Z : c.X) - wide.Min(c => alongX ? c.Z : c.X) + 1) * 0.5 + (wide.Count < cells.Count ? 0.25 : 0);
                    if (wide is { Count: > 0 }) t.Long = wide.Max(c => alongX ? c.X : c.Z) - wide.Min(c => alongX ? c.X : c.Z) + 1;
                }
                else if (cells is { Count: > 0 })
                {
                    int spanX = cells.Max(c => c.X) - cells.Min(c => c.X) + 1;
                    int spanZ = cells.Max(c => c.Z) - cells.Min(c => c.Z) + 1;
                    t.HalfWidth = bowFace != null ? (alongX ? spanZ : spanX) * 0.5 : Math.Min(spanX, spanZ) * 0.5;
                    t.Long = bowFace != null ? (alongX ? spanX : spanZ) : Math.Max(spanX, spanZ);
                }
                t.WayRound = Math.Sqrt((t.Long + 0.7) * (t.Long + 0.7) + (t.HalfWidth + 0.65) * (t.HalfWidth + 0.65)) + 0.2;
                // Nobody can knot a longer one of the old towlines any more, so those get what they lack here.
                foreach (var link in t.Traces)
                    if (atlas.GetRope(link.RopeId) is { } old && old.Spec?.Kind == GanglineKind && old.Full < t.WayRound) atlas.SetRopeLength(old.Id, old.Length, t.WayRound + 0.1);
            }

            foreach (var bid in teams.Keys.ToList())
            {
                var body = atlas.GetBody(bid);
                var t = teams[bid];
                if (body == null || !BodyManagedByUs(body, 0, whoPulls))
                {
                    if (t.DriverUid != null) ReleaseHandlebar(t, null);
                    ClearTeamSimState(t);
                    teams.Remove(bid);
                    continue;
                }
                t.Traces.Clear();
                if (rebuildBuf.TryGetValue(bid, out var links)) t.Traces.AddRange(links);
                FinalizeTeam(t, body);
                if (!t.IsSled && t.Traces.Count == 0 && !t.HasSeat && !t.SnowHooked)
                {
                    ClearTeamSimState(t);
                    teams.Remove(bid);
                }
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
            // Restore team state for 0-wolf snow-hooked sleds across server restart too.
            foreach (var bid in hookedBodies)
            {
                if (teams.ContainsKey(bid)) continue;
                var body = atlas.GetBody(bid);
                if (body == null || !body.Tags.ContainsKey(SledTag)) continue;
                if (!body.Tags.ContainsKey(TeamOwnerTag)) body.SetTag(TeamOwnerTag, Us);
                var t = GetOrCreateTeam(body);
                FinalizeTeam(t, body);
            }
            // Sleds from before the claw stayed down by itself.
            seenSleds.RemoveWhere(id => atlas.GetBody(id) == null);
            foreach (var body in bodies)
            {
                if (!body.Tags.ContainsKey(SledTag)) continue;
                SyncClaimTags(body);
                if (!seenSleds.Add(body.Id) || body.Tags.TryGetValue(SledBrakeTag, out var claw) && claw == "1") continue;
                if (body.Tags.TryGetValue(TeamOwnerTag, out var owner) && owner != Us) continue;          // another mod drives it
                if (!teams.TryGetValue(body.Id, out var t)) SyncBrakeState(body, true);
                else if (t.DriverUid == null) SetBrake(t, body, true);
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

        static double HungerFactor(Entity ent, TraceLink link, double dt, double workRatio)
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
                    if (link.ToldHunger < 0) link.ToldHunger = sat;
                    if (dt > 0 && cur > max * 0.05f)
                    {
                        float nextCur = Math.Max(0f, cur - (float)(0.8 * dt));
                        ht.SetFloat("currentsaturation", nextCur);
                        double nextSat = nextCur / max;
                        if (Math.Abs(nextSat - link.ToldHunger) >= 0.02 || nextSat <= 0.051 && link.ToldHunger > 0.051)
                        {
                            link.ToldHunger = nextSat;
                            ent.WatchedAttributes.MarkPathDirty("hunger");
                        }
                    }
                }
            }
            if (sat < 0)
            {
                sat = link.Satiety;
                if (dt > 0 && sat > 0.0)
                {
                    double drain = (0.00045 + 0.00065 * GameMath.Clamp(workRatio, 0.0, 1.5)) * dt;
                    link.Satiety = sat = Math.Max(0.0, sat - drain);
                    Show(ent, AttrSatiety, ref link.Satiety, ref link.LastSyncedSatiety);
                }
            }
            return sat >= 0 && sat < 0.15 ? 0.75 : 1.0;
        }

        BagHold bags;
        /// <summary>What pulls at the bags of a sled, and what holds them.</summary>
        public IEnumerable<(BlockPos Cell, double Kg, double Pull, double Holds, int Straps)> BagsOf(Guid sled) => bags?.Look(sled) ?? Enumerable.Empty<(BlockPos, double, double, double, int)>();

        /// <summary>Whoever drives hears of it, or whoever is nearest.</summary>
        void TellDriver(Guid sled, string key, object[] args)
        {
            var who = teams.TryGetValue(sled, out var t) && t.DriverUid != null ? sapi.World.PlayerByUid(t.DriverUid) as IServerPlayer ?? t.Driver : null;
            if (who == null && atlas.GetBody(sled) is { } b && sapi.World.NearestPlayer(b.Position.X, b.Position.Y, b.Position.Z) is IServerPlayer near && near.Entity?.Pos.DistanceTo(b.Position) < 16) who = near;
            Tell(who, key, args);
        }

        void TickSlow(float dt)
        {
            if (atlas == null || sapi == null || SledModSystem.Rests(sapi)) return;
            refreshCooldown -= dt;
            if (topologyDirty || refreshCooldown <= 0 || atlas.Ropes.Count != lastRopeCount || atlas.GetAllBodies().Count != lastBodyCount)
            {
                refreshCooldown = 1.0;
                RefreshTopology();
            }
            Leading.Update(sapi, atlas.Ropes);
            bags ??= new BagHold(sapi, atlas, TellDriver, id => teams.TryGetValue(id, out var t) && t.DriverUid != null ? sapi.World.PlayerByUid(t.DriverUid) : null);
            bags.Check(atlas.GetAllBodies().Where(b => b.Tags.ContainsKey(SledTag)), atlas.Ropes);
            if (teams.Count == 0) return;

            foreach (var t in teams.Values.ToList())
            {
                var body = atlas.GetBody(t.BodyId);
                if (body == null) continue;
                if (t.Stuck && !t.ToldStuck) TellDriver(t.BodyId, "towrope-behind", new object[] { (t.WayRound + 0.05).ToString("0.#") });
                t.ToldStuck = t.Stuck;
                foreach (var link in t.Traces) if (link.Caught) LiftOver(link, body, t);
                if (t.Pace == 0 && t.Traces.Count > 0)
                {
                    bool anyRecover = false, still = body.LinearVelocity.LengthSq() < 0.09;          // while she slides out the team runs on before her
                    double minS = 1.0;
                    for (int i = 0; i < t.Traces.Count; i++)
                    {
                        var link = t.Traces[i];
                        if (sapi.World.GetEntityById(link.EntityId) is not { Alive: true } ent) continue;
                        if (ent is EntityAgent agent)
                        {
                            // At a stand WaitsInHarness keeps them in their places. Whatever still runs then is a look round or a bite, and a bite takes longer than this goes round.
                            if (!still) StopAiTasks(agent);
                            if (still) agent.Controls.WalkVector.Set(0, 0, 0);
                            agent.Controls.Forward = false;
                            agent.Controls.Backward = false;
                            agent.Controls.Left = false;
                            agent.Controls.Right = false;
                        }
                        double s = link.Stamina;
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
                        if (t.LeadGeneration < BestGeneration && t.Traces[^1].Spec.MinGeneration > 0)
                        {
                            var leadLink = t.Traces[^1];
                            if (sapi.World.GetEntityById(leadLink.EntityId) is { Alive: true } leadEnt)
                            {
                                var prey = sapi.World.GetEntitiesAround(leadEnt.Pos.XYZ, 14f, 5f, IsWildDistraction);
                                if (prey is { Length: > 0 })
                                {
                                    Entity nearest = null;
                                    double bestSq = double.MaxValue;
                                    for (int pi = 0; pi < prey.Length; pi++)
                                    {
                                        double sq = prey[pi].Pos.SquareDistanceTo(leadEnt.Pos);
                                        if (sq < bestSq) { bestSq = sq; nearest = prey[pi]; }
                                    }
                                    if (nearest != null && bestSq > 0.25)
                                    {
                                        double toPrey = Math.Atan2(nearest.Pos.Z - leadEnt.Pos.Z, nearest.Pos.X - leadEnt.Pos.X);
                                        double diff = WrapRad(toPrey - t.HeadingRad);
                                        double scale = 0.55 * (1.0 - Bred(t.LeadGeneration));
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
            bags?.Feel(body, dt);
            if (body == null || dt <= 0 || SledModSystem.Rests(api ?? sapi)) return;
            if (topologyDirty) RefreshTopology();
            if (!teams.TryGetValue(body.Id, out var team)) return;
            if (team.SignalDirty)
            {
                team.SignalDirty = false;
                SyncBrakeState(body, team.Braked);
            }
            else if (team.Braked && body.GetSignal("brake") < 0.5)
            {
                body.SetSignal("brake", 1.0);
            }
            team.FootN = 0;
            if (team.Pace == 0 && team.SteerDir == 0 && (body.IsSleeping || body.LinearVelocity.LengthSq() < 0.04))
                return;
            if (team.Traces.Count == 0) { team.LastPullN = 0; team.BlockedGap = false; return; }
            StepTeam(team, body, dt);
        }

        void EnsureHeadingInitialized(SledTeam team, ISubGridBody body)
        {
            if (team.HeadingSet) return;
            if (ReadBowFacing(body) is { } bow)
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
                sx += e.Pos.X - body.Position.X;
                sz += e.Pos.Z - body.Position.Z;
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
            bool fresh = (team.LookIn -= dt) <= 0; double sinceLook = team.SinceLook += dt; if (fresh) { team.LookIn = 0.045; team.SinceLook = 0; }

            double minTurnRadius = 2.0, needWidth = 1.2;
            int liveCount = 0;
            int maxRow = int.MinValue, frontCount = 0;
            bool stuck = false;
            // where the bow looks: in a turn the team is already heading elsewhere
            double headX = Math.Cos(team.HeadingRad), headZ = Math.Sin(team.HeadingRad);
            if (ReadBowFacing(body) is { } to && body.DirectionToWorld(new Vec3d(to.Normali.X, 0, to.Normali.Z)) is { } look && look.X * look.X + look.Z * look.Z is > 1e-4 and var len2) { double len = Math.Sqrt(len2); headX = look.X / len; headZ = look.Z / len; }
            double leadX = 0, leadY = 0, leadZ = 0; Vec3d bowKnot = null;
            for (int i = team.Traces.Count - 1; i >= 0; i--)
            {
                var link = team.Traces[i];
                var r = atlas.GetRope(link.RopeId);
                var ent = sapi.World.GetEntityById(link.EntityId);
                if (r == null || ent == null || !ent.Alive || fresh && !ent.WatchedAttributes.GetBool(AttrHarnessed)
                    || (link.EntityIsA ? (r.A.Tie != RopeTie.Entity || r.A.EntityId != link.EntityId || r.B.Tie != RopeTie.Body || r.B.BodyId != body.Id)
                                       : (r.B.Tie != RopeTie.Entity || r.B.EntityId != link.EntityId || r.A.Tie != RopeTie.Body || r.A.BodyId != body.Id)))
                {
                    sapi.Logger.Debug("[SledWerks] {0} left the team at {1:0.0} blocks/s: {2}", ent?.Code, Math.Sqrt(body.LinearVelocity.X * body.LinearVelocity.X + body.LinearVelocity.Z * body.LinearVelocity.Z),
                        r == null ? "its rope is gone" : ent == null ? "it is not loaded" : !ent.Alive ? "it died" : r.A.Tie == RopeTie.Loose || r.B.Tie == RopeTie.Loose ? $"its rope came off or broke, {r.Spec?.Kind} bears {r.EffectiveBreaks:0} N" : "it is out of its harness or tied elsewhere");
                    team.Traces.RemoveAt(i);
                    continue;
                }
                // Behind the stern on a rope too short to get round: pulled against the sled it would only be an anchor, so the others stop.
                if (team.IsSled && link.GangRow >= 0 && r.Full < team.WayRound)
                {
                    var knot = body.LocalToWorld((link.EntityIsA ? r.B : r.A).At); double ox = ent.Pos.X - knot.X, oz = ent.Pos.Z - knot.Z;
                    if (ox * headX + oz * headZ < 0.3 - team.Long && Math.Abs(oz * headX - ox * headZ) < team.HalfWidth + 0.4) stuck = true;
                }
                bowKnot ??= body.LocalToWorld((link.EntityIsA ? r.B : r.A).At);
                if (link.Spec.TurnRadius > minTurnRadius) minTurnRadius = link.Spec.TurnRadius;
                if (link.Spec.MinGapWidth > needWidth) needWidth = link.Spec.MinGapWidth;
                int effRow = team.IsSled ? link.GangRow : 0;
                if (effRow > maxRow)
                {
                    maxRow = effRow;
                    leadX = ent.Pos.X; leadY = ent.Pos.Y; leadZ = ent.Pos.Z;
                    frontCount = 1;
                }
                else if (effRow == maxRow)
                {
                    leadX += ent.Pos.X; leadY += ent.Pos.Y; leadZ += ent.Pos.Z;
                    frontCount++;
                }
                liveCount++;
            }
            team.Stuck = stuck;
            if (liveCount == 0) { team.LastPullN = 0; team.BlockedGap = false; return; }
            leadX /= Math.Max(1, frontCount); leadY /= Math.Max(1, frontCount); leadZ /= Math.Max(1, frontCount);
            if (liveCount >= 2) needWidth = Math.Max(needWidth, 2.0);
            needWidth = Math.Max(needWidth, team.HalfWidth * 2);          // the vehicle has to get through as well, with what hangs on its sides
            if (!team.IsSled && (team.HasSeat || team.HasDraft))
            {
                double bodyWidth = Math.Min(3.6, Math.Max(1.0, body.BoundingRadius * 1.1));
                needWidth = Math.Max(needWidth, bodyWidth);
            }

            double horizSpeed = Math.Sqrt(body.LinearVelocity.X * body.LinearVelocity.X + body.LinearVelocity.Z * body.LinearVelocity.Z);
            var ba = sapi.World.BlockAccessor;

            bool Tight(double heading) => IsPathTooNarrow(ba, leadX, leadY, leadZ, heading, needWidth);
            bool seen = false;          // the way they go from here on, already looked at while they were steered
            team.BlockedGap = false;
            bool leadBred = team.Traces.Count > 0 && team.Traces[^1].Spec.MinGeneration > 0;
            double obey = leadBred ? 0.74 + 0.26 * Bred(team.LeadGeneration) : 1.0;
            // Longer multi-pair ganglines sweep wider arcs so the team never snaps 90 deg and jackknifes the runners
            double effTurnRadius = Math.Max(minTurnRadius, 2.0 + 0.55 * liveCount);
            if (team.SteerDir != 0 && !team.Braked)
            {
                double vTurn = GameMath.Clamp(horizSpeed, 0.9, 4.8);
                double maxOmega = (vTurn / Math.Max(1.8, effTurnRadius)) * obey;
                // The leaders have the longest way round. The heading waits for them, else they end up beside the sled in a long turn.
                double lag = -team.SteerDir * WrapRad(team.HeadingRad - Math.Atan2(leadZ - bowKnot.Z, leadX - bowKnot.X));
                if (horizSpeed > 1.0) maxOmega *= GameMath.Clamp((1.2 - lag) / 0.5, 0.0, 1.0);          // standing before a wall they do not move, and there she has to come right round
                double cand = WrapRad(team.HeadingRad - team.SteerDir * maxOmega * dt);
                if (fresh)
                {
                    bool there = Tight(cand);
                    team.Narrow = there && Tight(team.HeadingRad);
                    team.NarrowThere = there && !team.Narrow;
                    seen = true;
                }
                if (team.NarrowThere) team.BlockedGap = true; else team.HeadingRad = cand;
            }
            else if (team.Pace > 0 && !team.Braked && Math.Abs(team.DistractRad) > 0.01)
            {
                double cand = WrapRad(team.HeadingRad + GameMath.Clamp(team.DistractRad, -0.35, 0.35) * dt);
                if (fresh) team.NarrowThere = Tight(cand);
                if (!team.NarrowThere) team.HeadingRad = cand;
            }

            int effPace = team.Braked || stuck ? 0 : team.Pace;
            bool waiting = stuck && !team.Braked && team.Pace > 0;          // told to go, and one of them has to come round first
            // Met at speed, the gap counts until she stands or is steered clear of it. Or the leaders run through while she slides on, and then pull her into the posts.
            if (effPace <= 0) team.Narrow = false; else if (fresh && !seen) team.Narrow = Tight(team.HeadingRad);
            bool narrow = effPace > 0 && (team.Narrow || team.GapHeld && team.SteerDir == 0 && body.LinearVelocity.LengthSq() > 0.09);
            team.GapHeld = narrow;
            if (narrow)
            {
                team.BlockedGap = true;
                effPace = 0;
            }

            // Musher runner-carving & rockered bow alignment applies to sleds; carts/ships use wheel contacts and a downhill pole.
            bool slides = team.IsSled && effPace == 0 && body.LinearVelocity.X * Math.Cos(team.HeadingRad) + body.LinearVelocity.Z * Math.Sin(team.HeadingRad) > 0.3;
            if (team.IsSled && (effPace > 0 || slides) && !team.Braked && body.OnGround && body.Tags.TryGetValue(SledBowTag, out var bowCode) && BlockFacing.FromCode(bowCode) is { } bowFace)
            {
                var bowW = body.DirectionToWorld(new Vec3d(bowFace.Normali.X, 0, bowFace.Normali.Z));
                if (bowW.X * bowW.X + bowW.Z * bowW.Z > 1e-4)
                {
                    double bowRad = Math.Atan2(bowW.Z, bowW.X);
                    double yawErr = WrapRad(team.HeadingRad - bowRad);
                    if (Math.Abs(yawErr) > 0.015 || Math.Abs(body.AngularVelocity.Y) > 0.05)
                    {
                        double latMuEst = team.Rolls ? OnIce(team, body) ? 0.35 : 0.70 : OnIce(team, body) ? 0.16 : 0.85;          // what Atlas Core gives wheels and runners to the side
                        double carveScale = GameMath.Clamp(0.55 + horizSpeed * 0.22, 0.55, 1.5);
                        // Right-handed Y-up: increasing bowRad (East -> South) requires negative omegaY.
                        double wantOmegaY = Math.Abs(yawErr) > 0.015 ? -GameMath.Clamp(yawErr * 3.2 * carveScale, -1.6, 1.6) : 0.0;
                        double omegaErr = wantOmegaY - body.AngularVelocity.Y;
                        // Smooth quadratic-like turn ramp clears residual 1-4 deg crabbing without straightaway jitter.
                        double turnGate = Math.Abs(yawErr) > 0.015 ? Math.Min(1.0, (Math.Abs(yawErr) - 0.015) * 8.0) : 0.0;
                        double resistTorque = latMuEst * body.Mass * 9.81 * Math.Max(0.8, body.BoundingRadius * 0.72);
                        double ff = turnGate > 0 && Math.Abs(omegaErr) > 0.02 ? Math.Sign(omegaErr) * resistTorque * turnGate * Math.Min(1.0, Math.Abs(omegaErr) * 3.5) : 0.0;
                        double pd = Math.Max(40.0, body.Inertia.Y) * GameMath.Clamp(omegaErr * 10.0, -10.0, 10.0);
                        body.AddTorque(new Vec3d(0, ff + pd, 0));
                    }
                }
            }

            double dirX = Math.Cos(team.HeadingRad), dirZ = Math.Sin(team.HeadingRad);
            double perpX = -dirZ, perpZ = dirX;
            double vBodyAlong = body.LinearVelocity.X * dirX + body.LinearVelocity.Z * dirZ;
            double totalPullN = 0, minStam = 1.0;
            bool hasPole = HasDownhillPole(team.IsSled, team.HasDraft, team.DriverUid != null, team.Braked);
            if (team.IsSled) DragFoot(team, body, team.LiningOut ? Math.Min(effPace, 1) : effPace, vBodyAlong, dirX, dirZ, dt);          // while one of them has to get past, whoever drives holds her back
            bool anyRecover = false, lining = false;
            int liveIdx = 0;

            for (int idx = 0; idx < team.Traces.Count; idx++)
            {
                var link = team.Traces[idx];
                var r = atlas.GetRope(link.RopeId);
                var ent = sapi.World.GetEntityById(link.EntityId);
                if (r == null || ent == null || !ent.Alive) continue;
                int curIdx = liveIdx++;
                var spec = link.Spec;
                var bodyEnd = link.EntityIsA ? r.B : r.A;
                var pBody = body.LocalToWorld(bodyEnd.At);
                double animX = ent.Pos.X, animY = ent.Pos.Y, animZ = ent.Pos.Z;
                double pAnimY = animY + spec.HitchY;

                var agent = ent as EntityAgent;
                if (agent != null)
                {
                    if (fresh && (effPace > 0 || waiting || horizSpeed > 0.3)) StopAiTasks(agent);
                    agent.Controls.Forward = false;
                    agent.Controls.Backward = false;
                    agent.Controls.Left = false;
                    agent.Controls.Right = false;
                    if (effPace == 0) agent.Controls.WalkVector.Set(0, 0, 0);
                }

                double dxH = animX - pBody.X, dyH = pAnimY - pBody.Y, dzH = animZ - pBody.Z;
                double dist = Math.Sqrt(dxH * dxH + dyH * dyH + dzH * dzH);
                double hDist = Math.Sqrt(dxH * dxH + dzH * dzH);
                // The game moves an animal once in a tick, the sled goes on in steps in between. So the rope is longest right after the animal has moved, and that is the moment that counts for a rope that is to hang.
                link.Stood = animX == link.LastX && animZ == link.LastZ ? link.Stood + dt : 0.0; link.LastX = animX; link.LastZ = animZ;
                double since = link.Stood < 0.3 ? Math.Max(0.0, vBodyAlong) * link.Stood : 0.0;
                bool grounded = ent.OnGround && !ent.Swimming;
                // Downhill holding pole (#9): applies on carts (horizonshulls.draft), driven vehicles, or braked non-sleds; never on sleds or bare boulders.
                if (hasPole && grounded && hDist > 0.25)
                {
                    double ux = dxH / hDist, uz = dzH / hDist;
                    double animVx = ent.Pos.Motion.X * 60.0, animVz = ent.Pos.Motion.Z * 60.0;
                    double closing = (body.LinearVelocity.X - animVx) * ux + (body.LinearVelocity.Z - animVz) * uz;
                    double braceN = ComputePoleBraceN(hasPole, grounded, team.Braked, hDist, dist, r.Length, pBody.Y, pAnimY, closing, body.Mass, spec.SustainedPullN, spec.BurstPullN);
                    if (braceN > 0) body.AddForce(new Vec3d(-ux * braceN, 0, -uz * braceN));
                }
                double stam = link.Stamina;
                double ropeN = Math.Max(r.Tension, ent.WatchedAttributes.GetDouble("atlasTetherN", 0.0));
                totalPullN += ropeN;

                // The others stand and wait, but not the one they wait for: a step to the side is often all it takes, and standing there it would never get away. A rope that does not even reach round the corner of the stern would only make it tug at the sled: then it stands as well, and the driver has been told.
                bool round = waiting && link.GangRow >= 0 && r.Full > Math.Sqrt(team.Long * team.Long + team.HalfWidth * team.HalfWidth) + 0.25 && Math.Max(dxH * dirX + dzH * dirZ, dxH * headX + dzH * headZ) + since < Math.Min(1.0, Math.Min(RowLength(link.GangRow), r.Full) * 0.4);
                if ((effPace == 0 && !slides && !round) || !grounded)
                {
                    if (effPace == 0 && !slides)
                    {
                        double damp = Math.Max(0.0, 1.0 - 10.0 * dt);
                        ent.Pos.Motion.X *= damp;
                        ent.Pos.Motion.Z *= damp;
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
                if (fresh) link.HungerMul = HungerFactor(ent, link, sinceLook, ropeN / Math.Max(1.0, spec.SustainedPullN));
                double hungerMul = link.HungerMul;
                double vigour = spec.MinGeneration > 0 ? Vigour(link.Generation) : 1.0;
                double maxPullN = (spec.SustainedPullN + (spec.BurstPullN - spec.SustainedPullN) * burstShare) * hungerMul * vigour;
                if (stam < 0.20) targetSpeed *= 0.60 + 0.40 * (stam / 0.20);
                targetSpeed *= hungerMul;
                bool outrun = vBodyAlong > targetSpeed + 0.05;

                float faceYaw = (float)Math.Atan2(dirX, dirZ);
                ent.Pos.Yaw = faceYaw;

                bool staggered = team.IsSled && link.GangRow >= 0;
                double pairOffset = Math.Max(0.72, spec.MinGapWidth * 0.55);
                double abreastStep = Math.Max(1.35, spec.MinGapWidth * 0.85);
                double laneOffset = staggered ? link.GangSide * pairOffset : (liveCount >= 2 ? (curIdx - (liveCount - 1) * 0.5) * abreastStep : 0.0);
                bool overtakes = false;
                // Behind one that belongs behind it, it swings out and overtakes. Else it would trot after that one for good, and its rope would never be tight.
                if (staggered && link.GangRow > 0 && dxH * dirX + dzH * dirZ < Math.Min(RowLength(link.GangRow), r.Full) - 1.2)
                    foreach (var o in team.Traces)
                    {
                        if (o.GangSide != link.GangSide || o.GangRow >= link.GangRow || sapi.World.GetEntityById(o.EntityId) is not { } mate) continue;
                        double before = (mate.Pos.X - animX) * dirX + (mate.Pos.Z - animZ) * dirZ;
                        if (before > -1.0 && before < 2.4) { laneOffset = link.GangSide * 1.9; overtakes = true; break; }
                    }
                double refX = staggered ? pBody.X : body.Position.X;
                double refZ = staggered ? pBody.Z : body.Position.Z;
                double curLat = (animX - refX) * perpX + (animZ - refZ) * perpZ;
                double swing = staggered && team.SteerDir != 0 && vBodyAlong > 1.0 ? 1.8 + Math.Min(1.8, Math.Max(0, link.GangRow) * 0.6) : 1.8;          // in a turn those in front have the longer way round
                double latV = GameMath.Clamp((laneOffset - curLat) * (staggered ? 2.2 : 1.4), -swing, swing);

                gapProbe.Set((int)Math.Floor(animX), Math.Max(1, (int)Math.Floor(animY - 0.1)), (int)Math.Floor(animZ));
                double surfWalk = GameMath.Clamp(ba.GetBlock(gapProbe)?.WalkSpeedMultiplier ?? 1.0, 0.5, 2.0);
                double gaitDiv = 135.0 * surfWalk;
                // Runs beside or before the sled at a speed of its own. "push" is how hard it may speed up while its rope is tight: more than an animal can pull and it would drag her along, faster and faster.
                // One that is not to pull at all gives way until the rope hangs again.
                void RunFree(double along, double side, double push)
                {
                    double now = (ent.Pos.Motion.X * dirX + ent.Pos.Motion.Z * dirZ) * 60.0; bool tight = dxH * dirX + dzH * dirZ > 0 && dist + since > r.Length - 0.03 || link.Caught; if (tight && push <= 0) along = Math.Max(0.0, Math.Min(along, vBodyAlong - 0.5));
                    double vx = dirX * along + perpX * side, vz = dirZ * along + perpZ * side, ease = Math.Min(1.0, 10.0 * dt);
                    double gain = (along - now) * ease, held = Math.Max(0.0, gain - (tight ? push / spec.MassKg : 9.81) * dt) / 60.0;
                    agent?.Controls.WalkVector.Set(vx / gaitDiv, 0, vz / gaitDiv);
                    ent.Pos.Motion.X += (vx / 60.0 - ent.Pos.Motion.X) * ease - dirX * held;
                    ent.Pos.Motion.Z += (vz / 60.0 - ent.Pos.Motion.Z) * ease - dirZ * held;
                    ent.Attributes?.SetDouble("atlasPullFx", 0);
                    ent.Attributes?.SetDouble("atlasPullFz", 0);
                    ent.Attributes?.SetBool("atlasSimValid", false);
                }

                // A tight rope with plenty of it out runs round something. Does it go farther back than the animal, then that is the bar or the load of the sled.
                link.Caught = false;
                if (team.IsSled && link.GangRow >= 0 && r.Tension > 60 && dist < r.Length - 0.4 && r.Guides.Count == 0)
                {
                    double back = dxH * dirX + dzH * dirZ;
                    for (int k = 1; k < 8 && !link.Caught; k++) { var q = r.PointAt(r.Length * k / 8); double bx = (q.X - pBody.X) * dirX + (q.Z - pBody.Z) * dirZ; link.Caught = bx < Math.Min(back, 0.0) - 0.5; }
                }
                // Running with nothing to pull: at full pace it costs breath all the same, slower it gets some back.
                void Breathe()
                {
                    if (effPace >= 3) WriteStamina(ent, link, stam = Math.Max(0.0, stam - 0.18 / Math.Max(5.0, spec.StaminaSec) * dt));
                    else if (stam < 1.0) WriteStamina(ent, link, stam = Math.Min(1.0, stam + 0.25 * dt / Math.Max(5.0, spec.RecoverySec)));
                    if (stam < 0.999) anyRecover = true;
                    if (stam < minStam) minStam = stam;
                }
                // Before a team can pull it has to stand in front of the sled. One that is still beside or behind it runs past, on a rope let out as far as that takes, and the others wait for it.
                if (team.IsSled && link.GangRow >= 0)
                {
                    double ahead = dxH * dirX + dzH * dirZ + since, place = Math.Min(RowLength(link.GangRow), r.Full);
                    if (Math.Max(ahead, dxH * headX + dzH * headZ + since) < Math.Min(1.0, place * 0.4))
                    {
                        lining = true; link.GaveWay = 0; link.GivesWay = false;
                        if (dist > r.Length - 0.3 && r.Full > r.Length + 0.05) hands?.DrawIn(r.Id, Math.Min(r.Full, dist + 0.8));
                        // past the sled on the side where it is, whatever its place: the other way round there is the sled in between
                        double clear = team.HalfWidth + 0.65, by = Math.Abs(curLat) > 0.3 ? Math.Sign(curLat) : link.GangSide, passLat = GameMath.Clamp((by * clear - curLat) * 3.0, -2.2, 2.2);
                        double passV = Math.Min(spec.CanterSpeed * 1.4, Math.Max(0.0, vBodyAlong)) + (Math.Abs(curLat) > clear - 0.3 || ahead > 0.3 ? 2.4 : 0.2);
                        RunFree(passV, passLat, slides || outrun ? 0.0 : maxPullN);
                        Breathe();
                        continue;
                    }
                    if (r.Length > place + 0.05 && dist + since < r.Length - 0.1 && (r.Spec?.Kind != GanglineKind || r.Length > place + 1.45)) hands?.DrawIn(r.Id, Math.Max(place, dist + since + 0.05));
                    // A rope that was lifted over the bar is let out again as far as its place needs.
                    if (r.Length < place - 0.05 && dist + since > r.Length - 0.4) hands?.DrawIn(r.Id, Math.Min(place, r.Length + 0.8));
                    // They wait for the one that has to get past, but not right before a sled that comes on behind them: then they keep their places and let the ropes hang.
                    if (team.LiningOut) targetSpeed = Math.Min(targetSpeed, vBodyAlong > 0.8 ? vBodyAlong + GameMath.Clamp(place - 0.6 - ahead, 0.0, 1.5) : 0.8);
                    // One that comes round the sled is past its place before its rope is in, and a tight rope does not come in. So it gives way until no more than a tenth of a block is too much. A whole block takes two seconds. If the rope is caught somewhere that ends after three, and it pulls at the length it has.
                    // Only under way: before a sled that stands nobody gives way, or it would stand for good. From 2.5 blocks a second on she coasts for those two seconds, even when nobody else pulls.
                    if (r.Length <= place + 0.1) { link.GaveWay = 0; link.GivesWay = false; }
                    else if (link.GivesWay = !team.LiningOut && !slides && !outrun && r.Spec?.Kind != GanglineKind && ahead > place - 0.3 && link.GaveWay < 3.0 && vBodyAlong > (link.GivesWay ? 0.8 : 2.5))
                    {
                        link.GaveWay += dt;
                        RunFree(Math.Max(0.0, vBodyAlong - 0.8), latV, 0.0);
                        Breathe();
                        continue;
                    }
                }
                // One that is far behind its place catches up, also at full speed: its rope hangs, so it has nothing to pull.
                double missing = team.IsSled && link.GangRow >= 0 && dist + since < r.Length - 0.5 ? Math.Min(RowLength(link.GangRow), r.Length) - (dxH * dirX + dzH * dirZ + since) : 0.0;          // on a slope a tight rope reaches less far ahead
                if (overtakes || missing > 0.8 && !slides && !outrun)
                {
                    RunFree(Math.Min(spec.CanterSpeed * 1.4, Math.Max(0.0, vBodyAlong)) + (overtakes ? 2.0 : Math.Min(2.0, missing * 1.5)), latV, slides || outrun ? 0.0 : maxPullN);
                    Breathe();
                    continue;
                }
                // Told to halt or to go slower, or tired: no team stops dead in front of a sled that still slides. It runs on before it, on a slack rope, and slows down as the sled does.
                if (slides || outrun)
                {
                    // Ropes that hang low hardly pull, and there is room for one tick that is longer than the last.
                    double ahead = dxH * dirX + dzH * dirZ + since, keep = Math.Max(1.0, (staggered ? Math.Min(RowLength(link.GangRow), r.Full) : r.Length) - 0.6);
                    RunFree(Math.Max(0.0, vBodyAlong + GameMath.Clamp((keep - ahead) * 3.0, -3.0, 3.0)), latV, 0.0);
                    Breathe();
                    continue;
                }

                double vAnimX = ent.Pos.Motion.X * 60.0, vAnimZ = ent.Pos.Motion.Z * 60.0;
                double slackLeft = r.Length - dist;
                if (slackLeft > 0.05 && ropeN < 20.0)
                {
                    double closing = GameMath.Clamp(slackLeft * 1.5, 0.30, 1.2);
                    double takeupSpeed = Math.Min(targetSpeed, Math.Max(0.0, vBodyAlong) + closing);
                    double wantVx = dirX * takeupSpeed + perpX * latV;
                    double wantVz = dirZ * takeupSpeed + perpZ * latV;
                    if (agent != null) agent.Controls.WalkVector.Set(wantVx / gaitDiv, 0, wantVz / gaitDiv);
                    double blend = Math.Min(1.0, 10.0 * dt);
                    ent.Pos.Motion.X = (vAnimX + (wantVx - vAnimX) * blend) / 60.0;
                    ent.Pos.Motion.Z = (vAnimZ + (wantVz - vAnimZ) * blend) / 60.0;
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
                    double stretchAllow = Math.Max(0.08, r.Length * 0.035);
                    if (vCurAlong > targetSpeed)
                    {
                        double trim = vCurAlong - targetSpeed;
                        vAnimX -= dirX * trim;
                        vAnimZ -= dirZ * trim;
                        vCurAlong = targetSpeed;
                    }
                    else if (over > stretchAllow && vCurAlong > Math.Max(0.0, vBodyAlong))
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
                    ent.Pos.Motion.X = vAnimX / 60.0;
                    ent.Pos.Motion.Z = vAnimZ / 60.0;

                    double stretchFactor = over > stretchAllow ? GameMath.Clamp(1.0 - (over - stretchAllow) / 0.10, 0.0, 1.0) : 1.0;
                    double wantWalk = Math.Min(targetSpeed, Math.Max(vCurAlong, Math.Max(0.0, vBodyAlong) + 1.8));
                    double walkAlong = wantWalk > 0.02 ? wantWalk * stretchFactor : 0.0;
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
                        double drain = (0.35 + 0.65 * Math.Min(1.5, overload)) / Math.Max(5.0, spec.StaminaSec * vigour);
                        stam = Math.Max(0.0, stam - drain * dt);
                        WriteStamina(ent, link, stam);
                        anyRecover = true;
                    }
                    else if (effPace >= 3)
                    {
                        stam = Math.Max(0.0, stam - 0.18 / Math.Max(5.0, spec.StaminaSec) * dt);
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
            team.LiningOut = lining;
            team.LastPullN = totalPullN;
            team.MinStamina = minStam;
            team.NeedsRecovery = anyRecover;
        }

        /// <summary>A rope that is caught on the bar or the load is lifted over it, and then runs from the bow to the animal on the side where that is.</summary>
        void LiftOver(TraceLink link, ISubGridBody body, SledTeam team)
        {
            link.Caught = false;
            if (atlas.GetRope(link.RopeId) is not { } r || sapi.World.GetEntityById(link.EntityId) is not { Alive: true } ent) return;
            var bodyEnd = link.EntityIsA ? r.B : r.A; var animalEnd = link.EntityIsA ? r.A : r.B; var knot = body.LocalToWorld(bodyEnd.At); var neck = ent.Pos.XYZ.Add(0, link.Spec.HitchY, 0);
            double dirX = Math.Cos(team.HeadingRad), dirZ = Math.Sin(team.HeadingRad), back = (neck.X - knot.X) * dirX + (neck.Z - knot.Z) * dirZ, lat = (neck.Z - knot.Z) * dirX - (neck.X - knot.X) * dirZ;
            var way = new List<Vec3d> { knot };
            // beside or behind the bow it goes round the corner of the sled first
            if (back < 0) { double side = (lat < 0 ? -1 : 1) * Math.Min(Math.Abs(lat), team.HalfWidth + 0.3); way.Add(new Vec3d(knot.X + dirX * 0.3 - dirZ * side, knot.Y, knot.Z + dirZ * 0.3 + dirX * side)); }
            way.Add(neck); double length = 0.5; for (int i = 1; i < way.Count; i++) length += way[i].DistanceTo(way[i - 1]);
            if (link.EntityIsA) way.Reverse();
            var laid = atlas.AddRope(r.Spec, r.A, r.B, Math.Min(length, r.Full), r.Full, way); if (laid == null) return;
            laid.Note = r.Note; atlas.RemoveRope(r.Id); link.RopeId = laid.Id;
        }

        /// <summary>
        /// Whoever drives and wants to go slower than the sled does drags a foot: half of 80 kg on snow, next to nothing on ice. From a run an empty narrow sled stands after some ten blocks, one of 460 kg after thirty to forty. In a hurry there is the claw.
        /// </summary>
        void DragFoot(SledTeam team, ISubGridBody body, int pace, double along, double dirX, double dirZ, double dt)
        {
            if (team.DriverUid == null || team.Braked || !body.OnGround || team.Traces.Count == 0) return;
            var kind = team.Traces[^1].Spec; double over = pace == 0 ? along : along - (pace == 1 ? kind.WalkSpeed : pace == 2 ? kind.TrotSpeed : kind.CanterSpeed) - 0.2; if (over <= 0) return;
            double grip = OnIce(team, body) ? 0.1 : 0.5, n = 80 * 9.81 * grip * Math.Min(1.0, over / (pace == 0 ? 0.1 : 0.5)) * body.Mass / (body.Mass + 80);          // the foot stops the one who drives as well, and Atlas Core moves the sled alone
            n = Math.Min(n, body.Mass * along / dt * 0.5);
            team.FootN = n; body.AddForce(new Vec3d(-dirX * n, 0, -dirZ * n));
        }

        /// <summary>What the runners stand on.</summary>
        bool OnIce(SledTeam team, ISubGridBody body)
        {
            if (team.RunnerMinYVer != body.BlocksVersion) { team.RunnerMinY = SledModSystem.MinLocalY(body); team.RunnerMinYVer = body.BlocksVersion; }
            var com = body.LocalCenterOfMass; var at = body.LocalToWorld(new Vec3d(com.X, team.RunnerMinY, com.Z));
            gapProbe.Set((int)Math.Floor(at.X), Math.Max(1, (int)Math.Floor(at.Y - 0.15)), (int)Math.Floor(at.Z));
            return sapi.World.BlockAccessor.GetBlock(gapProbe, BlockLayersAccess.MostSolid)?.BlockMaterial == EnumBlockMaterial.Ice;
        }

        public static void WriteStamina(Entity ent, TraceLink link, double stam)
        {
            if (stam >= 0.999 && stam > link.Stamina) stam = 1.0;
            link.Stamina = stam; Show(ent, AttrStamina, ref link.Stamina, ref link.LastSyncedStamina);
        }

        /// <summary>Writes a value into the animal, in steps of two percent and when it comes to either end. Has somebody else written there since, because it was fed for example, then that counts.</summary>
        static void Show(Entity ent, string key, ref double value, ref double told)
        {
            if (Math.Abs(value - told) < 0.02 && value >= 0.999 == told >= 0.999 && value <= 0.001 == told <= 0.001) return;
            double there = ent.WatchedAttributes.GetDouble(key, told); if (there != told) { value = told = there; return; }
            told = value; ent.WatchedAttributes.SetDouble(key, value);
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
            if (b.BlockMaterial == EnumBlockMaterial.Snow && b.Code?.Path?.StartsWith("snowlayer-", StringComparison.Ordinal) == true) return false;
            var boxes = b.GetCollisionBoxes(ba, gapProbe);
            if (boxes == null || boxes.Length == 0) return false;
            double relY = wy - by;
            for (int i = 0; i < boxes.Length; i++)
            {
                var box = boxes[i];
                if (box != null && box.Y2 > relY && box.Y1 < relY + 0.35) return true;
            }
            return false;
        }
    }
}
