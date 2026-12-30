using System.IO;
using UnityEditor;
using UnityEngine;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// Procedural sprites for the carousel position strip between the selector arrows:
    ///   - CarouselPositionTrack: soft translucent pale-blue/white glass pill,
    ///   - CarouselPositionFill: deeper-blue -> lighter-blue horizontal gradient pill.
    /// Both are 9-sliced (border = pill radius) so the rounded caps stay round at any
    /// slider value / width while the center stretches across the strip.
    /// </summary>
    public static class AvatarSelectorProgressArt
    {
        public const string GeneratedFolder = "Assets/Resources/Textures/Avatar Select/Generated";
        public const string TrackFileName = "CarouselPositionTrack.png";
        public const string FillFileName = "CarouselPositionFill.png";

        // Pixel sizes match the 1:1 Full HD UI sizes (strip 720x16, fill inset 1px -> 14 high).
        const int TrackWidth = 64;
        const int TrackHeight = 16;
        const int TrackRadius = 8;
        const int FillWidth = 64;
        const int FillHeight = 14;
        const int FillRadius = 7;
        const float PixelsPerUnit = 100f;

        // Pale blue/white glass track palette (premultiplied by coverage in the PNG).
        static readonly Color TrackTop = new Color(0.95f, 0.985f, 1.00f);
        static readonly Color TrackBottom = new Color(0.62f, 0.81f, 1.00f);
        static readonly Color TrackRimTop = new Color(1.00f, 1.00f, 1.00f);
        static readonly Color TrackRimBottom = new Color(0.34f, 0.63f, 0.98f);

        // Blue fill horizontal gradient: deeper blue (left) -> lighter sky blue (right).
        // Deliberately blue (green channel well above red), never violet/purple.
        static readonly Color FillDeep = new Color(0.035f, 0.345f, 0.965f);
        static readonly Color FillLight = new Color(0.310f, 0.770f, 1.00f);

        public static Sprite TrackSprite(bool force = true)
        {
            EnsureGenerated(force);
            return LoadTrackSprite();
        }

        public static Sprite FillSprite(bool force = true)
        {
            EnsureGenerated(force);
            return LoadFillSprite();
        }

        public static Sprite LoadTrackSprite()
        {
            return AssetDatabase.LoadAssetAtPath<Sprite>(TrackAssetPath);
        }

        public static Sprite LoadFillSprite()
        {
            return AssetDatabase.LoadAssetAtPath<Sprite>(FillAssetPath);
        }

        public static string TrackAssetPath => GeneratedFolder + "/" + TrackFileName;
        public static string FillAssetPath => GeneratedFolder + "/" + FillFileName;

        public static void EnsureGenerated(bool force = true)
        {
            Directory.CreateDirectory(GeneratedFolder);

            WriteSprite(TrackAssetPath, BuildTrackTexture(), TrackRadius, force);
            WriteSprite(FillAssetPath, BuildFillTexture(), FillRadius, force);
        }

        static void WriteSprite(string assetPath, Texture2D texture, int border, bool force)
        {
            if (texture == null) return;
            try
            {
                string fullPath = Path.GetFullPath(assetPath);
                bool needsWrite = force || !File.Exists(fullPath);
                if (needsWrite)
                {
                    File.WriteAllBytes(fullPath, texture.EncodeToPNG());
                    AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
                }

                TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
                if (importer == null)
                {
                    AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
                    importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
                }
                if (importer != null)
                {
                    importer.textureType = TextureImporterType.Sprite;
                    importer.spriteImportMode = SpriteImportMode.Single;
                    importer.spriteBorder = new Vector4(border, border, border, border);
                    importer.spritePixelsPerUnit = PixelsPerUnit;
                    importer.mipmapEnabled = false;
                    importer.filterMode = FilterMode.Bilinear;
                    importer.wrapMode = TextureWrapMode.Clamp;
                    importer.alphaIsTransparency = true;
                    importer.textureCompression = TextureImporterCompression.Uncompressed;
                    importer.maxTextureSize = 128;
                    importer.isReadable = true;
                    importer.SaveAndReimport();
                }
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        static Texture2D BuildTrackTexture()
        {
            var texture = new Texture2D(TrackWidth, TrackHeight, TextureFormat.RGBA32, false);
            var pixels = new Color[TrackWidth * TrackHeight];
            for (int y = 0; y < TrackHeight; y++)
            {
                float ty = (y + 0.5f) / TrackHeight;
                for (int x = 0; x < TrackWidth; x++)
                {
                    float d = RoundedRectSignedDistance(x + 0.5f, y + 0.5f,
                        TrackWidth, TrackHeight, TrackRadius);
                    float coverage = Mathf.Clamp01(0.5f - d);

                    Color body = Color.Lerp(TrackBottom, TrackTop, ty);
                    float alpha = Mathf.Lerp(0.44f, 0.58f, ty);

                    // Soft 1px inner rim: brighter top highlight, deeper blue lower edge,
                    // keeping the glass strip readable on the bright scene backdrop.
                    float rim = Mathf.Clamp01(1f - Mathf.Abs(-d - 1.05f) / 1.15f);
                    Color rimColor = Color.Lerp(TrackRimBottom, TrackRimTop, ty);
                    body = Color.Lerp(body, rimColor, rim * 0.72f);
                    alpha = Mathf.Lerp(alpha, Mathf.Lerp(0.64f, 0.9f, ty), rim * 0.8f);

                    // Subtle glass sheen across the upper half.
                    float sheen = Mathf.Clamp01((ty - 0.52f) / 0.48f) * Mathf.Clamp01(coverage);
                    body = Color.Lerp(body, Color.white, sheen * 0.16f);
                    alpha = Mathf.Lerp(alpha, alpha + 0.06f, sheen);

                    pixels[y * TrackWidth + x] = new Color(body.r, body.g, body.b, alpha * coverage);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        static Texture2D BuildFillTexture()
        {
            var texture = new Texture2D(FillWidth, FillHeight, TextureFormat.RGBA32, false);
            var pixels = new Color[FillWidth * FillHeight];
            for (int y = 0; y < FillHeight; y++)
            {
                float ty = (y + 0.5f) / FillHeight;
                for (int x = 0; x < FillWidth; x++)
                {
                    float d = RoundedRectSignedDistance(x + 0.5f, y + 0.5f,
                        FillWidth, FillHeight, FillRadius);
                    float coverage = Mathf.Clamp01(0.5f - d);
                    float tx = (x + 0.5f) / FillWidth;

                    Color color = Color.Lerp(FillDeep, FillLight, tx);
                    // Modern glossy pill shading: faint highlight top, slightly deeper bottom.
                    float gloss = Mathf.Clamp01((ty - 0.42f) / 0.58f);
                    color = Color.Lerp(color, Color.white, gloss * 0.14f);
                    float shade = Mathf.Clamp01((0.34f - ty) / 0.34f);
                    color = Color.Lerp(color, new Color(FillDeep.r, FillDeep.g, FillDeep.b), shade * 0.10f);
                    // Inner top rim highlight.
                    float rim = Mathf.Clamp01(1f - Mathf.Abs(-d - 0.75f) / 0.85f);
                    color = Color.Lerp(color, Color.white, rim * Mathf.Lerp(0.08f, 0.30f, ty));

                    pixels[y * FillWidth + x] = new Color(color.r, color.g, color.b, coverage);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        static float RoundedRectSignedDistance(float px, float py, int width, int height, float radius)
        {
            float cx = width * 0.5f;
            float cy = height * 0.5f;
            float qx = Mathf.Abs(px - cx) - (cx - radius);
            float qy = Mathf.Abs(py - cy) - (cy - radius);
            float ax = Mathf.Max(qx, 0f);
            float ay = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ax * ax + ay * ay) + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;
        }
    }
}
