// The info line ("300 m across · 7.1 ha · 1:150 · model 2.0 m") and the enabled state of the
// area / zoom buttons. Driven by MapPlacementController.ViewChanged; rebuilds the string only when
// a displayed value actually changes. No AR SDK references here.
// Phase 2 note: the canvas this lives on is Screen Space Overlay, which does not exist on glasses;
// it will have to become a world-space (or head-locked) canvas there.
using UnityEngine;
using UnityEngine.UI;

namespace ArMap.App
{
    public sealed class MapControlsView : MonoBehaviour
    {
        [SerializeField] MapPlacementController controller;
        [SerializeField] Text infoLabel;
        [SerializeField] Button areaSmallerButton;
        [SerializeField] Button areaLargerButton;
        [SerializeField] Button zoomOutButton;
        [SerializeField] Button zoomInButton;

        int _shownRadius = -1;
        int _shownDenominator = -1;
        int _shownWidthTenths = -1;

        public string InfoText => infoLabel != null ? infoLabel.text : null;

        public void Configure(MapPlacementController mapController, Text info,
            Button areaSmaller, Button areaLarger, Button zoomOut, Button zoomIn)
        {
            controller = mapController;
            infoLabel = info;
            areaSmallerButton = areaSmaller;
            areaLargerButton = areaLarger;
            zoomOutButton = zoomOut;
            zoomInButton = zoomIn;
        }

        void OnEnable()
        {
            if (controller != null) controller.ViewChanged += Refresh;
        }

        void Start() => Refresh();

        void OnDisable()
        {
            if (controller != null) controller.ViewChanged -= Refresh;
        }

        public void Refresh()
        {
            if (controller == null) return;
            float radius = controller.RadiusMetres;
            float width = controller.ModelWidthMetres;

            SetInteractable(areaSmallerButton, controller.CanShrinkArea);
            SetInteractable(areaLargerButton, controller.CanGrowArea);
            SetInteractable(zoomOutButton, MapViewMath.CanZoomOut(width));
            SetInteractable(zoomInButton, MapViewMath.CanZoomIn(width));

            // Compare what would be printed, so a pinch only allocates a string when the text changes.
            int radiusKey = Mathf.RoundToInt(radius);
            int denominatorKey = Mathf.RoundToInt(MapViewMath.ScaleDenominator(radius, width));
            int widthKey = Mathf.RoundToInt(width * (width >= 1f ? 10f : 100f));
            if (radiusKey == _shownRadius && denominatorKey == _shownDenominator && widthKey == _shownWidthTenths) return;
            _shownRadius = radiusKey;
            _shownDenominator = denominatorKey;
            _shownWidthTenths = widthKey;
            if (infoLabel != null) infoLabel.text = MapViewMath.FormatInfo(radius, width);
        }

        static void SetInteractable(Button button, bool value)
        {
            if (button == null || button.interactable == value) return;
            button.interactable = value;
            // Fade label and background together so a button at its limit reads as unavailable.
            var group = button.GetComponent<CanvasGroup>();
            if (group != null) group.alpha = value ? 1f : 0.4f;
        }
    }
}
