using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Network_A.Avatar
{
    /// <summary>
    /// Single runtime resolver for Avatar Selector UI art. Chooses the Desktop or Mobile
    /// texture folder once per platform (mobile/Android/iOS -> Mobile, desktop/Editor/
    /// Standalone -> Desktop) and never loads from the other platform folder.
    /// </summary>
    public static class AvatarSelectTextureTheme
    {
        private const string DesktopRoot = "Textures/Avatar Select/Desktop";
        private const string MobileRoot = "Textures/Avatar Select/Mobile";
        private const string ThemeSpritePrefix = "AvatarSelectTheme:";

        private enum PlatformSet { Desktop, Mobile }

        private sealed class ArtSpec
        {
            public readonly string Key;
            public readonly string DesktopFile;
            public readonly string MobileFile;
            public readonly bool CropToOpaqueBounds;
            public readonly bool PreferLandscape;

            public ArtSpec(string key, string desktopFile, string mobileFile, bool cropToOpaqueBounds, bool preferLandscape = false)
            {
                Key = key;
                DesktopFile = desktopFile;
                MobileFile = mobileFile;
                CropToOpaqueBounds = cropToOpaqueBounds;
                PreferLandscape = preferLandscape;
            }
        }

        private static readonly Dictionary<string, ArtSpec> SpecsByKey;
        private static readonly Dictionary<string, ArtSpec> SpecsBySpriteName;
        private static readonly Dictionary<string, Sprite> SpriteCache = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly HashSet<string> MissingWarnings = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, List<Texture2D>> LoadedFolder = new Dictionary<string, List<Texture2D>>(StringComparer.OrdinalIgnoreCase);
        private static PlatformSet loadedSet;
        private static bool folderLoaded;

        static AvatarSelectTextureTheme()
        {
            // Generated sprite name -> source artboard in Desktop / Mobile folders.
            // Desktop has no "tik" (Check) or "User Rounded" (Profile) art; those two keep the
            // existing generated fallback on Desktop and never pull from the Mobile folder.
            var specs = new List<ArtSpec>
            {
                new ArtSpec("Background", "Desktop background", "mobile background", false, true),
                new ArtSpec("CardFrame", "card 1", "card 1", true),
                new ArtSpec("CardFrameSelected", "card 2", "card 2", true),
                new ArtSpec("NamePill", "small lable", "small lable", true),
                new ArtSpec("TitlePill", "choose your avatar", "choose your avatar", true),
                new ArtSpec("LogoPill", "logo", "logo", true),
                new ArtSpec("ButtonPrimary", "choose", "choose", true),
                new ArtSpec("ButtonSecondary", "button", "button", true),
                new ArtSpec("CircleButton", "big button", "big button", true),
                new ArtSpec("ArrowLeft", "arrow 2", "arrow 2", true),
                new ArtSpec("ArrowRight", "arrow 1", "arrow 1", true),
                new ArtSpec("BackArrow", "arrow 3", "arrow 3", true),
                new ArtSpec("Gear", "setting", "Settings", true),
                new ArtSpec("Check", null, "tik", true),
                new ArtSpec("Profile", null, "User Rounded", true),
                new ArtSpec("AvatarFallback", "card 4", "card4", true)
            };

            SpecsByKey = new Dictionary<string, ArtSpec>(StringComparer.OrdinalIgnoreCase);
            SpecsBySpriteName = new Dictionary<string, ArtSpec>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < specs.Count; i++)
            {
                ArtSpec spec = specs[i];
                SpecsByKey[spec.Key] = spec;
                AddSpriteName(spec.Key, spec);
                AddSpriteName(spec.DesktopFile, spec);
                AddSpriteName(spec.MobileFile, spec);
            }
        }

        private static void AddSpriteName(string name, ArtSpec spec)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (!SpecsBySpriteName.ContainsKey(name)) SpecsBySpriteName[name] = spec;
        }

        public static bool IsMobileTextureSet
        {
            get
            {
                if (Application.isMobilePlatform) return true;
                RuntimePlatform platform = Application.platform;
                return platform == RuntimePlatform.Android || platform == RuntimePlatform.IPhonePlayer;
            }
        }

        public static string CurrentTextureRoot
        {
            get { return IsMobileTextureSet ? MobileRoot : DesktopRoot; }
        }

        /// <summary>
        /// Single platform decision for selector prefab ownership: mobile/Android/iPhone ->
        /// Mobile prefab, every other platform -> Desktop prefab. The mobile fallback only keeps
        /// legacy scenes/tests that wire a single prefab working; production wires both prefabs.
        /// </summary>
        public static GameObject SelectSelectorPrefab(GameObject desktopPrefab, GameObject mobilePrefab)
        {
            if (IsMobileTextureSet) return mobilePrefab;
            return desktopPrefab != null ? desktopPrefab : mobilePrefab;
        }

        public static string SelectorPrefabPath(bool mobile)
        {
            return mobile
                ? "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab"
                : "Assets/Prefab/UI/Avatar/AvatarSelector_Desktop.prefab";
        }

        /// <summary>Applies the platform texture set to every mapped Image under the selector root.</summary>
        public static void ApplyTo(Transform root)
        {
            if (root == null) return;
            Image[] images = root.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < images.Length; i++)
                ApplyToImage(images[i]);
        }

        private static void ApplyToImage(Image image)
        {
            if (image == null) return;

            // Product thumbnails are owned by the card/download pipeline. The theme must
            // never replace the placeholder or a finished product image with card art.
            AvatarCardUI card = image.GetComponentInParent<AvatarCardUI>();
            if (card != null && ReferenceEquals(card.ThumbnailImage, image)) return;

            // The bottom carousel progress strip is built at runtime (gray track + blue
            // pill) and must not receive TitlePill/card art from the theme.
            for (Transform t = image.transform; t != null; t = t.parent)
            {
                string n = t.name;
                if (n.IndexOf("Thumb", StringComparison.OrdinalIgnoreCase) >= 0) return;
                if (n.IndexOf("DownloadProgress", StringComparison.OrdinalIgnoreCase) >= 0) return;
                if (n.IndexOf("CarouselProgress", StringComparison.OrdinalIgnoreCase) >= 0) return;
            }
            ArtSpec spec = ResolveSpec(image);
            if (spec == null) return;

            PlatformSet set = IsMobileTextureSet ? PlatformSet.Mobile : PlatformSet.Desktop;
            string expectedName = ThemeSpritePrefix + spec.Key + "_" + (set == PlatformSet.Mobile ? "Mobile" : "Desktop");
            Sprite current = image.sprite;
            if (current != null && string.Equals(current.name, expectedName, StringComparison.Ordinal)) return;

            string fileName = set == PlatformSet.Mobile ? spec.MobileFile : spec.DesktopFile;
            if (string.IsNullOrEmpty(fileName))
            {
                WarnMissingOnce((set == PlatformSet.Mobile ? MobileRoot : DesktopRoot) + "/" + spec.Key +
                                " (Desktop asset absent; keeping existing generated sprite)");
                return;
            }

            Sprite sprite = GetOrCreateSprite(spec, set, fileName, current);
            if (sprite == null)
            {
                WarnMissingOnce((set == PlatformSet.Mobile ? MobileRoot : DesktopRoot) + "/" + fileName);
                return;
            }

            image.sprite = sprite;
            if (string.Equals(spec.Key, "TitlePill", StringComparison.Ordinal))
            {
                image.preserveAspect = true;
                image.type = Image.Type.Simple;
            }
        }

        private static ArtSpec ResolveSpec(Image image)
        {
            Sprite sprite = image.sprite;
            if (sprite != null && !string.IsNullOrEmpty(sprite.name))
            {
                string name = sprite.name;
                if (name.StartsWith(ThemeSpritePrefix, StringComparison.Ordinal))
                {
                    string rest = name.Substring(ThemeSpritePrefix.Length);
                    int separator = rest.LastIndexOf('_');
                    string key = separator > 0 ? rest.Substring(0, separator) : rest;
                    ArtSpec themedSpec;
                    if (SpecsByKey.TryGetValue(key, out themedSpec)) return themedSpec;
                }

                ArtSpec spec;
                if (SpecsBySpriteName.TryGetValue(name, out spec)) return spec;
            }

            // The prefab background is serialized without a platform sprite; identify it by name.
            if (image.transform != null && string.Equals(image.transform.name, "BG", StringComparison.OrdinalIgnoreCase))
            {
                ArtSpec backgroundSpec;
                if (SpecsByKey.TryGetValue("Background", out backgroundSpec)) return backgroundSpec;
            }

            return null;
        }

        private static Sprite GetOrCreateSprite(ArtSpec spec, PlatformSet set, string fileName, Sprite original)
        {
            string originalKey = original != null
                ? Mathf.RoundToInt(original.rect.width) + "x" + Mathf.RoundToInt(original.rect.height) + ":" +
                  Mathf.RoundToInt(original.border.x) + "," + Mathf.RoundToInt(original.border.y) + "," +
                  Mathf.RoundToInt(original.border.z) + "," + Mathf.RoundToInt(original.border.w)
                : "0";
            string cacheKey = (set == PlatformSet.Mobile ? "M|" : "D|") + spec.Key + "|" + originalKey;
            Sprite cached;
            if (SpriteCache.TryGetValue(cacheKey, out cached) && cached != null) return cached;

            Texture2D source = FindTexture(spec, fileName, set);
            if (source == null) return null;

            Sprite sprite = null;
            if (spec.CropToOpaqueBounds)
            {
                sprite = CreateCroppedSprite(source, spec, set, original);
                if (sprite == null)
                    Debug.LogWarning("[AvatarSelectTextureTheme] Runtime crop failed for " + fileName + "; using full " + set + " texture.");
            }
            if (sprite == null) sprite = CreateFullSprite(source, spec, set);
            if (sprite != null) SpriteCache[cacheKey] = sprite;
            return sprite;
        }

        private static Texture2D FindTexture(ArtSpec spec, string fileName, PlatformSet set)
        {
            EnsureFolderLoaded(set);
            List<Texture2D> candidates;
            if (!LoadedFolder.TryGetValue(fileName, out candidates) || candidates == null || candidates.Count == 0)
                return null;

            Texture2D best = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                Texture2D candidate = candidates[i];
                if (candidate == null) continue;
                if (best == null) { best = candidate; continue; }

                if (spec.PreferLandscape)
                {
                    bool candidateLandscape = candidate.width > candidate.height;
                    bool bestLandscape = best.width > best.height;
                    if (candidateLandscape != bestLandscape)
                    {
                        if (candidateLandscape) best = candidate;
                        continue;
                    }
                }

                if ((long)candidate.width * candidate.height > (long)best.width * best.height)
                    best = candidate;
            }
            return best;
        }

        private static void EnsureFolderLoaded(PlatformSet set)
        {
            if (folderLoaded && loadedSet == set) return;
            folderLoaded = true;
            loadedSet = set;
            LoadedFolder.Clear();

            string root = set == PlatformSet.Mobile ? MobileRoot : DesktopRoot;
            Texture2D[] textures = Resources.LoadAll<Texture2D>(root);
            if (textures == null) return;
            for (int i = 0; i < textures.Length; i++)
            {
                Texture2D texture = textures[i];
                if (texture == null || string.IsNullOrEmpty(texture.name)) continue;
                List<Texture2D> list;
                if (!LoadedFolder.TryGetValue(texture.name, out list))
                {
                    list = new List<Texture2D>();
                    LoadedFolder[texture.name] = list;
                }
                list.Add(texture);
            }
        }

        private static Sprite CreateFullSprite(Texture2D source, ArtSpec spec, PlatformSet set)
        {
            Sprite sprite = Sprite.Create(source, new Rect(0f, 0f, source.width, source.height),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, Vector4.zero);
            if (sprite == null) return null;
            sprite.name = ThemeSpritePrefix + spec.Key + "_" + (set == PlatformSet.Mobile ? "Mobile" : "Desktop");
            return sprite;
        }

        private static Sprite CreateCroppedSprite(Texture2D source, ArtSpec spec, PlatformSet set, Sprite original)
        {
            Color32[] pixels;
            int width;
            int height;
            if (!TryReadPixels(source, out pixels, out width, out height)) return null;

            RectInt bounds = string.Equals(spec.Key, "AvatarFallback", StringComparison.Ordinal)
                ? ComputeFallbackBounds(width, height)
                : ComputeAlphaBounds(pixels, width, height);
            if (bounds.width <= 0 || bounds.height <= 0) return null;

            int x = Mathf.Clamp(bounds.x, 0, width - 1);
            int y = Mathf.Clamp(bounds.y, 0, height - 1);
            int w = Mathf.Clamp(bounds.width, 1, width - x);
            int h = Mathf.Clamp(bounds.height, 1, height - y);

            Color32[] croppedPixels = new Color32[w * h];
            for (int row = 0; row < h; row++)
                Array.Copy(pixels, (y + row) * width + x, croppedPixels, row * w, w);

            Texture2D cropped = null;
            try
            {
                cropped = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
                cropped.name = source.name + " (" + (set == PlatformSet.Mobile ? "Mobile" : "Desktop") + " crop)";
                cropped.wrapMode = TextureWrapMode.Clamp;
                cropped.filterMode = FilterMode.Bilinear;
#if UNITY_EDITOR
                cropped.alphaIsTransparency = true;
#endif
                cropped.SetPixels32(croppedPixels);
                cropped.Apply(false, true);

                Vector4 border = Vector4.zero;
                if (original != null && original.rect.width > 0f && original.rect.height > 0f)
                {
                    Vector4 originalBorder = original.border;
                    float sx = w / original.rect.width;
                    float sy = h / original.rect.height;
                    float maxX = w * 0.45f;
                    float maxY = h * 0.45f;
                    border = new Vector4(
                        Mathf.Min(originalBorder.x * sx, maxX),
                        Mathf.Min(originalBorder.y * sy, maxY),
                        Mathf.Min(originalBorder.z * sx, maxX),
                        Mathf.Min(originalBorder.w * sy, maxY));
                }

                Sprite sprite = Sprite.Create(cropped, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f),
                    100f, 0, SpriteMeshType.FullRect, border);
                if (sprite == null)
                {
                    UnityEngine.Object.Destroy(cropped);
                    return null;
                }
                sprite.name = ThemeSpritePrefix + spec.Key + "_" + (set == PlatformSet.Mobile ? "Mobile" : "Desktop");
                return sprite;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarSelectTextureTheme] Could not build cropped sprite for " + source.name + ": " + ex.Message);
                if (cropped != null) UnityEngine.Object.Destroy(cropped);
                return null;
            }
        }

        private static bool TryReadPixels(Texture2D source, out Color32[] pixels, out int width, out int height)
        {
            width = source.width;
            height = source.height;
            pixels = null;
            if (source.isReadable)
            {
                try
                {
                    pixels = source.GetPixels32();
                    return pixels != null;
                }
                catch (Exception) { }
            }

            RenderTexture renderTexture = null;
            RenderTexture previous = RenderTexture.active;
            Texture2D readable = null;
            try
            {
                renderTexture = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(source, renderTexture);
                RenderTexture.active = renderTexture;
                readable = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                readable.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                readable.Apply(false, false);
                pixels = readable.GetPixels32();
                return pixels != null;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarSelectTextureTheme] Could not read texture pixels for " + source.name + ": " + ex.Message);
                return false;
            }
            finally
            {
                RenderTexture.active = previous;
                if (renderTexture != null) RenderTexture.ReleaseTemporary(renderTexture);
                if (readable != null) UnityEngine.Object.Destroy(readable);
            }
        }

        private static RectInt ComputeAlphaBounds(Color32[] pixels, int width, int height)
        {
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

        private static RectInt ComputeFallbackBounds(int width, int height)
        {
            // Mirrors AvatarSelectArtSlices.AvatarFallback crop on the 230px source artboard.
            const float fx = 76f / 230f;
            const float fy = 64f / 230f;
            const float fw = 76f / 230f;
            const float fh = 96f / 230f;
            int w = Mathf.Clamp(Mathf.RoundToInt(width * fw), 1, width);
            int h = Mathf.Clamp(Mathf.RoundToInt(height * fh), 1, height);
            int x = Mathf.Clamp(Mathf.RoundToInt(width * fx), 0, Mathf.Max(0, width - w));
            int top = Mathf.Clamp(Mathf.RoundToInt(height * fy), 0, Mathf.Max(0, height - h));
            int bottom = Mathf.Clamp(height - (top + h), 0, Mathf.Max(0, height - h));
            return new RectInt(x, bottom, w, h);
        }

        private static void WarnMissingOnce(string details)
        {
            if (!MissingWarnings.Add(details)) return;
            Debug.LogWarning("[AvatarSelectTextureTheme] Missing platform texture: " + details);
        }
    }
}