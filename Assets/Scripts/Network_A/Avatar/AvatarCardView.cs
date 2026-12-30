using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Network_A.Avatar
{
    ///* Card view for avatar list items.
    ///* Shows thumbnail, title, and product ID. Click invokes onCardClick event.
    [RequireComponent(typeof(Button))]
    public class AvatarCardView : MonoBehaviour
    {
        [Header("UI References")]
        [SerializeField] Image thumbnailImage;
        [SerializeField] Text titleText;
        [SerializeField] Text idText;

        [Header("Visual")]
        [SerializeField] Color selectedHighlight = new Color(0.15f, 0.55f, 1f, 1f);
        [SerializeField] Color normalColor = new Color(0.20f, 0.20f, 0.24f, 1f);

        public string ProductId { get; private set; }
        public event Action<AvatarCardView> OnCardClick;

        Button button;

        void Awake()
        {
            button = GetComponent<Button>();
            if (button != null)
                button.onClick.AddListener(OnClick);
        }

        void OnClick()
        {
            OnCardClick?.Invoke(this);
        }

        public void Bind(AvatarProductItem product)
        {
            if (product == null) return;
            ProductId = product.id;
            if (titleText != null) titleText.text = product.title ?? product.name ?? product.id;
            if (idText != null) idText.text = "ID: " + product.id;
        }

        public void SetThumbnail(Sprite sprite)
        {
            if (thumbnailImage != null && sprite != null)
                thumbnailImage.sprite = sprite;
        }

        public void SetSelected(bool selected)
        {
            if (TryGetComponent<Image>(out var img))
                img.color = selected ? selectedHighlight : normalColor;
        }
    }
}