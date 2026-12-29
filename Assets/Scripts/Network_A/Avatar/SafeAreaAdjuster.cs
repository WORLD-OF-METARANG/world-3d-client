using UnityEngine;

namespace Network_A.Avatar
{
    //* applies Screen.safeArea as padding to a full-stretch RectTransform so the mobile
    //* selector respects notches and bottom home indicators on WebGL mobile + Android.
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SafeAreaAdjuster : MonoBehaviour
    {
        [SerializeField] private RectTransform target;
        [SerializeField] public bool ApplyLeft = true;
        [SerializeField] public bool ApplyRight = true;
        [SerializeField] public bool ApplyTop = true;
        [SerializeField] public bool ApplyBottom = true;

        private Rect lastSafeArea;
        private int lastScreenW;
        private int lastScreenH;
        private int lastOrientation;

        void OnEnable()
        {
            if (target == null) target = GetComponent<RectTransform>();
            Apply();
        }

        void Update()
        {
            if (Screen.width != lastScreenW || Screen.height != lastScreenH ||
                Screen.orientation.GetHashCode() != lastOrientation ||
                Screen.safeArea != lastSafeArea)
            {
                lastScreenW = Screen.width;
                lastScreenH = Screen.height;
                lastOrientation = Screen.orientation.GetHashCode();
                lastSafeArea = Screen.safeArea;
                Apply();
            }
        }

        void Apply()
        {
            if (target == null) return;
            var area = Screen.safeArea;
            var anchorMin = target.anchorMin;
            var anchorMax = target.anchorMax;
            var size = target.sizeDelta;

            float l = ApplyLeft ? area.x : 0f;
            float r = ApplyRight ? (Screen.width - (area.x + area.width)) : 0f;
            float t = ApplyTop ? (Screen.height - (area.y + area.height)) : 0f;
            float b = ApplyBottom ? area.y : 0f;

            target.offsetMin = new Vector2(l, b);
            target.offsetMax = new Vector2(-r, -t);
        }
    }
}
