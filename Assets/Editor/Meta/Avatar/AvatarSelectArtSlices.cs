using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// Derives the selector UI sprites from the supplied Avatar Select art.
    ///
    /// The source sheets in "Resources/Textures/Avatar Select/Mobile" are full artboards:
    /// every shape (card frame, pill, icon) sits in the middle of a large transparent square.
    /// UGUI cannot crop a sprite rect from a single-sprite texture, so this tool crops the
    /// opaque bounding box into small PNGs once and configures them as sprites (with 9-slice
    /// borders where the shape must stretch). No new visual art is introduced: every output
    /// pixel comes from the supplied sheets.
    ///
    /// Menu: Tools ▸ Meta ▸ Avatar ▸ Generate Avatar Select Art Slices
    /// </summary>
    public static class AvatarSelectArtSlices
    {
        public const string GeneratedFolder = "Assets/Resources/Textures/Avatar Select/Generated";
        const string MobileFolder = "Assets/Resources/Textures/Avatar Select/Mobile";

        sealed class SliceSpec
        {
            public string Output;
            public string Source;
            public Vector4 Border;
            public bool AutoCrop = true;
            // Explicit crop in top-left PNG coordinates. Only used when AutoCrop == false.
            public RectInt CropTopLeft;

            public SliceSpec(string output, string source, float border = 0f)
            {
                Output = output;
                Source = source;
                Border = new Vector4(border, border, border, border);
            }
        }

        static readonly SliceSpec[] Slices =
        {
            new SliceSpec("CardFrame", "card 1.png", 24f),
            new SliceSpec("CardFrameSelected", "card 2.png", 30f),
            new SliceSpec("NamePill", "small lable.png", 10f),
            new SliceSpec("TitlePill", "choose your avatar 1.png"),
            new SliceSpec("LogoPill", "logo.png"),
            new SliceSpec("ButtonPrimary", "choose.png"),
            new SliceSpec("ButtonSecondary", "button.png"),
            new SliceSpec("CircleButton", "big button.png"),
            new SliceSpec("ArrowLeft", "arrow 1.png"),
            new SliceSpec("ArrowRight", "arrow 2.png"),
            new SliceSpec("BackArrow", "arrow 3.png"),
            new SliceSpec("Check", "tik.png"),
            new SliceSpec("Gear", "Settings.png"),
            new SliceSpec("Profile", "User Rounded.png"),
            new SliceSpec("AvatarFallback", "card4.png")
            {
                AutoCrop = false,
                // Clean portrait interior of the sample card: full face and hoodie collar,
                // strictly inside the glowing card frame and above the baked name band.
                CropTopLeft = new RectInt(76, 64, 76, 96)
            }
        };

        [MenuItem("Tools/Meta/Avatar/Generate Avatar Select Art Slices", false, 24)]
        public static void GenerateMenu()
        {
            EnsureGenerated(force: true);
            EditorUtility.DisplayDialog("Avatar Select Art",
                "Generated sprites in " + GeneratedFolder + ".", "OK");
        }

        /// <summary>Creates any missing derived sprites. Safe to call from Build/Repair.</summary>
        public static void EnsureGenerated(bool force = false)
        {
            EnsureFolder(GeneratedFolder);

            bool wroteAny = false;
            foreach (SliceSpec spec in Slices)
            {
                string outputPath = GeneratedFolder + "/" + spec.Output + ".png";
                if (!force && File.Exists(outputPath))
                    continue;

                if (!WriteSlice(spec, outputPath))
                    continue;

                AssetDatabase.ImportAsset(outputPath, ImportAssetOptions.ForceUpdate);
                ConfigureImporter(outputPath, spec.Border);
                wroteAny = true;
            }

            if (wroteAny)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
                Debug.Log("[AvatarSelectArtSlices] Derived selector sprites are ready in " + GeneratedFolder +
                          " (" + Slices.Length + " slices).");
            }
        }

        public static Sprite Load(string name)
        {
            return AssetDatabase.LoadAssetAtPath<Sprite>(GeneratedFolder + "/" + name + ".png");
        }

        static bool WriteSlice(SliceSpec spec, string outputPath)
        {
            string sourcePath = MobileFolder + "/" + spec.Source;
            if (!File.Exists(sourcePath))
            {
                Debug.LogWarning("[AvatarSelectArtSlices] Missing source art: " + sourcePath);
                return false;
            }

            Texture2D source = null;
            Texture2D cropped = null;
            try
            {
                source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!source.LoadImage(File.ReadAllBytes(sourcePath)))
                {
                    Debug.LogWarning("[AvatarSelectArtSlices] Could not decode " + sourcePath);
                    return false;
                }

                RectInt crop;
                if (spec.AutoCrop)
                {
                    crop = AlphaBounds(source);
                    if (crop.width <= 0 || crop.height <= 0)
                    {
                        Debug.LogWarning("[AvatarSelectArtSlices] Fully transparent source: " + sourcePath);
                        return false;
                    }
                }
                else
                {
                    RectInt topLeft = spec.CropTopLeft;
                    int y = source.height - (topLeft.y + topLeft.height);
                    crop = new RectInt(topLeft.x, y, topLeft.width, topLeft.height);
                    crop = Clamp(crop, source.width, source.height);
                    if (crop.width <= 0 || crop.height <= 0)
                    {
                        Debug.LogWarning("[AvatarSelectArtSlices] Invalid crop for " + sourcePath);
                        return false;
                    }
                }

                cropped = new Texture2D(crop.width, crop.height, TextureFormat.RGBA32, false);
                cropped.SetPixels(source.GetPixels(crop.x, crop.y, crop.width, crop.height));
                cropped.Apply();

                File.WriteAllBytes(outputPath, cropped.EncodeToPNG());
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarSelectArtSlices] Could not derive '" + spec.Output + "': " + ex.Message);
                return false;
            }
            finally
            {
                if (cropped != null) UnityEngine.Object.DestroyImmediate(cropped);
                if (source != null) UnityEngine.Object.DestroyImmediate(source);
            }
        }

        static RectInt AlphaBounds(Texture2D texture)
        {
            Color32[] pixels = texture.GetPixels32();
            int width = texture.width;
            int height = texture.height;
            int minX = width;
            int minY = height;
            int maxX = -1;
            int maxY = -1;

            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    if (pixels[row + x].a <= 6) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            if (maxX < minX || maxY < minY) return new RectInt(0, 0, 0, 0);
            return new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        static RectInt Clamp(RectInt rect, int width, int height)
        {
            int xMin = Mathf.Clamp(rect.xMin, 0, width);
            int yMin = Mathf.Clamp(rect.yMin, 0, height);
            int xMax = Mathf.Clamp(rect.xMax, xMin, width);
            int yMax = Mathf.Clamp(rect.yMax, yMin, height);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        static void ConfigureImporter(string path, Vector4 border)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null) return;

            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spriteBorder = border;
            importer.spritePixelsPerUnit = 100f;
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.maxTextureSize = 2048;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.SaveAndReimport();
        }

        static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            Directory.CreateDirectory(folder);
        }
    }
}
