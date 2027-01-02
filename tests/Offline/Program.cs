using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AtlasCore.Api;
using SledWerks;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace OfflineTests
{
    public class MockProxy : DispatchProxy
    {
        public readonly Dictionary<string, System.Func<object[], object>> Handlers = new();

        public static (T Proxy, MockProxy Control) Create<T>() where T : class
        {
            var proxy = DispatchProxy.Create<T, MockProxy>();
            return (proxy, (MockProxy)(object)proxy);
        }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            args ??= Array.Empty<object>();
            if (Handlers.TryGetValue(targetMethod.Name, out var h)) return h(args);
            if (targetMethod.Name.StartsWith("get_", StringComparison.Ordinal)
                && Handlers.TryGetValue(targetMethod.Name.Substring(4), out h))
                return h(args);
            return targetMethod.ReturnType == typeof(void) || !targetMethod.ReturnType.IsValueType
                ? null
                : Activator.CreateInstance(targetMethod.ReturnType);
        }
    }

    sealed class CountingSyncedTree : SyncedTreeAttribute
    {
        public int SetDoubleCalls;
        public override void SetDouble(string key, double value)
        {
            SetDoubleCalls++;
            base.SetDouble(key, value);
        }
    }

    sealed class FakeAnimal : EntityAgent
    {
        static readonly ICoreAPI StubApi = MakeStubApi();
        static readonly IWorldAccessor StubWorld = MakeStubWorld();
        static ICoreAPI MakeStubApi()
        {
            var (api, ctl) = MockProxy.Create<ICoreAPI>();
            ctl.Handlers["Side"] = _ => EnumAppSide.Server;
            return api;
        }
        static IWorldAccessor MakeStubWorld()
        {
            var (w, ctl) = MockProxy.Create<IWorldAccessor>();
            ctl.Handlers["Side"] = _ => EnumAppSide.Server;
            return w;
        }

        public CountingSyncedTree Tree { get; }
        public FakeAnimal(long id, string code, Vec3d pos, int gen = 0, bool harnessed = false, string draftId = "", string ownerUid = "", string harnessItem = "sledwerks:sledharness", string groups = "")
        {
            EntityId = id;
            Code = new AssetLocation(code);
            Alive = true;
            OnGround = true;
            Api = StubApi;
            World = StubWorld;
            var srvProps = new EntityServerProperties(Array.Empty<JsonObject>(), new Dictionary<string, JsonObject>()) { Behaviors = new List<EntityBehavior>() };
            var cliProps = new EntityClientProperties(Array.Empty<JsonObject>(), new Dictionary<string, JsonObject>()) { Behaviors = new List<EntityBehavior>() };
            Properties = new EntityProperties { Server = srvProps, Client = cliProps };
            Pos.SetPos(pos.X, pos.Y, pos.Z);
            Tree = new CountingSyncedTree();
            if (gen > 0) Tree.SetInt("generation", gen);
            if (harnessed)
            {
                Tree.SetBool(SledTeamSystem.AttrHarnessed, true);
                if (!string.IsNullOrEmpty(draftId)) Tree.SetString(SledTeamSystem.AttrDraftId, draftId);
                Tree.SetDouble(SledTeamSystem.AttrStamina, 1.0);
                Tree.SetDouble(SledTeamSystem.AttrSatiety, 1.0);
                Tree.SetString(SledTeamSystem.AttrHarnessItem, harnessItem);
                if (!string.IsNullOrEmpty(ownerUid)) Tree.SetString(SledTeamSystem.AttrOwner, ownerUid);
                if (!string.IsNullOrEmpty(groups)) Tree.SetString("atlasHarnessGroups", groups);
            }
            Tree.SetDoubleCalls = 0;
            WatchedAttributes = Tree;
            Attributes = new SyncedTreeAttribute();
        }
    }

    sealed class FakeBody
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Name;
        public Vec3d Position;
        public Vec3d Velocity = new(0, 0, 0);
        public Vec3d AngularVelocity = new(0, 0, 0);
        public Vec3d Inertia = new(100, 100, 100);
        public double Mass = 600;
        public double BoundingRadius = 2.0;
        public bool OnGround = true;
        public bool IsSleeping = false;
        public long BlocksVersion = 1;
        public readonly Dictionary<string, string> Tags = new();
        public readonly Dictionary<string, double> Signals = new();
        public readonly Dictionary<(int, int, int), string> Blocks = new();
        public readonly ISubGridBody Proxy;

        public FakeBody(string name, Vec3d pos, Dictionary<string, string> tags = null)
        {
            Name = name;
            Position = pos;
            if (tags != null) foreach (var kv in tags) Tags[kv.Key] = kv.Value;
            Blocks[(0, 0, 0)] = "game:planks-oak-ud";
            var (p, ctl) = MockProxy.Create<ISubGridBody>();
            ctl.Handlers["Id"] = _ => Id;
            ctl.Handlers["Name"] = _ => Name;
            ctl.Handlers["Position"] = _ => Position;
            ctl.Handlers["LinearVelocity"] = _ => Velocity;
            ctl.Handlers["AngularVelocity"] = _ => AngularVelocity;
            ctl.Handlers["Inertia"] = _ => Inertia;
            ctl.Handlers["Mass"] = _ => Mass;
            ctl.Handlers["BoundingRadius"] = _ => BoundingRadius;
            ctl.Handlers["OnGround"] = _ => OnGround;
            ctl.Handlers["IsSleeping"] = _ => IsSleeping;
            ctl.Handlers["BlocksVersion"] = _ => BlocksVersion;
            ctl.Handlers["AddForce"] = _ => null;
            ctl.Handlers["AddTorque"] = _ => null;
            ctl.Handlers["Tags"] = _ => (IReadOnlyDictionary<string, string>)Tags;
            ctl.Handlers["SetTag"] = a =>
            {
                string k = (string)a[0], v = (string)a[1];
                if (v == null) Tags.Remove(k);
                else Tags[k] = v;
                return null;
            };
            ctl.Handlers["GetSignal"] = a => Signals.TryGetValue((string)a[0], out var v) ? v : 0.0;
            ctl.Handlers["SetSignal"] = a => { Signals[(string)a[0]] = (double)a[1]; return null; };
            ctl.Handlers["GetBlockPositions"] = _ => (IReadOnlyList<BlockPos>)Blocks.Keys.Select(k => new BlockPos(k.Item1, k.Item2, k.Item3, 0)).ToList();
            ctl.Handlers["GetBlockCode"] = a => Blocks.TryGetValue(((int)a[0], (int)a[1], (int)a[2]), out var c) ? c : null;
            ctl.Handlers["LocalToWorld"] = a => { var v = (Vec3d)a[0]; return new Vec3d(Position.X + v.X, Position.Y + v.Y, Position.Z + v.Z); };
            ctl.Handlers["WorldToLocal"] = a => { var v = (Vec3d)a[0]; return new Vec3d(v.X - Position.X, v.Y - Position.Y, v.Z - Position.Z); };
            ctl.Handlers["DirectionToWorld"] = a => ((Vec3d)a[0]).Clone();
            ctl.Handlers["LocalCenterOfMass"] = _ => new Vec3d(0.5, 0.5, 0.5);
            ctl.Handlers["Wake"] = _ => null;
            Proxy = p;
        }
    }

    sealed class FakeRope
    {
        public Guid Id { get; } = Guid.NewGuid();
        public RopeSpec Spec;
        public RopeEnd A;
        public RopeEnd B;
        public double Length;
        public double Full;
        public double Tension;
        public string Note = "";
        public readonly IRope Proxy;

        public FakeRope(RopeSpec spec, RopeEnd a, RopeEnd b, double len, double full, string note = "")
        {
            Spec = spec; A = a; B = b; Length = len; Full = full; Note = note;
            var (p, ctl) = MockProxy.Create<IRope>();
            ctl.Handlers["Id"] = _ => Id;
            ctl.Handlers["Spec"] = _ => Spec;
            ctl.Handlers["A"] = _ => A;
            ctl.Handlers["B"] = _ => B;
            ctl.Handlers["Length"] = _ => Length;
            ctl.Handlers["Full"] = _ => Full;
            ctl.Handlers["Tension"] = _ => Tension;
            ctl.Handlers["EffectiveBreaks"] = _ => Spec?.Breaks ?? 10000.0;
            ctl.Handlers["Guides"] = _ => (IReadOnlyList<RopeGuide>)Array.Empty<RopeGuide>();
            ctl.Handlers["get_Note"] = _ => Note;
            ctl.Handlers["set_Note"] = a2 => { Note = (string)a2[0]; return null; };
            Proxy = p;
        }
    }

    sealed class MockWorldHarness
    {
        public readonly Dictionary<string, object> ObjectCache = new();
        public readonly List<FakeBody> Bodies = new();
        public readonly List<FakeRope> Ropes = new();
        public readonly Dictionary<long, Entity> Entities = new();
        public readonly Dictionary<string, IServerPlayer> Players = new();
        public readonly Dictionary<string, List<string>> Errors = new();
        public readonly Dictionary<string, List<string>> Discoveries = new();
        public readonly List<(string PlayerUid, SledStatusPacket Packet)> SentStatus = new();
        public readonly Dictionary<int, PlayerGroup> GroupsById = new();
        public bool ClaimsGranted = true;
        public System.Func<IPlayer, BlockPos, bool> ClaimsTryAccess;
        public bool ForceProviderRegistered;
        public Action<IRope, IRope> RopeBrokeHandler;

        public readonly IAtlasPhysicsApi Atlas;
        public readonly ICoreServerAPI Sapi;

        public MockWorldHarness()
        {
            var (atlas, aCtl) = MockProxy.Create<IAtlasPhysicsApi>();
            aCtl.Handlers["RegisterForceProvider"] = _ => { ForceProviderRegistered = true; return null; };
            aCtl.Handlers["UnregisterForceProvider"] = _ => { ForceProviderRegistered = false; return null; };
            aCtl.Handlers["add_RopeBroke"] = a => { RopeBrokeHandler += (Action<IRope, IRope>)a[0]; return null; };
            aCtl.Handlers["remove_RopeBroke"] = a => { RopeBrokeHandler -= (Action<IRope, IRope>)a[0]; return null; };
            aCtl.Handlers["GetAllBodies"] = _ => (IReadOnlyList<ISubGridBody>)Bodies.Select(b => b.Proxy).ToList();
            aCtl.Handlers["GetBody"] = a => Bodies.FirstOrDefault(b => b.Id == (Guid)a[0])?.Proxy;
            aCtl.Handlers["Ropes"] = _ => (IReadOnlyCollection<IRope>)Ropes.Select(r => r.Proxy).ToList();
            aCtl.Handlers["GetRope"] = a => Ropes.FirstOrDefault(r => r.Id == (Guid)a[0])?.Proxy;
            aCtl.Handlers["AddRope"] = a =>
            {
                var r = new FakeRope((RopeSpec)a[0], (RopeEnd)a[1], (RopeEnd)a[2], (double)a[3], (double)a[4]);
                Ropes.Add(r);
                return r.Proxy;
            };
            aCtl.Handlers["RemoveRope"] = a => { Ropes.RemoveAll(r => r.Id == (Guid)a[0]); return null; };
            aCtl.Handlers["TieRope"] = a =>
            {
                var r = Ropes.FirstOrDefault(x => x.Id == (Guid)a[0]);
                if (r != null) { if ((bool)a[1]) r.B = (RopeEnd)a[2]; else r.A = (RopeEnd)a[2]; }
                return null;
            };
            aCtl.Handlers["PosInWorld"] = a => ((Entity)a[0]).Pos;
            aCtl.Handlers["WhereAboard"] = _ => null;
            Atlas = atlas;
            ObjectCache["atlasphysics.api"] = Atlas;

            var (claims, clCtl) = MockProxy.Create<ILandClaimAPI>();
            clCtl.Handlers["TryAccess"] = a => ClaimsTryAccess != null ? ClaimsTryAccess(a[0] as IPlayer, a[1] as BlockPos) : ClaimsGranted;
            clCtl.Handlers["TestAccess"] = a => (ClaimsTryAccess != null ? ClaimsTryAccess(a[0] as IPlayer, a[1] as BlockPos) : ClaimsGranted)
                ? EnumWorldAccessResponse.Granted : EnumWorldAccessResponse.LandClaimed;

            var snowBlock = new Block { BlockId = 1, BlockMaterial = EnumBlockMaterial.Snow, WalkSpeedMultiplier = 1.0f };
            var airBlock = new Block { BlockId = 0, BlockMaterial = EnumBlockMaterial.Air, WalkSpeedMultiplier = 1.0f };
            var (ba, baCtl) = MockProxy.Create<IBlockAccessor>();
            baCtl.Handlers["MapSizeY"] = _ => 256;
            baCtl.Handlers["GetBlock"] = a => (a.Length > 0 && a[0] is BlockPos bp && bp.Y <= 9) ? snowBlock : airBlock;

            var (world, wCtl) = MockProxy.Create<IServerWorldAccessor>();
            wCtl.Handlers["Claims"] = _ => claims;
            wCtl.Handlers["BlockAccessor"] = _ => ba;
            wCtl.Handlers["Api"] = _ => Sapi;
            wCtl.Handlers["GetEntityById"] = a => Entities.TryGetValue((long)a[0], out var e) ? e : null;
            wCtl.Handlers["PlayerByUid"] = a => Players.TryGetValue((string)a[0], out var p) ? p : null;
            wCtl.Handlers["AllOnlinePlayers"] = _ => Players.Values.Cast<IPlayer>().ToArray();
            wCtl.Handlers["NearestPlayer"] = a =>
            {
                var target = new Vec3d((double)a[0], (double)a[1], (double)a[2]);
                return Players.Values.OrderBy(p => p.Entity.Pos.XYZ.DistanceTo(target)).FirstOrDefault();
            };
            wCtl.Handlers["PlaySoundAt"] = _ => null;
            wCtl.Handlers["ElapsedMilliseconds"] = _ => 10000L;

            var (netChan, nCtl) = MockProxy.Create<IServerNetworkChannel>();
            nCtl.Handlers["SetMessageHandler"] = _ => netChan;
            nCtl.Handlers["SendPacket"] = a =>
            {
                if (a.Length >= 2 && a[0] is SledStatusPacket pkt && a[1] is IServerPlayer[] arr)
                    foreach (var sp in arr) SentStatus.Add((sp.PlayerUID, pkt));
                return null;
            };

            var (netApi, naCtl) = MockProxy.Create<IServerNetworkAPI>();
            naCtl.Handlers["GetChannel"] = _ => netChan;

            var (evApi, evCtl) = MockProxy.Create<IServerEventAPI>();
            evCtl.Handlers["RegisterGameTickListener"] = _ => 1L;

            var (modLoader, mlCtl) = MockProxy.Create<IModLoader>();
            mlCtl.Handlers["IsModEnabled"] = a => string.Equals((string)a[0], "sledwerks", StringComparison.OrdinalIgnoreCase)
                || string.Equals((string)a[0], "horizonshulls", StringComparison.OrdinalIgnoreCase);

            var (logger, _) = MockProxy.Create<ILogger>();

            var (grpMgr, gCtl) = MockProxy.Create<IGroupManager>();
            gCtl.Handlers["PlayerGroupsById"] = _ => GroupsById;

            var (pdata, _) = MockProxy.Create<IPlayerDataManager>();

            var (sapi, sCtl) = MockProxy.Create<ICoreServerAPI>();
            sCtl.Handlers["ObjectCache"] = _ => ObjectCache;
            sCtl.Handlers["World"] = _ => world;
            sCtl.Handlers["Network"] = _ => netApi;
            sCtl.Handlers["Event"] = _ => evApi;
            sCtl.Handlers["ModLoader"] = _ => modLoader;
            sCtl.Handlers["Logger"] = _ => logger;
            sCtl.Handlers["Groups"] = _ => grpMgr;
            sCtl.Handlers["PlayerData"] = _ => pdata;
            sCtl.Handlers["SendIngameDiscovery"] = a =>
            {
                var p = (IServerPlayer)a[0];
                string code = (string)a[1];
                if (!Discoveries.TryGetValue(p.PlayerUID, out var list)) Discoveries[p.PlayerUID] = list = new();
                list.Add(code);
                return null;
            };
            Sapi = sapi;
        }

        sealed class MockPlayer : Vintagestory.Server.ServerPlayer, IServerPlayer, IPlayer
        {
            readonly string uid;
            readonly EntityPlayer ent;
            readonly IWorldPlayerData wd;
            readonly PlayerGroupMembership[] groups;
            readonly Action<string> onErr;
            public MockPlayer(string uid, EntityPlayer ent, IWorldPlayerData wd, PlayerGroupMembership[] groups, Action<string> onErr) : base(null, null)
                => (this.uid, this.ent, this.wd, this.groups, this.onErr) = (uid, ent, wd, groups, onErr);
            protected override void Init() { }
            public override string PlayerUID => uid;
            string IPlayer.PlayerName => uid;
            string IServerPlayer.LanguageCode => "en";
            EntityPlayer IPlayer.Entity => ent;
            IWorldPlayerData IPlayer.WorldData => wd;
            PlayerGroupMembership[] IPlayer.Groups => groups;
            PlayerGroupMembership IPlayer.GetGroup(int groupUid) => groups.FirstOrDefault(g => g.GroupUid == groupUid);
            EnumClientState IServerPlayer.ConnectionState => EnumClientState.Playing;
            void IServerPlayer.SendIngameError(string code, string message, params object[] with) => onErr(code);
        }

        public IServerPlayer AddPlayer(string uid, Vec3d pos, int[] groupIds = null, EnumGameMode mode = EnumGameMode.Survival)
        {
            var (wd, wdCtl) = MockProxy.Create<IWorldPlayerData>();
            wdCtl.Handlers["PickingRange"] = _ => 4.5f;
            wdCtl.Handlers["CurrentGameMode"] = _ => mode;
            var memberships = (groupIds ?? Array.Empty<int>())
                .Select(gid => new PlayerGroupMembership { GroupUid = gid, Level = EnumPlayerGroupMemberShip.Member })
                .ToArray();
            var realEp = new EntityPlayer { EntityId = 20000 + Players.Count, Alive = true };
            realEp.Pos.SetPos(pos.X, pos.Y, pos.Z);
            var p = new MockPlayer(uid, realEp, wd, memberships, code =>
            {
                if (!Errors.TryGetValue(uid, out var list)) Errors[uid] = list = new();
                list.Add(code);
            });
            Players[uid] = p;
            return p;
        }

        /// <summary>Exact Horizons &amp; Hulls rc.11+ WhoPulls implementation for testing the live cross-mod contract.</summary>
        public string SimulateHullsWhoPulls(long animal, Guid bodyId)
        {
            var body = Bodies.FirstOrDefault(b => b.Id == bodyId);
            if (body == null) return "";
            string Marked(FakeBody b) => b.Tags.TryGetValue(SledTeamSystem.TeamOwnerTag, out var o) && !string.IsNullOrEmpty(o) ? o.ToLowerInvariant() : null;
            string marked = Marked(body);
            if (animal != 0)
            {
                Guid home = Guid.Empty;
                bool fixedHome = false;
                foreach (var r in Ropes)
                {
                    bool aEnt = r.A.Tie == RopeTie.Entity && r.B.Tie == RopeTie.Body;
                    bool bEnt = r.B.Tie == RopeTie.Entity && r.A.Tie == RopeTie.Body;
                    if (!aEnt && !bEnt) continue;
                    long eid = aEnt ? r.A.EntityId : r.B.EntityId;
                    Guid bid = aEnt ? r.B.BodyId : r.A.BodyId;
                    if (eid != animal) continue;
                    var b = Bodies.FirstOrDefault(x => x.Id == bid);
                    if (b == null) continue;
                    bool theirs = Marked(b) is { } m && m != "horizonshulls";
                    if (home == Guid.Empty || (theirs && !fixedHome)) { home = bid; fixedHome = theirs; }
                }
                if (home != bodyId) return "";
            }
            string lead = ObjectCache.TryGetValue(SledTeamSystem.LeadKey, out var raw) && raw is string s && s.Length > 0
                && ObjectCache.TryGetValue(s + ".reins", out var fn) && fn is System.Func<IServerPlayer, Guid, BlockPos, bool>
                ? s : null;
            return marked ?? lead ?? "horizonshulls";
        }
    }

    static class Program
    {
        static int pass, fail;

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                pass++;
                Console.WriteLine($"PASS {name}{(string.IsNullOrEmpty(detail) ? "" : ": " + detail)}");
            }
            else
            {
                fail++;
                Console.WriteLine($"FAIL {name}{(string.IsNullOrEmpty(detail) ? "" : ": " + detail)}");
            }
        }

        const string SampleDraftJson = @"[
          { ""id"": ""elk"", ""codePrefixes"": [""tameddeer-elk"", ""tameddeer-albinoelk"", ""deer-elk-tamed""], ""excludeSubstrings"": [""baby"", ""fawn"", ""semitamed""], ""requireTamed"": true, ""minGeneration"": 0, ""massKg"": 450, ""sustainedPullN"": 450, ""burstPullN"": 2250, ""walkSpeed"": 2.4, ""trotSpeed"": 4.8, ""canterSpeed"": 7.4, ""turnRadius"": 3.5, ""minGapWidth"": 1.6, ""hitchY"": 1.15, ""staminaSec"": 28.0, ""recoverySec"": 18.0 },
          { ""id"": ""wolf"", ""codePrefixes"": [""wolf-""], ""excludeSubstrings"": [""pup"", ""baby""], ""requireTamed"": false, ""minGeneration"": 2, ""massKg"": 76, ""sustainedPullN"": 120, ""burstPullN"": 450, ""walkSpeed"": 2.6, ""trotSpeed"": 5.2, ""canterSpeed"": 8.2, ""turnRadius"": 2.4, ""minGapWidth"": 1.2, ""hitchY"": 0.65, ""staminaSec"": 36.0, ""recoverySec"": 16.0 },
          { ""id"": ""horse"", ""codePrefixes"": [""horse-"", ""tamedhorse-"", ""drafthorse-""], ""excludeSubstrings"": [""foal"", ""baby"", ""wild""], ""requireTamed"": true, ""minGeneration"": 0, ""massKg"": 600, ""sustainedPullN"": 600, ""burstPullN"": 3000, ""walkSpeed"": 2.6, ""trotSpeed"": 5.4, ""canterSpeed"": 8.5, ""turnRadius"": 4.0, ""minGapWidth"": 1.8, ""hitchY"": 1.25, ""staminaSec"": 34.0, ""recoverySec"": 20.0 },
          { ""id"": ""dog"", ""codePrefixes"": [""dog-"", ""sleddog-"", ""hound-""], ""excludeSubstrings"": [""pup"", ""baby""], ""requireTamed"": false, ""minGeneration"": 0, ""massKg"": 40, ""sustainedPullN"": 80, ""burstPullN"": 300, ""walkSpeed"": 2.6, ""trotSpeed"": 5.4, ""canterSpeed"": 8.4, ""turnRadius"": 2.0, ""minGapWidth"": 1.0, ""hitchY"": 0.55, ""staminaSec"": 40.0, ""recoverySec"": 15.0 },
          { ""id"": ""ox"", ""codePrefixes"": [""ox-""], ""excludeSubstrings"": [""calf""], ""requireTamed"": true, ""minGeneration"": 0, ""massKg"": 700, ""sustainedPullN"": 650, ""burstPullN"": 3200, ""walkSpeed"": 2.0, ""trotSpeed"": 3.8, ""canterSpeed"": 5.5, ""turnRadius"": 4.2, ""minGapWidth"": 2.0, ""hitchY"": 1.3, ""staminaSec"": 45.0, ""recoverySec"": 22.0 }
        ]";

        static void TestRegistryAndSpecies(string repoRoot)
        {
            string sledJson = File.ReadAllText(Path.Combine(repoRoot, "SledWerks/assets/sledwerks/config/sledanimals.json"));
            var reg = new SledAnimalRegistry();
            reg.LoadFromJson(sledJson, SampleDraftJson);

            var wolf = reg.GetById("wolf");
            var dog = reg.GetById("dog");
            var elk = reg.GetById("elk");
            var horse = reg.GetById("horse");
            var ox = reg.GetById("ox");

            Check("#9 wolf keeps SledWerks 165 N sustained pull over draftanimals 120 N", wolf != null && Math.Abs(wolf.SustainedPullN - 165) < 1e-6 && Math.Abs(wolf.BurstPullN - 480) < 1e-6 && Math.Abs(wolf.StaminaSec - 90) < 1e-6);
            Check("#9 dog keeps SledWerks 110 N sustained pull over draftanimals 80 N", dog != null && Math.Abs(dog.SustainedPullN - 110) < 1e-6 && Math.Abs(dog.BurstPullN - 340) < 1e-6 && Math.Abs(dog.StaminaSec - 96) < 1e-6);
            Check("#9 elk loads with Horizons & Hulls exact numbers", elk != null && Math.Abs(elk.MassKg - 450) < 1e-6 && Math.Abs(elk.SustainedPullN - 450) < 1e-6 && Math.Abs(elk.BurstPullN - 2250) < 1e-6 && elk.RequireTamed && Math.Abs(elk.HitchY - 1.15) < 1e-6);
            Check("#9 horse loads with Horizons & Hulls exact numbers", horse != null && Math.Abs(horse.MassKg - 600) < 1e-6 && Math.Abs(horse.SustainedPullN - 600) < 1e-6 && Math.Abs(horse.BurstPullN - 3000) < 1e-6 && horse.RequireTamed && Math.Abs(horse.HitchY - 1.25) < 1e-6);
            Check("#9 third-party draftanimals.json species (ox) loads automatically", ox != null && Math.Abs(ox.SustainedPullN - 650) < 1e-6 && ox.RequireTamed);

            // Built-in fallback without draftanimals.json still includes wolf, elk, horse
            var fallback = new SledAnimalRegistry();
            fallback.LoadFromJson(sledJson, null);
            Check("#9 fallback without draftanimals.json provides elk 450 N", fallback.GetById("elk") is { } fe && Math.Abs(fe.SustainedPullN - 450) < 1e-6);
            Check("#9 fallback without draftanimals.json provides horse 600 N", fallback.GetById("horse") is { } fh && Math.Abs(fh.SustainedPullN - 600) < 1e-6);
            Check("#9 fallback without draftanimals.json keeps wolf 165 N", fallback.GetById("wolf") is { } fw && Math.Abs(fw.SustainedPullN - 165) < 1e-6);

            // Entity matching positive + negative
            var tamedElk = new FakeAnimal(1, "game:tameddeer-elk-adult-male", new Vec3d());
            Check("#9 tameddeer-elk matches elk spec", reg.Match(tamedElk, out var ms, out _, out _) && ms.Id == "elk");

            var ownedElk = new FakeAnimal(2, "game:deer-elk-tamed-male", new Vec3d());
            var ownedTree = new TreeAttribute();
            ownedTree.SetString("uid", "alice");
            ownedElk.WatchedAttributes.SetAttribute("ownedby", ownedTree);
            Check("#9 ownedby.uid elk matches elk spec", reg.Match(ownedElk, out ms, out _, out _) && ms.Id == "elk");

            var untamedElk = new FakeAnimal(3, "game:deer-elk-tamed-male", new Vec3d());
            Check("#9 untamed elk without tamed/owner rejected as harness-untamed", !reg.Match(untamedElk, out _, out var fk, out _) && fk == "harness-untamed", fk);

            var semiElk = new FakeAnimal(4, "game:tameddeer-elk-semitamed", new Vec3d());
            Check("#9 semitamed elk rejected", !reg.Match(semiElk, out _, out fk, out _) && fk == "harness-young", fk);

            var elkFawn = new FakeAnimal(5, "game:tameddeer-elk-fawn", new Vec3d());
            Check("#9 elk fawn rejected as young", !reg.Match(elkFawn, out _, out fk, out _) && fk == "harness-young", fk);
            Check("#9 elk fawn not treated as wolf hand-rearing pup", reg.Young(elkFawn) == null);

            var tamedHorse = new FakeAnimal(6, "game:tamedhorse-adult", new Vec3d());
            Check("#9 tamed horse matches horse spec", reg.Match(tamedHorse, out ms, out _, out _) && ms.Id == "horse");

            var wildHorse = new FakeAnimal(7, "game:horse-adult", new Vec3d());
            Check("#9 untamed horse rejected", !reg.Match(wildHorse, out _, out fk, out _) && fk == "harness-untamed", fk);

            var foal = new FakeAnimal(8, "game:tamedhorse-foal", new Vec3d());
            Check("#9 foal rejected as young", !reg.Match(foal, out _, out fk, out _) && fk == "harness-young", fk);

            var gen2Wolf = new FakeAnimal(9, "game:wolf-eurasian-adult-male", new Vec3d(), gen: 2);
            Check("#9 gen-2 wolf matches wolf spec", reg.Match(gen2Wolf, out ms, out _, out _) && ms.Id == "wolf");

            var wildWolf = new FakeAnimal(10, "game:wolf-eurasian-adult-male", new Vec3d(), gen: 0);
            Check("#9 gen-0 wild wolf rejected with minGen=2", !reg.Match(wildWolf, out _, out fk, out int mg) && fk == "harness-wild-gen" && mg == 2);

            var villageWolf = new FakeAnimal(11, "game:wolf-eurasian-adult-male", new Vec3d(), gen: 5);
            villageWolf.WatchedAttributes.SetString(SledAnimalRegistry.AttrVillage, "oakham");
            Check("#9 village wolf rejected as harness-village", !reg.Match(villageWolf, out _, out fk, out _) && fk == "harness-village", fk);

            var wolfPup = new FakeAnimal(12, "game:wolf-eurasian-pup-male", new Vec3d(), gen: 0);
            Check("#9 wolf pup recognized by Young() for hand-rearing", reg.Young(wolfPup)?.Id == "wolf");
        }

        static void TestVersionPairMatrixAndLifecycle()
        {
            var sled = new FakeBody("sled", new Vec3d(0, 10, 0), new Dictionary<string, string> { [SledTeamSystem.SledTag] = "1", [SledTeamSystem.TeamOwnerTag] = "sledwerks" });
            var cart = new FakeBody("vehicle", new Vec3d(10, 10, 0), new Dictionary<string, string> { [SledTeamSystem.DraftTag] = "1", [SledTeamSystem.DraftBowTag] = "east" });
            var ship = new FakeBody("ship", new Vec3d(20, 10, 0), new Dictionary<string, string> { ["horizonshulls.bow"] = "north" });
            var boulder = new FakeBody("load", new Vec3d(30, 10, 0));
            var thirdMod = new FakeBody("wagon", new Vec3d(40, 10, 0), new Dictionary<string, string> { [SledTeamSystem.TeamOwnerTag] = "othermod" });

            // Without atlas.whopulls (only SledWerks OR old Horizons & Hulls <= rc.10): ONLY sledwerks.sled managed
            Check("#9 matrix (no whopulls): sled managed", SledTeamSystem.BodyManagedByUs(sled.Proxy, 0, null));
            Check("#9 matrix (no whopulls): cart NOT managed (zero double-driving with old H&H)", !SledTeamSystem.BodyManagedByUs(cart.Proxy, 0, null));
            Check("#9 matrix (no whopulls): ship NOT managed", !SledTeamSystem.BodyManagedByUs(ship.Proxy, 0, null));
            Check("#9 matrix (no whopulls): boulder NOT managed", !SledTeamSystem.BodyManagedByUs(boulder.Proxy, 0, null));
            Check("#9 matrix (no whopulls): null body rejected", !SledTeamSystem.BodyManagedByUs(null, 0, null));

            // With atlas.whopulls (both mods new)
            var h = new MockWorldHarness();
            h.Bodies.AddRange(new[] { sled, cart, ship, boulder, thirdMod });
            var sys = new SledTeamSystem();
            sys.StartServerSide(h.Sapi);
            Check("#9 StartServerSide registers ForceProvider", h.ForceProviderRegistered);
            Check("#9 StartServerSide publishes atlas.teams = sledwerks", Equals(h.ObjectCache[SledTeamSystem.LeadKey], "sledwerks"));
            Check("#9 StartServerSide publishes sledwerks.reins delegate", h.ObjectCache[SledTeamSystem.ReinsKey] is System.Func<IServerPlayer, Guid, BlockPos, bool>);

            System.Func<long, Guid, string> who = h.SimulateHullsWhoPulls;
            Check("#9 matrix (both new): sled managed", SledTeamSystem.BodyManagedByUs(sled.Proxy, 0, who));
            Check("#9 matrix (both new): cart managed by SledWerks", SledTeamSystem.BodyManagedByUs(cart.Proxy, 0, who));
            Check("#9 matrix (both new): ship with seat managed by SledWerks", SledTeamSystem.BodyManagedByUs(ship.Proxy, 0, who));
            Check("#9 matrix (both new): boulder on trace managed by SledWerks", SledTeamSystem.BodyManagedByUs(boulder.Proxy, 0, who));
            Check("#9 matrix (both new): third-party marked body NOT managed", !SledTeamSystem.BodyManagedByUs(thirdMod.Proxy, 0, who));

            // Dispose cleans up ObjectCache entries so Horizons & Hulls wakes up on reload/removal
            sys.Dispose();
            Check("#9 Dispose removes atlas.teams", !h.ObjectCache.ContainsKey(SledTeamSystem.LeadKey));
            Check("#9 Dispose removes sledwerks.reins", !h.ObjectCache.ContainsKey(SledTeamSystem.ReinsKey));
            Check("#9 Dispose unregisters ForceProvider", !h.ForceProviderRegistered);
            Check("#9 after SledWerks Dispose, H&H WhoPulls falls back to horizonshulls for cart", h.SimulateHullsWhoPulls(0, cart.Id) == "horizonshulls");

            // Resting (switched off via Kin & Craft villagers.off): publishes NOTHING
            var hRest = new MockWorldHarness();
            hRest.ObjectCache["villagers.off"] = new[] { "sledwerks" };
            var sysRest = new SledTeamSystem();
            sysRest.StartServerSide(hRest.Sapi);
            Check("#9 resting SledWerks does NOT publish atlas.teams", !hRest.ObjectCache.ContainsKey(SledTeamSystem.LeadKey));
            Check("#9 resting SledWerks does NOT publish sledwerks.reins", !hRest.ObjectCache.ContainsKey(SledTeamSystem.ReinsKey));
            Check("#9 resting SledWerks does NOT register ForceProvider", !hRest.ForceProviderRegistered);

            // Dispose does not clobber atlas.teams if another mod replaced it
            var hOther = new MockWorldHarness();
            var sysOther = new SledTeamSystem();
            sysOther.StartServerSide(hOther.Sapi);
            hOther.ObjectCache[SledTeamSystem.LeadKey] = "futuremod";
            sysOther.Dispose();
            Check("#9 Dispose preserves another mod's atlas.teams value", Equals(hOther.ObjectCache[SledTeamSystem.LeadKey], "futuremod"));
            Check("#9 Dispose still removes sledwerks.reins", !hOther.ObjectCache.ContainsKey(SledTeamSystem.ReinsKey));
        }

        static void TestUniversalCartShipBoulderAndDualRope(string repoRoot)
        {
            var h = new MockWorldHarness();
            h.ObjectCache[SledTeamSystem.WhoKey] = (System.Func<long, Guid, string>)h.SimulateHullsWhoPulls;
            bool allowShipHandle = false;
            h.ObjectCache[SledTeamSystem.HullsMayHandleKey] = (System.Func<IServerPlayer, Guid, bool>)((_, _) => allowShipHandle);

            var sys = new SledTeamSystem();
            sys.StartServerSide(h.Sapi);
            sys.Registry.LoadFromJson(File.ReadAllText(Path.Combine(repoRoot, "SledWerks/assets/sledwerks/config/sledanimals.json")), SampleDraftJson);

            var traceSpec = new RopeSpec { Kind = SledTeamSystem.HullsTraceKind, Breaks = 9810 };
            var coilSpec = new RopeSpec { Kind = "ropewerks:coil-flax", Breaks = 15000 };
            var alice = h.AddPlayer("alice", new Vec3d(0, 10, 0), new[] { 10 });
            var bob = h.AddPlayer("bob", new Vec3d(0, 10, 0), new[] { 20 });

            // 1. Saved Horizons & Hulls cart with 2 elk on unslotted traces and draftbrake=1
            var cart = new FakeBody("vehicle", new Vec3d(0, 10, 0), new Dictionary<string, string>
            {
                [SledTeamSystem.DraftTag] = "1",
                [SledTeamSystem.DraftBowTag] = "east",
                [SledTeamSystem.DraftBrakeTag] = "1"
            });
            h.Bodies.Add(cart);
            var elk1 = new FakeAnimal(101, "game:tameddeer-elk-adult-male", new Vec3d(3, 10, -1), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
            var elk2 = new FakeAnimal(102, "game:tameddeer-elk-adult-male", new Vec3d(3, 10, +1), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
            h.Entities[101] = elk1; h.Entities[102] = elk2;
            var r1 = new FakeRope(traceSpec, RopeEnd.ToEntity(101, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(cart.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.2, 4.0);
            var r2 = new FakeRope(traceSpec, RopeEnd.ToEntity(102, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(cart.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.2, 4.0);
            h.Ropes.AddRange(new[] { r1, r2 });

            var team = sys.CommandTeam(cart.Id, pace: 0);
            Check("#9 saved cart taken over by SledWerks with 2 elk", team != null && team.Traces.Count == 2 && !team.IsSled && team.HasDraft && team.HasSeat);
            Check("#9 saved cart brake preserved (horizonshulls.draftbrake=1 -> Braked=true, signal=1)", team.Braked && cart.Signals["brake"] > 0.5);
            Check("#9 unslotted traces assigned pair slots automatically", SledTeamSystem.TryParseGangNote(r1.Note, out int gr1, out int gs1) && gr1 == 0 && gs1 == -1
                && SledTeamSystem.TryParseGangNote(r2.Note, out int gr2, out int gs2) && gr2 == 0 && gs2 == 1, $"r1={r1.Note}, r2={r2.Note}");
            Check("#9 cart NOT stamped with atlasTeamOwner or sledwerks.sled or atlasClaimOwners",
                !cart.Tags.ContainsKey(SledTeamSystem.TeamOwnerTag) && !cart.Tags.ContainsKey(SledTeamSystem.SledTag) && !cart.Tags.ContainsKey(SledTeamSystem.ClaimOwnersTag));
            Check("#9 elk keeps horizonshulls:harness untouched", elk1.WatchedAttributes.GetString(SledTeamSystem.AttrHarnessItem) == "horizonshulls:harness");

            // 2. More than 8 animals on a cart: 9th & 10th stay hitched, do not pull, nearby player told gangline-full
            for (int k = 3; k <= 10; k++)
            {
                long id = 100 + k;
                var e = new FakeAnimal(id, "game:tameddeer-elk-adult-male", new Vec3d(3 + k * 0.2, 10, 0), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
                h.Entities[id] = e;
                h.Ropes.Add(new FakeRope(traceSpec, RopeEnd.ToEntity(id, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(cart.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.2, 4.0));
            }
            var teamCapped = sys.CommandTeam(cart.Id, pace: 0);
            Check("#9 cart caps pulling animals at 8", teamCapped.Traces.Count == 8, $"count={teamCapped.Traces.Count}");
            Check("#9 9th and 10th elk remain hitched (ropes not removed/untied)", h.Ropes.Count == 10 && h.Ropes[8].A.Tie == RopeTie.Entity && h.Ropes[8].B.Tie == RopeTie.Body);
            Check("#9 9th and 10th elk have no gang slot note", !SledTeamSystem.TryParseGangNote(h.Ropes[8].Note, out _, out _) && !SledTeamSystem.TryParseGangNote(h.Ropes[9].Note, out _, out _));
            Check("#9 nearby player notified with gangline-full", h.Errors.TryGetValue("alice", out var aErrs) && aErrs.Contains("sledwerks-gangline-full"));

            // 3. Ship with helm + driver's seat (no draft tag, no draftbow): reins delegation & horizonshulls.mayhandle security (#9/#13)
            var ship = new FakeBody("ship", new Vec3d(0, 10, 0), new Dictionary<string, string> { ["horizonshulls.bow"] = "north" });
            h.Bodies.Add(ship);
            var shipElk = new FakeAnimal(201, "game:tameddeer-elk-adult-male", new Vec3d(0, 10, -4), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
            h.Entities[201] = shipElk;
            h.Ropes.Add(new FakeRope(traceSpec, RopeEnd.ToEntity(201, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(ship.Id, new Vec3d(0, 0.5, -1), new BlockPos(0, 0, -1, 0)), 3.5, 4.0));

            var reinsFn = (System.Func<IServerPlayer, Guid, BlockPos, bool>)h.ObjectCache[SledTeamSystem.ReinsKey];
            allowShipHandle = false;
            Check("#9/#13 UseReinsFromSeat refuses when horizonshulls.mayhandle returns false", !reinsFn(alice, ship.Id, new BlockPos(0, 0, 0, 0)) && sys.GetTeam(ship.Id)?.DriverUid == null);

            allowShipHandle = true;
            // Stranger Bob cannot take reins when team wears Alice's harness
            Check("#9/#13 UseReinsFromSeat refuses stranger Bob when elk wears Alice's harness", !reinsFn(bob, ship.Id, new BlockPos(0, 0, 0, 0)) && sys.GetTeam(ship.Id)?.DriverUid == null);

            // Authorized Alice takes reins
            Check("#9 UseReinsFromSeat grants reins to authorized Alice", reinsFn(alice, ship.Id, new BlockPos(0, 0, 0, 0)) && sys.GetTeam(ship.Id)?.DriverUid == "alice");
            var shipTeam = sys.GetTeam(ship.Id);
            Check("#9 ship without draftbow derives bow heading from elk position (-Z = -pi/2)", shipTeam.HeadingSet && Math.Abs(shipTeam.HeadingRad - (-Math.PI / 2)) < 0.05, $"rad={shipTeam.HeadingRad:0.00}");
            Check("#9 taking reins sends SledStatusPacket Driving=true", h.SentStatus.Any(s => s.PlayerUid == "alice" && s.Packet.Driving && s.Packet.SledId == ship.Id.ToString()));

            // Brake toggle writes BOTH horizonshulls.draftbrake AND signal brake
            sys.HandleInput(alice, new SledInputPacket { HasSetBrake = true, SetBrake = true });
            Check("#9 brake writes horizonshulls.draftbrake=1 and signal brake=1 without sledwerks.brake on ship",
                ship.Tags.GetValueOrDefault(SledTeamSystem.DraftBrakeTag) == "1" && ship.Signals["brake"] > 0.5 && !ship.Tags.ContainsKey(SledTeamSystem.SledBrakeTag));

            // Releasing reins on ship keeps driver's brake setting & returns true
            Check("#9 second UseReinsFromSeat releases reins cleanly", reinsFn(alice, ship.Id, new BlockPos(0, 0, 0, 0)) && shipTeam.DriverUid == null && shipTeam.Braked);

            // 4. Boulder on a trace (no draft, no driver, no brake)
            var boulder = new FakeBody("load", new Vec3d(20, 10, 0));
            h.Bodies.Add(boulder);
            var bElk = new FakeAnimal(301, "game:tameddeer-elk-adult-male", new Vec3d(23, 10, 0), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
            h.Entities[301] = bElk;
            h.Ropes.Add(new FakeRope(traceSpec, RopeEnd.ToEntity(301, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(boulder.Id, new Vec3d(0, 0.5, 0), new BlockPos(0, 0, 0, 0)), 3.2, 4.0));
            var bTeam = sys.CommandTeam(boulder.Id, pace: 0);
            Check("#9 boulder on a trace tracked calmly by SledWerks", bTeam != null && bTeam.Traces.Count == 1 && !bTeam.IsSled && !bTeam.HasDraft && !bTeam.HasSeat && !bTeam.Braked);
            Check("#9 boulder has NO downhill pole", !SledTeamSystem.HasDownhillPole(bTeam.IsSled, bTeam.HasDraft, bTeam.DriverUid != null, bTeam.Braked));

            // 5. Elk with ONE rope to a sled AND ONE rope to a cart -> pulls ONLY the sled even if cart rope was first & had a stale slot note!
            var dualSled = new FakeBody("sled", new Vec3d(40, 10, 0), new Dictionary<string, string>
            {
                [SledTeamSystem.SledTag] = "1",
                [SledTeamSystem.TeamOwnerTag] = "sledwerks",
                [SledTeamSystem.SledBowTag] = "east"
            });
            var dualCart = new FakeBody("vehicle", new Vec3d(40, 10, 5), new Dictionary<string, string>
            {
                [SledTeamSystem.DraftTag] = "1",
                [SledTeamSystem.DraftBowTag] = "east"
            });
            h.Bodies.AddRange(new[] { dualSled, dualCart });
            var dualElk = new FakeAnimal(401, "game:tameddeer-elk-adult-male", new Vec3d(43, 10, 2), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
            h.Entities[401] = dualElk;
            // Deliberately add cart rope FIRST with a stale gang: note to prove SledWerks strips it and assigns sled only!
            var toCart = new FakeRope(coilSpec, RopeEnd.ToEntity(401, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(dualCart.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.2, 5.0, note: "gang:row=0;side=-1");
            var toSled = new FakeRope(coilSpec, RopeEnd.ToEntity(401, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(dualSled.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.2, 5.0);
            h.Ropes.AddRange(new[] { toCart, toSled });
            sys.CommandTeam(dualSled.Id, pace: 0);
            var dsTeam = sys.GetTeam(dualSled.Id);
            var dcTeam = sys.GetTeam(dualCart.Id);
            Check("#9 dual-roped elk pulls ONLY the sled, NOT the cart",
                dsTeam != null && dsTeam.Traces.Count == 1 && dsTeam.Traces[0].EntityId == 401 && (dcTeam == null || dcTeam.Traces.Count == 0),
                $"sledCount={dsTeam?.Traces.Count ?? 0}, cartCount={dcTeam?.Traces.Count ?? 0}");
            Check("#9 dual-roped elk stale gang note stripped from secondary cart rope", !SledTeamSystem.TryParseGangNote(toCart.Note, out _, out _) && SledTeamSystem.TryParseGangNote(toSled.Note, out _, out _));

            // 6. #24 Broken-trace alert fires for active cart/sled team when rope breaks
            h.Errors.Clear();
            sys.UseReinsFromSeat(alice, ship.Id, new BlockPos(0, 0, 0, 0));
            var shipRope = h.Ropes.First(r => r.A.Tie == RopeTie.Entity && r.A.EntityId == 201);
            var brokenPiece = new FakeRope(traceSpec, RopeEnd.Loose(), RopeEnd.Loose(), 1.0, 1.0);
            h.RopeBrokeHandler?.Invoke(shipRope.Proxy, brokenPiece.Proxy);
            Check("#24 broken trace notifies driver with sledwerks-trace-broke", h.Errors.TryGetValue("alice", out var brErrs) && brErrs.Contains("sledwerks-trace-broke"));

            // 7. ParkSled still refuses non-sled cart/ship bodies
            Check("#9 ParkSled refuses non-sled cart body", !sys.ParkSled(alice, cart.Proxy));
            Check("#9 ParkSled refuses non-sled ship body", !sys.ParkSled(alice, ship.Proxy));

            // 8. Additional security & ergonomics edge cases for UseReinsFromSeat
            // Out-of-reach player rejected
            var farPlayer = h.AddPlayer("far", new Vec3d(100, 10, 100));
            Check("#9 UseReinsFromSeat rejects out-of-reach player", !reinsFn(farPlayer, cart.Id, new BlockPos(0, 0, 0, 0)));

            // Seat already taken by Alice -> Bob (even in same group / creative) gets sled-taken refusal
            var groupFriend = h.AddPlayer("friend", new Vec3d(0, 10, 0), new[] { 10 });
            h.GroupsById[10] = new PlayerGroup { Uid = 10, JoinPolicy = "inviteonly" };
            Check("#9 UseReinsFromSeat refuses second driver when seat is taken",
                !reinsFn(groupFriend, ship.Id, new BlockPos(0, 0, 0, 0)) && h.Errors.TryGetValue("friend", out var fErrs) && fErrs.Contains("sledwerks-sled-taken"));

            // Empty cart on claimed land does NOT stamp horizonshulls.lastdriver for guest
            var emptyCart = new FakeBody("vehicle", new Vec3d(0, 10, 0), new Dictionary<string, string> { [SledTeamSystem.DraftTag] = "1", [SledTeamSystem.DraftBowTag] = "north" });
            h.Bodies.Add(emptyCart);
            h.ClaimsGranted = false;
            Check("#9 UseReinsFromSeat on empty cart switches Alice from ship to emptyCart", reinsFn(alice, emptyCart.Id, new BlockPos(0, 0, 0, 0)) && sys.GetTeam(ship.Id).DriverUid == null && sys.GetTeam(emptyCart.Id).DriverUid == "alice");
            Check("#9 empty cart on claimed land does NOT stamp horizonshulls.lastdriver", !emptyCart.Tags.ContainsKey(SledTeamSystem.DraftLastDriverTag));
            reinsFn(alice, emptyCart.Id, new BlockPos(0, 0, 0, 0));
            h.ClaimsGranted = true;

            // Empty cart on unclaimed land DOES record horizonshulls.lastdriver when unclaimed
            Check("#9 empty cart on unclaimed land records horizonshulls.lastdriver", reinsFn(alice, emptyCart.Id, new BlockPos(0, 0, 0, 0)) && emptyCart.Tags.GetValueOrDefault(SledTeamSystem.DraftLastDriverTag) == "alice");
            reinsFn(alice, emptyCart.Id, new BlockPos(0, 0, 0, 0));

            // Foreign-owned body (atlasTeamOwner=othermod) refused by CommandTeam & UseReinsFromSeat
            var foreignBody = new FakeBody("wagon", new Vec3d(0, 10, 0), new Dictionary<string, string> { [SledTeamSystem.TeamOwnerTag] = "othermod" });
            h.Bodies.Add(foreignBody);
            Check("#9 CommandTeam refuses body owned by another mod", sys.CommandTeam(foreignBody.Id, pace: 1) == null);
            Check("#9 UseReinsFromSeat refuses body owned by another mod", !reinsFn(alice, foreignBody.Id, new BlockPos(0, 0, 0, 0)));

            // Stranger tying an animal to an actively driven cart has the rope detached
            reinsFn(alice, emptyCart.Id, new BlockPos(0, 0, 0, 0));
            var bobElk = new FakeAnimal(450, "game:tameddeer-elk-adult-male", new Vec3d(2, 10, 0), harnessed: true, draftId: "elk", ownerUid: "bob", harnessItem: "horizonshulls:harness");
            h.Entities[450] = bobElk;
            var intruderRope = new FakeRope(traceSpec, RopeEnd.ToEntity(450, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(emptyCart.Id, new Vec3d(0.5, 0.5, 0), new BlockPos(0, 0, 0, 0)), 3.0, 4.0);
            h.Ropes.Add(intruderRope);
            sys.CommandTeam(emptyCart.Id, pace: 0);
            Check("#9/#13 stranger animal tied to actively driven cart is detached to Loose", intruderRope.B.Tie == RopeTie.Loose && sys.GetTeam(emptyCart.Id).Traces.Count == 0);
            reinsFn(alice, emptyCart.Id, new BlockPos(0, 0, 0, 0));

            sys.Dispose();
        }

        static void TestBowBrakePoleAndClaimInvariants(string repoRoot)
        {
            // Bow resolution precedence: sledwerks.bow -> horizonshulls.draftbow -> null
            var bSled = new FakeBody("sled", new Vec3d(), new Dictionary<string, string> { [SledTeamSystem.SledBowTag] = "west", [SledTeamSystem.DraftBowTag] = "east" });
            var bCart = new FakeBody("cart", new Vec3d(), new Dictionary<string, string> { [SledTeamSystem.DraftBowTag] = "south" });
            var bShip = new FakeBody("ship", new Vec3d(), new Dictionary<string, string> { ["horizonshulls.bow"] = "north" });
            var bVert = new FakeBody("bad", new Vec3d(), new Dictionary<string, string> { [SledTeamSystem.DraftBowTag] = "up" });
            Check("#9 ReadBowFacing prefers sledwerks.bow", SledTeamSystem.ReadBowFacing(bSled.Proxy) == BlockFacing.WEST);
            Check("#9 ReadBowFacing falls back to horizonshulls.draftbow", SledTeamSystem.ReadBowFacing(bCart.Proxy) == BlockFacing.SOUTH);
            Check("#9 ReadBowFacing returns null for ship without draftbow", SledTeamSystem.ReadBowFacing(bShip.Proxy) == null);
            Check("#9 ReadBowFacing ignores vertical facing", SledTeamSystem.ReadBowFacing(bVert.Proxy) == null);

            // Brake dual-sync & initial read
            var sledB = new FakeBody("sled", new Vec3d(), new Dictionary<string, string> { [SledTeamSystem.SledTag] = "1" });
            SledTeamSystem.SyncBrakeState(sledB.Proxy, true);
            Check("#9 SyncBrakeState on sled sets draftbrake, sledbrake, and signal",
                sledB.Tags[SledTeamSystem.DraftBrakeTag] == "1" && sledB.Tags[SledTeamSystem.SledBrakeTag] == "1" && sledB.Signals["brake"] == 1.0);
            SledTeamSystem.SyncBrakeState(sledB.Proxy, false);
            Check("#9 SyncBrakeState false clears draftbrake, sledbrake, and signal",
                sledB.Tags[SledTeamSystem.DraftBrakeTag] == "0" && sledB.Tags[SledTeamSystem.SledBrakeTag] == "0" && sledB.Signals["brake"] == 0.0);
            var cartSavedBrake = new FakeBody("cart", new Vec3d(), new Dictionary<string, string> { [SledTeamSystem.DraftBrakeTag] = "1" });
            Check("#9 ReadInitialBrake reads horizonshulls.draftbrake=1", SledTeamSystem.ReadInitialBrake(cartSavedBrake.Proxy));
            var boulderFree = new FakeBody("boulder", new Vec3d());
            Check("#9 ReadInitialBrake false on unbraked boulder", !SledTeamSystem.ReadInitialBrake(boulderFree.Proxy));

            // Downhill pole policy & physics
            Check("#9 HasDownhillPole: cart (draft tag) = true", SledTeamSystem.HasDownhillPole(false, true, false, false));
            Check("#9 HasDownhillPole: ship with driver = true", SledTeamSystem.HasDownhillPole(false, false, true, false));
            Check("#9 HasDownhillPole: braked ship = true", SledTeamSystem.HasDownhillPole(false, false, false, true));
            Check("#9 HasDownhillPole: bare boulder = false", !SledTeamSystem.HasDownhillPole(false, false, false, false));
            Check("#9 HasDownhillPole: sled (even with driver+brake) = false", !SledTeamSystem.HasDownhillPole(true, true, true, true));

            double braceCart = SledTeamSystem.ComputePoleBraceN(true, true, false, 1.8, 1.9, 3.0, 11.5, 11.15, 1.0, 800, 450, 2250);
            double braceBraked = SledTeamSystem.ComputePoleBraceN(true, true, true, 1.8, 1.9, 3.0, 11.0, 11.15, 1.0, 800, 450, 2250);
            double braceBoulder = SledTeamSystem.ComputePoleBraceN(false, true, false, 1.8, 1.9, 3.0, 11.5, 11.15, 1.0, 800, 450, 2250);
            double braceAir = SledTeamSystem.ComputePoleBraceN(true, false, true, 1.8, 1.9, 3.0, 11.5, 11.15, 1.0, 800, 450, 2250);
            double braceTaut = SledTeamSystem.ComputePoleBraceN(true, true, false, 2.9, 2.95, 3.0, 11.5, 11.15, 1.0, 800, 450, 2250);
            double braceSlow = SledTeamSystem.ComputePoleBraceN(true, true, false, 1.8, 1.9, 3.0, 11.5, 11.15, 0.10, 800, 450, 2250);
            double braceFlat = SledTeamSystem.ComputePoleBraceN(true, true, false, 1.8, 1.9, 3.0, 11.2, 11.15, 1.0, 800, 450, 2250);
            Check("#9 downhill pole clamps unbraked cart brace to 0.9 * SustainedPullN", Math.Abs(braceCart - 405.0) < 1e-6, $"N={braceCart:0.0}");
            Check("#9 downhill pole uses BurstPullN cap when braked even on flat ground", Math.Abs(braceBraked - 2000.0) < 1e-6, $"N={braceBraked:0.0}");
            Check("#9 downhill pole zero when hasPole=false (boulder/sled)", braceBoulder == 0.0);
            Check("#9 downhill pole zero when animal airborne/swimming", braceAir == 0.0);
            Check("#9 downhill pole zero when rope already taut (>= 0.92 * len)", braceTaut == 0.0);
            Check("#9 downhill pole zero below closing threshold (<= 0.20 b/s)", braceSlow == 0.0);
            Check("#9 downhill pole zero on flat unbraked ground", braceFlat == 0.0);

            // Rope kind classification
            Check("#9 IsManagedTraceRope accepts ropewerks:coil-flax", SledTeamSystem.IsManagedTraceRope(new FakeRope(new RopeSpec { Kind = "ropewerks:coil-flax" }, RopeEnd.Loose(), RopeEnd.Loose(), 3, 4).Proxy));
            Check("#9 IsManagedTraceRope accepts horizonshulls:trace", SledTeamSystem.IsManagedTraceRope(new FakeRope(new RopeSpec { Kind = "horizonshulls:trace" }, RopeEnd.Loose(), RopeEnd.Loose(), 3, 4).Proxy));
            Check("#9 IsManagedTraceRope accepts sledwerks:gangline", SledTeamSystem.IsManagedTraceRope(new FakeRope(new RopeSpec { Kind = "sledwerks:gangline" }, RopeEnd.Loose(), RopeEnd.Loose(), 3, 4).Proxy));
            Check("#9 IsManagedTraceRope rejects snowhook", !SledTeamSystem.IsManagedTraceRope(new FakeRope(new RopeSpec { Kind = "sledwerks:snowhook" }, RopeEnd.Loose(), RopeEnd.Loose(), 3, 4).Proxy));
            Check("#9 IsManagedTraceRope rejects ship sling", !SledTeamSystem.IsManagedTraceRope(new FakeRope(new RopeSpec { Kind = "sling" }, RopeEnd.Loose(), RopeEnd.Loose(), 3, 4).Proxy));

            // #22 Claim-tag protection on sleds (private group kept, open 'everyone' group filtered out!)
            var h22 = new MockWorldHarness();
            h22.GroupsById[10] = new PlayerGroup { Uid = 10, JoinPolicy = "inviteonly" };
            h22.GroupsById[99] = new PlayerGroup { Uid = 99, JoinPolicy = "everyone" };
            h22.AddPlayer("alice", new Vec3d(0, 10, 0), new[] { 10, 99 });
            var sled22 = new FakeBody("sled", new Vec3d(0, 10, 0), new Dictionary<string, string>
            {
                [SledTeamSystem.SledTag] = "1",
                [SledTeamSystem.SledBowTag] = "north",
                [SledTeamSystem.ReadiedByTag] = "alice"
            });
            sled22.Blocks[(0, 0, 0)] = "sledwerks:sledbed-wheel-bow-north";
            h22.Bodies.Add(sled22);
            var sys22 = new SledTeamSystem();
            sys22.StartServerSide(h22.Sapi);
            var t22 = sys22.CommandTeam(sled22.Id, pace: 0);
            Check("#22 sled SyncClaimTags sets atlasWhole=0", sled22.Tags.GetValueOrDefault(SledTeamSystem.ClaimWholeTag) == "0");
            Check("#22 sled SyncClaimTags sets atlasClaimOwners=alice", sled22.Tags.GetValueOrDefault(SledTeamSystem.ClaimOwnersTag) == "alice");
            Check("#22 sled SyncClaimTags includes private group 10 and excludes open group 99", sled22.Tags.GetValueOrDefault(SledTeamSystem.ClaimGroupsTag) == "10", sled22.Tags.GetValueOrDefault(SledTeamSystem.ClaimGroupsTag));
            // #11 Wheeled sled bed detection
            var w22 = new FakeAnimal(501, "game:wolf-eurasian-adult-male", new Vec3d(0, 10, -3), gen: 3, harnessed: true, draftId: "wolf", ownerUid: "alice", groups: "10,99");
            h22.Entities[501] = w22;
            h22.Ropes.Add(new FakeRope(SledTeamSystem.GanglineSpec, RopeEnd.ToEntity(501, new Vec3d(0, 0.65, 0), 0), RopeEnd.ToBody(sled22.Id, new Vec3d(0.5, 0.5, 0), new BlockPos(0, 0, 0, 0)), 3.0, 3.5, "gang:row=0;side=-1"));
            t22 = sys22.CommandTeam(sled22.Id, pace: 0);
            var rollsField = typeof(SledTeamSystem.SledTeam).GetField("Rolls", BindingFlags.Instance | BindingFlags.NonPublic);
            bool isRolls = rollsField != null && (bool)rollsField.GetValue(t22);
            Check("#11 wheeled sledbed detected as Rolls=true", t22 != null && t22.Traces.Count == 1 && isRolls);
            var rolledMethod = typeof(BlockSledBed).GetMethod("Rolled", BindingFlags.Static | BindingFlags.NonPublic);
            double wheelRad = (double)typeof(BlockSledBed).GetField("WheelRadius", BindingFlags.Static | BindingFlags.NonPublic).GetRawConstantValue();
            double roll1 = (double)rolledMethod.Invoke(null, new object[] { new Vec3d(0, 0, 0), new Vec3d(1, 0, 0), new Vec3d(1, 0, 0) });
            double rollJump = (double)rolledMethod.Invoke(null, new object[] { new Vec3d(0, 0, 0), new Vec3d(5, 0, 0), new Vec3d(1, 0, 0) });
            Check("#11 BlockSledBed.Rolled computes forward roll radians and rejects jumps",
                Math.Abs(roll1 - (1.0 / wheelRad)) < 1e-6 && rollJump == 0.0);
            sys22.Dispose();

            // Stamina write throttling (#75 parity)
            var stEnt = new FakeAnimal(601, "game:tameddeer-elk-adult-male", new Vec3d(), harnessed: true, draftId: "elk");
            var stLink = new SledTeamSystem.TraceLink { Stamina = 1.0, LastSyncedStamina = 1.0 };
            double sVal = 1.0;
            for (int i = 0; i < 100; i++) { sVal -= 0.001; SledTeamSystem.WriteStamina(stEnt, stLink, sVal); }
            Check("#9 stamina write throttling: 100 small drain steps emit ~5 attribute writes", stEnt.Tree.SetDoubleCalls >= 4 && stEnt.Tree.SetDoubleCalls <= 6, $"writes={stEnt.Tree.SetDoubleCalls}");
            int beforeOsc = stEnt.Tree.SetDoubleCalls;
            SledTeamSystem.WriteStamina(stEnt, stLink, stLink.LastSyncedStamina - 0.005);
            SledTeamSystem.WriteStamina(stEnt, stLink, stLink.LastSyncedStamina + 0.005);
            Check("#9 stamina sub-threshold oscillation emits 0 writes", stEnt.Tree.SetDoubleCalls == beforeOsc);
            stEnt.Tree.SetDouble(SledTeamSystem.AttrStamina, 0.01);
            stLink.Stamina = stLink.LastSyncedStamina = 0.01;
            stEnt.Tree.SetDoubleCalls = 0;
            SledTeamSystem.WriteStamina(stEnt, stLink, 0.0);
            Check("#9 stamina exhaustion boundary (0.0) flushes immediately", stEnt.Tree.SetDoubleCalls == 1 && stEnt.Tree.GetDouble(SledTeamSystem.AttrStamina) == 0.0);
            stEnt.Tree.SetDouble(SledTeamSystem.AttrStamina, 0.992);
            stLink.Stamina = stLink.LastSyncedStamina = 0.992;
            stEnt.Tree.SetDoubleCalls = 0;
            SledTeamSystem.WriteStamina(stEnt, stLink, 0.9993);
            Check("#9 stamina full-recovery boundary (>=0.999 -> 1.0) flushes immediately", stEnt.Tree.SetDoubleCalls == 1 && stEnt.Tree.GetDouble(SledTeamSystem.AttrStamina) == 1.0);
            // External write honored
            stEnt.Tree.SetDouble(SledTeamSystem.AttrStamina, 0.72);
            stEnt.Tree.SetDoubleCalls = 0;
            SledTeamSystem.WriteStamina(stEnt, stLink, 0.95);
            Check("#9 stamina honors external attribute change without clobbering it", stEnt.Tree.SetDoubleCalls == 0 && Math.Abs(stLink.Stamina - 0.72) < 1e-6 && Math.Abs(stEnt.Tree.GetDouble(SledTeamSystem.AttrStamina) - 0.72) < 1e-6);

            // Modinfo & asset JSON integrity
            using var modDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(repoRoot, "SledWerks/modinfo.json")));
            Check("rc.6 modinfo version is 0.1.0-rc.6", modDoc.RootElement.GetProperty("version").GetString() == "0.1.0-rc.6");
            var lang = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(repoRoot, "SledWerks/assets/sledwerks/lang/en.json")));
            Check("en.json valid and contains required team/harness/trace-broke keys",
                lang.ContainsKey("gangline-full") && lang.ContainsKey("team-not-yours") && lang.ContainsKey("trace-broke") && lang.ContainsKey("sled-taken"));

            // SledModSystem utility invariants
            Check("SledModSystem.RotatedFacing cycles N->E->S->W->N",
                SledModSystem.RotatedFacing(BlockFacing.NORTH, 1) == BlockFacing.EAST
                && SledModSystem.RotatedFacing(BlockFacing.NORTH, 2) == BlockFacing.SOUTH
                && SledModSystem.RotatedFacing(BlockFacing.NORTH, 3) == BlockFacing.WEST
                && SledModSystem.RotatedFacing(BlockFacing.NORTH, -1) == BlockFacing.WEST);
            var wHarnessSled = new FakeAnimal(701, "game:wolf-eurasian-adult-male", new Vec3d(), gen: 2, harnessed: true, draftId: "wolf", harnessItem: "sledwerks:sledharness");
            var wHarnessHulls = new FakeAnimal(702, "game:tameddeer-elk-adult-male", new Vec3d(), harnessed: true, draftId: "elk", harnessItem: "horizonshulls:harness");
            Check("InSledHarness distinguishes sledwerks:sledharness from horizonshulls:harness",
                SledTeamSystem.InSledHarness(wHarnessSled) && !SledTeamSystem.InSledHarness(wHarnessHulls));
            Check("TryParseGangNote accepts valid rows 0..3 and rejects invalid rows/sides",
                SledTeamSystem.TryParseGangNote("gang:row=3;side=1", out int pr, out int ps) && pr == 3 && ps == 1
                && !SledTeamSystem.TryParseGangNote("gang:row=4;side=1", out _, out _)
                && !SledTeamSystem.TryParseGangNote("gang:row=-1;side=1", out _, out _)
                && !SledTeamSystem.TryParseGangNote("unrelated", out _, out _));
        }

        static void TestReviewFixesB1ToN2(string repoRoot)
        {
            string sledJson = File.ReadAllText(Path.Combine(repoRoot, "SledWerks/assets/sledwerks/config/sledanimals.json"));
            var coilSpec = new RopeSpec { Kind = "ropewerks:coil-flax", Breaks = 15000 };
            var traceSpec = new RopeSpec { Kind = SledTeamSystem.HullsTraceKind, Breaks = 9810 };

            // --- B1: 3rd & 4th elk on a non-sled cart pull (never trapped in overtakes), fan abreast, and respect r.Length in downhill outrun ---
            {
                var h = new MockWorldHarness();
                h.ObjectCache[SledTeamSystem.WhoKey] = (System.Func<long, Guid, string>)h.SimulateHullsWhoPulls;
                var sys = new SledTeamSystem();
                sys.StartServerSide(h.Sapi);
                sys.Registry.LoadFromJson(sledJson, SampleDraftJson);

                var cart = new FakeBody("vehicle", new Vec3d(0, 10, 0), new Dictionary<string, string>
                {
                    [SledTeamSystem.DraftTag] = "1",
                    [SledTeamSystem.DraftBowTag] = "east"
                }) { Velocity = new Vec3d(0.5, 0, 0) };
                h.Bodies.Add(cart);

                var elks = new FakeAnimal[4];
                for (int i = 0; i < 4; i++)
                {
                    // All 4 elk stand 3.2 blocks ahead of the bow hitch (x=1.0 -> animX=4.2) on 3.2-block RopeWerks coils (r.Full=12.0).
                    elks[i] = new FakeAnimal(801 + i, "game:tameddeer-elk-adult-male", new Vec3d(4.2, 10, 0), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
                    h.Entities[801 + i] = elks[i];
                    var r = new FakeRope(coilSpec, RopeEnd.ToEntity(801 + i, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(cart.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.2, 12.0) { Tension = 50 };
                    h.Ropes.Add(r);
                }

                var team = sys.CommandTeam(cart.Id, pace: 1);
                sys.ApplyForces(cart.Proxy, 0.05, h.Sapi);
                double[] pulls = elks.Select(e => e.Attributes.GetDouble("atlasPullFx", 0)).ToArray();
                double[] walkZ = elks.Select(e => e.Controls.WalkVector.Z).ToArray();
                for (int step = 0; step < 8; step++)
                {
                    foreach (var e in elks) e.Pos.Z += e.Pos.Motion.Z * 60.0 * 0.05;
                    sys.ApplyForces(cart.Proxy, 0.05, h.Sapi);
                }
                double[] posZ = elks.Select(e => e.Pos.Z).ToArray();
                Check("B1 all 4 elk on cart (3.2 b coil, 12 b full) emit positive atlasPullFx without trapping #3/#4 in overtakes",
                    team != null && team.Traces.Count == 4 && pulls.All(p => p > 10.0),
                    $"pulls=[{string.Join(", ", pulls.Select(p => p.ToString("0.0")))}]");
                Check("B1 4 elk on cart fan abreast symmetrically (strictly monotonic WalkVector.Z and fanned Z positions)",
                    walkZ[0] < walkZ[1] && walkZ[1] < 0 && walkZ[2] > 0 && walkZ[2] < walkZ[3]
                    && posZ[0] < posZ[1] && posZ[1] < 0 && posZ[2] > 0 && posZ[2] < posZ[3],
                    $"walkZ=[{string.Join(", ", walkZ.Select(z => z.ToString("0.0000")))}], posZ=[{string.Join(", ", posZ.Select(z => z.ToString("0.00")))}]");

                // Also verify 3 elk on horizonshulls:trace (r.Length=2.8, r.Full=3.3) all emit positive pull!
                var cartT = new FakeBody("vehicle", new Vec3d(0, 10, 20), new Dictionary<string, string>
                {
                    [SledTeamSystem.DraftTag] = "1",
                    [SledTeamSystem.DraftBowTag] = "east"
                }) { Velocity = new Vec3d(0.4, 0, 0) };
                h.Bodies.Add(cartT);
                var tElks = new FakeAnimal[3];
                for (int i = 0; i < 3; i++)
                {
                    tElks[i] = new FakeAnimal(821 + i, "game:tameddeer-elk-adult-male", new Vec3d(3.8, 10, 20), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
                    h.Entities[821 + i] = tElks[i];
                    h.Ropes.Add(new FakeRope(traceSpec, RopeEnd.ToEntity(821 + i, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(cartT.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 2.8, 3.3) { Tension = 40 });
                }
                sys.CommandTeam(cartT.Id, pace: 1);
                sys.ApplyForces(cartT.Proxy, 0.05, h.Sapi);
                double[] tPulls = tElks.Select(e => e.Attributes.GetDouble("atlasPullFx", 0)).ToArray();
                Check("B1 3rd elk on horizonshulls:trace (2.8/3.3) also emits positive pull",
                    tPulls.All(p => p > 10.0), $"pulls=[{string.Join(", ", tPulls.Select(p => p.ToString("0.0")))}]");

                // Downhill outrun: cart rolls at 4.0 b/s (> elk walk 2.4 b/s); elk #3 at ahead=3.1 on 3.2 b rope (r.Full=12.0).
                // With keep = r.Length - 0.6 = 2.6 < 3.1, elk #3 must slow below 4.0 b/s (NOT overshoot to keep=4.4 > 3.2) and emit 0 pull.
                cart.Velocity = new Vec3d(4.0, 0, 0);
                for (int i = 0; i < 4; i++)
                {
                    elks[i].Pos.SetPos(4.1, 10, 0);
                    elks[i].Pos.Motion.Set(4.0 / 60.0, 0, 0);
                }
                sys.ApplyForces(cart.Proxy, 0.05, h.Sapi);
                double elk3SpeedAfter = elks[2].Pos.Motion.X * 60.0;
                double elk3PullOutrun = elks[2].Attributes.GetDouble("atlasPullFx", -1);
                Check("B1 downhill outrun on cart respects r.Length (keep=2.6 < 3.1 slows elk #3 below cart speed 4.0, 0 pull)",
                    elk3SpeedAfter < 3.95 && elk3PullOutrun == 0.0,
                    $"elk3Speed={elk3SpeedAfter:0.000}, pull={elk3PullOutrun:0.0}");
                sys.Dispose();
            }

            // --- B2: Claimed-land cart theft exploit blocked in BeginGangline & HitchGangline ---
            {
                var h = new MockWorldHarness();
                h.ObjectCache[SledTeamSystem.WhoKey] = (System.Func<long, Guid, string>)h.SimulateHullsWhoPulls;
                // Exact Horizons & Hulls cart behavior: horizonshulls.mayhandle returns true for non-ship carts.
                h.ObjectCache[SledTeamSystem.HullsMayHandleKey] = (System.Func<IServerPlayer, Guid, bool>)((_, _) => true);
                var sys = new SledTeamSystem();
                sys.StartServerSide(h.Sapi);
                sys.Registry.LoadFromJson(sledJson, SampleDraftJson);

                var alice = h.AddPlayer("alice", new Vec3d(0, 10, 0));
                var bob = h.AddPlayer("bob", new Vec3d(2, 10, 0));
                // Alice's claim covers x <= 1; x >= 2 is unclaimed outside the claim.
                h.ClaimsTryAccess = (p, pos) => p?.PlayerUID == "alice" || (pos != null && pos.X >= 2);

                var aliceCart = new FakeBody("vehicle", new Vec3d(0, 10, 0), new Dictionary<string, string>
                {
                    [SledTeamSystem.DraftTag] = "1",
                    [SledTeamSystem.DraftBowTag] = "east",
                    [SledTeamSystem.DraftLastDriverTag] = "alice"
                });
                var aliceSled = new FakeBody("sled", new Vec3d(0, 10, 5), new Dictionary<string, string>
                {
                    [SledTeamSystem.SledTag] = "1",
                    [SledTeamSystem.TeamOwnerTag] = "sledwerks",
                    [SledTeamSystem.SledBowTag] = "east",
                    [SledTeamSystem.ReadiedByTag] = "alice"
                });
                h.Bodies.AddRange(new[] { aliceCart, aliceSled });

                var bobWolf = new FakeAnimal(851, "game:wolf-eurasian-adult-male", new Vec3d(3, 10, 0), gen: 2, harnessed: true, draftId: "wolf", ownerUid: "bob");
                var aliceWolf = new FakeAnimal(852, "game:wolf-eurasian-adult-male", new Vec3d(3, 10, 5), gen: 2, harnessed: true, draftId: "wolf", ownerUid: "alice");
                h.Entities[851] = bobWolf; h.Entities[852] = aliceWolf;

                sys.BeginGangline(bob, aliceCart.Proxy, new Vec3d(0.5, 0.5, 0.5), new BlockPos(0, 0, 0, 0));
                var stolenCartRope = sys.HitchGangline(bob, bobWolf, aliceCart.Proxy, new Vec3d(0.5, 0.5, 0.5), new BlockPos(0, 0, 0, 0));
                var stolenSledRope = sys.HitchGangline(bob, bobWolf, aliceSled.Proxy, new Vec3d(0.5, 0.5, 0.5), new BlockPos(0, 0, 0, 0));
                var ownSledRope = sys.HitchGangline(alice, aliceWolf, aliceSled.Proxy, new Vec3d(0.5, 0.5, 0.5), new BlockPos(0, 0, 0, 0));
                Check("B2 stranger Bob cannot clip or hitch sledwerks:gangline onto Alice's cart on Alice's claim",
                    stolenCartRope == null && h.Errors.TryGetValue("bob", out var bErrs) && bErrs.Contains("sledwerks-gangline-need-sled") && h.Ropes.All(r => r.B.BodyId != aliceCart.Id));
                Check("B2 stranger Bob cannot hitch onto Alice's claimed sled, while Alice can",
                    stolenSledRope == null && ownSledRope != null);
                sys.Dispose();
            }

            // --- B3: StakeSnowHook strictly sled-only + sled claim/team authorization ---
            {
                var h = new MockWorldHarness();
                h.ObjectCache[SledTeamSystem.WhoKey] = (System.Func<long, Guid, string>)h.SimulateHullsWhoPulls;
                h.ObjectCache[SledTeamSystem.HullsMayHandleKey] = (System.Func<IServerPlayer, Guid, bool>)((_, _) => true);
                var sys = new SledTeamSystem();
                sys.StartServerSide(h.Sapi);
                sys.Registry.LoadFromJson(sledJson, SampleDraftJson);

                var alice = h.AddPlayer("alice", new Vec3d(0, 10, 0));
                var bob = h.AddPlayer("bob", new Vec3d(3, 10, 0));
                // Alice's claim covers x <= 1; snow block at x = 3, y = 9 is outside Alice's claim.
                h.ClaimsTryAccess = (p, pos) => p?.PlayerUID == "alice" || (pos != null && pos.X >= 2);
                var snowOutsideClaim = new BlockPos(3, 9, 0, 0);

                var aliceCart = new FakeBody("vehicle", new Vec3d(0, 10, 0), new Dictionary<string, string>
                {
                    [SledTeamSystem.DraftTag] = "1",
                    [SledTeamSystem.DraftBowTag] = "east",
                    [SledTeamSystem.DraftBrakeTag] = "0"
                });
                var aliceShip = new FakeBody("ship", new Vec3d(1, 10, 1), new Dictionary<string, string>
                {
                    ["horizonshulls.bow"] = "north",
                    [SledTeamSystem.DraftBrakeTag] = "0"
                });
                h.Bodies.AddRange(new[] { aliceCart, aliceShip });
                var elkC = new FakeAnimal(861, "game:tameddeer-elk-adult-male", new Vec3d(3, 10, 0), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
                var elkS = new FakeAnimal(862, "game:tameddeer-elk-adult-male", new Vec3d(1, 10, -2), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
                h.Entities[861] = elkC; h.Entities[862] = elkS;
                h.Ropes.Add(new FakeRope(traceSpec, RopeEnd.ToEntity(861, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(aliceCart.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.0, 4.0));
                h.Ropes.Add(new FakeRope(traceSpec, RopeEnd.ToEntity(862, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(aliceShip.Id, new Vec3d(0, 0.5, -1), new BlockPos(0, 0, -1, 0)), 3.0, 4.0));
                sys.CommandTeam(aliceCart.Id, pace: 0);
                sys.CommandTeam(aliceShip.Id, pace: 0);

                // Even with cart & ship active in teams within 3 blocks of unclaimed snow, StakeSnowHook must never match, tag, or brake them.
                var hookAuto = sys.StakeSnowHook(bob, null, snowOutsideClaim);
                var hookExplicit = sys.StakeSnowHook(bob, null, snowOutsideClaim, explicitBody: aliceCart.Proxy);
                Check("B3 StakeSnowHook ignores foreign carts/ships in teams (neither tagged nor braked)",
                    hookAuto == null && hookExplicit == null
                    && !aliceCart.Tags.ContainsKey(SledTeamSystem.SnowHookTag)
                    && aliceCart.Tags.GetValueOrDefault(SledTeamSystem.DraftBrakeTag) == "0"
                    && !aliceShip.Tags.ContainsKey(SledTeamSystem.SnowHookTag)
                    && aliceShip.Tags.GetValueOrDefault(SledTeamSystem.DraftBrakeTag) == "0");

                // Claimed sled inside Alice's claim (x=0) with unclaimed snow at x=3: stranger Bob refused, owner Alice allowed.
                var aliceSled = new FakeBody("sled", new Vec3d(0, 10, 0), new Dictionary<string, string>
                {
                    [SledTeamSystem.SledTag] = "1",
                    [SledTeamSystem.TeamOwnerTag] = "sledwerks",
                    [SledTeamSystem.SledBowTag] = "east",
                    [SledTeamSystem.ReadiedByTag] = "alice"
                });
                h.Bodies.Add(aliceSled);
                var bobHookAuto = sys.StakeSnowHook(bob, null, snowOutsideClaim);
                var bobHookExplicit = sys.StakeSnowHook(bob, null, snowOutsideClaim, explicitBody: aliceSled.Proxy);
                Check("B3 stranger outside claim cannot stake snowhook onto Alice's claimed sled",
                    bobHookAuto == null && bobHookExplicit == null && !aliceSled.Tags.ContainsKey(SledTeamSystem.SnowHookTag));
                var aliceHook = sys.StakeSnowHook(alice, null, snowOutsideClaim, explicitBody: aliceSled.Proxy);
                Check("B3 owner Alice can stake snowhook onto her own claimed sled",
                    aliceHook != null && aliceSled.Tags.ContainsKey(SledTeamSystem.SnowHookTag));
                bool bobPulled = sys.PullSnowHookAt(bob, snowOutsideClaim);
                bool alicePulled = sys.PullSnowHookAt(alice, snowOutsideClaim);
                Check("B3 stranger outside claim cannot pull Alice's staked snowhook, while Alice can",
                    !bobPulled && alicePulled && !aliceSled.Tags.ContainsKey(SledTeamSystem.SnowHookTag));

                // Unclaimed sled carrying Alice's wolf: stranger Bob refused by MayHandleTeam.
                var openSled = new FakeBody("sled", new Vec3d(10, 10, 0), new Dictionary<string, string>
                {
                    [SledTeamSystem.SledTag] = "1",
                    [SledTeamSystem.TeamOwnerTag] = "sledwerks",
                    [SledTeamSystem.SledBowTag] = "east"
                });
                h.Bodies.Add(openSled);
                var aliceWolfOpen = new FakeAnimal(863, "game:wolf-eurasian-adult-male", new Vec3d(13, 10, 0), gen: 2, harnessed: true, draftId: "wolf", ownerUid: "alice");
                h.Entities[863] = aliceWolfOpen;
                h.Ropes.Add(new FakeRope(SledTeamSystem.GanglineSpec, RopeEnd.ToEntity(863, new Vec3d(0, 0.65, 0), 0), RopeEnd.ToBody(openSled.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.0, 3.5, "gang:row=0;side=-1"));
                var bobHookTeam = sys.StakeSnowHook(bob, null, new BlockPos(12, 9, 0, 0), explicitBody: openSled.Proxy);
                Check("B3 stranger Bob cannot stake snowhook onto unclaimed sled carrying Alice's wolf",
                    bobHookTeam == null && !openSled.Tags.ContainsKey(SledTeamSystem.SnowHookTag));
                sys.Dispose();
            }

            // --- N1 & N2: FinalizeTeam stamps DraftLastDriverTag when hitched while driving, and GiveRopesTheirPlaces prefers live PlayerByUid ---
            {
                var h = new MockWorldHarness();
                h.ObjectCache[SledTeamSystem.WhoKey] = (System.Func<long, Guid, string>)h.SimulateHullsWhoPulls;
                h.ObjectCache[SledTeamSystem.HullsMayHandleKey] = (System.Func<IServerPlayer, Guid, bool>)((_, _) => true);
                h.GroupsById[77] = new PlayerGroup { Uid = 77, JoinPolicy = "inviteonly" };
                var sys = new SledTeamSystem();
                sys.StartServerSide(h.Sapi);
                sys.Registry.LoadFromJson(sledJson, SampleDraftJson);

                // N1: Alice takes reins on an empty cart on claimed land -> no DraftLastDriverTag yet; once an elk is hitched, FinalizeTeam stamps it.
                var aliceNoGroup = h.AddPlayer("alice", new Vec3d(0, 10, 0));
                var cart = new FakeBody("vehicle", new Vec3d(0, 10, 0), new Dictionary<string, string>
                {
                    [SledTeamSystem.DraftTag] = "1",
                    [SledTeamSystem.DraftBowTag] = "east"
                });
                h.Bodies.Add(cart);
                h.ClaimsGranted = false;
                bool took = sys.UseReinsFromSeat(aliceNoGroup, cart.Id, new BlockPos(0, 0, 0, 0));
                bool emptyUnstamped = !cart.Tags.ContainsKey(SledTeamSystem.DraftLastDriverTag);
                var aliceElk = new FakeAnimal(871, "game:tameddeer-elk-adult-male", new Vec3d(3, 10, 0), harnessed: true, draftId: "elk", ownerUid: "alice", harnessItem: "horizonshulls:harness");
                h.Entities[871] = aliceElk;
                h.Ropes.Add(new FakeRope(traceSpec, RopeEnd.ToEntity(871, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(cart.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.0, 4.0));
                sys.CommandTeam(cart.Id, pace: 0);
                Check("N1 FinalizeTeam stamps horizonshulls.lastdriver once animal is hitched while driver holds reins",
                    took && emptyUnstamped && cart.Tags.GetValueOrDefault(SledTeamSystem.DraftLastDriverTag) == "alice",
                    $"tag={cart.Tags.GetValueOrDefault(SledTeamSystem.DraftLastDriverTag)}");

                // N2: held.Driver is stale (aliceNoGroup without group 77), while live PlayerByUid("alice") now has private group 77 matching mate's elk.
                h.AddPlayer("alice", new Vec3d(0, 10, 0), new[] { 77 });
                var mateElk = new FakeAnimal(872, "game:tameddeer-elk-adult-male", new Vec3d(3, 10, 1), harnessed: true, draftId: "elk", ownerUid: "mate", harnessItem: "horizonshulls:harness", groups: "77");
                h.Entities[872] = mateElk;
                // Give aliceElk group 77 too so Whose.Together allows aliceElk + mateElk, isolating N2's held.Driver check!
                aliceElk.WatchedAttributes.SetString("atlasHarnessGroups", "77");
                var mateRope = new FakeRope(traceSpec, RopeEnd.ToEntity(872, new Vec3d(0, 1.15, 0), 0), RopeEnd.ToBody(cart.Id, new Vec3d(1, 0.5, 0), new BlockPos(1, 0, 0, 0)), 3.0, 4.0);
                h.Ropes.Add(mateRope);
                sys.CommandTeam(cart.Id, pace: 0);
                Check("N2 GiveRopesTheirPlaces resolves live PlayerByUid(held.DriverUid) instead of stale held.Driver",
                    mateRope.B.Tie == RopeTie.Body && sys.GetTeam(cart.Id).Traces.Count == 2,
                    $"tie={mateRope.B.Tie}, count={sys.GetTeam(cart.Id)?.Traces.Count}");
                sys.Dispose();
            }
        }

        static int Main(string[] args)
        {
            string repoRoot = args.Length > 0 ? args[0] : Directory.GetCurrentDirectory();
            if (!Lang.AvailableLanguages.ContainsKey("en"))
            {
                var (tr, trCtl) = MockProxy.Create<ITranslationService>();
                trCtl.Handlers["LanguageCode"] = _ => "en";
                trCtl.Handlers["HasTranslation"] = _ => true;
                trCtl.Handlers["Get"] = a => (string)a[0];
                trCtl.Handlers["GetIfExists"] = a => (string)a[0];
                trCtl.Handlers["GetMatching"] = a => (string)a[0];
                Lang.AvailableLanguages["en"] = tr;
            }
            TestRegistryAndSpecies(repoRoot);
            TestVersionPairMatrixAndLifecycle();
            TestUniversalCartShipBoulderAndDualRope(repoRoot);
            TestBowBrakePoleAndClaimInvariants(repoRoot);
            TestReviewFixesB1ToN2(repoRoot);
            Console.WriteLine($"SUMMARY: {pass} PASS, {fail} FAIL");
            return fail == 0 ? 0 : 1;
        }
    }
}
