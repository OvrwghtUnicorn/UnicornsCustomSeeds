using UnityEngine;
using UnicornsCustomSeeds.Managers;
using UnicornsCustomSeeds.TemplateUtils;

#if IL2CPP
using Il2CppScheduleOne.AvatarFramework.Equipping;
using Il2CppScheduleOne.Equipping;
#elif MONO
using ScheduleOne.AvatarFramework.Equipping;
using ScheduleOne.Equipping;
#endif

namespace UnicornsCustomSeeds.Seeds
{
    /// <summary>
    /// Clone-a-prefab-and-swap-its-materials, shared by the factories that give custom items
    /// their own look (pseudo packs/pills, coca leaves, cocaine base). Same pattern as
    /// SeedFactory: clones live under an inactive DontDestroyOnLoad root and the definition is
    /// pointed at them, so the game spawns them like any vanilla prefab.
    /// </summary>
    public static class PrefabCloneUtils
    {
        /// <summary>
        /// Instantiates prefab under parent and replaces every material slot matching a swap's
        /// name prefix. Prefixes ("coca stem mat") tolerate suffixes like "_0".
        /// </summary>
        public static T CloneWithMaterials<T>(T prefab, Transform parent, string name, params (string prefix, Material mat)[] swaps) where T : Component
        {
            // Not every item has every prefab — vanilla coca leaf has no StationItem (the
            // cauldron spawns its own). Returning null keeps the definition's null as-is
            // instead of throwing and skipping the clones after it.
            if (prefab == null) return null;

            T clone = UnityEngine.Object.Instantiate(prefab, parent);
            clone.gameObject.name = name;
            ApplySwaps(clone.gameObject, name, swaps);
            return clone;
        }

        /// <summary>
        /// Material swaps on an existing object (e.g. a clone made elsewhere). Logs only a
        /// swap that matched nothing — that means a game update renamed the material and the
        /// item silently fell back to its vanilla look.
        /// </summary>
        public static void ApplySwaps(GameObject root, string label, params (string prefix, Material mat)[] swaps)
        {
            foreach (var (prefix, mat) in swaps)
            {
                if (mat == null) continue;
                if (MaterialUtils.ReplaceSlots(root, prefix, mat) == 0)
                    Utility.Error($"PrefabCloneUtils: no '{prefix}' material on '{label}' — it keeps its vanilla look.");
            }
        }

        /// <summary>
        /// Clones a first-person equippable together with its third-person AvatarEquippable,
        /// swaps materials on both, and registers the avatar clone with AvatarEquippableSync
        /// so other players see it too.
        /// </summary>
        public static Equippable CloneEquippable(Equippable prefab, Transform parent, string itemId, params (string prefix, Material mat)[] swaps)
        {
            Equippable clone = CloneWithMaterials(prefab, parent, $"{itemId}_Equippable", swaps);
            if (clone == null) return null;

#if IL2CPP
            Equippable_Viewmodel viewmodel = clone.TryCast<Equippable_Viewmodel>();
#elif MONO
            Equippable_Viewmodel viewmodel = clone as Equippable_Viewmodel;
#endif
            if (viewmodel == null || viewmodel.AvatarEquippable == null) return clone;

            AvatarEquippable avatar = CloneWithMaterials(viewmodel.AvatarEquippable, parent, $"{itemId}_AvatarEquippable", swaps);
            viewmodel.AvatarEquippable = avatar;
            AvatarEquippableSync.Register(AvatarEquippableSync.KeyPrefix + itemId, avatar);
            return clone;
        }
    }
}
