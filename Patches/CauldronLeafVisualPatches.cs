using System;
using System.Collections.Generic;
using HarmonyLib;
using UnicornsCustomSeeds.Managers;
using UnicornsCustomSeeds.TemplateUtils;

#if IL2CPP
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.ObjectScripts;
using Il2CppScheduleOne.StationFramework;
using Il2CppScheduleOne.UI.Stations;
#elif MONO
using ScheduleOne.ItemFramework;
using ScheduleOne.ObjectScripts;
using ScheduleOne.StationFramework;
using ScheduleOne.UI.Stations;
#endif

namespace UnicornsCustomSeeds.Patches
{
    /// <summary>
    /// Colours the 20 leaves of the cauldron task.
    ///
    /// CauldronTask spawns its leaves from Cauldron.CocaLeafPrefab, a prefab held by the
    /// cauldron, never from the leaf item's definition — so the per-mix prefab clones that
    /// colour leaves everywhere else can't reach it. Instead, swap that field to a recoloured
    /// clone (CocaFactory.GetCauldronLeafPrefab) before the task is built, and put the vanilla
    /// prefab back when the interface closes.
    ///
    /// Why not hook the task directly: on IL2CPP the CauldronTask constructor can't be patched
    /// ("Failed to init IL2CPP patch backend … using normal patch handlers" — the native call
    /// from BeginTask never reaches the managed patch), and BeginTask itself is inlined into
    /// BeginButtonPressed by the C++ build, so a patch on it is silently never hit.
    ///
    /// Ordering: BeginTask runs `Close(); new CauldronTask(cauldron);` — Close comes FIRST. A
    /// restore on that Close would put the vanilla prefab back before the constructor reads it,
    /// so the Close made from inside BeginButtonPressed is skipped (beginningTask). The restore
    /// then happens on the later Close from the task's TaskStopped callback. By then the
    /// interface's own Cauldron is already null, which is why the swapped cauldron is
    /// remembered here rather than read from the interface.
    ///
    /// CocaLeafPrefab is read only by CauldronTask (employees running a cauldron don't use it),
    /// so a swap that outlives its task changes nothing else, and the next Open re-applies
    /// the right prefab for the cauldron's contents.
    /// </summary>
    public static class CauldronLeafPrefabSwap
    {
        // The cauldron whose CocaLeafPrefab is currently swapped, and its vanilla prefab.
        private static Cauldron swappedCauldron;
        private static StationItem vanillaPrefab;

        // True while BeginButtonPressed runs — covers the Close that BeginTask makes before
        // building the task.
        private static bool beginningTask;

        [HarmonyPatch(typeof(CauldronInterface), nameof(CauldronInterface.Open))]
        public static class Open_Patch
        {
            public static void Prefix(Cauldron cauldron)
            {
                Apply(cauldron, "Open");
            }
        }

        [HarmonyPatch(typeof(CauldronInterface), nameof(CauldronInterface.BeginButtonPressed))]
        public static class BeginButtonPressed_Patch
        {
            // Re-apply here too: leaves can be added or swapped while the interface is open,
            // so the winner chosen at Open may be stale.
            public static void Prefix(CauldronInterface __instance)
            {
                Apply(__instance.Cauldron, "BeginButtonPressed");
                beginningTask = true;
            }

            // Finalizer, not Postfix: clears the flag even if the game's code throws, so a
            // later Close can't be skipped forever.
            public static void Finalizer()
            {
                beginningTask = false;
            }
        }

        [HarmonyPatch(typeof(CauldronInterface), nameof(CauldronInterface.Close))]
        public static class Close_Patch
        {
            public static void Prefix()
            {
                // The Close inside BeginTask runs before the task reads CocaLeafPrefab.
                if (beginningTask) return;
                Restore("Close");
            }
        }

        private static void Apply(Cauldron cauldron, string from)
        {
            try
            {
                if (cauldron == null) return;

                // A different cauldron still swapped (interface switched without a Close):
                // put that one back first.
                if (swappedCauldron != null && swappedCauldron != cauldron)
                    Restore($"{from} (other cauldron)");

                StationItem vanilla = swappedCauldron == cauldron ? vanillaPrefab : cauldron.CocaLeafPrefab;

                string winnerId = ElectLeafWinner(cauldron);
                StationItem custom = CustomCocaSeedsManager.factory?.GetCauldronLeafPrefab(winnerId, vanilla);

                if (custom != null)
                {
                    swappedCauldron = cauldron;
                    vanillaPrefab = vanilla;
                    cauldron.CocaLeafPrefab = custom;
                }
                else if (swappedCauldron == cauldron)
                {
                    // Now holds vanilla leaves (or nothing custom wins): undo the swap.
                    Restore(from);
                }
            }
            catch (Exception e)
            {
                Utility.PrintException(e, $"CauldronLeafPrefabSwap.Apply({from})");
            }
        }

        private static void Restore(string from)
        {
            try
            {
                if (swappedCauldron != null && vanillaPrefab != null)
                    swappedCauldron.CocaLeafPrefab = vanillaPrefab;
            }
            catch (Exception e)
            {
                Utility.PrintException(e, $"CauldronLeafPrefabSwap.Restore({from})");
            }
            finally
            {
                swappedCauldron = null;
                vanillaPrefab = null;
            }
        }

        /// <summary>
        /// The leaf the cauldron will cook: the largest total quantity, first-seen breaking
        /// ties. Must match the election in Patch_Cauldron_RemoveIngredients (CauldronPatches),
        /// so the leaves on screen are the ones that become the base.
        /// </summary>
        private static string ElectLeafWinner(Cauldron cauldron)
        {
            var orderedIds = new List<string>();
            var counts = new Dictionary<string, int>();

            for (int i = 0; i < cauldron.IngredientSlots.Length; i++)
            {
                ItemSlot slot = cauldron.IngredientSlots[i];
                if (slot?.ItemInstance == null || slot.Quantity <= 0) continue;

                string id = slot.ItemInstance.ID;
                if (!counts.ContainsKey(id))
                {
                    orderedIds.Add(id);
                    counts[id] = 0;
                }
                counts[id] += slot.Quantity;
            }

            string winnerId = null;
            int max = 0;
            foreach (string id in orderedIds)
            {
                if (counts[id] > max) { max = counts[id]; winnerId = id; }
            }
            return winnerId;
        }
    }
}
