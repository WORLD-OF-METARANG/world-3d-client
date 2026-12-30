using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using RTLTMPro;

namespace Network_A.Avatar
{
    /// <summary>
    /// Reusable one-avatar card used by <see cref="MetaAvatarSelectorUI"/>.
    ///
    /// The card is a pure presentation component: it never talks to the catalog and never
    /// downloads anything. The selector owns the catalog request and the thumbnail requests,
    /// then hands the resulting sprite to the card through <see cref="SetThumbnail"/>.
    ///
    /// Resource ownership:
    ///   - The sprite passed to Bind is a shared placeholder owned by the selector. The card
    ///     never destroys it.
    ///   - A sprite passed with takeOwnership=true is owned by the card and released in
    ///     OnDestroy. The selector currently keeps ownership itself (its own sprite table),
    ///     so it always calls the non-owning overload.
    ///
    /// Button listeners:
    ///   - Exactly one runtime listener is registered, in Awake/OnEnable/Bind via
    ///     EnsureButtonBound. Bind can run multiple times without stacking listeners.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Meta/Avatar/Avatar Card UI")]
    public class AvatarCardUI : MonoBehaviour
    {
        [Header("Card")]
        [SerializeField] private Image background;
        [SerializeField] private Button selectButton;
        [SerializeField] private CanvasGroup canvasGroup;

        [Header("Content")]
        [SerializeField] private Image avatarThumbnail;
        [SerializeField] private RTLTextMeshPro avatarName;
        [SerializeField] private TMP_Text avatarId;
        [SerializeField] private Image selectedIndicator;
        [SerializeField] private GameObject selectedFrame;
        [SerializeField] private GameObject loadingIndicator;

        [Header("Colors")]
        [SerializeField] private Color normalBackgroundColor = new Color(0.122f, 0.133f, 0.169f, 1f);
        [SerializeField] private Color selectedBackgroundColor = new Color(0.165f, 0.178f, 0.224f, 1f);
        [SerializeField] private Color focusedBackgroundColor = new Color(0.22f, 0.18f, 0.34f, 1f);
        [SerializeField] private Color focusGlowColor = new Color(0.12f, 0.45f, 0.95f, 0.95f);
        [SerializeField] private float disabledAlpha = 0.55f;

        /// <summary>
        /// Fade applied to side (non-focused) carousel cards so the focused card stands out
        /// clearly while neighbours stay readable but smaller.
        /// </summary>
        const float SideFadeAlpha = 0.6f;

        private AvatarCatalogEntry currentAvatar;
        private string currentAvatarId;
        private Action<string> selectionCallback;
        private Sprite ownedThumbnail;
        private Outline focusOutline;
        private Vector3 baseScale = Vector3.one;

        private bool buttonBound;
        private bool baseScaleCaptured;
        private bool isSelected;
        private bool isFocused;
        private bool isInteractable = true;

        public string AvatarId => currentAvatarId;
        public AvatarCatalogEntry Entry => currentAvatar;
        public Sprite CurrentThumbnail => avatarThumbnail != null ? avatarThumbnail.sprite : null;
        public bool IsSelected => isSelected;
        public bool IsFocused => isFocused;
        public Image ThumbnailImage => avatarThumbnail;
        public Button SelectionButton => selectButton;

        private void Awake()
        {
            CaptureBaseScale();
            EnsureButtonBound();
            ApplyFallbackFonts();
        }

        private void OnEnable()
        {
            EnsureButtonBound();
        }

        private void OnDestroy()
        {
            if (selectButton != null)
                selectButton.onClick.RemoveListener(OnButtonClicked);

            buttonBound = false;
            selectionCallback = null;
            ReleaseOwnedThumbnail();
        }

        /// <summary>
        /// Binds one catalog entry (or the synthetic local-Skin entry) to this card.
        /// Missing names and IDs are handled safely; a null placeholder simply leaves the
        /// thumbnail area empty instead of throwing.
        /// </summary>
        public void Bind(AvatarCatalogEntry avatar, Sprite placeholder, Action<string> onSelected)
        {
            ReleaseOwnedThumbnail();

            currentAvatar = avatar;
            currentAvatarId = avatar != null ? avatar.ProductId : null;
            selectionCallback = onSelected;
            CaptureBaseScale();

            string displayName = avatar != null ? avatar.DisplayName : null;
            if (string.IsNullOrWhiteSpace(displayName))
                displayName = string.IsNullOrWhiteSpace(currentAvatarId) ? "Unknown Avatar" : currentAvatarId;

            if (avatarName != null)
            {
                avatarName.Farsi = true;
                avatarName.ForceFix = true;
                avatarName.FixTags = true;
                avatarName.raycastTarget = false;
                avatarName.text = displayName;
                // The setter short-circuits equal strings; UpdateText is idempotent and
                // guarantees RTL shaping even when the prefab already carried the value.
                avatarName.UpdateText();
            }

            SetIdDisplay(null);
            SetThumbnail(placeholder, false);

            EnsureButtonBound();
            ApplyFallbackFonts();
            SetSelected(false);
            SetFocused(false, 1f, 1f);
            SetLoading(false);
            SetInteractable(true);
        }

        /// <summary>Overrides the product-ID line (used by the local Skin card).</summary>
        public void SetIdDisplay(string text)
        {
            if (avatarId == null) return;

            if (string.IsNullOrWhiteSpace(text))
            {
                avatarId.text = string.IsNullOrWhiteSpace(currentAvatarId)
                    ? string.Empty
                    : "ID: " + currentAvatarId;
            }
            else
            {
                avatarId.text = text;
            }
        }

        public void SetSelected(bool selected)
        {
            isSelected = selected;

            if (selectedIndicator != null)
                selectedIndicator.gameObject.SetActive(selected);
            if (selectedFrame != null)
                selectedFrame.SetActive(selected);

            UpdateFocusAppearance();
        }

        public void SetFocused(bool focused, float focusedScale, float adjacentScale)
        {
            CaptureBaseScale();
            isFocused = focused;
            float scale = focused ? focusedScale : adjacentScale;
            transform.localScale = baseScale * Mathf.Max(0.1f, scale);

            if (focused && background != null && focusOutline == null)
            {
                focusOutline = background.GetComponent<Outline>();
                if (focusOutline == null)
                    focusOutline = background.gameObject.AddComponent<Outline>();
            }

            if (focusOutline != null)
            {
                focusOutline.effectColor = focusGlowColor;
                focusOutline.effectDistance = new Vector2(5f, 5f);
                focusOutline.useGraphicAlpha = true;
            }

            // Focused card: full alpha. Side cards: slightly faded (carousel depth cue).
            if (canvasGroup != null)
                canvasGroup.alpha = isFocused
                    ? (isInteractable ? 1f : disabledAlpha)
                    : Mathf.Clamp01(SideFadeAlpha);

            UpdateFocusAppearance();
        }

        private void CaptureBaseScale()
        {
            if (baseScaleCaptured) return;
            baseScale = transform.localScale;
            baseScaleCaptured = true;
        }

        private void UpdateFocusAppearance()
        {
            if (background != null)
                background.color = isSelected
                    ? selectedBackgroundColor
                    : isFocused ? focusedBackgroundColor : normalBackgroundColor;

            if (focusOutline != null)
                focusOutline.enabled = isFocused;
        }

        public void SetInteractable(bool interactable)
        {
            isInteractable = interactable;

            if (selectButton != null)
                selectButton.interactable = interactable;

            if (canvasGroup != null)
                canvasGroup.alpha = interactable ? (isFocused ? 1f : Mathf.Clamp01(SideFadeAlpha)) : disabledAlpha;
        }

        public void SetLoading(bool loading)
        {
            if (loadingIndicator != null)
                loadingIndicator.SetActive(loading);
        }

        /// <summary>
        /// Displays a thumbnail sprite. Pass takeOwnership=true only when this card should
        /// destroy the sprite (and its texture) itself.
        /// </summary>
        public void SetThumbnail(Sprite sprite, bool takeOwnership = false)
        {
            // Replacing a card-owned thumbnail with any other sprite must release the old
            // resource regardless of who owns the new one.
            if (!ReferenceEquals(ownedThumbnail, sprite))
                ReleaseOwnedThumbnail();

            if (takeOwnership)
                ownedThumbnail = sprite;

            if (avatarThumbnail == null)
            {
                if (takeOwnership)
                {
                    DestroyThumbnailResource(sprite);
                    ownedThumbnail = null;
                }
                return;
            }

            avatarThumbnail.sprite = sprite;
            avatarThumbnail.enabled = sprite != null;
            avatarThumbnail.preserveAspect = true;
        }

        /// <summary>Clears the thumbnail and releases a card-owned sprite if present.</summary>
        public void ClearThumbnail()
        {
            ReleaseOwnedThumbnail();
            SetThumbnail(null, false);
        }

        private void EnsureButtonBound()
        {
            if (buttonBound || selectButton == null) return;
            selectButton.onClick.AddListener(OnButtonClicked);
            buttonBound = true;
        }

        private void OnButtonClicked()
        {
            if (!isInteractable) return;
            if (string.IsNullOrWhiteSpace(currentAvatarId)) return;

            selectionCallback?.Invoke(currentAvatarId);
        }

        private void ApplyFallbackFonts()
        {
            TMP_FontAsset fallback = TMP_Settings.defaultFontAsset;

            if (avatarName != null && avatarName.font == null)
                avatarName.font = fallback;
            if (avatarId != null && avatarId.font == null)
                avatarId.font = fallback;
        }

        private void ReleaseOwnedThumbnail()
        {
            if (ownedThumbnail == null) return;

            DestroyThumbnailResource(ownedThumbnail);
            ownedThumbnail = null;
        }

        private static void DestroyThumbnailResource(Sprite sprite)
        {
            if (sprite == null) return;

            Texture2D texture = sprite.texture;
            DestroyOwnedObject(sprite);
            if (texture != null) DestroyOwnedObject(texture);
        }

        private static void DestroyOwnedObject(UnityEngine.Object target)
        {
            if (target == null) return;

            if (Application.isPlaying)
                UnityEngine.Object.Destroy(target);
            else
                UnityEngine.Object.DestroyImmediate(target);
        }
    }
}
