using System;
using System.Collections.Generic;
using UnityEngine;
using UnicornsCustomSeeds.Managers;
using UnicornsCustomSeeds.TemplateUtils;

#if IL2CPP
using Il2CppScheduleOne.Equipping;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.Product;
using Il2CppScheduleOne.StationFramework;
using Il2CppScheduleOne.Storage;
#elif MONO
using ScheduleOne.Equipping;
using ScheduleOne.ItemFramework;
using ScheduleOne.Product;
using ScheduleOne.StationFramework;
using ScheduleOne.Storage;
#endif

namespace UnicornsCustomSeeds.Seeds
{
    /// <summary>
    /// Pseudo pack and pill colours, done by cloning prefabs rather than tinting at runtime.
    ///
    /// The three pseudo tiers share one set of prefabs, and the pill and pack materials are
    /// also shared with Paracetamol, Viagra and Addy. Cloning per tier and per mix, with the
    /// clones getting their own materials, leaves every shared asset untouched — no ID gates,
    /// no reset logic, no Harmony patches.
    ///
    /// Tier clones: built once per session, then the vanilla tier definitions are pointed at
    /// them, so vanilla pseudo packs are colour-coded by quality too.
    /// Mix clones: built per custom pseudo from its tier's clones (pack colour carries over),
    /// with the pill set to the mix colour. Destroyed with the factory root on scene exit.
    /// </summary>
    public class PseudoVisuals
    {
        // Material names in the game's pseudo prefabs (confirmed in the ripped project).
        private const string PillMaterial = "pill red mat";
        private const string PackMaterial = "round pill pack metal mat";

        private class TierPrefabs
        {
            public StoredItem Stored;
            public Equippable Equippable;
            public StationItem Station;
            public Color PackColor;

            public bool Alive => Stored != null && Equippable != null && Station != null;
        }

        // Session-lived: tier clones survive scene changes, like the vanilla definitions.
        private static Transform tierRoot;
        private static readonly Dictionary<string, TierPrefabs> tiers = new Dictionary<string, TierPrefabs>();

        // Per-save: mix clones live under the factory root, which DeleteChildren clears.
        private readonly Transform mixRoot;
        private readonly HashSet<string> builtMixIds = new HashSet<string>();
        private readonly List<Material> mixMaterials = new List<Material>();

        public PseudoVisuals(Transform mixRoot)
        {
            this.mixRoot = mixRoot;
        }

        public static Color PackColorFor(EQuality quality)
        {
            switch (quality)
            {
                case EQuality.Trash:    return new Color(0.50f, 0.00f, 0.13f, 1f); // maroon
                case EQuality.Poor:     return new Color(0.20f, 0.70f, 0.25f, 1f); // green
                case EQuality.Premium:  return new Color(0.90f, 0.15f, 0.75f, 1f); // magenta
                case EQuality.Heavenly: return new Color(1.00f, 0.78f, 0.20f, 1f); // gold
                case EQuality.Standard:
                default:                return new Color(0.15f, 0.40f, 0.90f, 1f); // blue
            }
        }

        // ── Tier clones ─────────────────────────────────────────────────────

        /// <summary>
        /// Points each vanilla tier definition at its coloured clones, building them the first
        /// time. Idempotent: safe to call on every Main load, which also covers a definition
        /// object being reloaded by the game.
        /// </summary>
        public static void ApplyTierPrefabs(IEnumerable<QualityItemDefinition> tierDefinitions)
        {
            foreach (QualityItemDefinition def in tierDefinitions)
            {
                if (def == null) continue;
                try
                {
                    if (!tiers.TryGetValue(def.ID, out TierPrefabs prefabs) || !prefabs.Alive)
                    {
                        prefabs = BuildTierPrefabs(def);
                        if (prefabs == null) continue;
                        tiers[def.ID] = prefabs;
                    }

                    def.StoredItem = prefabs.Stored;
                    def.Equippable = prefabs.Equippable;
                    def.StationItem = prefabs.Station;
                }
                catch (Exception e)
                {
                    Utility.PrintException(e, $"PseudoVisuals.ApplyTierPrefabs('{def.ID}')");
                }
            }
        }

        private static TierPrefabs BuildTierPrefabs(QualityItemDefinition def)
        {
            if (def.StoredItem == null || def.Equippable == null || def.StationItem == null)
            {
                Utility.Error($"PseudoVisuals: '{def.ID}' is missing a stored/equippable/station prefab — pack left vanilla.");
                return null;
            }

            Material packSource = MaterialUtils.FindMaterial(def.StoredItem.gameObject, PackMaterial);
            if (packSource == null)
            {
                Utility.Error($"PseudoVisuals: '{PackMaterial}' not found on '{def.ID}' — pack left vanilla.");
                return null;
            }

            if (tierRoot == null)
            {
                GameObject go = new GameObject("UnicornsPseudoTierPrefabs");
                go.SetActive(false);
                GameObject.DontDestroyOnLoad(go);
                tierRoot = go.transform;
            }

            Color packColor = PackColorFor(def.DefaultQuality);
            Material packMat = MaterialUtils.CreateTinted(packSource, packColor, def.ID);

            var prefabs = new TierPrefabs { PackColor = packColor };
            prefabs.Stored = PrefabCloneUtils.CloneWithMaterials(def.StoredItem, tierRoot, $"{def.ID}_Stored", (PackMaterial, packMat));
            prefabs.Station = PrefabCloneUtils.CloneWithMaterials(def.StationItem, tierRoot, $"{def.ID}_StationItem", (PackMaterial, packMat));
            prefabs.Equippable = PrefabCloneUtils.CloneEquippable(def.Equippable, tierRoot, def.ID, (PackMaterial, packMat));
            return prefabs;
        }

        // ── Mix clones ──────────────────────────────────────────────────────

        /// <summary>
        /// Gives a custom pseudo definition its own prefabs: its tier's coloured pack with the
        /// pill in the mix colour. Built from the tier clones, never from the definition's
        /// current references — those may point at prefabs a previous save's
        /// DeleteChildren already destroyed.
        /// </summary>
        public void ApplyMixPrefabs(QualityItemDefinition customPseudo, QualityItemDefinition tierDefinition, MethDefinition methDef)
        {
            if (customPseudo == null || tierDefinition == null || methDef == null) return;
            if (builtMixIds.Contains(customPseudo.ID) && customPseudo.StoredItem != null) return;

            try
            {
                if (!tiers.TryGetValue(tierDefinition.ID, out TierPrefabs tier) || !tier.Alive)
                {
                    Utility.Error($"PseudoVisuals: no tier prefabs for '{tierDefinition.ID}' — '{customPseudo.ID}' keeps the tier's look.");
                    return;
                }

                Material pillSource = MaterialUtils.FindMaterial(tier.Stored.gameObject, PillMaterial);
                MethAppearanceSettings appearance = ResolveAppearance(methDef);
                if (pillSource == null || appearance == null)
                {
                    Utility.Error($"PseudoVisuals: '{customPseudo.ID}' pill={pillSource != null}, appearance={appearance != null} — pill left vanilla.");
                    return;
                }

                // The pill sits in its tier's pack, so that's the colour it must stand out
                // from (a green mix would vanish into a green Poor pack). Only the pill moves;
                // the pack keeps its exact tier colour.
                (Color pillColor, _) = SeedVisualsManager.BoostContrastIfSimilar(appearance.MainColor, tier.PackColor);
                Material pillMat = MaterialUtils.CreateTinted(pillSource, pillColor, customPseudo.ID);
                mixMaterials.Add(pillMat);

                customPseudo.StoredItem = PrefabCloneUtils.CloneWithMaterials(tier.Stored, mixRoot, $"{customPseudo.ID}_Stored", (PillMaterial, pillMat));
                customPseudo.StationItem = PrefabCloneUtils.CloneWithMaterials(tier.Station, mixRoot, $"{customPseudo.ID}_StationItem", (PillMaterial, pillMat));
                customPseudo.Equippable = PrefabCloneUtils.CloneEquippable(tier.Equippable, mixRoot, customPseudo.ID, (PillMaterial, pillMat));
                builtMixIds.Add(customPseudo.ID);
            }
            catch (Exception e)
            {
                Utility.PrintException(e, $"PseudoVisuals.ApplyMixPrefabs('{customPseudo.ID}')");
            }
        }

        /// <summary>Called with the factory's DeleteChildren: the mix clones are gone.</summary>
        public void ClearMixes()
        {
            builtMixIds.Clear();
            foreach (Material m in mixMaterials)
            {
                if (m != null) UnityEngine.Object.Destroy(m);
            }
            mixMaterials.Clear();
        }

        // ── Helpers ─────────────────────────────────────────────────────────

        private static MethAppearanceSettings ResolveAppearance(MethDefinition methDef)
        {
            MethAppearanceSettings appearance = methDef.AppearanceSettings;
            if (appearance == null || appearance.IsUnintialized())
                appearance = MethDefinition.GetAppearanceSettings(methDef.Properties);
            return appearance;
        }
    }
}
