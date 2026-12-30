using System.Collections.Generic;
using AtlasCore.Api;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SledWerks
{
    /// <summary>
    /// An animal in harness comes along with whoever holds its rope from RopeWerks. It walks with the game's own task for following on a lead, so it finds its way round things.
    /// </summary>
    static class Leading
    {
        static readonly Dictionary<long, long> holders = new();
        static readonly ClothPoint held = (ClothPoint)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ClothPoint));

        /// <summary>Looks up who holds which animal. Runs on the server five times a second.</summary>
        public static void Update(ICoreServerAPI sapi, IEnumerable<IRope> ropes)
        {
            holders.Clear();
            foreach (var r in ropes)
            {
                var (animal, hand) = r.A.Tie == RopeTie.Entity && r.B.Tie == RopeTie.Hand ? (r.A, r.B) : r.B.Tie == RopeTie.Entity && r.A.Tie == RopeTie.Hand ? (r.B, r.A) : (null, null);
                if (animal != null && SledTeamSystem.InSledHarness(sapi.World.GetEntityById(animal.EntityId))) holders[animal.EntityId] = hand.EntityId;
            }
        }

        static bool Holder(Entity animal, out Entity who) { who = null; return animal?.World?.Side == EnumAppSide.Server && holders.TryGetValue(animal.EntityId, out long id) && (who = animal.World.GetEntityById(id)) is { Alive: true }; }

        // AiTaskFollowLeadHolder
        public static bool ShouldFollow(Entity ___entity, ref Entity ___targetEntity, ref bool __result)
        {
            if (!Holder(___entity, out var who)) return true;
            ___targetEntity = who; __result = who.Pos.DistanceTo(___entity.Pos) > 2.5; return false;
        }
        // The game's own lead is __0. There is none when it was a rope from RopeWerks, and that has just been tied to something else.
        public static bool StillHeld(ClothSystem __0, EntityAgent __1, ref ClothPoint __result) { if (Holder(__1, out _)) { __result = held; return false; } __result = null; return __0 != null; }
    }
}
