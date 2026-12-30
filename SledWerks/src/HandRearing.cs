using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SledWerks
{
    /// <summary>
    /// A wild pup that is fed from the hand learns to trust people. Grown up it does not hunt them, follows on a rope and takes the harness, whatever its generation.
    /// Hurt it, and it defends itself like any other wolf. A harness has the same effect on a bred animal: in harness it waits where it stands and leaves people alone.
    /// </summary>
    public sealed class HandRearing : ModSystem
    {
        public const string AttrMeals = "sledwerksMeals", AttrNextMeal = "sledwerksNextMeal", AttrTrusts = "sledwerksTrusts", AttrStays = "sledwerksStays";
        static Harmony harmony; static int users;

        /// <summary>Has eaten from a hand at least once, so it no longer runs from people.</summary>
        public static bool Knows(Entity e) => e?.WatchedAttributes is { } w && (w.GetInt(AttrMeals) > 0 || w.GetBool(AttrTrusts));
        /// <summary>Was raised by hand, to the last meal.</summary>
        public static bool Trusts(Entity e) => e?.WatchedAttributes?.GetBool(AttrTrusts) == true;
        static bool LeavesPeopleAlone(Entity e) => Knows(e) || SledTeamSystem.InSledHarness(e);

        public override void Start(ICoreAPI api)
        {
            if (users++ > 0) return;       // one game can be server and player at once
            harmony = new Harmony("sledwerks.handrearing");
            foreach (string task in new[] { "AiTaskBaseTargetable", "AiTaskBaseTargetableR" }) Patch(api, task, "CanSensePlayer", postfix: nameof(NotPrey));
            Patch(api, "AiTaskManager", "ShouldExecuteTask", postfix: nameof(WaitsInHarness));
            Patch(api, "EntityBehaviorGrow", "BecomeAdult", prefix: nameof(Remembers), postfix: nameof(StaysTied));
            Patch(api, "EntityBehaviorDespawn", "GetInfoText", prefix: nameof(NeedsLight));
            Patch(api, "EntityBehaviorRopeTieable", "CanAttach", prefix: nameof(TakesTheRope));
            Patch(api, "AiTaskFollowLeadHolder", "ShouldExecute", prefix: nameof(FollowsTheRope));
            Patch(api, "AiTaskFollowLeadHolder", "ShouldExecute", prefix: nameof(Leading.ShouldFollow), from: typeof(Leading));
            Patch(api, "AiTaskFollowLeadHolder", "getPinnedToPoint", prefix: nameof(Leading.StillHeld), from: typeof(Leading));
        }
        static void Patch(ICoreAPI api, string type, string method, string prefix = null, string postfix = null, Type from = null)
        {
            var m = AccessTools.TypeByName("Vintagestory.GameContent." + type) is { } t ? AccessTools.DeclaredMethod(t, method) : null;
            if (m == null) { api.Logger.Warning("[sledwerks] {0}.{1} is not in this game version, so hand-raised wolves behave as wild ones there.", type, method); return; }
            harmony.Patch(m, prefix == null ? null : new HarmonyMethod(from ?? typeof(HandRearing), prefix), postfix == null ? null : new HarmonyMethod(from ?? typeof(HandRearing), postfix));
        }
        public override void Dispose() { if (users == 0 || --users > 0) return; harmony?.UnpatchAll("sledwerks.handrearing"); harmony = null; }

        // whoever hits it is fair game for the half minute an animal remembers that
        static void NotPrey(Entity ___entity, Entity ___attackedByEntity, EntityPlayer __0, ref bool __result) { if (__result && ___attackedByEntity != __0 && LeavesPeopleAlone(___entity)) __result = false; }
        static void Remembers(EntityBehavior __instance, Entity __0)
        {
            var young = __instance.entity.WatchedAttributes; if (!young.HasAttribute(AttrMeals)) return;
            if (young.GetBool(AttrTrusts)) { __0.WatchedAttributes.SetBool(AttrTrusts, true); Tell(__0, Lang.Get("sledwerks:rear-info-trusts")); Keep(__0); }
        }
        /// <summary>The grown wolf is a new animal to the game, and the rope still names the pup. So the rope goes over to the wolf.</summary>
        static void StaysTied(EntityBehavior __instance, Entity __0)
        {
            var young = __instance.entity; if (!Knows(young) || young.GetBehavior<EntityBehaviorRopeTieable>()?.ClothIds?.value is not { Length: > 0 } ids || __0.GetBehavior<EntityBehaviorRopeTieable>() is not { } grown) return;
            var ropes = young.World.Api.ModLoader.GetModSystem<ClothManager>();
            foreach (int id in ids.ToArray()) if (ropes.GetClothSystem(id) is { } rope) rope.WalkPoints(p => { if (p.PinnedToEntity?.EntityId == young.EntityId) grown.Attach(rope, p); });
        }

        /// <summary>The game lets an animal vanish that stands in the dark for five minutes with nobody near. One that has eaten from a hand or wears our harness stays, and so does what it has learned.</summary>
        internal static void Keep(Entity e)
        {
            e.WatchedAttributes.SetBool(AttrStays, true); e.Attributes.SetInt("minsecondsToDespawn", int.MaxValue);
            // A wolf that is just growing up is not in the world yet and has no behaviours to ask for. It reads the number by itself when it comes in.
            if (e.Properties != null && e.GetBehavior<EntityBehaviorDespawn>() is { } dark) dark.DespawnSeconds = int.MaxValue;
        }
        /// <summary>The same for animals from a world of an older version.</summary>
        internal static void KeepLoaded(Entity e) { if (e is EntityAgent && LeavesPeopleAlone(e) && !e.WatchedAttributes.GetBool(AttrStays)) Keep(e); }
        static bool NeedsLight(EntityBehavior __instance) => !__instance.entity.WatchedAttributes.GetBool(AttrStays);
        /// <summary>In harness it stands and waits for its place in the team. It looks about, comes along on a rope, gets out of water and bites back, but it neither strolls off nor hunts.</summary>
        static void WaitsInHarness(object __0, Entity ___entity, ref bool __result)
        {
            if (!__result || !SledTeamSystem.InSledHarness(___entity)) return;
            string task = __0.GetType().Name;
            foreach (string may in new[] { "AiTaskIdle", "AiTaskLookAround", "AiTaskFollowLead", "AiTaskGetOutOfWater", "AiTaskMeleeAttack" }) if (task.StartsWith(may, StringComparison.Ordinal)) { CanTurn(___entity); return; }
            __result = false;
        }
        /// <summary>The game settles how fast an animal turns when it sets out for its first walk. One that has stood in harness since the world was loaded had none, so it could not turn to whoever bites it. It gets the slowest turn the game has for animals.</summary>
        static void CanTurn(Entity e) { if (e.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser is { curTurnRadPerSec: 0 } legs) legs.curTurnRadPerSec = 250 * 0.87266463f; }
        static bool TakesTheRope(EntityBehavior __instance, ref bool __result) { if (!Trusts(__instance.entity)) return true; __result = true; return false; }
        static void FollowsTheRope(Entity ___entity, ref int ___minGeneration) { if (___minGeneration > 0 && Trusts(___entity)) ___minGeneration = 0; }

        /// <summary>The line the game shows when somebody looks at the animal.</summary>
        static void Tell(Entity e, string line) { e.WatchedAttributes.GetOrAddTreeAttribute("extraInfoText").SetString("sledwerks", line); e.WatchedAttributes.MarkPathDirty("extraInfoText"); }

        /// <summary>One mouthful from the hand. Returns the message for whoever gave it, or nothing if this animal is not one to raise.</summary>
        public static (string Key, object[] Args) Feed(ICoreServerAPI sapi, Entity pup, SledAnimalSpec kind, ItemSlot from, bool free)
        {
            var w = pup.WatchedAttributes; double now = sapi.World.Calendar.TotalHours; int meals = w.GetInt(AttrMeals);
            if (w.GetBool(AttrTrusts)) return ("rear-trusts-already", Array.Empty<object>());
            if (now < w.GetDouble(AttrNextMeal)) return ("rear-not-hungry", new object[] { Math.Max(1, (int)Math.Ceiling(w.GetDouble(AttrNextMeal) - now)) });
            w.SetInt(AttrMeals, ++meals); w.SetDouble(AttrNextMeal, now + kind.RearHours); Keep(pup); if (meals >= kind.RearMeals) w.SetBool(AttrTrusts, true);
            foreach (string k in new[] { AttrMeals, AttrNextMeal, AttrTrusts }) w.MarkPathDirty(k);
            if (!free) { from.TakeOut(1); from.MarkDirty(); }
            Tell(pup, meals >= kind.RearMeals ? Lang.Get("sledwerks:rear-info-trusts") : Lang.Get("sledwerks:rear-info-meals", meals, kind.RearMeals));
            return meals >= kind.RearMeals ? ("rear-done", Array.Empty<object>()) : ("rear-fed", new object[] { meals, kind.RearMeals, (int)Math.Round(kind.RearHours) });
        }
    }
}
