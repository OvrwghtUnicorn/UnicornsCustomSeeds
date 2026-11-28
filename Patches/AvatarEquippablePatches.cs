using System;
using HarmonyLib;
using UnicornsCustomSeeds.Managers;
using UnicornsCustomSeeds.TemplateUtils;
using UnityEngine;

#if IL2CPP
using Il2CppFishNet;
using Il2CppScheduleOne.AvatarFramework.Equipping;
using Il2CppScheduleOne.PlayerScripts;
using GameAvatar = Il2CppScheduleOne.AvatarFramework.Avatar;
#elif MONO
using FishNet;
using ScheduleOne.AvatarFramework.Equipping;
using ScheduleOne.PlayerScripts;
using GameAvatar = ScheduleOne.AvatarFramework.Avatar;
#endif

namespace UnicornsCustomSeeds.Patches
{
    /// <summary>
    /// Receiving side of AvatarEquippableSync. Every held-item change on every machine ends
    /// here (players via SetEquippable_Networked, NPCs directly), so stripping the key in this
    /// one place is enough — nothing else reads the string.
    /// </summary>
    [HarmonyPatch(typeof(GameAvatar), nameof(GameAvatar.SetEquippable))]
    public static class Avatar_SetEquippable_Patch
    {
        public static bool Prefix(GameAvatar __instance, ref string assetPath, ref AvatarEquippable __result)
        {
            try
            {
                if (string.IsNullOrEmpty(assetPath)) return true;

                // Already holding exactly this (full tagged string): keep it. The join resync
                // below is an ObserversRpc, so players who can already see the item receive it
                // too — without this they would unequip and re-equip it.
                //
                // _equipped matters: vanilla never clears CurrentEquippable on unequip, and
                // Destroy is deferred to the end of the frame. A client switching A → B runs
                // "" and B locally, then receives the server's echo of both. The echoed ""
                // unequips B; if the echoed B lands in the same frame, B still looks alive and
                // matches — keeping it would leave the player holding nothing once it is
                // destroyed.
                AvatarEquippable current = __instance.CurrentEquippable;
                if (current != null && current._equipped && current.AssetPath == assetPath)
                {
                    __result = current;
                    return false;
                }

                string fallback = AvatarEquippableSync.StripKey(assetPath, out string key);
                if (key == null) return true;

                // Resources.Load must never see the key, whether or not a clone exists.
                assetPath = fallback;

                AvatarEquippable clone = AvatarEquippableSync.Get(key);
                if (clone == null) return true;   // not built on this peer yet: vanilla item

                if (current != null) current.Unequip();

                AvatarEquippable spawned = UnityEngine.Object.Instantiate(clone.gameObject).GetComponent<AvatarEquippable>();
                __instance.CurrentEquippable = spawned;
                spawned.Equip(__instance);
                __result = spawned;
                return false;
            }
            catch (Exception e)
            {
                Utility.PrintException(e, "Avatar_SetEquippable_Patch.Prefix");
                return true;
            }
        }
    }

    /// <summary>
    /// Vanilla never re-sends what a player is holding to someone who joins later
    /// (OnSpawnServer resends crouch, name and appearance, not the equipped item). A joiner
    /// calls SetPlayerLoaded_Server once its world exists, so the host re-broadcasts every
    /// other player's held item then. The host's copy of each avatar holds the spawned clone,
    /// so its AssetPath is already the tagged string — no state to track.
    /// </summary>
    [HarmonyPatch(typeof(Player), "RpcLogic___SetPlayerLoaded_Server_2166136261")]
    public static class Player_SetPlayerLoaded_ResyncEquippables_Patch
    {
        public static void Postfix(Player __instance)
        {
            try
            {
                if (!InstanceFinder.IsServer) return;

                foreach (Player p in Player.PlayerList)
                {
                    if (p == null || p == __instance || p.Avatar == null) continue;

                    AvatarEquippable held = p.Avatar.CurrentEquippable;
                    if (held == null || string.IsNullOrEmpty(held.AssetPath)) continue;

                    p.SetEquippable_Networked(held.AssetPath);
                }
            }
            catch (Exception e)
            {
                Utility.PrintException(e, "Player_SetPlayerLoaded_ResyncEquippables_Patch.Postfix");
            }
        }
    }
}
