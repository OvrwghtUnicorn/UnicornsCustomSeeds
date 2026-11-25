using System;
using System.Collections.Generic;
using UnityEngine;
using UnicornsCustomSeeds.Managers;
using UnicornsCustomSeeds.TemplateUtils;

#if IL2CPP
using Il2CppScheduleOne;
using Il2CppScheduleOne.AvatarFramework.Equipping;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Equipping;
using Il2CppScheduleOne.Growing;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.ObjectScripts;
using Il2CppScheduleOne.Product;
using Il2CppScheduleOne.StationFramework;
using Il2CppScheduleOne.Storage;
using Il2CppFluffyUnderware.DevTools.Extensions;
#elif MONO
using ScheduleOne;
using ScheduleOne.AvatarFramework.Equipping;
using ScheduleOne.DevUtilities;
using ScheduleOne.Equipping;
using ScheduleOne.Growing;
using ScheduleOne.ItemFramework;
using ScheduleOne.ObjectScripts;
using ScheduleOne.Product;
using ScheduleOne.StationFramework;
using ScheduleOne.Storage;
using FluffyUnderware.DevTools.Extensions;
#endif

namespace UnicornsCustomSeeds.Seeds
{
    public class CocaFactory
    {
        // Coca seeds reuse the weed seed vial art, turned 45 degrees so they read as a
        // distinct item at a glance in inventory/shop grids.
        private const float CocaIconRotation = 45f;

        // Static registries for type-safe identification in patches.
        // Key: cloned QualityItemDefinition ID
        // Value for leaves: the linked base definition ID
        // Value for bases: the target cocaine mix ID
        public static readonly Dictionary<string, string> CustomLeafIdToBaseId
            = new Dictionary<string, string>();
        public static readonly Dictionary<string, string> CustomBaseIdToMixId
      = new Dictionary<string, string>();

        private Transform rootGameObject;
        private SeedDefinition baseSeedDefinition;
        private CocaPlant baseCocaPlantPrefab;
        private PlantHarvestable baseHarvestable;
        private FunctionalSeed baseFunctionalSeedPrefab;
        private Equippable_Seed baseEquippableSeedPrefab;
        private AvatarEquippable baseAvatarEquippablePrefab;
        private StoredItem baseStoredItem;

        private QualityItemDefinition baseCocaLeafDefinition;
        private QualityItemDefinition baseCocaineBaseDefinition;

        // Material names in the coca prefabs. Prefixes, so a "_0"-style suffix still matches.
        public const string LeafMaterial = "coca leaf mat";
        public const string StemMaterial = "coca stem mat";
        private const string CocaineBaseMaterial = "cocaine base mat";

        // Source materials, read once from the vanilla prefabs. Null when not found — the
        // items then keep their vanilla look instead of failing.
        private Material leafMaterialSource;
        private Material stemMaterialSource;
        private Material cocaineBaseMaterialSource;

        // Greyscale copy of the leaf's green texture, built on first use and kept for the
        // session (shared by every mix's leaf material). See MaterialUtils.CreateGreyscaleCopy.
        private Texture2D greyLeafTexture;
        private bool greyLeafTextureTried;

        // Custom leaf ID → its tinted leaf/stem materials. Read by the cauldron task patch,
        // whose leaves come from Cauldron.CocaLeafPrefab rather than the leaf definition.
        public static readonly Dictionary<string, (Material leaf, Material stem)> CustomLeafMaterials
            = new Dictionary<string, (Material leaf, Material stem)>();

        // Every material made for the current save, destroyed with the clones.
        private readonly List<Material> mixMaterials = new List<Material>();

        // Custom leaf ID → recoloured clone of Cauldron.CocaLeafPrefab, built on first use.
        // The cauldron spawns its own leaf prefab instead of the leaf definition's (which has
        // no StationItem at all), so this is the only way to colour cauldron leaves.
        private readonly Dictionary<string, StationItem> cauldronLeafPrefabs = new Dictionary<string, StationItem>();

        public CocaFactory(SeedDefinition baseSeed, QualityItemDefinition baseCocaLeaf, QualityItemDefinition baseCocaineBase)
        {
            baseSeedDefinition = baseSeed;
            baseCocaLeafDefinition = baseCocaLeaf;
            baseCocaineBaseDefinition = baseCocaineBase;

#if IL2CPP
            baseCocaPlantPrefab = baseSeed.PlantPrefab.TryCast<CocaPlant>();
#elif MONO
          baseCocaPlantPrefab = (CocaPlant)baseSeed.PlantPrefab;
#endif
            if (baseCocaPlantPrefab == null)
                Utility.Error("CocaFactory: Failed to cast PlantPrefab to CocaPlant.");

            baseHarvestable = baseCocaPlantPrefab?.Harvestable;
            baseFunctionalSeedPrefab = baseSeed.FunctionSeedPrefab;
            baseStoredItem = baseSeed.StoredItem;

#if IL2CPP
            baseEquippableSeedPrefab = baseSeed.Equippable.TryCast<Equippable_Seed>();
#elif MONO
    baseEquippableSeedPrefab = (Equippable_Seed)baseSeed.Equippable;
#endif
            if (baseEquippableSeedPrefab == null)
                Utility.Error("CocaFactory: Failed to cast Equippable to Equippable_Seed.");

            baseAvatarEquippablePrefab = baseEquippableSeedPrefab?.AvatarEquippable;

            GameObject go = new GameObject($"{baseSeedDefinition.ID}_CustomCocaSeeds");
            go.SetActive(false);
            GameObject.DontDestroyOnLoad(go);
            rootGameObject = go.transform;

            ResolveMaterialSources();
        }

        private void ResolveMaterialSources()
        {
            GameObject leafStored = baseCocaLeafDefinition?.StoredItem?.gameObject;
            GameObject baseStored = baseCocaineBaseDefinition?.StoredItem?.gameObject;

            leafMaterialSource = MaterialUtils.FindMaterial(leafStored, LeafMaterial);
            stemMaterialSource = MaterialUtils.FindMaterial(leafStored, StemMaterial);
            cocaineBaseMaterialSource = MaterialUtils.FindMaterial(baseStored, CocaineBaseMaterial);

            if (leafMaterialSource == null || stemMaterialSource == null || cocaineBaseMaterialSource == null)
                Utility.Error($"CocaFactory: material sources leaf={leafMaterialSource != null}, stem={stemMaterialSource != null}, base={cocaineBaseMaterialSource != null} — missing ones keep the vanilla look.");
        }

        public void DeleteChildren()
        {
            rootGameObject.DeleteChildren(true, false);
            CustomLeafIdToBaseId.Clear();
            CustomBaseIdToMixId.Clear();
            CustomLeafMaterials.Clear();
            cauldronLeafPrefabs.Clear();   // the clones themselves died with rootGameObject's children
            foreach (Material m in mixMaterials)
            {
                if (m != null) UnityEngine.Object.Destroy(m);
            }
            mixMaterials.Clear();
        }

        /// <summary>
        /// A recoloured copy of the cauldron's own leaf prefab for this custom leaf, or null
        /// when the leaf isn't custom (or has no materials) — callers then keep the vanilla
        /// prefab. Cached per leaf; cleared with the factory root between saves.
        /// </summary>
        public StationItem GetCauldronLeafPrefab(string leafId, StationItem vanillaPrefab)
        {
            if (vanillaPrefab == null || string.IsNullOrEmpty(leafId)) return null;
            if (!CustomLeafMaterials.TryGetValue(leafId, out var mats)) return null;

            if (cauldronLeafPrefabs.TryGetValue(leafId, out StationItem cached) && cached != null)
                return cached;

            StationItem clone = PrefabCloneUtils.CloneWithMaterials(vanillaPrefab, rootGameObject, $"{leafId}_CauldronLeaf",
                (LeafMaterial, mats.leaf), (StemMaterial, mats.stem));
            cauldronLeafPrefabs[leafId] = clone;
            return clone;
        }

        private Texture2D GetGreyLeafTexture()
        {
            if (greyLeafTextureTried) return greyLeafTexture;
            greyLeafTextureTried = true;

            Texture source = null;
            if (leafMaterialSource != null)
            {
                if (leafMaterialSource.HasProperty("_BaseMap")) source = leafMaterialSource.GetTexture("_BaseMap");
                if (source == null && leafMaterialSource.HasProperty("_MainTex")) source = leafMaterialSource.GetTexture("_MainTex");
            }

            greyLeafTexture = MaterialUtils.CreateGreyscaleCopy(source, "Coca leaf tex (grey)");
            // Session-lived, but between saves no material references it — keep
            // Resources.UnloadUnusedAssets from collecting it. (DontDestroyOnLoad is for
            // GameObjects only.)
            if (greyLeafTexture != null) greyLeafTexture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return greyLeafTexture;
        }

        private Material CreateMixMaterial(Material source, Color color, string suffix)
        {
            Material mat = MaterialUtils.CreateTinted(source, color, suffix);
            if (mat != null) mixMaterials.Add(mat);
            return mat;
        }

        public SeedDefinition CreateCocaSeedDefinition(ProductDefinition cocaineDef)
        {
            if (baseSeedDefinition == null) throw new InvalidOperationException("Base seed definition not initialized.");

            // Leaf, base, and seed icons all derive from the same mix's appearance — resolve once.
            CocaineAppearanceSettings appearance = ResolveCocaAppearance(cocaineDef);

            // Step 1: Clone cocaine base � Object.Instantiate works for ScriptableObjects under IL2CPP
            QualityItemDefinition customBase = CloneCustomCocaineBase(cocaineDef, appearance);

            // Step 2: Clone coca leaf, link to base
            QualityItemDefinition customLeaf = CloneCustomCocaLeaf(customBase, cocaineDef, appearance);

            // Step 3: Clone plant, wire harvestable product to custom leaf
            CocaPlant newPlant = CloneCocaPlant(customLeaf);

            // Step 4: Clone seed definition ScriptableObject
            SeedDefinition newSeed = UnityEngine.Object.Instantiate(baseSeedDefinition);
            newSeed.ID = $"{cocaineDef.ID}_customcocaseed";
            newSeed.name = newSeed.ID;
            newSeed.Name = $"{cocaineDef.name} Coca Seed";
            newSeed.Description = $"A custom coca seed that produces {cocaineDef.name}.";
            newSeed.Icon = baseSeedDefinition.Icon;

            // The appearance was resolved at the top of this method but never reached the
            // vial label, so coca labels rendered transparent black. Register before the
            // functional seed is cloned, since that is what attaches SeedVialLabel.
            SeedVisualsManager.cocaAppearanceMap[newSeed.ID] = appearance;

            newSeed.PlantPrefab = newPlant;
            newSeed.PlantPrefab.SeedDefinition = newSeed;
            newSeed.FunctionSeedPrefab = CloneFunctionalSeedPrefab(newSeed.ID);
            newSeed.FunctionSeedPrefab.name = $"{cocaineDef.ID}CocaSeed_Functional";
            newSeed.Equippable = CloneEquippableSeedPrefab(newSeed);
            newSeed.StoredItem = CloneStoredItem(newSeed.ID);

            AssignCocaIcon(newSeed, appearance);

            // Register intermediates in the Registry so patches can resolve them by ID
            Singleton<Registry>.Instance.AddToRegistry(customLeaf);
            Singleton<Registry>.Instance.AddToRegistry(customBase);

            return newSeed;
        }

        /// <summary>
        /// Resolves the cocaine mix's appearance settings once, shared by the seed, leaf, and
        /// base icons (they all derive from the same mix). Falls back to
        /// CocaineDefinition.GetAppearanceSettings(Properties) if uninitialized.
        /// </summary>
        private CocaineAppearanceSettings ResolveCocaAppearance(ProductDefinition cocaineDef)
        {
#if IL2CPP
            CocaineDefinition cocaDef = cocaineDef.TryCast<CocaineDefinition>();
#elif MONO
            CocaineDefinition cocaDef = cocaineDef as CocaineDefinition;
#endif
            if (cocaDef == null)
            {
                Utility.Error($"CocaFactory: '{cocaineDef.ID}' is not a CocaineDefinition — no appearance available.");
                return null;
            }

            CocaineAppearanceSettings appearance = cocaDef.AppearanceSettings;
            if (appearance == null || appearance.IsUnintialized())
                appearance = CocaineDefinition.GetAppearanceSettings(cocaDef.Properties);

            if (appearance == null)
                Utility.Error($"CocaFactory: No appearance settings for '{cocaineDef.ID}'.");

            return appearance;
        }

        /// <summary>
        /// Generates a per-mix coloured icon from the cocaine mix's appearance settings,
        /// rotated 45 degrees to set coca seeds apart from weed seeds. Mirrors the icon
        /// step in SeedFactory.CreateSeedDefinition. Falls back to the base vial sprite
        /// (and ultimately the base seed's own icon) if generation fails.
        /// </summary>
        private void AssignCocaIcon(SeedDefinition newSeed, CocaineAppearanceSettings appearance)
        {
            if (SeedVisualsManager.baseSeedSprite == null || appearance == null) return;

            try
            {
                (Color top, Color bottom) = SeedVisualsManager.BoostContrastIfSimilar(appearance.MainColor, appearance.SecondaryColor);
                Sprite newIcon = SeedVisualsManager.GenerateIconWithKeyColorFill(
                    SeedVisualsManager.baseCocaSeedSprite, top, bottom);
                newIcon.name = newSeed.name + "_icon";
                SeedVisualsManager.seedIcons[newSeed.ID] = newIcon;
                newSeed.Icon = newIcon;
            }
            catch (Exception e)
            {
                newSeed.Icon = SeedVisualsManager.baseSeedSprite;
                Utility.PrintException(e);
            }
        }

        /// <summary>
        /// Generates a per-mix coloured icon for a coca intermediate item (leaf or cocaine
        /// base) via key-color fill on its dedicated base sprite. Mirrors AssignCocaIcon's
        /// shape but generic over QualityItemDefinition since leaf/base share it, only the
        /// base sprite differs.
        /// </summary>
        private void AssignCocaIntermediateIcon(QualityItemDefinition clone, Sprite baseIcon, CocaineAppearanceSettings appearance)
        {
            if (baseIcon == null || appearance == null) return;

            try
            {
                (Color top, Color bottom) = SeedVisualsManager.BoostContrastIfSimilar(appearance.MainColor, appearance.SecondaryColor);
                Sprite newIcon = SeedVisualsManager.GenerateIconWithKeyColorFill(
                    baseIcon, top, bottom);
                if (newIcon == null) return;

                newIcon.name = clone.name + "_icon";
                SeedVisualsManager.seedIcons[clone.ID] = newIcon;
                clone.Icon = newIcon;
            }
            catch (Exception e)
            {
                clone.Icon = baseIcon;
                Utility.PrintException(e);
            }
        }

        private void GrowLabel(Transform root, string seedDefId)
        {
            Transform labelTransform = null;
            var items = root.GetComponentsInChildren<Transform>();
            foreach (var item in items)
            {
                //Utility.Log(item.name);
                if (item.name == "Label")
                {
                    labelTransform = item.transform;
                }
            }
            if (labelTransform != null)
            {
                labelTransform.localScale = new Vector3(1.05f, 1.05f, 2);
                labelTransform.position = new Vector3(0, -0.05f, 0);
                if (SeedVisualsManager.customMat == null)
                {
                    SeedVisualsManager.LoadSeedMaterial();
                }

                if (SeedVisualsManager.customMat != null)
                {
                    var rend = labelTransform.GetComponent<Renderer>();
                    // Create an instance of the material instead of using shared
                    rend.material = SeedVisualsManager.customMat;
                    labelTransform.gameObject.AddComponent<SeedVialLabel>();
                    labelTransform.name = labelTransform.name + ":" + seedDefId;
                }
                else
                {
                    Utility.Log("MATERIAL NOT LOADED!!!");
                }
            }
        }

        /// <summary>
        /// Clones baseCocaineBaseDefinition and patches its StationItem's CookableModule.Product
        /// to point at cocaineDef. This makes the LabOven output the right mix with zero oven patching.
        /// Also registers this base's ID in CustomBaseIdToMixId for CauldronPatches.
        /// </summary>
        private QualityItemDefinition CloneCustomCocaineBase(ProductDefinition cocaineDef, CocaineAppearanceSettings appearance)
        {
            QualityItemDefinition clone = UnityEngine.Object.Instantiate(baseCocaineBaseDefinition);
            clone.ID = $"{cocaineDef.ID}_customcocainebase";
            clone.name = clone.ID;
            clone.Name = $"{cocaineDef.name} Base";

            // Clone the StationItem so CookableModule.Product can be set per-mix
            // without affecting the vanilla cocainebase used by other cauldrons
            if (baseCocaineBaseDefinition.StationItem != null)
            {
                StationItem clonedStationItem = UnityEngine.Object.Instantiate(
         baseCocaineBaseDefinition.StationItem, rootGameObject);
                clonedStationItem.name = $"{cocaineDef.ID}_CocaineBaseStationItem";

                CookableModule cookable = clonedStationItem.GetModule<CookableModule>();
                if (cookable != null)
                {
                    cookable.Product = cocaineDef;
                }
                else
                {
                    Utility.Error($"CocaFactory: No CookableModule on StationItem for {cocaineDef.ID}. LabOven will output vanilla product.");
                }
                clone.StationItem = clonedStationItem;
            }
            else
            {
                Utility.Error("CocaFactory: baseCocaineBaseDefinition.StationItem is null.");
            }

            AssignCocaIntermediateIcon(clone, SeedVisualsManager.baseCocaBaseSprite, appearance);
            ApplyCocaineBaseVisuals(clone, appearance);

            // Register for CauldronPatches: base ID ? target mix ID
            CustomBaseIdToMixId[clone.ID] = cocaineDef.ID;
            return clone;
        }

        /// <summary>
        /// Clones baseCocaLeafDefinition. The StationItem is shared (not cloned) because
        /// CookableModule on the leaf drives Cauldron cook time, not output � output is
        /// intercepted by CauldronPatches via CustomLeafIdToBaseId.
        /// </summary>
        private QualityItemDefinition CloneCustomCocaLeaf(QualityItemDefinition customBase, ProductDefinition cocaineDef, CocaineAppearanceSettings appearance)
        {
            QualityItemDefinition clone = UnityEngine.Object.Instantiate(baseCocaLeafDefinition);
            clone.ID = $"{cocaineDef.ID}_customcocaleaf";
            clone.name = clone.ID;
            clone.Name = $"Coca Leaf ({cocaineDef.name})";
            // StationItem shared � controls Cauldron cook time; output overridden in patch.
            // ApplyCocaLeafVisuals replaces it with a recoloured clone, which keeps the same
            // CookableModule values.
            clone.StationItem = baseCocaLeafDefinition.StationItem;

            AssignCocaIntermediateIcon(clone, SeedVisualsManager.baseCocaLeafSprite, appearance);
            ApplyCocaLeafVisuals(clone, appearance);

            // Register for CauldronPatches: leaf ID ? base ID
            CustomLeafIdToBaseId[clone.ID] = customBase.ID;
            return clone;
        }

        /// <summary>
        /// Gives the custom leaf its own stored/equippable/station prefabs with leaf and stem
        /// both in the mix colour. The drying rack draws from the stored prefab, so it's
        /// covered too. Cauldron leaves are not: see CauldronLeafPrefabSwap.
        /// </summary>
        private void ApplyCocaLeafVisuals(QualityItemDefinition clone, CocaineAppearanceSettings appearance)
        {
            if (appearance == null || leafMaterialSource == null || stemMaterialSource == null) return;

            try
            {
                // Mix colours are often pastel (bighaze is pale pink), which on a leaf reads as
                // washed-out white rather than as a colour — raise the saturation for leaves.
                Color leafColor = SeedVisualsManager.BoostSaturation(appearance.MainColor);
                Material leafMat = CreateMixMaterial(leafMaterialSource, leafColor, clone.ID);
                Material stemMat = CreateMixMaterial(stemMaterialSource, leafColor, clone.ID);

                // The leaf texture is green, and _BaseColor multiplies over it: a red mix came
                // out muddy olive. Swap in a greyscale copy so the mix colour shows as-is.
                MaterialUtils.SetBaseTexture(leafMat, GetGreyLeafTexture());
                CustomLeafMaterials[clone.ID] = (leafMat, stemMat);

                var swaps = new[] { (LeafMaterial, leafMat), (StemMaterial, stemMat) };
                clone.StoredItem = PrefabCloneUtils.CloneWithMaterials(baseCocaLeafDefinition.StoredItem, rootGameObject, $"{clone.ID}_Stored", swaps);
                clone.StationItem = PrefabCloneUtils.CloneWithMaterials(baseCocaLeafDefinition.StationItem, rootGameObject, $"{clone.ID}_StationItem", swaps);
                clone.Equippable = PrefabCloneUtils.CloneEquippable(baseCocaLeafDefinition.Equippable, rootGameObject, clone.ID, swaps);
            }
            catch (Exception e)
            {
                Utility.PrintException(e, $"CocaFactory.ApplyCocaLeafVisuals('{clone.ID}')");
            }
        }

        /// <summary>
        /// Cocaine base in the mix's MainColor — the colour the finished cocaine gets. The
        /// station item is already a per-mix clone (for CookableModule.Product), so it is
        /// recoloured in place; stored and equippable prefabs are cloned here.
        /// </summary>
        private void ApplyCocaineBaseVisuals(QualityItemDefinition clone, CocaineAppearanceSettings appearance)
        {
            if (appearance == null || cocaineBaseMaterialSource == null) return;

            try
            {
                Material baseMat = CreateMixMaterial(cocaineBaseMaterialSource, appearance.MainColor, clone.ID);
                var swap = (CocaineBaseMaterial, baseMat);

                if (clone.StationItem != null)
                    PrefabCloneUtils.ApplySwaps(clone.StationItem.gameObject, clone.StationItem.name, swap);
                clone.StoredItem = PrefabCloneUtils.CloneWithMaterials(baseCocaineBaseDefinition.StoredItem, rootGameObject, $"{clone.ID}_Stored", swap);
                clone.Equippable = PrefabCloneUtils.CloneEquippable(baseCocaineBaseDefinition.Equippable, rootGameObject, clone.ID, swap);
            }
            catch (Exception e)
            {
                Utility.PrintException(e, $"CocaFactory.ApplyCocaineBaseVisuals('{clone.ID}')");
            }
        }

        private CocaPlant CloneCocaPlant(QualityItemDefinition customLeaf)
        {
            CocaPlant newPlant = UnityEngine.Object.Instantiate(baseCocaPlantPrefab, rootGameObject);
            newPlant.gameObject.name = $"{customLeaf.ID}_CocaPlant";

            PlantHarvestable newHarvestable = UnityEngine.Object.Instantiate(baseHarvestable, rootGameObject);
            newHarvestable.gameObject.name = $"{customLeaf.ID}_Harvestable";
            newHarvestable.Product = customLeaf;
            newPlant.Harvestable = newHarvestable;

            foreach (PlantHarvestable pH in newPlant.GetComponentsInChildren<PlantHarvestable>())
                pH.Product = customLeaf;

            // The pickable leaves on the plant match the item they turn into. Only the
            // harvestables: the plant body stays vanilla green.
            if (CustomLeafMaterials.TryGetValue(customLeaf.ID, out var mats))
            {
                var swaps = new[] { (LeafMaterial, mats.leaf), (StemMaterial, mats.stem) };
                PrefabCloneUtils.ApplySwaps(newHarvestable.gameObject, newHarvestable.name, swaps);
                foreach (PlantHarvestable pH in newPlant.GetComponentsInChildren<PlantHarvestable>(true))
                    PrefabCloneUtils.ApplySwaps(pH.gameObject, $"{newPlant.name}/{pH.name}", swaps);
            }

            return newPlant;
        }

        private FunctionalSeed CloneFunctionalSeedPrefab(string seedDefId)
        {
            if (baseFunctionalSeedPrefab == null) throw new InvalidOperationException("Base functional seed prefab not initialized.");
            FunctionalSeed newSeed = UnityEngine.Object.Instantiate(baseFunctionalSeedPrefab, rootGameObject);
            newSeed.gameObject.name = $"{seedDefId}_Functional";
            GrowLabel(newSeed.transform, seedDefId);
            return newSeed;
        }

        private Equippable_Seed CloneEquippableSeedPrefab(SeedDefinition newDef)
        {
            if (baseEquippableSeedPrefab == null) throw new InvalidOperationException("Base equippable seed prefab not initialized.");
            Equippable_Seed newEquipSeed = UnityEngine.Object.Instantiate(baseEquippableSeedPrefab, rootGameObject);
            GrowLabel(newEquipSeed.transform, newDef.ID);
            newEquipSeed.gameObject.name = $"{newDef.ID}_Equippable";
            newEquipSeed.gameObject.layer = baseEquippableSeedPrefab.gameObject.layer;
            newEquipSeed.Seed = newDef;
            newEquipSeed.AvatarEquippable = CloneAvatarEquippablePrefab(newDef.ID);
            newEquipSeed.AvatarEquippable.name = $"{newDef.ID}_AvatarEquippable";
            return newEquipSeed;
        }

        private AvatarEquippable CloneAvatarEquippablePrefab(string newDefId)
        {
            if (baseAvatarEquippablePrefab == null) throw new InvalidOperationException("Base avatar equippable prefab not initialized.");
            AvatarEquippable newAvatarEquip = UnityEngine.Object.Instantiate(baseAvatarEquippablePrefab, rootGameObject);
            GrowLabel(newAvatarEquip.transform, newDefId);
            newAvatarEquip.gameObject.name = $"{newDefId}_AvatarEquippable";
            AvatarEquippableSync.Register(AvatarEquippableSync.KeyPrefix + newDefId, newAvatarEquip);
            return newAvatarEquip;
        }

        private StoredItem CloneStoredItem(string newDefId)
        {
            if (baseStoredItem == null) throw new InvalidOperationException("Base stored item not initialized.");
            StoredItem newStoredItem = UnityEngine.Object.Instantiate(baseStoredItem, rootGameObject);
            GrowLabel(newStoredItem.transform, newDefId);
            newStoredItem.gameObject.name = $"{newDefId}_StoredItem";
            return newStoredItem;
        }

        /// <summary>
        /// Whitelists a custom leaf on every cauldron, present and future.
        ///
        /// The whitelist is one shared list that ItemSlot_AddFilter_Patch hands to each
        /// cauldron ingredient filter as it is built, so registering the id here is all
        /// that is needed - there is no scene to walk.
        ///
        /// The previous FindObjectsOfType walk was dropped along with the Awake postfix:
        /// reading Cauldron.IngredientSlots access-violates on a ghost (placement
        /// preview), so the walk would crash if one existed while a mix was synthesized.
        ///
        /// Call this after the leaf has been registered in the Registry.
        /// </summary>
        public static void AddLeafToCauldrons(QualityItemDefinition customLeaf)
        {
            if (customLeaf == null)
            {
                Utility.Error("CocaFactory.AddLeafToCauldrons: customLeaf is null.");
                return;
            }

            Patches.CauldronIngredientFilter.Register(customLeaf.ID);
        }
    }
}
