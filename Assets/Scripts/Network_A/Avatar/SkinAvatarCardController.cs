using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using RTLTMPro;

namespace Network_A.Avatar
{
    /// <summary>
    /// One SkinAvatar product card inside the SkinAvatar selector grid
    /// (category/type id "skin_avatar_1").
    ///
    /// Purely presentational + event surface: the card binds ONE verified API item
    /// (AvatarCatalogEntry from the /v1/avatars paginator), renders thumbnail/name/id and
    /// exposes two distinct actions:
    ///   - CardSelected  (card body click)  → highlight + preview only (no network work)
    ///   - SelectRequested (per-card Select button) → the ONLY path that starts the
    ///     lazy model download through SkinAvatarApplyFlow.
    ///
    /// The card hierarchy is created procedurally (no card prefab), mirroring
    /// MetaAvatarSelectorUI.AddCard, with fractional anchors so the card keeps its look
    /// at any grid cell size / device resolution (mobile compatible).
    /// </summary>
    [DisallowMultipleComponent]
    public class SkinAvatarCardController : MonoBehaviour
    {
        /// <summary>Per-card Select button label (bilingual, matches the standard selector).</summary>
        public const string DefaultSelectLabel = "انتخاب / Select";

        /// <summary>Card body click: highlight + preview only. Never downloads the model.</summary>
        public event Action<SkinAvatarCardController> CardSelected;

        /// <summary>Per-card Select button: starts the lazy SkinAvatar selection flow.</summary>
        public event Action<SkinAvatarCardController> SelectRequested;

        public string ProductId { get; private set; }
        public AvatarCatalogEntry Entry { get; private set; }

        public Image Background;
        public Image Thumbnail;
        public Image Check;
        public RTLTextMeshPro NameText;
        public TMP_Text IdText;
        public RTLTextMeshPro SelectLabel;
        public Button CardButton;
        public Button SelectButton;

        // Colors mirror MetaAvatarSelectorUI.AddCard/SelectCard so both selectors look alike.
        static readonly Color NormalColor = new Color(0.122f, 0.133f, 0.169f);
        static readonly Color SelectedColor = new Color(0.165f, 0.178f, 0.224f);
        static readonly Color PrimaryColor = new Color(0.486f, 0.302f, 1f);

        /// <summary>
        /// Builds one card under <paramref name="parent"/> with the designed hierarchy
        /// (Thumb / Name / ProductId / Check / SelectButton+Label) and wires its buttons.
        /// Returns the controller, or null when no parent is available.
        /// </summary>
        public static SkinAvatarCardController Create(RectTransform parent, string productId,
            TMP_FontAsset persianFont, TMP_FontAsset latinFont, Sprite defaultThumbnail)
        {
            if (parent == null) return null;

            var go = new GameObject("Card_" + productId, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);

            var card = go.AddComponent<SkinAvatarCardController>();
            card.ProductId = productId ?? string.Empty;

            card.Background = go.GetComponent<Image>();
            card.Background.color = NormalColor;
            card.Background.raycastTarget = true; // the card body is clickable

            card.CardButton = go.GetComponent<Button>();
            card.CardButton.targetGraphic = card.Background;
            card.CardButton.onClick.AddListener(card.OnCardButtonClicked);

            // Thumb: top band, horizontally stretched with margins (fractional anchors).
            var thumbGo = new GameObject("Thumb", typeof(RectTransform), typeof(Image));
            thumbGo.transform.SetParent(go.transform, false);
            var thumbRect = thumbGo.GetComponent<RectTransform>();
            thumbRect.anchorMin = new Vector2(0.06f, 0.40f);
            thumbRect.anchorMax = new Vector2(0.94f, 0.94f);
            thumbRect.offsetMin = Vector2.zero;
            thumbRect.offsetMax = Vector2.zero;
            card.Thumbnail = thumbGo.GetComponent<Image>();
            card.Thumbnail.preserveAspect = true;
            card.Thumbnail.sprite = defaultThumbnail; // may be null: renders empty until a thumbnail loads
            card.Thumbnail.raycastTarget = false;

            // Name: RTL-shaped (product names can be Persian), derived Persian font.
            var nameGo = new GameObject("Name", typeof(RectTransform), typeof(CanvasRenderer), typeof(RTLTextMeshPro));
            nameGo.transform.SetParent(go.transform, false);
            var nameRect = nameGo.GetComponent<RectTransform>();
            nameRect.anchorMin = new Vector2(0.05f, 0.27f);
            nameRect.anchorMax = new Vector2(0.95f, 0.38f);
            nameRect.offsetMin = Vector2.zero;
            nameRect.offsetMax = Vector2.zero;
            card.NameText = nameGo.GetComponent<RTLTextMeshPro>();
            card.NameText.font = persianFont != null ? persianFont : TMP_Settings.defaultFontAsset;
            card.NameText.fontSize = 20;
            card.NameText.alignment = TextAlignmentOptions.Center;
            card.NameText.color = Color.white;
            card.NameText.raycastTarget = false;
            card.NameText.Farsi = true;
            card.NameText.ForceFix = true;
            card.NameText.text = string.Empty;

            // ProductId: latin, never RTL-processed (IDs must not be reordered).
            var idGo = new GameObject("ProductId", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            idGo.transform.SetParent(go.transform, false);
            var idRect = idGo.GetComponent<RectTransform>();
            idRect.anchorMin = new Vector2(0.05f, 0.20f);
            idRect.anchorMax = new Vector2(0.95f, 0.26f);
            idRect.offsetMin = Vector2.zero;
            idRect.offsetMax = Vector2.zero;
            card.IdText = idGo.GetComponent<TextMeshProUGUI>();
            card.IdText.font = latinFont != null ? latinFont : TMP_Settings.defaultFontAsset;
            card.IdText.fontSize = 16;
            card.IdText.alignment = TextAlignmentOptions.Center;
            card.IdText.color = new Color(1f, 1f, 1f, 0.55f);
            card.IdText.raycastTarget = false;
            card.IdText.text = string.Empty;

            // Check badge: selection marker (top-right corner, hidden until selected).
            var checkGo = new GameObject("Check", typeof(RectTransform), typeof(Image));
            checkGo.transform.SetParent(go.transform, false);
            var checkRect = checkGo.GetComponent<RectTransform>();
            checkRect.anchorMin = new Vector2(1f, 1f);
            checkRect.anchorMax = new Vector2(1f, 1f);
            checkRect.pivot = new Vector2(1f, 1f);
            checkRect.sizeDelta = new Vector2(36f, 36f);
            checkRect.anchoredPosition = new Vector2(-10f, -10f);
            card.Check = checkGo.GetComponent<Image>();
            card.Check.color = PrimaryColor;
            card.Check.raycastTarget = false;
            checkGo.SetActive(false);

            // Per-card Select button: the ONLY card control that starts the model download.
            var buttonGo = new GameObject("SelectButton", typeof(RectTransform), typeof(Image), typeof(Button));
            buttonGo.transform.SetParent(go.transform, false);
            var buttonRect = buttonGo.GetComponent<RectTransform>();
            buttonRect.anchorMin = new Vector2(0.10f, 0.04f);
            buttonRect.anchorMax = new Vector2(0.90f, 0.17f);
            buttonRect.offsetMin = Vector2.zero;
            buttonRect.offsetMax = Vector2.zero;
            var buttonImage = buttonGo.GetComponent<Image>();
            buttonImage.color = PrimaryColor;
            buttonImage.raycastTarget = true;
            card.SelectButton = buttonGo.GetComponent<Button>();
            card.SelectButton.targetGraphic = buttonImage;
            card.SelectButton.onClick.AddListener(card.OnSelectButtonClicked);

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(RTLTextMeshPro));
            labelGo.transform.SetParent(buttonGo.transform, false);
            var labelRect = labelGo.GetComponent<RectTransform>();
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;
            card.SelectLabel = labelGo.GetComponent<RTLTextMeshPro>();
            card.SelectLabel.font = persianFont != null ? persianFont : TMP_Settings.defaultFontAsset;
            card.SelectLabel.fontSize = 18;
            card.SelectLabel.alignment = TextAlignmentOptions.Center;
            card.SelectLabel.color = Color.white;
            card.SelectLabel.raycastTarget = false;
            card.SelectLabel.Farsi = true;
            card.SelectLabel.ForceFix = true;
            card.SelectLabel.text = DefaultSelectLabel;

            return card;
        }

        /// <summary>
        /// Binds ONE API item to this card: product id, display name and the latin id line.
        /// Does NOT start any download — thumbnails are fetched by the selector, models
        /// exclusively by SkinAvatarApplyFlow on explicit selection.
        /// </summary>
        public void Bind(AvatarCatalogEntry entry)
        {
            Entry = entry;
            ProductId = entry != null && !string.IsNullOrWhiteSpace(entry.ProductId)
                ? entry.ProductId.Trim()
                : string.Empty;

            string displayName = entry != null && !string.IsNullOrWhiteSpace(entry.DisplayName)
                ? entry.DisplayName
                : ProductId;

            if (!string.IsNullOrEmpty(ProductId))
                gameObject.name = "Card_" + ProductId;

            if (NameText != null) NameText.text = displayName ?? string.Empty;
            if (IdText != null) IdText.text = string.IsNullOrEmpty(ProductId) ? string.Empty : "ID: " + ProductId;
        }

        /// <summary>Highlights this card (Check badge + background) or restores the normal look.</summary>
        public void SetSelected(bool value)
        {
            if (Check != null) Check.gameObject.SetActive(value);
            if (Background != null) Background.color = value ? SelectedColor : NormalColor;
        }

        /// <summary>
        /// Locks/unlocks both card controls (used while a selection is in flight so a
        /// duplicate event can never start a second download).
        /// </summary>
        public void SetInteractable(bool value)
        {
            if (CardButton != null) CardButton.interactable = value;
            if (SelectButton != null) SelectButton.interactable = value;
            if (SelectLabel != null) SelectLabel.color = value ? Color.white : new Color(1f, 1f, 1f, 0.5f);
        }

        /// <summary>Assigns a loaded thumbnail sprite. Null keeps the current placeholder.</summary>
        public void SetThumbnailSprite(Sprite sprite)
        {
            if (sprite == null) return;
            if (Thumbnail != null) Thumbnail.sprite = sprite;
        }

        void OnCardButtonClicked()
        {
            var handler = CardSelected;
            if (handler != null) handler(this);
        }

        void OnSelectButtonClicked()
        {
            var handler = SelectRequested;
            if (handler != null) handler(this);
        }
    }
}
