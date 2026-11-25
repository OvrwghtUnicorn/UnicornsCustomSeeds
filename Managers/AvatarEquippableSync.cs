using System.Collections.Generic;
using UnicornsCustomSeeds.TemplateUtils;
using UnityEngine;

#if IL2CPP
using Il2CppScheduleOne.AvatarFramework.Equipping;
#elif MONO
using ScheduleOne.AvatarFramework.Equipping;
#endif

namespace UnicornsCustomSeeds.Managers
{
    /// <summary>
    /// Makes per-item third-person models (AvatarEquippable clones) visible to other players.
    ///
    /// The game syncs a held item as a Resources path string only:
    /// Equippable_Viewmodel.PlayEquipAnimation → Player.SendEquippable_Networked(AssetPath)
    /// → SetEquippable_Networked (ObserversRpc) → Avatar.SetEquippable(path) → Resources.Load.
    /// A runtime clone has no Resources path, so every machine used to load the base prefab
    /// — custom weed vials were built per mix and never shown.
    ///
    /// Fix: a clone's AssetPath becomes "&lt;vanilla path&gt;|&lt;key&gt;". Vanilla code sends that
    /// string unchanged; the Avatar.SetEquippable prefix (AvatarEquippablePatches) strips the
    /// key and spawns the registered clone. A peer without that clone loads the vanilla path,
    /// so the worst case is the old behaviour, never an empty hand.
    ///
    /// Only one patch may strip the key. If a second mod (e.g. custom guns) needs this, move
    /// this class and its patches into a shared library rather than copying them.
    /// </summary>
    public static class AvatarEquippableSync
    {
        public const char Separator = '|';
        public const string KeyPrefix = "ucs:";

        private static readonly Dictionary<string, AvatarEquippable> clones = new Dictionary<string, AvatarEquippable>();

        /// <summary>
        /// Tags the clone's AssetPath with the key and registers it. Pass clones only —
        /// tagging a base prefab would tag every vanilla item for the rest of the session.
        /// Safe to call again for the same clone; the tag is applied once.
        /// </summary>
        public static void Register(string key, AvatarEquippable clone)
        {
            if (string.IsNullOrEmpty(key) || clone == null) return;

            string fallback = StripKey(clone.AssetPath, out _);
            if (string.IsNullOrEmpty(fallback))
            {
                Utility.Error($"AvatarEquippableSync: '{clone.name}' has no AssetPath — '{key}' would have no fallback, not registered.");
                return;
            }

            clone.AssetPath = fallback + Separator + key;
            clones[key] = clone;
        }

        public static void Unregister(string key)
        {
            if (!string.IsNullOrEmpty(key)) clones.Remove(key);
        }

        /// <summary>
        /// The clone registered for this key, or null. Entries whose clone was destroyed (a
        /// factory clearing its root on scene exit) are dropped here, so callers fall back to
        /// the vanilla path instead of instantiating a dead object.
        /// </summary>
        public static AvatarEquippable Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (!clones.TryGetValue(key, out AvatarEquippable clone)) return null;
            if (clone == null)
            {
                clones.Remove(key);
                return null;
            }
            return clone;
        }

        /// <summary>
        /// Splits "&lt;path&gt;|&lt;key&gt;". Returns the path; key is null when there is no tag.
        /// </summary>
        public static string StripKey(string assetPath, out string key)
        {
            key = null;
            if (string.IsNullOrEmpty(assetPath)) return assetPath;

            int bar = assetPath.IndexOf(Separator);
            if (bar < 0) return assetPath;

            key = assetPath.Substring(bar + 1);
            return assetPath.Substring(0, bar);
        }
    }
}
