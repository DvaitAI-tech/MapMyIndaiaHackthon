// Keeps a full-screen RectTransform inside the display's safe area (status bar, camera cut-out,
// gesture bar). Put all overlay UI under it. Re-applies only when the safe area changes.
using UnityEngine;

namespace ArMap.App
{
    [RequireComponent(typeof(RectTransform))]
    public sealed class SafeAreaFitter : MonoBehaviour
    {
        Rect _applied;
        int _appliedWidth;
        int _appliedHeight;

        void OnEnable() => Apply();

        void Update()
        {
            if (Screen.safeArea != _applied || Screen.width != _appliedWidth || Screen.height != _appliedHeight)
                Apply();
        }

        void Apply()
        {
            Rect safe = Screen.safeArea;
            _applied = safe;
            _appliedWidth = Screen.width;
            _appliedHeight = Screen.height;
            if (Screen.width <= 0 || Screen.height <= 0) return;

            var rect = (RectTransform)transform;
            rect.anchorMin = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
            rect.anchorMax = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }
    }
}
