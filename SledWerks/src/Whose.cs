using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace SledWerks
{
    /// <summary>
    /// Who may handle the harness on an animal: whoever put it on, their group, the owner of the animal, and anybody in creative mode. Everybody when nobody's name is on it, or when the animal has no owner and whoever put it on has not been here for a month.
    /// A group counts as it is now: whoever joins later is a friend, and whoever has left is none. One that is open to everybody makes no friends. The groups that were written down with the harness only speak for somebody this server knows nothing about.
    /// Horizons &amp; Hulls goes by the same rule and the same names. RopeWerks does too when it ties a coil or rolls it up, from 0.1.0-rc.12 on, except for the month: then the harness is taken off first and put on anew.
    /// </summary>
    static class Whose
    {
        /// <summary>The ids of the groups of whoever put the harness on, with commas between.</summary>
        public const string AttrGroups = "atlasHarnessGroups";
        public const double AwayDays = 30;

        static IEnumerable<int> Groups(IServerPlayer p) => p?.Groups?.Where(g => g != null && g.GroupUid != 0 && g.Level != EnumPlayerGroupMemberShip.None).Select(g => g.GroupUid).Distinct() ?? Enumerable.Empty<int>();

        /// <summary>Whose animal it is, as the game keeps it for elks. Nobody can own a wolf, but an animal of another mod may have an owner.</summary>
        static string Master(Entity animal) => animal.WatchedAttributes.GetTreeAttribute("ownedby")?.GetString("uid");
        static string NameOf(ICoreServerAPI sapi, string uid) => sapi.PlayerData?.GetPlayerDataByUid(uid)?.LastKnownPlayername ?? "?";
        static bool Friends(ICoreServerAPI sapi, IServerPlayer by, string uid, string written = null)
        {
            return Groups(by).Intersect(GroupsOf(sapi, uid, written)).Any();
        }
        static IEnumerable<int> GroupsOf(ICoreServerAPI sapi, string uid, string written)
        {
            var theirs = sapi.World.PlayerByUid(uid) is IServerPlayer there
                ? Groups(there)
                : sapi.PlayerData?.GetPlayerDataByUid(uid) is { } data
                    ? (data.PlayerGroupMemberships?.Values
                        .Where(m => m != null && m.GroupUid != 0 && m.Level != EnumPlayerGroupMemberShip.None)
                        .Select(m => m.GroupUid) ?? Enumerable.Empty<int>())
                    : null;
            theirs ??= written?.Split(',').Select(g => int.TryParse(g, out int id) ? id : 0);
            return theirs?.Where(id => id != 0 && !Open(sapi, id)) ?? Enumerable.Empty<int>();
        }
        /// <summary>A group that anybody can join by themselves makes no friends, or a stranger would join it and drive off. The game's words for it are everyone and inviteonly.</summary>
        public static bool IsOpen(ICoreServerAPI sapi, int group) => sapi.Groups?.PlayerGroupsById is { } all && all.TryGetValue(group, out var it) && string.Equals(it?.JoinPolicy, "everyone", StringComparison.OrdinalIgnoreCase);
        static bool Open(ICoreServerAPI sapi, int group) => IsOpen(sapi, group);
        /// <summary>The non-open groups of this player right now, by id.</summary>
        public static IEnumerable<int> PrivateGroups(ICoreServerAPI sapi, IServerPlayer by) => Groups(by).Where(id => !Open(sapi, id));
        /// <summary>The non-open groups of a player id, using live server groups when known and falling back to written ids only when unknown.</summary>
        public static IEnumerable<int> PrivateGroupsOf(ICoreServerAPI sapi, string uid, string written = null) => GroupsOf(sapi, uid, written);
        /// <summary>The game writes down when somebody joins, by the real calendar. Of somebody it knows nothing about, nobody can say that they are gone.</summary>
        static bool LongAway(ICoreServerAPI sapi, string uid) => !sapi.World.AllOnlinePlayers.Any(p => p.PlayerUID == uid) && DateTime.TryParse(sapi.PlayerData?.GetPlayerDataByUid(uid)?.LastJoinDate, out var last) && (DateTime.UtcNow - last).TotalDays > AwayDays;

        /// <summary>Writes on the animal who has just put a harness on it.</summary>
        public static void Sign(IServerPlayer by, Entity animal)
        {
            if (by == null) return;
            animal.WatchedAttributes.SetString(SledTeamSystem.AttrOwner, by.PlayerUID);
            animal.WatchedAttributes.SetString(AttrGroups, string.Join(",", Groups(by)));
        }

        /// <summary>Whether this player may put a harness on the animal. If not, whose animal it is.</summary>
        public static bool MayFit(ICoreServerAPI sapi, IServerPlayer by, Entity animal, out string whose)
        {
            whose = null; string master = Master(animal);
            if (by == null || string.IsNullOrEmpty(master) || master == by.PlayerUID || by.WorldData.CurrentGameMode == EnumGameMode.Creative || Friends(sapi, by, master)) return true;
            whose = NameOf(sapi, master); return false;
        }

        /// <summary>Whether this player may take the harness off, or hitch the animal that wears it. If not, whose harness it is.</summary>
        public static bool MayHandle(ICoreServerAPI sapi, IServerPlayer by, Entity animal, out string whose)
        {
            whose = null; string owner = animal.WatchedAttributes.GetString(SledTeamSystem.AttrOwner), master = Master(animal);
            if (by == null || string.IsNullOrEmpty(owner) || owner == by.PlayerUID || master == by.PlayerUID || by.WorldData.CurrentGameMode == EnumGameMode.Creative) return true;
            if (Friends(sapi, by, owner, animal.WatchedAttributes.GetString(AttrGroups))) return true;
            if (string.IsNullOrEmpty(master) && LongAway(sapi, owner)) return true;
            whose = NameOf(sapi, owner); return false;
        }

        /// <summary>The same for somebody who need not be there: whether the harness is theirs or nobody's, or the animal is, or they share a group with whoever put it on.</summary>
        public static bool IsOf(ICoreServerAPI sapi, string uid, Entity animal)
        {
            string owner = animal.WatchedAttributes.GetString(SledTeamSystem.AttrOwner);
            return string.IsNullOrEmpty(owner) || owner == uid || Master(animal) == uid || GroupsOf(sapi, uid, null).Intersect(GroupsOf(sapi, owner, animal.WatchedAttributes.GetString(AttrGroups))).Any();
        }

        /// <summary>
        /// Whether two animals in harness may go before one sled: somebody has to be able to drive them both. If not, whose harness the first one wears.
        /// Nobody is asked who tied the rope, for that is not known. It goes by the two harnesses alone.
        /// </summary>
        public static bool Together(ICoreServerAPI sapi, Entity one, Entity other, out string whose)
        {
            whose = null; string a = one.WatchedAttributes.GetString(SledTeamSystem.AttrOwner), b = other.WatchedAttributes.GetString(SledTeamSystem.AttrOwner), mine = Master(one), yours = Master(other);
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b || mine == b || yours == a || !string.IsNullOrEmpty(mine) && mine == yours) return true;
            if (GroupsOf(sapi, a, one.WatchedAttributes.GetString(AttrGroups)).Intersect(GroupsOf(sapi, b, other.WatchedAttributes.GetString(AttrGroups))).Any()) return true;
            if (string.IsNullOrEmpty(mine) && LongAway(sapi, a) || string.IsNullOrEmpty(yours) && LongAway(sapi, b)) return true;
            whose = NameOf(sapi, a); return false;
        }

        /// <summary>
        /// Whether the land lets this player see to the animal. Their own animal in their own harness asks nobody:
        /// whoever drives through a town they have no rights in would else sit there with a team that they cannot unhitch.
        /// </summary>
        public static bool LandAllows(ICoreServerAPI sapi, IServerPlayer by, Entity animal)
        {
            if (by == null) return true;
            string master = Master(animal);
            if (animal.WatchedAttributes.GetBool(SledTeamSystem.AttrHarnessed) && animal.WatchedAttributes.GetString(SledTeamSystem.AttrOwner) == by.PlayerUID && (string.IsNullOrEmpty(master) || master == by.PlayerUID)) return true;
            return sapi.World.Claims.TryAccess(by, animal.Pos.AsBlockPos, EnumBlockAccessFlags.Use);
        }

        /// <summary>A harness of another mod is taken off with that one, and stays what it was. Is that mod gone or switched off, nobody else is left to do it.</summary>
        public static bool OfAnotherMod(ICoreAPI api, Entity animal)
        {
            string item = animal.WatchedAttributes.GetString(SledTeamSystem.AttrHarnessItem);
            // the first harnesses of Horizons & Hulls did not say what they were
            if (string.IsNullOrEmpty(item)) return api.ModLoader.IsModEnabled("horizonshulls") && !SledModSystem.Off(api, "horizonshulls");
            var code = new AssetLocation(item);
            return code.Domain != "sledwerks" && api.World.GetItem(code) != null && !SledModSystem.Off(api, code.Domain);
        }
    }
}
