using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using AtlasCore.Api;
using HarmonyLib;
using OpenTK.Graphics.OpenGL;
using SledWerks;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SledHands
{
    /// <summary>The server's side of the same game: snow, animals and what the player is given. It never drives, harnesses or moves anything.</summary>
    public sealed class Yard : ModSystem
    {
        public static ICoreServerAPI Sapi;
        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
        public override double ExecuteOrder() => 0;
        /// <summary>Laid snow has to stay as it was laid, whatever the weather of this world would make of it.</summary>
        public override void AssetsLoaded(ICoreAPI api) => api.World.Config.SetBool("snowAccum", false);
        public override void StartServerSide(ICoreServerAPI api) => Sapi = api;
        public override void Dispose() => Sapi = null;

        public static int Id(string code) => Sapi.World.GetBlock(new AssetLocation(code))?.Id ?? throw new Exception("no block " + code);

        /// <summary>Snow as far as the sled is to run, with free air above.</summary>
        public static void Snow(int x0, int x1, int y, int z0, int z1, string ground = "game:snowblock")
        {
            var ba = Sapi.World.BulkBlockAccessor; int snow = Id(ground);
            for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) { ba.SetBlock(snow, new BlockPos(x, y, z, 0)); for (int k = 1; k < 7; k++) ba.SetBlock(0, new BlockPos(x, y + k, z, 0)); }
            ba.Commit();
        }

        public static EntityAgent Animal(string code, Vec3d at, int generation, bool raised = false)
        {
            var type = Sapi.World.GetEntityType(new AssetLocation(code)) ?? throw new Exception("no creature " + code); var e = (EntityAgent)Sapi.World.ClassRegistry.CreateEntity(type);
            e.Pos.SetPos(at); e.PositionBeforeFalling.Set(at); if (generation > 0) e.WatchedAttributes.SetInt("generation", generation); if (raised) e.WatchedAttributes.SetBool("sledwerksTrusts", true); Sapi.World.SpawnEntity(e); return e;
        }
    }

    /// <summary>Plays like a person: looks around and presses the same keys and mouse buttons, through the game's own input handlers.</summary>
    public sealed class Hands : ModSystem
    {
        ICoreClientAPI capi; object game; MethodInfo down, up, mouse; Harmony harmony; static Hands me; IEnumerator<double> run; double wait; readonly HashSet<string> held = new();
        IAtlasPhysicsApi Seen => capi.ObjectCache["atlasphysics.api"] as IAtlasPhysicsApi; static IAtlasPhysicsApi Known => Yard.Sapi.ObjectCache["atlasphysics.api"] as IAtlasPhysicsApi; static SledTeamSystem Sleds => Yard.Sapi.ModLoader.GetModSystem<SledTeamSystem>();
        EntityPlayer Me => capi.World.Player.Entity;
        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;
        public override double ExecuteOrder() => 1;
        void Log(FormattableString s) => capi.Logger.Notification("[hands] " + FormattableString.Invariant(s));
        void Check(string name, bool ok, FormattableString what) => capi.Logger.Notification($"[hands] {(ok ? "PASS" : "FAIL")} {name}: " + FormattableString.Invariant(what));

        /// <summary>A check that everything after it needs. Without it the part ends here, instead of failing for minutes at things that cannot work.</summary>
        void Need(string name, bool ok, FormattableString what) { Check(name, ok, what); if (!ok) throw new Enough(name); }
        sealed class Enough : Exception { public Enough(string name) : base(name) { } }

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api; me = this; game = api.World; var t = game.GetType(); down = t.GetMethod("OnKeyDown", new[] { typeof(KeyEvent) }); up = t.GetMethod("OnKeyUp", new[] { typeof(KeyEvent) }); mouse = t.GetMethod("UpdateMouseButtonState", new[] { typeof(EnumMouseButton), typeof(bool) });
            api.Event.RegisterGameTickListener(dt =>
            {
                if (run != null) Centre(); if (run == null || (wait -= dt) > 0) return;
                try { if (run.MoveNext()) wait = run.Current; else { run = null; Log($"DONE"); } } catch (Exception e) { capi.Logger.Notification("[hands] FAIL " + (e is Enough ? "ended here, everything after it needs this: " + e.Message : "exception " + e)); run = null; foreach (string k in held.ToArray()) Key(k, false); Log($"DONE"); }
            }, 10);
            api.Event.InGameError += (_, code, text) => { said = code; if (run != null) Log($"the game says: {code} {text}"); }; api.Event.RegisterRenderer(tape, EnumRenderStage.Done, "sledhands-tape"); api.Event.RegisterRenderer(frames, EnumRenderStage.Before, "sledhands-frames");
            // A window without a screen never holds the mouse. For the player's hands it has to look as if it did.
            harmony = new Harmony("sledhands"); var clicks = AccessTools.TypeByName("Vintagestory.Client.NoObf.SystemMouseInWorldInteractions"); foreach (var name in new[] { "OnFinalizeFrame", "OnGameTick" }) harmony.Patch(AccessTools.Method(clicks, name), prefix: new HarmonyMethod(typeof(Hands), nameof(ClicksReachTheWorld)));
            harmony.Patch(AccessTools.Method("Vintagestory.Client.NoObf.SystemPlayerControl:SendServerPackets"), prefix: new HarmonyMethod(typeof(Hands), nameof(KeysReachThePlayer))); harmony.Patch(AccessTools.PropertyGetter(capi.Input.GetType(), "MouseGrabbed"), postfix: new HarmonyMethod(typeof(Hands), nameof(HoldsTheMouse)));
            api.ChatCommands.Create("hands").WithArgs(api.ChatCommands.Parsers.Word("part")).HandleWith(a => { capi.Settings.Bool["immersiveMouseMode"] = true; capi.Input.MouseWorldInteractAnyway = true; run = ((string)a[0] == "breed" ? Breed() : (string)a[0] == "pup" ? Pup() : (string)a[0] == "size" ? Size() : Sled((string)a[0] is "dogs" or "bags" or "wide" or "cart", (string)a[0] == "wide", (string)a[0] is "bags" or "strap", (string)a[0] != "strap", (string)a[0] == "cart")).GetEnumerator(); wait = 0; return TextCommandResult.Success("ok"); });
        }
        public override void Dispose() { harmony?.UnpatchAll("sledhands"); me = null; }
        static void HoldsTheMouse(ref bool __result) { if (me?.run != null) __result = true; }
        static void ClicksReachTheWorld() { if (me?.run == null) return; me.Centre(); me.capi.Input.MouseWorldInteractAnyway = true; }
        /// <summary>Jumping, sneaking and sprinting only count while the game holds the mouse. Set them just before they are sent, so that the server hears the same.</summary>
        static void KeysReachThePlayer(EntityControls now) { if (me?.run == null || me.Me.MountedOn != null) return; var c = now; c.Jump = me.held.Contains("jump") && me.Me.PrevFrameCanStandUp; c.Sneak = me.held.Contains("sneak"); c.Sprint = me.held.Contains("sprint"); }
        void Centre()
        {
            foreach (var (name, v) in new[] { ("MouseCurrentX", capi.Render.FrameWidth / 2), ("MouseCurrentY", capi.Render.FrameHeight / 2) })
            { var t = game.GetType(); var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic; if (t.GetField(name, flags) is { } f) f.SetValue(game, v); else t.GetProperty(name, flags)?.SetValue(game, v); }
        }

        void Key(string hotkey, bool press) { if (press == held.Contains(hotkey)) return; if (press) held.Add(hotkey); else held.Remove(hotkey); (press ? down : up).Invoke(game, new object[] { new KeyEvent { KeyCode = capi.Input.GetHotKeyByCode(hotkey).CurrentMapping.KeyCode } }); }
        void Look(Vec3d at)
        {
            var eye = Me.Pos.XYZ.Add(0, Me.LocalEyePos.Y, 0); double dx = at.X - eye.X, dy = at.Y - eye.Y, dz = at.Z - eye.Z; float yaw = (float)Math.Atan2(dx, dz), pitch = (float)(Math.PI - Math.Atan2(dy, Math.Sqrt(dx * dx + dz * dz)));
            Me.Pos.Yaw = yaw; Me.Pos.Pitch = pitch; capi.Input.MouseYaw = yaw; capi.Input.MousePitch = pitch;
        }
        IEnumerable<double> Click() { mouse.Invoke(game, new object[] { EnumMouseButton.Right, true }); yield return .12; mouse.Invoke(game, new object[] { EnumMouseButton.Right, false }); yield return .5; }
        IEnumerable<double> Tap(string key) { Key(key, true); yield return .12; Key(key, false); yield return .3; }
        /// <summary>Where to walk next to get to a place: straight there, or to a corner a block off the sled when that stands in between.</summary>
        Vec3d Round(Vec3d to, out bool clear)
        {
            clear = true; var sled = Seat; if (sled == null) return to; var cells = sled.GetBlockPositions().ToList(); if (cells.Count == 0) return to;
            double x0 = cells.Min(c => c.X), x1 = cells.Max(c => c.X) + 1, z0 = cells.Min(c => c.Z), z1 = cells.Max(c => c.Z) + 1; Vec3d me = sled.WorldToLocal(Me.Pos.XYZ), t = sled.WorldToLocal(new Vec3d(to.X, Me.Pos.Y, to.Z));
            double Far(Vec3d a, Vec3d b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
            // A player is .6 wide. The last bit of the way does not count: whoever is to be reached may lean against the sled.
            bool Free(Vec3d a, Vec3d b) { double d = Far(a, b), end = ReferenceEquals(b, t) ? d - .6 : d; for (double s = .1; s < end; s += .1) { double x = a.X + (b.X - a.X) * s / d, z = a.Z + (b.Z - a.Z) * s / d; if (x > x0 - .28 && x < x1 + .28 && z > z0 - .28 && z < z1 + .28) return false; } return true; }
            if (clear = Free(me, t)) return to;
            var corners = new[] { new Vec3d(x0 - 1, me.Y, z0 - 1), new Vec3d(x1 + 1, me.Y, z0 - 1), new Vec3d(x1 + 1, me.Y, z1 + 1), new Vec3d(x0 - 1, me.Y, z1 + 1) };
            double Rest(int c, int more) => Free(corners[c], t) ? Far(corners[c], t) : more == 0 ? 1e9 : Math.Min(Far(corners[c], corners[(c + 1) % 4]) + Rest((c + 1) % 4, more - 1), Far(corners[c], corners[(c + 3) % 4]) + Rest((c + 3) % 4, more - 1));
            int best = -1; double least = 1e8; for (int c = 0; c < 4; c++) { double d = Far(me, corners[c]); if (d < .4 || !Free(me, corners[c])) continue; d += Rest(c, 2); if (d < least) (best, least) = (c, d); }
            return best < 0 ? to : sled.LocalToWorld(corners[best]);
        }
        IEnumerable<double> Walk(Func<Vec3d> to, bool jump = false, double near = .35)
        {
            var was = Me.Pos.XYZ; bool left = true;
            for (int i = 0; i < 400; i++)
            {
                // against something: a step aside, now to one side and now to the other
                if (i % 30 == 29) { if (was.DistanceTo(Me.Pos.XYZ) < .3) { string side = left ? "walkleft" : "walkright"; left = !left; Key(side, true); yield return .5; Key(side, false); } was = Me.Pos.XYZ; }
                var t = to(); double dx = t.X - Me.Pos.X, dz = t.Z - Me.Pos.Z; var by = Round(t, out bool clear); if (clear && Math.Sqrt(dx * dx + dz * dz) < near) break; t = by; Look(new Vec3d(t.X, Me.Pos.Y + Me.LocalEyePos.Y - .3, t.Z)); Key("walkforward", true); Key("jump", jump); yield return .02;
            }
            Key("walkforward", false); Key("jump", false); yield return .3;
        }
        IEnumerable<double> Shot(string n, bool text = false) { var f = game.GetType().GetField("ShouldRender2DOverlays"); f.SetValue(game, text); yield return .3; Log($"SHOT {n}"); yield return 1.4; f.SetValue(game, true); }
        /// <summary>Has the server do something, in its own time.</summary>
        IEnumerable<double> Server(Action what) { bool done = false; Exception why = null; Yard.Sapi.Event.EnqueueMainThreadTask(() => { try { what(); } catch (Exception e) { why = e; } done = true; }, "sledhands"); while (!done) yield return .05; if (why != null) throw why; }
        IEnumerable<double> Take(int slot) { capi.World.Player.InventoryManager.ActiveHotbarSlotNumber = slot; yield return .35; }
        void Give(params (string Code, int Count)[] what)
        {
            var p = (IServerPlayer)Yard.Sapi.World.AllOnlinePlayers[0]; var bar = p.InventoryManager.GetHotbarInventory();
            for (int i = 0; i < 10; i++) { bar[i].Itemstack = null; if (i < what.Length && what[i].Code != null) { var code = new AssetLocation(what[i].Code); var item = Yard.Sapi.World.GetItem(code); bar[i].Itemstack = item != null ? new ItemStack(item, what[i].Count) : new ItemStack(Yard.Sapi.World.GetBlock(code) ?? throw new Exception("nothing called " + code), what[i].Count); } bar[i].MarkDirty(); }
        }
        /// <summary>Tips and windows out of the picture, as a player would click them away.</summary>
        void Tidy() { capi.Settings.Int["viewDistance"] = 160; foreach (var g in capi.Gui.OpenedGuis.ToArray()) if (g.GetType().Name is var gn && new[] { "Chat", "Map", "Tutorial", "Help", "Discovery", "FirstLaunch" }.Any(gn.Contains)) g.TryClose(); }
        /// <summary>What a part before this one has left behind: its sled, its wolves, its ropes in the snow and what fell down. Else this one takes them for its own, or clicks on them.</summary>
        void Clear() { foreach (var r in Known.Ropes.ToList()) Known.RemoveRope(r.Id); foreach (var b in Known.GetAllBodies().ToList()) Known.RemoveBody(b.Id); var me = Yard.Sapi.World.AllOnlinePlayers[0].Entity.Pos.XYZ; foreach (var e in Yard.Sapi.World.GetEntitiesAround(me, 400, 100, e => e is EntityItem || e.Code.Path.StartsWith("wolf-"))) e.Die(EnumDespawnReason.Removed); }
        ISubGridBody Seat => Known.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey(SledTeamSystem.SledTag));

        /// <summary>Writes down how it came about when the player ends up in the ground.</summary>
        void WatchTheGround(double ground)
        {
            var last = new Queue<string>(); double was = Me.Pos.Y; int told = 0; long next = 0;
            frames.Each = () =>
            {
                var p = Me.Pos; var sled = Seen?.GetAllBodies().FirstOrDefault(b => b.Tags.ContainsKey(SledTeamSystem.SledTag)); var at = sled?.WorldToLocal(p.XYZ);
                if (capi.World.ElapsedMilliseconds >= next)
                {
                    next = capi.World.ElapsedMilliseconds + 40; var srv = ((IServerPlayer)Yard.Sapi.World.AllOnlinePlayers[0]).Entity.Pos; var close = capi.World.GetEntitiesAround(p.XYZ, 2, 2, e => e != Me).Select(e => $"{e.Code.Path[..Math.Min(8, e.Code.Path.Length)]} {e.Pos.X - p.X:0.0}/{e.Pos.Y - p.Y:0.0}/{e.Pos.Z - p.Z:0.0}");
                    last.Enqueue(FormattableString.Invariant($"y {p.Y - ground:0.00} (server {srv.Y - ground:0.00}) on the sled's grid {at?.X:0.00}/{at?.Y:0.00}/{at?.Z:0.00} motion {p.Motion.X:0.000}/{p.Motion.Y:0.000}/{p.Motion.Z:0.000} ground {Me.OnGround} aboard {(sled == null ? null : Seen.WhereAboard(Me.EntityId, sled.Id)) != null} hp {Health():0.0} near {string.Join(", ", close)}")); while (last.Count > 45) last.Dequeue();
                }
                if (p.Y < ground - .25 && was >= ground - .25 && told++ < 3) { Log($"  IN THE GROUND. What came before:"); foreach (string l in last) Log($"    {l}"); }
                was = p.Y;
            };
        }

        /// <summary>Nothing but pictures: a sled one bed wide and one two beds wide, a player and a wolf beside them, and the player at the bar. They show whether the size is right.</summary>
        IEnumerable<double> Size()
        {
            Tidy(); yield return 2; int x0 = (int)Me.Pos.X, z0 = (int)Me.Pos.Z, y = 0; EntityAgent wolf = null; var ba = Yard.Sapi.World.BlockAccessor; IServerPlayer Player() => (IServerPlayer)Yard.Sapi.World.AllOnlinePlayers[0];
            void Set(int x, int z, string part) => ba.SetBlock(Yard.Id("sledwerks:" + part + "-east"), new BlockPos(x0 + x, y, z0 + z, 0)); void Row(int x, int z, string half) { Set(x, z, "sledhandlebar-low" + half); Set(x + 1, z, "sledbed-iron-bed" + half); Set(x + 2, z, "sledbed-iron-bow" + half); }
            void Empty() { for (int x = -3; x <= 8; x++) for (int z = -3; z <= 8; z++) ba.SetBlock(0, new BlockPos(x0 + x, y, z0 + z, 0)); }
            // where the player and the wolf stand for a picture. The wolf has a mind of its own, so it is put there again right before
            IEnumerable<double> Stand(double px, double pz, double wx, double wz) { foreach (var w in Server(() => { Player().Entity.TeleportToDouble(x0 + px, y + .05, z0 + pz); wolf.TeleportToDouble(x0 + wx, y + .05, z0 + wz); wolf.Pos.Yaw = GameMath.PIHALF; })) yield return w; yield return .7; }
            foreach (var w in Server(() => { Clear(); y = ba.GetTerrainMapheightAt(new BlockPos(x0, 0, z0, 0)) + 1; Yard.Snow(x0 - 30, x0 + 30, y - 1, z0 - 30, z0 + 30); Give(); Row(0, 0, ""); Row(0, 4, "left"); Row(0, 5, "right"); wolf = Yard.Animal("game:wolf-eurasian-adult-male", new Vec3d(x0 + 1.5, y + .1, z0 + 3.1), 3, true); })) yield return w;
            foreach (var w in Stand(1.2, 1.9, 1.5, 3.1)) yield return w; yield return 2; foreach (var w in Tap("cyclecamera")) yield return w;
            void To(double dx, double dz) => Look(new Vec3d(Me.Pos.X + dx, Me.Pos.Y + Me.LocalEyePos.Y - .25 * (Math.Abs(dx) + Math.Abs(dz)), Me.Pos.Z + dz));
            foreach (var w in Stand(1.2, 1.9, 1.5, 3.1)) yield return w; To(4, 0); foreach (var w in Shot("z0-between-both")) yield return w;
            foreach (var (name, wide) in new[] { ("z1-one-bed-wide", false), ("z2-two-beds-wide", true) })
            {
                foreach (var w in Server(() => { Empty(); if (wide) { Row(0, 0, "left"); Row(0, 1, "right"); } else Row(0, 0, ""); })) yield return w; double mid = wide ? 1 : .5;
                foreach (var w in Stand(3.9, mid, -1, mid)) yield return w; To(0, -4); foreach (var w in Shot(name)) yield return w;
            }
            // and on it: the bar and the footboards against somebody who really stands there
            ISubGridBody sled = null; foreach (var w in Stand(-1.2, .5, -1, 2.6)) yield return w; foreach (var w in Server(() => Sleds.LaunchSled(Player(), new BlockPos(x0, y, z0, 0), out sled))) yield return w; yield return 1.5; foreach (var w in Server(() => { if (sled != null) Sleds.UseHandlebarAboard(Player(), sled, sled.GetBlockPositions().First(c => sled.GetBlockCode(c.X, c.Y, c.Z).Contains("handlebar-lowleft")).Copy(), false); wolf.TeleportToDouble(x0 + 1, y + .05, z0 - .8); })) yield return w; yield return 1;
            Check("the wide sled is readied, and the player stands at its bar", sled?.BlockCount == 6 && Sleds.GetTeam(sled.Id)?.DriverUid == capi.World.Player.PlayerUID, $"{sled?.BlockCount} blocks, {sled?.Mass:0} kg"); To(4, 0); foreach (var w in Shot("z3-at-the-bar")) yield return w; To(1, -4); foreach (var w in Shot("z4-at-the-bar-from-the-side")) yield return w; foreach (var w in Tap("cyclecamera")) yield return w; foreach (var w in Tap("cyclecamera")) yield return w;
        }

        /// <summary>A sled from nothing but parts in the hand, four wolves with minds of their own, and a run over the snow.</summary>
        string said;
        IEnumerable<double> Sled(bool raised, bool wide = false, bool bags = false, bool ride = true, bool cart = false)
        {
            // a cart is built by the same hands from the bed on wheels, and stands on soil
            string shoe = cart ? "wheel" : "iron", foot = cart ? "roll" : "";
            yield return 2; Tidy(); foreach (var w in Server(() => { var c = Yard.Sapi.World.Calendar; c.Add((float)GameMath.Mod(11 - c.HourOfDay, c.HoursPerDay)); })) yield return w;
            int x0 = (int)Me.Pos.X + 4, z0 = (int)Me.Pos.Z, y = 0; bool there = false; EntityAgent[] wolves = null;
            foreach (var w in Server(() => Yard.Sapi.WorldManager.LoadChunkColumnPriority((x0 - 40) >> 5, (z0 - 100) >> 5, (x0 + 260) >> 5, (z0 + 100) >> 5, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => there = true }))) yield return w; for (int i = 0; i < 400 && !there; i++) yield return .1;
            foreach (var w in Server(() => { Clear(); y = Yard.Sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(x0, 0, z0, 0)); Yard.Snow(x0 - 30, x0 + 240, y, z0 - 80, z0 + 80, cart ? "game:soil-medium-normal" : "game:snowblock"); if (wide) Give(("sledwerks:sledbed-iron-bed-north", 4), ("sledwerks:sledhandlebar-low-north", 2), ("game:planks-oak-we", 4), ("sledwerks:sledharness", 2), ("sledwerks:sledharness", 2), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1));
                else Give(($"sledwerks:sledbed-{shoe}-bed-north", 2), ("sledwerks:sledhandlebar-low-north", 1), (null, 0), ("sledwerks:sledharness", 2), ("sledwerks:sledharness", 2), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1)); ((IServerPlayer)Yard.Sapi.World.AllOnlinePlayers[0]).Entity.TeleportToDouble(x0 - 2.5, y + 1.1, z0 + 1.5); })) yield return w; yield return 3;

            Log($"snow under the feet: {Yard.Sapi.World.BlockAccessor.GetBlock(new BlockPos(x0, y, z0, 0)).Code}, {capi.World.BlockAccessor.GetClimateAt(new BlockPos(x0, y, z0, 0), EnumGetClimateMode.NowValues)?.Temperature:0} degrees, player {Me.Pos.Y - y - 1:0.00} above it");
            // build it: the beds in a row, the stern behind them, and for a wide one the same again beside it
            int g0 = y + 1; Vec3d At(double x, double up, double z) => new(x0 + x, g0 + up, z0 + z); int Placed(string part) { int n = 0; Yard.Sapi.World.BlockAccessor.WalkBlocks(new BlockPos(x0 - 2, g0, z0 - 2, 0), new BlockPos(x0 + 5, g0 + 3, z0 + 5, 0), (b, _, _, _) => { if (b.Code?.Domain == "sledwerks" && b.Code.Path.StartsWith(part)) n++; }); return n; }
            WatchTheGround(g0); foreach (var w in Walk(() => At(-1.4, 0, 1.5))) yield return w;
            // a click that the game did not take is made again, as anybody would
            IEnumerable<double> Lay(string part, Vec3d at) { int n = Placed(part); for (int k = 0; k < 5 && Placed(part) == n; k++) { Look(at); yield return .3; foreach (var w in Click()) yield return w; if (Placed(part) == n) yield return .4; }
                if (Placed(part) == n) Log($"  {part} not laid: standing at {Me.Pos.X - x0:0.00}/{Me.Pos.Y - g0:0.00}/{Me.Pos.Z - z0:0.00}, wanted {at.X - x0:0.0}/{at.Y - g0:0.0}/{at.Z - z0:0.0}, {at.DistanceTo(Me.Pos.XYZ.Add(0, Me.LocalEyePos.Y, 0)):0.0} from the eye, looking at {capi.World.Player.CurrentBlockSelection?.Block?.Code?.Path ?? "nothing"}"); }
            // a player reaches 4.5 blocks from the eye, so the front of the sled is laid from nearer: straight ahead, with the place more in front than to the side, or the part would lie across
            IEnumerable<double> Before(double x, double z = 1.5) => Walk(() => At(x - 1.7, 0, z));
            Vec3d nose = new(2.9, .35, wide ? .8 : .5), helm = new(.5, .75, .5); double mid = wide ? 1 : .5;
            IEnumerable<double> Row(double z)
            {
                foreach (var w in Take(0)) yield return w; foreach (int x in new[] { 2, 1 }) { foreach (var w in Before(x, z)) yield return w; foreach (var w in Lay("sledbed", At(x + .5, 0, z))) yield return w; }
                foreach (var w in Take(1)) yield return w; foreach (var w in Before(0, z)) yield return w; foreach (var w in Lay("sledhandlebar-low", At(.5, 0, z))) yield return w;
            }
            foreach (var w in Row(1.5)) yield return w;
            Need("two beds and a stern stand in a row, the bow in front", Placed($"sledbed-{shoe}-bow-east") == 1 && Placed($"sledbed-{shoe}-bed-east") == 1 && Placed($"sledhandlebar-low{foot}-east") == 1, $"bow {Placed($"sledbed-{shoe}-bow-east")}, bed {Placed($"sledbed-{shoe}-bed-east")}, stern {Placed($"sledhandlebar-low{foot}-east")}");
            if (wide)
            {
                foreach (var w in Walk(() => At(-1.7, 0, 3))) yield return w; foreach (var w in Row(2.5)) yield return w; int Half(string part) => Placed($"{part}left-east") + Placed($"{part}right-east");
                Need("the same again beside it makes one wide sled", Half("sledbed-iron-bow") == 2 && Half("sledbed-iron-bed") == 2 && Half("sledhandlebar-low") == 2 && Placed("sled") == 6, $"halves of the bow {Half("sledbed-iron-bow")}, of the bed {Half("sledbed-iron-bed")}, of the stern {Half("sledhandlebar-low")}, {Placed("sled")} parts in all");
                // sneaking, as anybody does who wants to put a block onto something that opens
                foreach (var w in Take(2)) yield return w; foreach (var spot in new[] { At(-1.4, 0, 4.4), At(1.5, 0, 4.4) }) foreach (var w in Walk(() => spot)) yield return w; said = null; Key("sneak", true); yield return .3; Look(At(1.5, .66, 2.3)); yield return .3; foreach (var w in Click()) yield return w; Key("sneak", false); yield return .5;
                var over = Yard.Sapi.World.BlockAccessor.GetBlock(new BlockPos(x0 + 1, g0 + 1, z0 + 2, 0)); Check("nothing can be built on top of it", over.Id == 0 && said?.Contains("sledtop") == true && Me.RightHandItemSlot.StackSize == 4, $"{over.Code.Path} on the bed, the game said '{said}', {Me.RightHandItemSlot.StackSize} of 4 planks in the hand");
            }
            foreach (var spot in new[] { At(-1.4, 0, 4.6), At(1, 0, wide ? 5.4 : 4.4) }) foreach (var w in Walk(() => spot)) yield return w; Look(At(1.5, .4, wide ? 2 : 1.5)); foreach (var w in Shot(wide ? "s0-wide-sled" : "s0-small-sled")) yield return w; foreach (var spot in new[] { At(-1.4, 0, 4.6), At(-1.4, 0, 1.5) }) foreach (var w in Walk(() => spot)) yield return w;
            foreach (var w in Take(9)) yield return w; Key("sneak", true); yield return .3; Look(At(.5, .75, 1.5)); yield return .2; foreach (var w in Click()) yield return w; Key("sneak", false); yield return 1; var sled = Seat; var parked = sled?.Position.Clone();
            Need("sneak and right-click makes it a sled", sled != null, $"{sled?.BlockCount} blocks, {sled?.Mass:0} kg");
            // A sled counts its places from the stern that was clicked. Here they count from the lowest corner at the back.
            var low = sled.GetBlockPositions(); var corner = new Vec3d(low.Min(c => c.X), low.Min(c => c.Y), low.Min(c => c.Z)); Vec3d Out(Vec3d q) => sled.LocalToWorld(q.AddCopy(corner)); Vec3d In(Vec3d q) => sled.WorldToLocal(q).SubCopy(corner);

            // bags: one on each rail of the bow, the big one on the bed behind it, and a rope over that
            string Aim() => capi.World.Player.CurrentBlockSelection is { } q && Seen.TryFindAboard(q.Position, out var sb, out var sc) ? sb.GetBlockCode(sc.X, sc.Y, sc.Z) : capi.World.Player.CurrentBlockSelection?.Block?.Code?.ToString() ?? "nothing";
            int Bags(string kind) => sled.GetBlockPositions().Count(c => sled.GetBlockCode(c.X, c.Y, c.Z)?.StartsWith("sledwerks:sledbag-" + kind) == true); Vec3d On(double x, double up, double z) => Out(new Vec3d(x, up, z)); IRope strap = null;
            if (bags)
            {
                foreach (var w in Server(() => Give(("sledwerks:sledbag-side-lying-north", 2), ("sledwerks:sledbag-back-lying-north", 1), ("ropewerks:coil-flax", 1)))) yield return w; yield return 1;
                IEnumerable<double> Hang(string kind, Vec3d at) { int n = Bags(kind); for (int k = 0; k < 5 && Bags(kind) == n; k++) { Look(at); yield return .4; if (k == 0) Log($"to hang a bag: looking at {Aim()}, face {capi.World.Player.CurrentBlockSelection?.Face?.Code}"); foreach (var w in Click()) yield return w; yield return .4; } }
                foreach (var spot in new[] { new Vec3d(-1.6, 0, 3), new Vec3d(2.5, 0, 3) }) foreach (var w in Walk(() => Out(spot))) yield return w; foreach (var w in Take(0)) yield return w; foreach (var w in Hang("side-on-north", On(2.5, .3, .9))) yield return w;
                foreach (var w in Take(1)) yield return w; foreach (var w in Hang("back-on", On(1.5, .3, .6))) yield return w;
                // open it like any chest
                foreach (var w in Take(9)) yield return w; bool Open() => capi.Gui.OpenedGuis.Any(g => g.GetType().Name.Contains("Inventory") && g.GetType().Name.Contains("BlockEntity")); for (int k = 0; k < 4 && !Open(); k++) { Look(On(1.5, .9, .7)); yield return .3; foreach (var w in Click()) yield return w; yield return .5; }
                Check("a right-click opens the back bag", Open(), $"looking at {Aim()}, windows {string.Join(" ", capi.Gui.OpenedGuis.Select(g => g.GetType().Name))}"); foreach (var w in Shot("b0-open", true)) yield return w; foreach (var g in capi.Gui.OpenedGuis.ToArray()) if (g.GetType().Name.Contains("BlockEntity")) g.TryClose(); yield return .5;
                foreach (var spot in new[] { new Vec3d(5, 0, 3), new Vec3d(5, 0, -2), new Vec3d(2.5, 0, -2) }) foreach (var w in Walk(() => Out(spot))) yield return w; foreach (var w in Take(0)) yield return w; foreach (var w in Hang("side-on-south", On(2.5, .3, .1))) yield return w;
                Check("two side bags hang on the rails and the big one lies on the bed", Bags("side-on") == 2 && Bags("back-on") == 1, $"{Bags("side-on")} on the rails, {Bags("back-on")} on the bed, {sled.BlockCount} blocks");
                double empty = sled.Mass; foreach (var w in Server(() => { foreach (var c in sled.GetBlockPositions()) if (sled.GetBlockCode(c.X, c.Y, c.Z).Contains("sledbag") && Yard.Sapi.World.BlockAccessor.GetBlockEntity(Known.LivePos(sled.Id, c.X, c.Y, c.Z)) is BlockEntityContainer box) { bool big = sled.GetBlockCode(c.X, c.Y, c.Z).Contains("back"); for (int i = 0; i < (big ? 3 : 1); i++) { box.Inventory[i].Itemstack = new ItemStack(Yard.Sapi.World.GetItem(new AssetLocation("game:ingot-iron")), big ? 14 : 6); box.Inventory[i].MarkDirty(); } box.MarkDirty(true); } })) yield return w; yield return 2;
                Check("what is in them weighs on the sled", sled.Mass - empty > 100, $"{empty:0} kg empty, {sled.Mass:0} kg with 54 ingots");
                // the strap: tied to the bed on this side, round the back, tied to the bed on the other side
                var tiedAt = Out(new Vec3d()); foreach (var w in Take(2)) yield return w; foreach (var spot in new[] { new Vec3d(1.5, 0, -2) }) foreach (var w in Walk(() => Out(spot))) yield return w; bool Held() => capi.World.Player.InventoryManager.ActiveHotbarSlot?.Itemstack?.Attributes.GetString("rope") != null;
                for (int k = 0; k < 4 && !Held(); k++) { Look(On(1.5, .3, .1)); yield return .3; if (k == 0) Log($"first knot: looking at {Aim()}"); foreach (var w in Click()) yield return w; yield return .5; }
                foreach (var spot in new[] { new Vec3d(-1.8, 0, -2), new Vec3d(-1.8, 0, 3), new Vec3d(1.5, 0, 3) }) foreach (var w in Walk(() => Out(spot))) yield return w;
                for (int k = 0; k < 4 && Held(); k++) { Look(On(1.5, .3, .9)); yield return .3; if (k == 0) Log($"second knot: looking at {Aim()}"); foreach (var w in Click()) yield return w; yield return .5; } yield return 1;
                tiedAt = Out(new Vec3d()); strap = Seen.Ropes.FirstOrDefault(r => r.A.Tie == RopeTie.Body && r.B.Tie == RopeTie.Body); var look = Sleds.BagsOf(sled.Id).ToList(); Check("a rope from one rail to the other is a strap over the big bag", look.Any(l => l.Kg > 60 && l.Straps == 1), $"{(strap == null ? "no rope" : $"{strap.Length:0.0} blocks of {strap.Spec.Kind}")}; {string.Join(", ", look.Select(l => FormattableString.Invariant($"{l.Kg:0} kg {l.Straps} strap(s)")))}");
                foreach (var spot in new[] { new Vec3d(3.6, 0, 3.4) }) foreach (var w in Walk(() => Out(spot))) yield return w; Look(On(1.5, .5, .5)); foreach (var w in Shot("b1-loaded")) yield return w; foreach (var w in Walk(() => Out(new Vec3d(-1.9, 0, 2.6)))) yield return w; Look(On(1.5, .6, .5)); foreach (var w in Shot("b2-loaded-from-behind")) yield return w; parked = sled.Position.Clone();
                Check("the strap does not move the sled", Out(new Vec3d()).DistanceTo(tiedAt) < .1 && Bags("back-on") == 1 && Bags("side-on") == 2, $"{Out(new Vec3d()).DistanceTo(tiedAt):0.00} blocks since it was tied"); if (!ride) yield break; foreach (var w in Server(() => Give((null, 0), (null, 0), (null, 0), ("sledwerks:sledharness", 2), ("sledwerks:sledharness", 2), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1), ("ropewerks:coil-flax", 1)))) yield return w;
            }

            // four wolves of the third generation, awake and with their own minds
            foreach (var w in Server(() => wolves = new[] { (6.0, -.4), (6.0, 3.4), (9.0, -.4), (9.0, 3.4) }.Select((p, i) => Yard.Animal("game:wolf-eurasian-adult-" + (i % 2 == 0 ? "male" : "female"), At(p.Item1, .1, p.Item2), raised ? 0 : 3, raised)).ToArray())) yield return w;
            float hale = Health(); yield return 3; Log($"wolves: {string.Join(", ", wolves.Select(q => FormattableString.Invariant($"{q.Pos.X - x0:0.0} {q.Pos.Z - z0:0.0} gen {q.WatchedAttributes.GetInt("generation")}")))}");
            foreach (var spot in new[] { At(-1.6, 0, 1.5), At(-1.6, 0, -2.5), At(4, 0, -2.8) }) foreach (var w in Walk(() => spot)) yield return w;       // round the sled
            int fitted = 0; foreach (var wolf in wolves) { foreach (var w in Take(fitted < 2 ? 3 : 4)) yield return w; for (int k = 0; k < 14 && !wolf.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed); k++) foreach (var w in Use(wolf)) yield return w; if (wolf.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed)) fitted++; }
            Need("a right-click fits the harness, on wolves that walk about", fitted == 4, $"{fitted} of 4"); Check("and none of them bites the one who does it", Health() > hale - 2 && Me.Alive, $"health {hale:0.0} before, {Health():0.0} after{(Me.Alive ? "" : ", dead")}"); foreach (var w in Shot("s1-harnessed")) yield return w;
            Log($"the sled has stood by itself for a while: {sled.Position.X - parked.X:0.00}/{sled.Position.Z - parked.Z:0.00} from where it was readied"); Check("nobody holds it, and it stays where it was", sled.Position.DistanceTo(parked) < .5, $"{sled.Position.DistanceTo(parked):0.00} blocks");
            // one rope from RopeWerks for each wolf: tie it to the wolf, lead it to the sled, tie the other end to the front
            int coil = 5; bool InHand() => capi.World.Player.InventoryManager.ActiveHotbarSlot?.Itemstack?.Attributes.GetString("rope") != null; double led = 0;
            foreach (var wolf in wolves)
            {
                foreach (var w in Take(coil++)) yield return w; for (int k = 0; k < 6 && !InHand(); k++) foreach (var w in Use(wolf)) yield return w; var stood = wolf.Pos.XYZ;
                double side = Me.Pos.Z > sled.Position.Z ? 2 : -2;
                // The first one on a way round, or it proves nothing when they all stand beside the sled already.
                if (coil == 6) { foreach (var w in Walk(() => Out(new Vec3d(11, 0, mid + side * 2)))) yield return w; for (int i = 0; i < 80 && wolf.Pos.DistanceTo(Me.Pos) > 3.5; i++) yield return .1; led = wolf.Pos.XYZ.DistanceTo(stood); Log($"led away from the sled: the wolf walked {led:0.0} and stands {wolf.Pos.DistanceTo(Me.Pos):0.0} from the player"); }
                foreach (var w in Walk(() => Out(new Vec3d(3.3, 0, mid + side)))) yield return w; for (int i = 0; i < 60 && wolf.Pos.DistanceTo(Me.Pos) > 3.5; i++) yield return .1; led = Math.Max(led, wolf.Pos.XYZ.DistanceTo(stood));
                if (coil == 7) foreach (var w in Shot("s1b-led-to-the-sled", true)) yield return w;
                for (int k = 0; k < 4 && InHand(); k++) { for (int i = 0; i < 60 && !Aim().Contains("sledbed"); i++) { Look(Out(nose)); yield return .05; } if (coil == 6) Log($"front of the sled: looking at {Aim()}, standing at {In(Me.Pos.XYZ)}, {frames.Rate:0} pictures a second"); foreach (var w in Click()) yield return w; yield return .5; }
                yield return .6;
            }
            Check("a wolf in harness comes along on its rope", led > 2, $"the longest walk was {led:0.0} blocks");
            int on = wolves.Count(Hitched); var team = Sleds.GetTeam(sled.Id); Need("rope from RopeWerks hitches each of them", on == 4, $"{on} of 4: {Places()}"); if (wide) { var knots = team.Traces.Select(t => Seen.GetRope(t.RopeId)).Where(r => r != null).Select(r => (r.A.Tie == RopeTie.Body ? r.A : r.B).At.Z - corner.Z).ToList(); Check("each rope sits in the middle of the wide bow", knots.Count == 4 && knots.All(k => Math.Abs(k - 1) < .05), $"{string.Join(" ", knots.Select(k => FormattableString.Invariant($"{k:0.00}")))} of 2"); } string Places() => string.Join(", ", team?.Traces.Select(t => Seen.GetRope(t.RopeId) is { } r ? $"pair {t.GangRow + 1} {(t.GangSide < 0 ? "left" : "right")} on {r.Length:0.0} blocks of {r.Spec.Kind}" : "?") ?? Array.Empty<string>()); yield return 4; foreach (var w in Walk(() => At(4, 0, -6))) yield return w; Look(Out(new Vec3d(5, .6, mid))); foreach (var w in Shot("s2-hitched")) yield return w;

            // the ride
            foreach (var w in Take(9)) yield return w; foreach (var spot in new[] { new Vec3d(-2, 0, -3), new Vec3d(-1.5, 0, helm.Z) }) foreach (var w in Walk(() => Out(spot))) yield return w; for (int i = 0; i < 60 && !Aim().Contains("handlebar"); i++) { Look(Out(helm)); yield return .05; } Log($"back of the sled: looking at {Aim()}, standing at {In(Me.Pos.XYZ)}"); foreach (var w in Click()) yield return w; yield return 1.5; string Uid() => Sleds.GetTeam(sled.Id)?.DriverUid;
            var stands = In(Me.Pos.XYZ); Need("a right-click takes the handlebar and puts the player on the sled", Uid() == capi.World.Player.PlayerUID && Math.Abs(stands.X - .4) < .5 && Math.Abs(stands.Z - helm.Z) < .4 && stands.Y > .1, $"driver {(Uid() == null ? "nobody" : "the player")}, standing at {In(Me.Pos.XYZ)} on the sled"); Look(Out(new Vec3d(9, 0, mid))); yield return .2; foreach (var w in Shot("s3-at-the-handlebar", true)) yield return w; foreach (var w in Tap("cyclecamera")) yield return w;
            string film = Environment.GetEnvironmentVariable("SLED_FILM"); if (film != null) tape.Start(film, capi.Render.FrameWidth, capi.Render.FrameHeight);
            var from = sled.Position.Clone(); double fast = 0, far = 0; for (int k = 0; k < 3; k++) foreach (var w in Tap("walkforward")) yield return w;
            // The wheels of a cart as the game draws them: a second set of the same parts is asked in every picture how far it has turned, and that is compared with the way
            if (cart)
            {
                var seen = Seen.GetAllBodies().First(b => b.Id == sled.Id); var c = seen.GetBlockPositions().First(q => seen.GetBlockCode(q.X, q.Y, q.Z).StartsWith("sledwerks:sledbed-wheel-bow")).Copy(); var parts = ((IGridParts)capi.World.GetBlock(new AssetLocation(seen.GetBlockCode(c.X, c.Y, c.Z)))).CreateParts(capi, null, c.X, c.Y, c.Z).ToList();
                double off = 0, rounds = 0; int pictures = 0; var before = frames.Each; if (parts.Count == 2)
                {
                    const double Radius = 4.55 / 16; Vec3d at() => seen.LocalToWorld(new Vec3d(c.X + .5, c.Y + Radius, c.Z + .5)); double Angle() => Math.Atan2(parts[1].Matrix[4], parts[1].Matrix[0]); parts[1].Update(parts[1], seen, 0); var last = at(); double turn = Angle();
                    frames.Each = () => { before?.Invoke(); parts[1].Update(parts[1], seen, 0); var now = at(); var ahead = seen.DirectionToWorld(new Vec3d(1, 0, 0)); double way = (now.X - last.X) * ahead.X + (now.Y - last.Y) * ahead.Y + (now.Z - last.Z) * ahead.Z, angle = Angle(), wrong = angle - turn - way / Radius; off = Math.Max(off, Math.Abs(wrong - Math.Round(wrong / (Math.PI * 2)) * Math.PI * 2)); rounds += way / Radius / (Math.PI * 2); pictures++; last = now; turn = angle; };
                    yield return 4; frames.Each = before;
                }
                Check("the wheels are drawn as a part of their own and turn as far as the cart goes", parts.Count == 2 && parts.All(p => p.Mesh?.VerticesCount > 0) && rounds > 5 && pictures > 20 && off < .05, $"{parts.Count} parts with {string.Join(" and ", parts.Select(p => p.Mesh?.VerticesCount ?? 0))} corners, {rounds:0.0} times round in {pictures} pictures, never more than {off:0.000} radians off"); foreach (var p in parts) p.Mesh?.Dispose();
            }
            for (double t = 0; t < 14; t += .25) { yield return .25; fast = Math.Max(fast, Flat(sled.LinearVelocity)); far = Math.Max(far, wolves.Max(q => q.Pos.DistanceTo(sled.Position))); if (t is 5 or 10) Log($"  after {t:0} s: {sled.Position.X - from.X:0.0} ahead, {Flat(sled.LinearVelocity):0.0} blocks/s, wolves {string.Join(" ", wolves.Select(q => FormattableString.Invariant($"{(q.Pos.X - sled.Position.X):0.0}/{(q.Pos.Z - sled.Position.Z):0.0}")))}"); }
            double gone = Math.Sqrt(Math.Pow(sled.Position.X - from.X, 2) + Math.Pow(sled.Position.Z - from.Z, 2)); Check("three taps forward, and the wolves pull her away", gone > 40 && fast > 5 && far < 14 && Me.Pos.XYZ.DistanceTo(sled.Position) < 3.2, $"{gone:0} blocks in 14 s, {fast:0.0} blocks/s at most, a sprinting player makes about 7, no wolf farther than {far:0.0}, player {Me.Pos.XYZ.DistanceTo(sled.Position):0.0} from the middle"); foreach (var w in Shot("s4-under-way")) yield return w;
            double Course() { var a = Out(new Vec3d()); var e = Out(new Vec3d(1, 0, 0)); return Math.Atan2(e.Z - a.Z, e.X - a.X) * GameMath.RAD2DEG; }
            double was = Course(), turned = 0; IEnumerable<double> Steer(string key, double hold) { turned = 0; Key(key, true); for (double t = 0; t < hold + 1; t += .1) { if (t >= hold) Key(key, false); yield return .1; double now = Course(); turned += GameMath.Mod(now - was + 180, 360) - 180; was = now; } } foreach (var w in Steer("walkleft", 3)) yield return w; double left = turned; foreach (var w in Steer("walkright", 6)) yield return w; double right = turned;
            Check("she turns left and right with the keys", left < -15 && right > 15, $"{left:0} and {right:0} degrees, {Flat(sled.LinearVelocity):0.0} blocks/s"); foreach (var w in Shot("s5-in-a-turn")) yield return w; if (bags) Log($"after the turns: {Bags("side-on")} side bags, {Bags("back-on")} back bag");
            // three taps back: whoever drives drags a foot, and the team runs on before her until she stands
            var easeAt = sled.Position.Clone(); double ran = Flat(sled.LinearVelocity), near = 99, slow = 0; for (int k = 0; k < 3; k++) foreach (var w in Tap("walkbackward")) yield return w; while (slow < 25 && Flat(sled.LinearVelocity) > .15) { yield return .1; slow += .1; near = Math.Min(near, wolves.Min(q => In(q.Pos.XYZ).X - 3)); if (Math.Abs(slow - .8) < .05) foreach (var w in Shot("s5b-a-foot-in-the-snow")) yield return w; }
            Check("stepped down she comes to a stand, with the team before her", Flat(sled.LinearVelocity) <= .15 && near > 0, $"from {ran:0.0} blocks/s in {slow:0} s and {easeAt.DistanceTo(sled.Position):0} blocks, the nearest wolf {near:0.0} before the bow"); yield return 1.5; for (int k = 0; k < 3; k++) foreach (var w in Tap("walkforward")) yield return w; yield return 7;
            var brakeAt = sled.Position.Clone(); double v = Flat(sled.LinearVelocity); foreach (var w in Tap("sneak")) yield return w; double t2 = 0; while (t2 < 12 && Flat(sled.LinearVelocity) > .15) { yield return .1; t2 += .1; }
            Check("the claw brake stops her", Flat(sled.LinearVelocity) <= .15 && brakeAt.DistanceTo(sled.Position) < 12, $"from {v:0.0} blocks/s in {t2:0.0} s and {brakeAt.DistanceTo(sled.Position):0.0} blocks"); yield return 1; Check("all four wolves are whole after the ride", wolves.All(q => q.Alive && Hale(q).Now >= Hale(q).Most - .1), $"{string.Join(" ", wolves.Select(q => FormattableString.Invariant($"{Hale(q).Now:0.0}/{Hale(q).Most:0.0}")))}"); if (bags) { bool Tied() => strap != null && Seen.GetRope(strap.Id) is { } r && r.B.Tie == RopeTie.Body; Check("all three bags are still on, and the strap holds", Bags("side-on") == 2 && Bags("back-on") == 1 && Tied(), $"{Bags("side-on")} on the rails, {Bags("back-on")} on the bed, the strap {(Tied() ? "tied" : "gone")}"); } if (film != null) tape.Stop(); foreach (var w in Shot("s6-stopped")) yield return w; Log($"film: {tape.Told}");
            foreach (var w in Tap("cyclecamera")) yield return w; foreach (var w in Tap("cyclecamera")) yield return w; foreach (var w in Click()) yield return w; yield return 1; Check("a right-click lets go again", string.IsNullOrEmpty(Uid()), $"driver '{Uid()}', the team stands {Flat(sled.LinearVelocity):0.0}"); yield return 5; foreach (var w in Shot("s7-let-go")) yield return w;

            static (float Now, float Most) Hale(Entity q) => q.GetBehavior<EntityBehaviorHealth>() is { } h ? (h.Health, h.MaxHealth) : (0, 1);
            static double Flat(Vec3d q) => Math.Sqrt(q.X * q.X + q.Z * q.Z);
            bool Hitched(EntityAgent q) => Sleds.GetTeam(sled.Id)?.Traces.Any(t => t.EntityId == q.EntityId) == true;
        }
        /// <summary>Goes up to an animal and clicks it, wherever it has walked to.</summary>
        IEnumerable<double> Use(EntityAgent q)
        {
            Vec3d Where() => capi.World.GetEntityById(q.EntityId)?.Pos.XYZ ?? q.Pos.XYZ; foreach (var w in Walk(Where, near: 2.4)) yield return w;
            // the crosshair stays on it until the game itself says that this is what is being looked at
            for (int go = 0; go < 4 && !Seen(); go++)
            {
                for (int i = 0; i < 100 && !Seen(); i++) { Look(Where().Add(0, i % 40 < 20 ? .6 : .35, 0)); yield return .01; }
                if (Seen()) break; string side = go % 2 == 0 ? "walkleft" : "walkright"; Key(side, true); yield return .35 * (go + 1); Key(side, false); yield return .1;          // another one stands in between: a step to the side, and not a click on the wrong one
            }
            if (!Seen()) Log($"  missed it: {Where().DistanceTo(Me.Pos.XYZ):0.0} away, {(Seat is { } s ? $"on the sled's grid the player at {s.WorldToLocal(Me.Pos.XYZ).X:0.0}/{s.WorldToLocal(Me.Pos.XYZ).Z:0.0} and the animal at {s.WorldToLocal(Where()).X:0.0}/{s.WorldToLocal(Where()).Z:0.0}," : "")} looking at {capi.World.Player.CurrentEntitySelection?.Entity?.Code?.Path ?? capi.World.Player.CurrentBlockSelection?.Block?.Code?.Path ?? "nothing"}, {frames.Rate:0} pictures a second");
            if (!Seen()) yield break;
            foreach (var w in Click()) yield return w; bool Seen() => capi.World.Player.CurrentEntitySelection?.Entity?.EntityId == q.EntityId;
        }

        /// <summary>From two wild ones to a wolf that takes the harness, by the game's own rules: meat, time, and pups that grow. Only the clock is turned on.</summary>
        IEnumerable<double> Breed()
        {
            yield return 2; int x0 = (int)Me.Pos.X + 6, z0 = (int)Me.Pos.Z, y = 0; var sw = Yard.Sapi.World;
            foreach (var w in Server(() => { y = sw.BlockAccessor.GetTerrainMapheightAt(new BlockPos(x0, 0, z0, 0)); int fence = Yard.Id("game:rock-granite"); for (int x = -1; x <= 8; x++) for (int z = -5; z <= 4; z++) for (int k = 1; k <= 3; k++) sw.BlockAccessor.SetBlock(x is -1 or 8 || z is -5 or 4 ? fence : 0, new BlockPos(x0 + x, y + k, z0 + z, 0)); Yard.Animal("game:wolf-eurasian-adult-male", new Vec3d(x0 + 2, y + 1.1, z0), 0); Yard.Animal("game:wolf-eurasian-adult-female", new Vec3d(x0 + 5, y + 1.1, z0), 0); })) yield return w;
            foreach (var w in Walk(() => new Vec3d(x0 - 2.5, 0, z0))) yield return w; double day0 = sw.Calendar.TotalDays; int best = 0; string seen = ""; bool eats = false;
            for (int i = 0; i < 90 && best < 2; i++)
            {
                List<Entity> pack = null; foreach (var w in Server(() =>
                {
                    pack = sw.GetEntitiesAround(new Vec3d(x0 + 3, y + 1, z0), 12, 6, e => e.Alive && e.Code.Path.StartsWith("wolf-")).ToList(); foreach (var e in pack) if (e.Pos.X < x0 || e.Pos.X > x0 + 8) e.TeleportToDouble(x0 + 3.5, y + 1.1, z0);
                    var grown = pack.Where(e => e.Code.Path.Contains("adult")).ToList(); best = grown.Count == 0 ? 0 : grown.Max(e => e.WatchedAttributes.GetInt("generation"));
                    // room for the next litter: of the older ones only a pair is kept
                    foreach (var old in grown.Where(e => e.WatchedAttributes.GetInt("generation") < best).ToList()) if (grown.Count(e => e.WatchedAttributes.GetInt("generation") == best) >= 2 && grown.Where(e => e.WatchedAttributes.GetInt("generation") == best).Select(e => e.Code.Path.EndsWith("female")).Distinct().Count() == 2) old.Die(EnumDespawnReason.Removed);
                    if (sw.GetEntitiesAround(new Vec3d(x0 + 3, y + 1, z0), 8, 4, e => e is EntityItem).Length < 4) for (int k = 0; k < 4; k++) sw.SpawnItemEntity(new ItemStack(sw.GetItem(new AssetLocation("game:redmeat-raw")), 2), new Vec3d(x0 + 2 + k, y + 1.3, z0 + (k % 2)));
                    eats |= pack.Any(e => e.WatchedAttributes.GetTreeAttribute("hunger")?.GetFloat("saturation") > 0); sw.Calendar.Add(12);
                })) yield return w;
                string now = string.Join(" ", pack.GroupBy(e => (e.Code.Path.Contains("baby") ? "pup" : e.Code.Path.EndsWith("female") ? "she-wolf" : "wolf") + " " + e.WatchedAttributes.GetInt("generation")).OrderBy(g => g.Key).Select(g => $"{g.Count()}x {g.Key}")); if (now != seen) Log($"day {sw.Calendar.TotalDays - day0:0}: {now}"); seen = now; yield return 5;
            }
            Check("wolves breed on meat until one takes the harness", best >= 2, $"generation {best} after {sw.Calendar.TotalDays - day0:0} days, ate {eats}"); foreach (var w in Shot("b0-the-pack")) yield return w;
        }

        float Health() => Me.WatchedAttributes.GetTreeAttribute("health")?.GetFloat("currenthealth") ?? 0;

        /// <summary>A wild pup, meat from the hand, two weeks, and then the harness. Only the clock is turned on; everything else is done with the mouse.</summary>
        IEnumerable<double> Pup()
        {
            Tidy(); yield return 2; int x0 = (int)Me.Pos.X + 5, z0 = (int)Me.Pos.Z, y = 0; var sw = Yard.Sapi.World; EntityAgent pup = null; Entity dog = null; string Line(Entity e) => e?.WatchedAttributes.GetTreeAttribute("extraInfoText")?.GetString("sledwerks") ?? "";
            // a yard with a fence, two high, and nothing else in it
            foreach (var w in Server(() => { Clear(); y = sw.BlockAccessor.GetTerrainMapheightAt(new BlockPos(x0, 0, z0, 0)); int fence = Yard.Id("game:log-placed-oak-ud"); for (int x = -1; x <= 7; x++) for (int z = -4; z <= 4; z++) for (int k = 1; k <= 4; k++) sw.BlockAccessor.SetBlock(k < 3 && (x is -1 or 7 || z is -4 or 4) ? fence : 0, new BlockPos(x0 + x, y + k, z0 + z, 0)); Give(("game:redmeat-raw", 16), ("sledwerks:sledharness", 2)); pup = Yard.Animal("game:wolf-eurasian-baby-male", new Vec3d(x0 + 5, y + 1.1, z0 + .5), 0); })) yield return w;
            foreach (var w in Server(() => ((IServerPlayer)sw.AllOnlinePlayers[0]).Entity.TeleportToDouble(x0 + 1.5, y + 1.1, z0 + .5))) yield return w; yield return 2; foreach (var w in Take(0)) yield return w;
            double shy = 0; for (int i = 0; i < 20; i++) { yield return .1; shy = Math.Max(shy, pup.Pos.DistanceTo(Me.Pos.XYZ)); } Look(pup.Pos.XYZ); foreach (var w in Shot("p0-wild-pup")) yield return w;
            int meat = Me.RightHandItemSlot.StackSize; for (int meal = 1; meal <= 5; meal++)
            {
                for (int k = 0; k < 12 && pup.WatchedAttributes.GetInt("sledwerksMeals") < meal; k++) foreach (var w in Use(pup)) yield return w; Log($"meal {meal}: {pup.WatchedAttributes.GetInt("sledwerksMeals")} eaten, it says '{Line(pup)}', {Me.RightHandItemSlot.StackSize} pieces left");
                if (meal == 1) { int before = pup.WatchedAttributes.GetInt("sledwerksMeals"); foreach (var w in Use(pup)) yield return w; Check("it does not eat twice in a row", pup.WatchedAttributes.GetInt("sledwerksMeals") == before, $"{pup.WatchedAttributes.GetInt("sledwerksMeals")} meals"); double near = 99; foreach (var w in Walk(() => new Vec3d(x0 + 3, 0, z0 + .5))) yield return w; for (int i = 0; i < 30; i++) { yield return .1; near = Math.Min(near, pup.Pos.DistanceTo(Me.Pos.XYZ)); } Look(pup.Pos.XYZ.Add(0, .3, 0)); foreach (var w in Shot("p1-first-meal", true)) yield return w; }
                foreach (var w in Server(() => sw.Calendar.Add(12.1f))) yield return w; yield return 1.5;
            }
            Need("five meals from the hand, and it trusts people", pup.WatchedAttributes.GetBool("sledwerksTrusts") && meat - Me.RightHandItemSlot.StackSize == 5, $"{pup.WatchedAttributes.GetInt("sledwerksMeals")} meals, {meat - Me.RightHandItemSlot.StackSize} pieces of meat");
            foreach (var w in Server(() => sw.Calendar.Add(24 * 14 + (float)GameMath.Mod(11 - sw.Calendar.HourOfDay, 24)))) yield return w; for (int i = 0; i < 40 && dog == null; i++) { yield return .5; dog = sw.GetEntitiesAround(new Vec3d(x0 + 3, y + 1, z0), 9, 5, e => e.Alive && e.Code.Path.StartsWith("wolf-eurasian-adult") && !e.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed) && e.Pos.X > x0 && e.Pos.X < x0 + 7 && e.Pos.Z > z0 - 3 && e.Pos.Z < z0 + 4).FirstOrDefault(); }
            Need("two weeks later it is grown and still trusts them", dog?.WatchedAttributes.GetBool("sledwerksTrusts") == true && !(pup.Alive && sw.GetEntityById(pup.EntityId) != null), $"{dog?.Code.Path}, generation {dog?.WatchedAttributes.GetInt("generation")}, it says '{Line(dog)}'");
            float hale = Health(); double close = 99; for (int i = 0; i < 150; i++) { yield return .1; if (i % 25 == 0) foreach (var w in Walk(() => dog.Pos.XYZ, near: 1.6)) yield return w; close = Math.Min(close, dog.Pos.DistanceTo(Me.Pos.XYZ)); }
            Check("a survival player can stand beside it", Me.Alive && Health() >= hale && close < 2.5, $"health {hale:0.0} before, {Health():0.0} after, nearest {close:0.0}"); Look(dog.Pos.XYZ.Add(0, .6, 0)); foreach (var w in Shot("p2-grown", true)) yield return w;
            foreach (var w in Take(1)) yield return w; for (int k = 0; k < 8 && !dog.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed); k++) foreach (var w in Use((EntityAgent)dog)) yield return w; Check("and it takes the harness", dog.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed), $"harnessed"); foreach (var w in Shot("p3-harnessed", true)) yield return w;
            // the same yard with a bred one that nobody raised: the check above has to be able to fail
            EntityAgent bred = null; void Heal() { var h = ((IServerPlayer)sw.AllOnlinePlayers[0]).Entity.WatchedAttributes; var t = h.GetTreeAttribute("health"); t.SetFloat("currenthealth", t.GetFloat("maxhealth", 15)); h.MarkPathDirty("health"); }
            foreach (var w in Server(() => { Heal(); dog.Die(EnumDespawnReason.Removed); bred = Yard.Animal("game:wolf-eurasian-adult-male", new Vec3d(x0 + 5, y + 1.1, z0 + .5), 2); })) yield return w; yield return .3; hale = Health(); for (int i = 0; i < 200 && Health() >= hale; i++) yield return .1;
            Check("a bred wolf that nobody raised still bites", Health() < hale, $"generation 2, health {hale:0.0} before, {Health():0.0} after"); bool on() => bred.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed);
            for (int k = 0; k < 12 && !on(); k++) { foreach (var w in Server(Heal)) yield return w; foreach (var w in Use(bred)) yield return w; }
            foreach (var w in Server(Heal)) yield return w; yield return 1.5; foreach (var w in Server(Heal)) yield return w; yield return .3; hale = Health(); close = 99; for (int i = 0; i < 120; i++) { yield return .1; close = Math.Min(close, bred.Pos.DistanceTo(Me.Pos.XYZ)); }
            Check("and stops as soon as it wears the harness", on() && Health() >= hale && Me.Alive, $"harnessed {on()}, health {hale:0.0} before, {Health():0.0} after 12 s, nearest {close:0.0}"); foreach (var w in Shot("p4-bred-in-harness", true)) yield return w;
            foreach (var w in Server(() => { bred.Die(EnumDespawnReason.Removed); for (int x = -1; x <= 7; x++) for (int z = -4; z <= 4; z++) for (int k = 1; k <= 2; k++) sw.BlockAccessor.SetBlock(0, new BlockPos(x0 + x, y + k, z0 + z, 0)); })) yield return w;
        }

        readonly Counter frames = new();
        sealed class Counter : IRenderer { public Action Each; readonly Stopwatch clock = Stopwatch.StartNew(); int n; public double Rate; public double RenderOrder => 0; public int RenderRange => 1; public void Dispose() { } public void OnRenderFrame(float dt, EnumRenderStage stage) { Each?.Invoke(); n++; if (clock.Elapsed.TotalSeconds < 2) return; Rate = n / clock.Elapsed.TotalSeconds; n = 0; clock.Restart(); } }
        readonly Tape tape = new();
        /// <summary>Hands every finished picture to ffmpeg, thirty a second, by the clock.</summary>
        sealed class Tape : IRenderer
        {
            readonly int[] boxes = new int[4]; readonly BlockingCollection<(byte[] Data, int Times)> todo = new(40); readonly ConcurrentBag<byte[]> free = new(); Process ff; int w, h, n, shown; Stopwatch clock; bool on; readonly (int Slot, int Times)[] sent = new (int, int)[4];
            public double RenderOrder => 2; public int RenderRange => 1; public void Dispose() { } const int Rate = 30; public string Told => clock == null ? "none" : FormattableString.Invariant($"{n} pictures of {w} by {h}, {n / Math.Max(1, clock.Elapsed.TotalSeconds):0} a second");
            public void Start(string file, int wide, int high)
            {
                (w, h, n, shown) = (wide & ~1, high & ~1, 0, 0); GL.GenBuffers(4, boxes); foreach (int b in boxes) { GL.BindBuffer(BufferTarget.PixelPackBuffer, b); GL.BufferData(BufferTarget.PixelPackBuffer, w * h * 4, IntPtr.Zero, BufferUsageHint.StreamRead); } GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
                ff = Process.Start(new ProcessStartInfo("ffmpeg", $"-y -loglevel error -f rawvideo -pix_fmt bgra -s {w}x{h} -r {Rate} -i - -vf vflip -c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p \"{file}\"") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true });
                new Thread(() => { foreach (var (d, times) in todo.GetConsumingEnumerable()) { if (d == null) break; for (int i = 0; i < times; i++) ff.StandardInput.BaseStream.Write(d, 0, w * h * 4); free.Add(d); } ff.StandardInput.Close(); }) { IsBackground = true }.Start(); clock = Stopwatch.StartNew(); on = true;
            }
            public void OnRenderFrame(float dt, EnumRenderStage stage)
            {
                if (!on) return; int due = (int)(clock.Elapsed.TotalSeconds * Rate) + 1 - shown; if (due <= 0) return; shown += due; int slot = n % 4; GL.PixelStore(PixelStoreParameter.PackAlignment, 4); GL.BindBuffer(BufferTarget.PixelPackBuffer, boxes[slot]); if (n >= 4) Take(slot);
                GL.ReadPixels(0, 0, w, h, PixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero); sent[slot] = (slot, due); n++; GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
            }
            void Take(int slot) { if (!free.TryTake(out var d) || d.Length < w * h * 4) d = new byte[w * h * 4]; var p = GL.MapBuffer(BufferTarget.PixelPackBuffer, BufferAccess.ReadOnly); System.Runtime.InteropServices.Marshal.Copy(p, d, 0, w * h * 4); GL.UnmapBuffer(BufferTarget.PixelPackBuffer); todo.Add((d, sent[slot].Times)); }
            public void Stop() { if (!on) return; on = false; for (int k = Math.Max(0, n - 4); k < n; k++) { GL.BindBuffer(BufferTarget.PixelPackBuffer, boxes[k % 4]); Take(k % 4); } GL.BindBuffer(BufferTarget.PixelPackBuffer, 0); todo.Add((null, 0)); }
        }
    }
}
