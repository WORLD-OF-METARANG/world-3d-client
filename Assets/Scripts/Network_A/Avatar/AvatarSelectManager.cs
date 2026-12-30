using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace Network_A.Avatar
{
    //* Manages the ported SkinAvatar avatar-selection UI.
    //* Buttons select skin codes 1..4 and apply them on the local Network_A player via MetaAvatarApplier.
    //* Remotes receive the code through player_state (avatarId/avatarRev) handled by MetaAvatarNetSync / G7RemotePlayerView.
    [RequireComponent(typeof(Canvas))]
    public class AvatarSelectManager : MonoBehaviour
    {
        [Header("UI References (wired by builder)")]
        [SerializeField] public Button confirmButton;
        [SerializeField] public Button cancelButton;
        [SerializeField] public RawImage previewImage;
        [SerializeField] public GameObject gridContent;

        [Header("Skin preview textures (assigned per skin code; leave null for procedural color)")]
        [SerializeField] public Texture[] skinTextures = new Texture[4];

        [Header("Platform panels (optional; driven by AvatarSelectPlatformDetector)")]
        [SerializeField] public GameObject panelPC;
        [SerializeField] public GameObject panelMobile;
        [SerializeField] public GameObject panelVR;

        private int selectedSkin = 1;
        private readonly Dictionary<int, AvatarSkinRowMeta> rowsByCode = new Dictionary<int, AvatarSkinRowMeta>();

        public int SelectedSkin => selectedSkin;

        void Awake()
        {
            if (confirmButton != null) confirmButton.onClick.AddListener(OnConfirm);
            if (cancelButton != null) cancelButton.onClick.AddListener(OnCancel);

            if (gridContent != null)
            {
                foreach (var row in gridContent.GetComponentsInChildren<AvatarSkinRowMeta>(true))
                {
                    if (!rowsByCode.ContainsKey(row.skinCode))
                        rowsByCode[row.skinCode] = row;
                }
            }

            RefreshRows();
            UpdatePreview();
        }

        void OnEnable()
        {
            RefreshRows();
        }

        //* Public API: open/close the select canvas.
        public void Open() => gameObject.SetActive(true);
        public void Close() => gameObject.SetActive(false);
        public void Toggle() => gameObject.SetActive(!gameObject.activeSelf);

        //* Public API: apply a skin code (1..4) received from server or UI selection.
        //* Issue #23: hooks for the model3d API will call this with the server-returned code.
        public void ApplyAvatarCodeFromServer(int code)
        {
            if (code < 1 || code > 4) return;
            SelectSkin(code);
            ApplySkinToLocalPlayer(code);
        }

        //* Select a skin code (1..4). Applies preview immediately; confirm persists + pushes network.
        public void SelectSkin(int code)
        {
            if (code < 1 || code > 4) return;
            selectedSkin = code;
            RefreshRows();
            UpdatePreview();
        }

        void RefreshRows()
        {
            foreach (var kvp in rowsByCode)
            {
                bool sel = kvp.Key == selectedSkin;
                kvp.Value.checkImage.gameObject.SetActive(sel);
                kvp.Value.rowBg.color = sel ? new Color(0.15f, 0.55f, 1f, 1f) : new Color(0.20f, 0.20f, 0.24f, 1f);
            }
            if (confirmButton != null) confirmButton.interactable = true;
        }

        void UpdatePreview()
        {
            if (previewImage == null) return;
            if (selectedSkin >= 1 && selectedSkin <= 4 && skinTextures.Length >= selectedSkin && skinTextures[selectedSkin - 1] != null)
                previewImage.texture = skinTextures[selectedSkin - 1];
            else
                previewImage.texture = Texture2D.whiteTexture;
        }

        //* Confirm: apply selected skin on local Network_A player, persist, push to network.
        void OnConfirm()
        {
            ApplySkinToLocalPlayer(selectedSkin);
            Close();
        }

        void OnCancel()
        {
            Close();
        }

        //* Finds the local Network_A player under Dedicated_Players_Root and applies the skin code.
        void ApplySkinToLocalPlayer(int code)
        {
            var local = FindLocalNetworkPlayer();
            if (local == null)
            {
                Debug.LogWarning("[AvatarSelectManager] Local Network_A player not found under Dedicated_Players_Root.");
                return;
            }

            var applier = local.GetComponent<MetaAvatarApplier>();
            if (applier == null)
            {
                Debug.LogWarning("[AvatarSelectManager] Local player has no MetaAvatarApplier.");
                return;
            }

            string avatarId = "skin_avatar_" + code;
            applier.ApplyAvatar(avatarId, savePersisted: true);

            Debug.Log("[AvatarSelectManager] Applied skin code " + code + " (" + avatarId + ") to local player.");
        }

        static GameObject FindLocalNetworkPlayer()
        {
            var root = GameObject.Find("Dedicated_Players_Root");
            if (root == null) return null;
            foreach (Transform child in root.transform)
            {
                if (child.name.StartsWith("Local_Player_", StringComparison.Ordinal))
                    return child.gameObject;
            }
            return null;
        }
    }

    //* Metadata attached to each skin selection row in the grid.
    [DisallowMultipleComponent]
    public class AvatarSkinRowMeta : MonoBehaviour
    {
        public int skinCode;
        public Image checkImage;
        public Image rowBg;
    }

    //* Rotates the avatar preview thumbnail (ported from the Rotate script on SkinAvatar.prefab).
    [DisallowMultipleComponent]
    public class AvatarSelectPreviewRotate : MonoBehaviour
    {
        public RectTransform target;
        public float rotationSpeed = 80f;

        void Update()
        {
            if (target == null) return;
            target.Rotate(0f, rotationSpeed * Time.deltaTime, 0f);
        }
    }

    //* Detects platform (PC / mobile / VR) and drives visibility of platform-specific panels.
    [DisallowMultipleComponent]
    public class AvatarSelectPlatformDetector : MonoBehaviour
    {
        public GameObject panelPC;
        public GameObject panelMobile;
        public GameObject panelVR;

        void Awake()
        {
            bool isMobile = Application.isMobilePlatform;
            bool isVR = UnityEngine.XR.XRSettings.enabled;

            if (panelPC != null) panelPC.SetActive(!isMobile && !isVR);
            if (panelMobile != null) panelMobile.SetActive(isMobile && !isVR);
            if (panelVR != null) panelVR.SetActive(isVR);
        }
    }
}
