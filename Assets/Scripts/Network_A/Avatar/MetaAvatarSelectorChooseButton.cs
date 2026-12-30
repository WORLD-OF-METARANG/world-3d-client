using UnityEngine;

namespace Network_A.Avatar
{
    [DisallowMultipleComponent]
    public sealed class MetaAvatarSelectorChooseButton : MonoBehaviour
    {
        public void SelectFocusedCard()
        {
            MetaAvatarSelectorUI selector = MetaAvatarSelectorUI.Instance;
            if (selector == null)
            {
                Debug.LogError("[MetaAvatarSelectorChooseButton] No MetaAvatarSelectorUI is active in the scene.", this);
                return;
            }

            selector.SelectFocusedCard();
        }
    }
}
