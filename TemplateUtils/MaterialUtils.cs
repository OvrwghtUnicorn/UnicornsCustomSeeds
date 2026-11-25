using UnityEngine;

namespace UnicornsCustomSeeds.TemplateUtils
{
    /// <summary>
    /// Material-slot swaps for prefab clones. Game materials are shared across unrelated items
    /// ("pill red mat" is also on Addy and Paracetamol), so these only ever replace slots on a
    /// clone's renderers and never edit a material asset.
    /// </summary>
    public static class MaterialUtils
    {
        /// <summary>First material under root whose name starts with namePrefix, or null.</summary>
        public static Material FindMaterial(GameObject root, string namePrefix)
        {
            if (root == null) return null;

            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] != null && mats[i].name.StartsWith(namePrefix))
                        return mats[i];
                }
            }
            return null;
        }

        /// <summary>
        /// Replaces every material slot under root whose name starts with namePrefix. Run it on
        /// clones only. Returns how many slots changed.
        /// </summary>
        public static int ReplaceSlots(GameObject root, string namePrefix, Material replacement)
        {
            if (root == null || replacement == null) return 0;

            int changed = 0;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                // sharedMaterials returns a copy: edits only apply once the whole array is
                // assigned back.
                var mats = r.sharedMaterials;
                bool rendererChanged = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] != null && mats[i].name.StartsWith(namePrefix))
                    {
                        mats[i] = replacement;
                        rendererChanged = true;
                        changed++;
                    }
                }
                if (rendererChanged) r.sharedMaterials = mats;
            }
            return changed;
        }

        /// <summary>
        /// A greyscale copy of a texture, brightened so its average is near white. Used where
        /// a material's texture is itself coloured (the green coca leaf): _BaseColor multiplies
        /// over the texture, so a red tint on a green texture comes out muddy olive. On the
        /// grey copy the tint shows as-is and the texture still contributes its light/dark
        /// detail. Works on non-readable textures by copying through a RenderTexture first.
        /// Returns null on failure — callers keep the original texture.
        /// </summary>
        public static Texture2D CreateGreyscaleCopy(Texture source, string name)
        {
            if (source == null) return null;

            RenderTexture previous = RenderTexture.active;
            RenderTexture rt = null;
            try
            {
                int w = source.width, h = source.height;
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;

                Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, true);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);

                // Plain arithmetic only: this touches every pixel, and Mathf/Color helpers
                // each cross the IL2CPP interop boundary (see SeedVisualsManager's hot path).
                Color[] pixels = tex.GetPixels();
                float[] lum = new float[pixels.Length];
                double sum = 0;
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color p = pixels[i];
                    float l = 0.299f * p.r + 0.587f * p.g + 0.114f * p.b;
                    lum[i] = l;
                    sum += l;
                }

                // Lift the average to ~0.9 so the tint isn't darkened by the source texture's
                // own brightness (a mid-green texture would otherwise halve every colour).
                float mean = pixels.Length > 0 ? (float)(sum / pixels.Length) : 1f;
                float scale = mean > 0.01f ? 0.9f / mean : 1f;
                for (int i = 0; i < pixels.Length; i++)
                {
                    float g = lum[i] * scale;
                    if (g > 1f) g = 1f;
                    pixels[i] = new Color(g, g, g, pixels[i].a);
                }

                tex.SetPixels(pixels);
                tex.Apply(true);
                tex.name = name;
                return tex;
            }
            catch (System.Exception e)
            {
                Utility.PrintException(e, $"MaterialUtils.CreateGreyscaleCopy('{source.name}')");
                return null;
            }
            finally
            {
                RenderTexture.active = previous;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
            }
        }

        /// <summary>Sets the albedo texture on every property URP/Lit or a legacy shader reads.</summary>
        public static void SetBaseTexture(Material mat, Texture tex)
        {
            if (mat == null || tex == null) return;
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
        }

        /// <summary>
        /// A copy of source with its colour changed. Keeps the game's own shader, so lighting
        /// and smoothness match the original. The name keeps source's name as a prefix so
        /// ReplaceSlots/FindMaterial still match it on clones made from clones.
        /// </summary>
        public static Material CreateTinted(Material source, Color color, string nameSuffix)
        {
            if (source == null) return null;

            Material mat = new Material(source);
            mat.name = $"{source.name} [{nameSuffix}]";

            // Set every colour property the shader has, not just the first. URP/Lit (what the
            // game's pseudo materials use) exposes both, but only _BaseColor is rendered —
            // setting _Color alone left the clones looking vanilla.
            bool set = false;
            if (mat.HasProperty("_BaseColor")) { mat.SetColor("_BaseColor", color); set = true; }
            if (mat.HasProperty("_Color")) { mat.SetColor("_Color", color); set = true; }
            if (!set)
                Utility.Error($"MaterialUtils: '{source.name}' has no _BaseColor or _Color — '{nameSuffix}' left uncoloured.");
            return mat;
        }
    }
}
