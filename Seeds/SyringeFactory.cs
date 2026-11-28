using System.Collections.Generic;
using UnityEngine;
using UnicornsCustomSeeds.Managers;
using UnicornsCustomSeeds.TemplateUtils;

#if IL2CPP
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.Growing;
using Il2CppScheduleOne.Product;
using Il2CppScheduleOne.PlayerTasks;
using Il2CppFluffyUnderware.DevTools.Extensions;
#elif MONO
using ScheduleOne;
using ScheduleOne.DevUtilities;
using ScheduleOne.ItemFramework;
using ScheduleOne.Growing;
using ScheduleOne.Product;
using ScheduleOne.PlayerTasks;
using FluffyUnderware.DevTools.Extensions;
#endif

namespace UnicornsCustomSeeds.Seeds
{
    public class SyringeFactory
    {
        private Transform rootGameObject;
        private SporeSyringeDefinition baseSyringeDef;
        private ShroomSpawnDefinition baseSpawnDefinition;
        private ShroomColony baseColonyPrefab;
        private ShroomDefinition baseShroomDef;
        private SpawnChunk baseChunkPrefab;

        // Material names on the vanilla prefabs (matched by prefix on clones).
        // "(lod)" is a separate material, so it needs its own prefix.
        private const string SyringeLiquidMaterial = "syringe yellowish liquid mat";
        private const string SyringeLiquidLodMaterial = "syringe yellowish liquid (lod) mat";
        private const string SpawnGrainMaterial = "mushroom spawn material";
        private const string GrowingShroomMaterial = "mushroom material";

        private Material syringeLiquidSource;
        private Material syringeLiquidLodSource;
        private Material spawnGrainSource;

        // Greyscale copy of the yellow grain texture, made once and shared by every mix.
        // _BaseColor multiplies over the texture, so on the yellow original a tint barely
        // shows (same issue as the coca leaf — see MaterialUtils.CreateGreyscaleCopy).
        private Texture2D greyGrainTexture;
        private bool greyGrainTextureTried;

        // Tinted materials made per mix; destroyed with the clones in DeleteChildren.
        private readonly List<Material> mixMaterials = new List<Material>();

        public SyringeFactory(SporeSyringeDefinition baseSyringe)
        {
            baseSyringeDef = baseSyringe;
            baseSpawnDefinition = baseSyringe.SpawnDefinition;
            baseColonyPrefab = baseSpawnDefinition.ColonyPrefab;
            baseShroomDef = baseSpawnDefinition.Shroom;
            baseChunkPrefab = baseSpawnDefinition.ChunkPrefab;

            GameObject go = new GameObject($"{baseSyringeDef.ID}_CustomSyringes");
            go.SetActive(false);
            GameObject.DontDestroyOnLoad(go);
            rootGameObject = go.transform;

            ResolveMaterialSources();
        }

        private void ResolveMaterialSources()
        {
            GameObject syringeModel = baseSyringeDef.Equippable?.gameObject;
            syringeLiquidSource = MaterialUtils.FindMaterial(syringeModel, SyringeLiquidMaterial);
            syringeLiquidLodSource = MaterialUtils.FindMaterial(syringeModel, SyringeLiquidLodMaterial);

            GameObject spawnModel = baseSpawnDefinition.Equippable?.gameObject ?? baseSpawnDefinition.StoredItem?.gameObject;
            spawnGrainSource = MaterialUtils.FindMaterial(spawnModel, SpawnGrainMaterial);

            if (syringeLiquidSource == null)
                Utility.Error($"SyringeFactory: no '{SyringeLiquidMaterial}' on the vanilla syringe — custom syringes keep the vanilla liquid.");
            if (spawnGrainSource == null)
                Utility.Error($"SyringeFactory: no '{SpawnGrainMaterial}' on the vanilla spawn — custom spawn keeps the vanilla grain.");
        }

        private Texture2D GetGreyGrainTexture()
        {
            if (greyGrainTextureTried) return greyGrainTexture;
            greyGrainTextureTried = true;

            Texture source = null;
            if (spawnGrainSource != null)
            {
                if (spawnGrainSource.HasProperty("_BaseMap")) source = spawnGrainSource.GetTexture("_BaseMap");
                if (source == null && spawnGrainSource.HasProperty("_MainTex")) source = spawnGrainSource.GetTexture("_MainTex");
            }

            greyGrainTexture = MaterialUtils.CreateGreyscaleCopy(source, "spawnroom spawn (grey)");
            // Not a GameObject, so DontDestroyOnLoad doesn't apply; this stops
            // Resources.UnloadUnusedAssets collecting it between saves.
            if (greyGrainTexture != null) greyGrainTexture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return greyGrainTexture;
        }

        private Material Tinted(Material source, Color color, string suffix)
        {
            Material mat = MaterialUtils.CreateTinted(source, color, suffix);
            if (mat != null) mixMaterials.Add(mat);
            return mat;
        }

        /// <summary>Mix colours from the shroom's appearance, regenerating them if the def has none.</summary>
        private static ShroomAppearanceSettings GetAppearance(ShroomDefinition shroomDef)
        {
            ShroomAppearanceSettings appearance = shroomDef.AppearanceSettings;
            if (appearance == null || appearance.IsUnintialized())
                appearance = ShroomDefinition.GetAppearanceSettings(shroomDef.Properties);
            return appearance;
        }

        public SporeSyringeDefinition CreateSyringeDefinition(ShroomDefinition shroomDef)
        {
            if (baseSyringeDef == null) throw new InvalidOperationException("Base syringe definition not initialized.");

            SporeSyringeDefinition newSyringe = UnityEngine.Object.Instantiate(baseSyringeDef);
            newSyringe.ID = $"{shroomDef.ID}_customsyringedefinition";
            newSyringe.name = newSyringe.ID;
            newSyringe.Name = $"{shroomDef.name} Spore Syringe";

            // Use the original ShroomDefinition directly � it's already registered and initialized
            ShroomSpawnDefinition clonedSpawnDef = CloneSpawnDefinition(shroomDef.ID, shroomDef);
            newSyringe.SpawnDefinition = clonedSpawnDef;

            // Register the cloned ShroomSpawnDefinition so MushroomBed.CreateAndAssignColony_Server
            // can look it up by ID when the player applies the spawn to a bed
            Singleton<Registry>.Instance.AddToRegistry(clonedSpawnDef);
            Utility.Log($"Registered ShroomSpawnDefinition: {clonedSpawnDef.ID}");

            AssignShroomIcons(newSyringe, clonedSpawnDef, shroomDef);

            try { ApplySyringeVisuals(newSyringe, shroomDef); }
            catch (Exception e) { Utility.PrintException(e, $"SyringeFactory.ApplySyringeVisuals('{shroomDef.ID}')"); }

            try { ApplySpawnVisuals(clonedSpawnDef, shroomDef); }
            catch (Exception e) { Utility.PrintException(e, $"SyringeFactory.ApplySpawnVisuals('{shroomDef.ID}')"); }

            return newSyringe;
        }

        /// <summary>
        /// Syringe liquid in the mix's primary colour: held (first and third person), at the
        /// spawn station, and stored. The "cubensis" label is left as-is.
        /// </summary>
        private void ApplySyringeVisuals(SporeSyringeDefinition syringe, ShroomDefinition shroomDef)
        {
            ShroomAppearanceSettings appearance = GetAppearance(shroomDef);
            if (appearance == null || syringeLiquidSource == null) return;

            Color liquid = appearance.PrimaryColor;
            var swaps = new List<(string, Material)>
            {
                (SyringeLiquidMaterial, Tinted(syringeLiquidSource, liquid, syringe.ID)),
            };
            if (syringeLiquidLodSource != null)
                swaps.Add((SyringeLiquidLodMaterial, Tinted(syringeLiquidLodSource, liquid, syringe.ID)));
            var swapArray = swaps.ToArray();

            syringe.Equippable = PrefabCloneUtils.CloneEquippable(baseSyringeDef.Equippable, rootGameObject, syringe.ID, swapArray);
            syringe.StationItem = PrefabCloneUtils.CloneWithMaterials(baseSyringeDef.StationItem, rootGameObject, $"{syringe.ID}_StationItem", swapArray);

            // Only clone the stored model if it actually shows the liquid.
            if (MaterialUtils.FindMaterial(baseSyringeDef.StoredItem?.gameObject, SyringeLiquidMaterial) != null)
                syringe.StoredItem = PrefabCloneUtils.CloneWithMaterials(baseSyringeDef.StoredItem, rootGameObject, $"{syringe.ID}_Stored", swapArray);
        }

        /// <summary>
        /// Spawn grain tinted towards the mix colour, on a greyscale copy of the grain
        /// texture: held, stored, and the chunks of the apply-to-bed task. The spawn-station
        /// model uses a custom shader graph with no colour input, so it stays vanilla.
        /// </summary>
        private void ApplySpawnVisuals(ShroomSpawnDefinition spawnDef, ShroomDefinition shroomDef)
        {
            ShroomAppearanceSettings appearance = GetAppearance(shroomDef);
            if (appearance == null || spawnGrainSource == null) return;

            // Lightened a little so it still reads as grain; the grey texture supplies the
            // light/dark grain detail.
            Color grain = Color.Lerp(appearance.PrimaryColor, Color.white, 0.3f);
            Material grainMat = Tinted(spawnGrainSource, grain, spawnDef.ID);
            MaterialUtils.SetBaseTexture(grainMat, GetGreyGrainTexture());
            var swap = (SpawnGrainMaterial, grainMat);

            spawnDef.Equippable = PrefabCloneUtils.CloneEquippable(baseSpawnDefinition.Equippable, rootGameObject, spawnDef.ID, swap);
            spawnDef.StoredItem = PrefabCloneUtils.CloneWithMaterials(baseSpawnDefinition.StoredItem, rootGameObject, $"{spawnDef.ID}_Stored", swap);
            spawnDef.ChunkPrefab = PrefabCloneUtils.CloneWithMaterials(baseChunkPrefab, rootGameObject, $"{spawnDef.ID}_Chunk", swap);
        }

        /// <summary>
        /// Points the colony clone at per-mix copies of its growing-mushroom prefabs, using the
        /// mix's own ShroomMaterial — the same material ShroomVisualsSetter puts on held and
        /// stored shrooms, so the colony shows what the bed will yield.
        /// </summary>
        private void ApplyColonyVisuals(ShroomColony colony, ShroomDefinition shroomDef)
        {
            Material shroomMat = shroomDef.ShroomMaterial;
            if (shroomMat == null) return;

            var prefabs = colony._growingShroomPrefabs;
            if (prefabs == null) return;

            // The clone's array is its own copy (Instantiate copies serialized arrays), so
            // replacing elements doesn't touch the vanilla colony.
            for (int i = 0; i < prefabs.Length; i++)
            {
                if (prefabs[i] == null) continue;
                prefabs[i] = PrefabCloneUtils.CloneWithMaterials(prefabs[i], rootGameObject,
                    $"{shroomDef.ID}_GrowingShroom{i}", (GrowingShroomMaterial, shroomMat));
            }
        }

        /// <summary>
        /// Generates per-mix coloured icons for both the syringe (player-carried item) and the
        /// spawn definition (used when applying to a MushroomBed) from the shroom mix's
        /// appearance settings. Mirrors CocaFactory's icon-assignment shape. Note
        /// ShroomAppearanceSettings uses PrimaryColor/SecondaryColor, not MainColor/SecondaryColor
        /// like weed/coca/pseudo.
        /// </summary>
        private void AssignShroomIcons(SporeSyringeDefinition syringe, ShroomSpawnDefinition spawnDef, ShroomDefinition shroomDef)
        {
            ShroomAppearanceSettings appearance = GetAppearance(shroomDef);
            if (appearance == null)
            {
                Utility.Error($"SyringeFactory: No appearance settings for '{shroomDef.ID}' — keeping base icons.");
                return;
            }

            (Color top, Color bottom) = PickIconColors(appearance);

            if (SeedVisualsManager.baseSyringeSprite != null)
            {
                try
                {
                    Sprite newIcon = SeedVisualsManager.GenerateIconWithKeyColorFill(
                        SeedVisualsManager.baseSyringeSprite, top, bottom);
                    if (newIcon != null)
                    {
                        newIcon.name = syringe.name + "_icon";
                        SeedVisualsManager.seedIcons[syringe.ID] = newIcon;
                        syringe.Icon = newIcon;
                    }
                }
                catch (Exception e)
                {
                    syringe.Icon = SeedVisualsManager.baseSyringeSprite;
                    Utility.PrintException(e);
                }
            }

            if (SeedVisualsManager.baseShroomSpawnSprite != null)
            {
                try
                {
                    Sprite newIcon = SeedVisualsManager.GenerateIconWithKeyColorFill(
                        SeedVisualsManager.baseShroomSpawnSprite, top, bottom);
                    if (newIcon != null)
                    {
                        newIcon.name = spawnDef.name + "_icon";
                        SeedVisualsManager.seedIcons[spawnDef.ID] = newIcon;
                        spawnDef.Icon = newIcon;
                    }
                }
                catch (Exception e)
                {
                    spawnDef.Icon = SeedVisualsManager.baseShroomSpawnSprite;
                    Utility.PrintException(e);
                }
            }
        }

        // Below this hue difference (fraction of the colour wheel, ~29°) the secondary colour
        // reads as the same colour as primary, so spots is used for the bottom instead.
        private const float MinIconHueDifference = 0.08f;

        /// <summary>
        /// Icon gradient: primary (the cap and syringe-liquid colour) at the top, secondary at
        /// the bottom. Spots stands in for secondary when the mix has spots and secondary has
        /// no hue of its own (grey/white) or nearly primary's hue — otherwise the icon would be
        /// a single flat colour.
        ///
        /// Each colour goes through Vivid first, because the game builds them washed out
        /// (ShroomDefinition.GetAppearanceSettings): secondary is blended from near-white
        /// (255,243,232), so it comes out pale; spots is blended from black, so it comes out
        /// dark. Unboosted, a pale pink and a dark red both read as white/black on a ~100px icon.
        ///
        /// Replaces the old "most distinct pair by RGB distance" pick: that distance was
        /// dominated by brightness, so pale-secondary vs dark-spots won almost every time and
        /// the primary colour — the one the syringe actually shows — was dropped.
        /// </summary>
        private (Color top, Color bottom) PickIconColors(ShroomAppearanceSettings appearance)
        {
            Color primary = SeedVisualsManager.Vivid(appearance.PrimaryColor, 0.5f, 0.5f);
            Color secondary = SeedVisualsManager.Vivid(appearance.SecondaryColor, 0.45f, 0.6f);

            if (appearance.HasSpots && !HasDistinctHue(secondary, primary))
                return (primary, SeedVisualsManager.Vivid(appearance.SpotsColor, 0.55f, 0.6f));

            return (primary, secondary);
        }

        /// <summary>True if c has a hue (not grey/white) at least MinIconHueDifference away from reference's.</summary>
        private static bool HasDistinctHue(Color c, Color reference)
        {
            Color.RGBToHSV(c, out float h, out float s, out _);
            if (s < 0.05f) return false;

            Color.RGBToHSV(reference, out float refH, out _, out _);
            float diff = Mathf.Abs(h - refH);
            if (diff > 0.5f) diff = 1f - diff; // hue wraps around
            return diff >= MinIconHueDifference;
        }

        private ShroomSpawnDefinition CloneSpawnDefinition(string shroomId, ShroomDefinition shroomDef)
        {
            ShroomSpawnDefinition cloned = UnityEngine.Object.Instantiate(baseSpawnDefinition);
            cloned.ID = $"{shroomId}_customspawndefinition";
            cloned.name = cloned.ID;
            cloned.Name = $"{shroomDef.name} Spawn";
            cloned.Shroom = shroomDef;

            // Clone the colony prefab so its serialized _spawnDefinition field points to our
            // cloned spawn def. ShroomColony.GetHarvestedShroom() reads _spawnDefinition.Shroom
            // to determine what product to yield. Without this, the colony uses the vanilla def.
            ShroomColony clonedColony = UnityEngine.Object.Instantiate(baseColonyPrefab, rootGameObject);
            clonedColony.gameObject.name = $"{shroomId}_Colony";
            clonedColony._spawnDefinition = cloned;
            cloned.ColonyPrefab = clonedColony;

            try { ApplyColonyVisuals(clonedColony, shroomDef); }
            catch (Exception e) { Utility.PrintException(e, $"SyringeFactory.ApplyColonyVisuals('{shroomId}')"); }

            return cloned;
        }

        public void DeleteChildren()
        {
            rootGameObject.DeleteChildren(true, false);

            foreach (Material m in mixMaterials)
            {
                if (m != null) UnityEngine.Object.Destroy(m);
            }
            mixMaterials.Clear();
        }
    }
}
