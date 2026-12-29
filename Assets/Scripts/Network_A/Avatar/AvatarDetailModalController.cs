using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Network_A.Avatar
{
    ///* Detail modal showing product info with large image, details, and Select button.
    [RequireComponent(typeof(Canvas))]
    public class AvatarDetailModalController : MonoBehaviour
    {
        [Header("UI References")]
        Image largeImage;
        Text titleText;
        Text descriptionText;
        Text downloadUrlText;
        Text versionText;
        Button selectButton;
        Button closeButton;

        [Header("State")]
        public string currentProductId;
        public AvatarProductItem currentProduct;

        public event Action<AvatarProductItem> OnSelectRequested;
        public event Action OnCloseRequested;

        void Awake()
        {
            if (selectButton != null)
                selectButton.onClick.AddListener(OnSelectClicked);
            if (closeButton != null)
                closeButton.onClick.AddListener(OnCloseClicked);
        }

        void OnSelectClicked()
        {
            if (currentProduct != null)
                OnSelectRequested?.Invoke(currentProduct);
        }

        void OnCloseClicked()
        {
            OnCloseRequested?.Invoke();
        }

        public void Show(AvatarProductItem product)
        {
            if (product == null) return;
            currentProduct = product;
            currentProductId = product.id;

            if (titleText != null) titleText.text = product.title ?? product.name ?? "Avatar";
            if (descriptionText != null) descriptionText.text = product.description ?? "";
            if (downloadUrlText != null) downloadUrlText.text = product.downloadUrl ?? product.modelUrl ?? "";
            if (versionText != null) versionText.text = !string.IsNullOrEmpty(product.version) ? "v" + product.version : "";

            // gameObject.SetActive(true);
        }

        public void Hide()
        {
            // gameObject.SetActive(false);
        }

        public void SetImageTexture(Sprite sprite)
        {
            if (largeImage != null && sprite != null)
                largeImage.sprite = sprite;
        }
    }
}