using System;
using System.Collections.Generic;
using HarmonyLib;
using UnicornsCustomSeeds.TemplateUtils;
using UnityEngine;

#if IL2CPP
using Il2CppFishNet;
using Il2CppFishNet.Connection;
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Growing;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.Product;
using GenericCol = Il2CppSystem.Collections.Generic;
#elif MONO
using FishNet;
using FishNet.Connection;
using ScheduleOne;
using ScheduleOne.DevUtilities;
using ScheduleOne.Growing;
using ScheduleOne.ItemFramework;
using ScheduleOne.Product;
using GenericCol = System.Collections.Generic;
#endif

namespace UnicornsCustomSeeds.Managers
{
    /// <summary>
    /// Tells clients which custom spawn a mushroom bed's colony was grown from.
    ///
    /// MushroomBed.CreateAndAssignColony runs on the server only: it instantiates
    /// spawnDef.ColonyPrefab and FishNet-spawns it. A custom ColonyPrefab is a runtime clone
    /// of the vanilla one, so its NetworkObject still carries the vanilla prefab ID, and every
    /// client instantiates the VANILLA colony. Nothing else in the game sends the spawn ID to
    /// clients (CreateAndAssignColony_Server is server-bound, SetColonyState carries only
    /// alignment/growth/quality). On a client that meant:
    ///   - the growing mushrooms used the vanilla material, and
    ///   - GrowingMushroom.Harvest — which runs on the harvesting client and adds the item to
    ///     its own inventory — read the vanilla _spawnDefinition and gave a vanilla shroom.
    ///
    /// The host sends "[NET-COLONY]{objectId},{spawnId}" over the hijacked CreateWeed_Server
    /// channel from ShroomColony.OnSpawnServer, which runs per observer for live plantings and
    /// for colonies a joining client receives on load. The client points the colony at the
    /// custom spawn def and swaps the growing-mushroom prefabs and materials.
    ///
    /// Either side of the client can arrive first: the message may beat the colony's spawn,
    /// and on load the custom syringe/spawn def is rebuilt from [NET-JSON] some time later.
    /// Unresolved messages wait in Pending and are retried on colony start and after each
    /// shroom rebuild.
    /// </summary>
    public static class ShroomColonySync
    {
        public const string PREFIX = "[NET-COLONY]";
        private const string CustomSpawnSuffix = "_customspawndefinition";
        private const string GrowingShroomMaterial = "mushroom material";

        // Client: colony NetworkObject id -> custom spawn def id, waiting for the colony or def.
        private static readonly Dictionary<int, string> Pending = new Dictionary<int, string>();
        // Client: colonies started on this client, by NetworkObject id.
        private static readonly Dictionary<int, ShroomColony> Colonies = new Dictionary<int, ShroomColony>();

        // ─────────────────────────────────────────────────────────────────────
        // Send (host)
        // ─────────────────────────────────────────────────────────────────────

        public static void SendColonySpawn(ShroomColony colony)
        {
            if (colony == null || !InstanceFinder.IsServer) return;

            ShroomSpawnDefinition spawnDef = colony._spawnDefinition;
            if (spawnDef == null || !spawnDef.ID.EndsWith(CustomSpawnSuffix)) return; // vanilla: nothing to fix

            ProductManager pm = NetworkSingleton<ProductManager>.Instance;
            if (pm == null) return;

            string payload = $"{PREFIX}{colony.NetworkObject.ObjectId},{spawnDef.ID}";
            var props = new GenericCol.List<string>();
            var appearance = new WeedAppearanceSettings(
                pm.DefaultWeed.MainMat.color,
                pm.DefaultWeed.SecondaryMat.color,
                pm.DefaultWeed.LeafMat.color,
                pm.DefaultWeed.StemMat.color);

            pm.CreateWeed_Server(payload, CustomSeedsManager.BASE_SEED_ID, EDrugType.Marijuana, props, appearance);
        }

        // ─────────────────────────────────────────────────────────────────────
        // Receive (client)
        // ─────────────────────────────────────────────────────────────────────

        public static void Handle(string payload)
        {
            // The host re-receives its own broadcast (RunLocally); its colonies are already right.
            if (!InstanceFinder.IsClientOnly) return;

            try
            {
                string body = payload.Substring(PREFIX.Length);
                int comma = body.IndexOf(',');
                if (comma <= 0 || !int.TryParse(body.Substring(0, comma), out int objectId))
                {
                    Utility.Error($"ShroomColonySync: malformed payload '{body}'.");
                    return;
                }

                Pending[objectId] = body.Substring(comma + 1);
                TryApply(objectId);
            }
            catch (Exception ex) { Utility.PrintException(ex, "ShroomColonySync.Handle"); }
        }

        public static void OnColonyStartClient(ShroomColony colony)
        {
            if (colony == null || !InstanceFinder.IsClientOnly) return;

            int objectId = colony.NetworkObject.ObjectId;
            Colonies[objectId] = colony;
            TryApply(objectId);
        }

        /// <summary>Retries every waiting colony. Call after a custom shroom is rebuilt.</summary>
        public static void TryApplyAll()
        {
            if (Pending.Count == 0) return;
            foreach (int objectId in new List<int>(Pending.Keys))
                TryApply(objectId);
        }

        public static void ClearAll()
        {
            Pending.Clear();
            Colonies.Clear();
        }

        private static void TryApply(int objectId)
        {
            if (!Pending.TryGetValue(objectId, out string spawnId)) return;

            if (!Colonies.TryGetValue(objectId, out ShroomColony colony) || colony == null)
                return; // colony not spawned here yet

            var raw = Registry.GetItem(spawnId);
#if IL2CPP
            ShroomSpawnDefinition spawnDef = raw?.TryCast<ShroomSpawnDefinition>();
#elif MONO
            ShroomSpawnDefinition spawnDef = raw as ShroomSpawnDefinition;
#endif
            if (spawnDef == null) return; // custom def not rebuilt yet

            Pending.Remove(objectId);

            try
            {
                Apply(colony, spawnDef);
                Utility.Log($"ShroomColonySync: colony #{objectId} -> '{spawnId}'.");
            }
            catch (Exception ex) { Utility.PrintException(ex, $"ShroomColonySync.Apply('{spawnId}')"); }
        }

        private static void Apply(ShroomColony colony, ShroomSpawnDefinition spawnDef)
        {
            // Harvest reads this to decide which shroom the client gets.
            colony._spawnDefinition = spawnDef;

            // Mushrooms added later (growth, SetColonyState) instantiate from this array.
            ShroomColony customPrefab = spawnDef.ColonyPrefab;
            if (customPrefab != null && customPrefab._growingShroomPrefabs != null)
                colony._growingShroomPrefabs = customPrefab._growingShroomPrefabs;

            // Mushrooms already instantiated from the vanilla prefabs: swap their material.
            Material shroomMat = spawnDef.Shroom != null ? spawnDef.Shroom.ShroomMaterial : null;
            if (shroomMat != null)
                MaterialUtils.ReplaceSlots(colony.gameObject, GrowingShroomMaterial, shroomMat);
        }
    }

    [HarmonyPatch(typeof(ShroomColony), nameof(ShroomColony.OnSpawnServer))]
    public static class ShroomColony_OnSpawnServer_Sync
    {
        public static void Postfix(ShroomColony __instance, NetworkConnection connection)
        {
            try
            {
                if (connection == null || connection.IsHost) return;
                ShroomColonySync.SendColonySpawn(__instance);
            }
            catch (Exception ex) { Utility.PrintException(ex, "ShroomColony_OnSpawnServer_Sync"); }
        }
    }

    [HarmonyPatch(typeof(ShroomColony), nameof(ShroomColony.OnStartClient))]
    public static class ShroomColony_OnStartClient_Sync
    {
        public static void Postfix(ShroomColony __instance)
        {
            try { ShroomColonySync.OnColonyStartClient(__instance); }
            catch (Exception ex) { Utility.PrintException(ex, "ShroomColony_OnStartClient_Sync"); }
        }
    }
}
