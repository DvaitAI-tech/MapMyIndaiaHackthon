// Shows a label for each place of a list. Knows nothing about the model: it is given
//   - the places (PlaceInfo.X / Z, metres east / north of the centre),
//   - a height per place (metres above ground in the same frame; none = all on the ground),
//   - the "place frame": the transform whose local axes are that frame. Its world scale is the
//     map scale. Stage 2 passes the map root (scaled to the miniature); the life-size overlay
//     passes a north-aligned transform with scale 1 and no heights. Nothing else changes.
//
// Labels are NOT children of the place frame, so they never take its scale: every frame each
// label is moved to its point in the world, turned to the viewer and scaled by its depth so that
// it always covers the same part of the view (LabelLayout.WorldPerUnit). Zooming the model
// therefore moves labels but never resizes them. Per frame this is transform writes only: no
// allocation, no mesh or text rebuild. Text is laid out once per Show.
//
// Crowding (LabelLayout.Resolve, a few times a second): plates that would overlap in the view are
// staggered upwards, nearest place first; a place that finds no free height shows only its dot.
//
// Offsets above the point (pin, stagger) are along the view's up axis, not the world's: looking
// steeply down at a floor model a world-vertical stack would collapse onto itself.
//
// No input here at all. Selecting a label later goes through ISelectInput (tap now, ray on glasses).
using System.Collections.Generic;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.App
{
    public sealed class PlaceLabelLayer : MonoBehaviour
    {
        [Tooltip("The viewer's camera (phone camera or headset). Empty = Camera.main.")]
        [SerializeField] Camera viewCamera;
        [SerializeField] PlaceLabelStyle style = new PlaceLabelStyle();
        [Tooltip("Seconds between crowding checks. Positions and sizes are still updated every frame.")]
        [SerializeField, Range(0.05f, 1f)] float declutterInterval = 0.2f;
        [Tooltip("Labels closer to the viewer than this (metres along the view) are hidden.")]
        [SerializeField] float minDepth = 0.05f;

        readonly List<PlaceLabelView> _views = new List<PlaceLabelView>();
        LabelLayout.Item[] _items = new LabelLayout.Item[0];
        Transform _frame;
        int _count;
        float _nextDeclutter;

        /// <summary>Number of labels being shown (plates or dots).</summary>
        public int Count => _count;
        public PlaceLabelStyle Style => style;
        /// <summary>The i-th label, in the order the places were given. For tests and later picking.</summary>
        public PlaceLabelView GetLabel(int index) => _views[index];

        /// <summary>Wires the layer from code (scene builder, tests).</summary>
        public void Configure(Camera viewerCamera, Font font, Material material)
        {
            viewCamera = viewerCamera;
            style.font = font;
            style.material = material;
        }

        /// <summary>Replaces the labels. places are in priority order (the first wins a contested
        /// spot). heights may be null or shorter than places; missing entries count as 0.</summary>
        public void Show(Transform placeFrame, IReadOnlyList<PlaceInfo> places, IReadOnlyList<float> heights = null)
        {
            _frame = placeFrame;
            int wanted = places == null || placeFrame == null ? 0 : places.Count;
            if (_items.Length < wanted) _items = new LabelLayout.Item[wanted];

            int count = 0;
            for (int i = 0; i < wanted; i++)
            {
                PlaceInfo place = places[i];
                if (place == null || string.IsNullOrEmpty(place.Name)) continue;
                if (count == _views.Count) _views.Add(new PlaceLabelView(transform, style));
                PlaceLabelView view = _views[count];
                float height = heights != null && i < heights.Count ? Mathf.Max(0f, heights[i]) : 0f;
                view.LocalPoint = new Vector3(place.X, height, place.Z);
                view.SetContent(place.Name, place.Category, place.DistanceM);
                view.Canvas.sortingOrder = wanted - count; // nearer places draw over farther ones
                view.Root.SetActive(true);
                _items[count].Level = LabelLayout.Collapsed;
                _items[count].Width = view.PlateWidth;
                _items[count].Height = style.PlateHeight;
                count++;
            }
            for (int i = count; i < _views.Count; i++) _views[i].Root.SetActive(false);
            _count = count;
            Refresh(true);
        }

        /// <summary>Removes every label. The objects are kept for the next Show.</summary>
        public void Clear()
        {
            for (int i = 0; i < _views.Count; i++) _views[i].Root.SetActive(false);
            _count = 0;
            _frame = null;
        }

        void Awake()
        {
            if (viewCamera == null) viewCamera = Camera.main;
        }

        void LateUpdate()
        {
            if (_count == 0) return;
            bool declutter = Time.unscaledTime >= _nextDeclutter;
            Refresh(declutter);
        }

        /// <summary>Places every label for the current viewer pose; with declutter also re-decides
        /// which plates show. LateUpdate calls this; tests and the editor preview call it directly.</summary>
        public void Refresh(bool declutter)
        {
            if (_count == 0 || _frame == null || viewCamera == null) return;

            Transform cam = viewCamera.transform;
            Vector3 camPosition = cam.position;
            Vector3 camForward = cam.forward;
            Vector3 camRight = cam.right;
            Vector3 camUp = cam.up;
            Quaternion camRotation = cam.rotation;
            Matrix4x4 projection = viewCamera.projectionMatrix;
            float m11 = projection.m11;
            float aspect = projection.m00 > 1e-6f ? m11 / projection.m00 : 1f;
            LabelLayout.ViewSizeUnits(aspect, style.shortSideUnits, out _, out float unitsHigh);

            for (int i = 0; i < _count; i++)
            {
                PlaceLabelView view = _views[i];
                Vector3 world = _frame.TransformPoint(view.LocalPoint);
                Vector3 offset = world - camPosition;
                float depth = Vector3.Dot(offset, camForward);
                bool inView = depth > minDepth;
                if (view.Canvas.enabled != inView) view.Canvas.enabled = inView;
                float worldPerUnit = 0f;
                if (inView)
                {
                    worldPerUnit = LabelLayout.WorldPerUnit(depth, m11, unitsHigh);
                    view.Transform.SetPositionAndRotation(world, camRotation);
                    view.Transform.localScale = new Vector3(worldPerUnit, worldPerUnit, worldPerUnit);
                }
                if (declutter)
                {
                    bool usable = inView && worldPerUnit > 0f;
                    _items[i].InView = usable;
                    if (usable)
                    {
                        _items[i].X = Vector3.Dot(offset, camRight) / worldPerUnit;
                        _items[i].Y = Vector3.Dot(offset, camUp) / worldPerUnit;
                    }
                }
            }

            if (!declutter) return;
            _nextDeclutter = Time.unscaledTime + declutterInterval;
            LabelLayout.Resolve(_items, _count, style.pinLength, style.LevelStep, style.maxLevels, style.appearMargin, style.keepOverlap);
            for (int i = 0; i < _count; i++) _views[i].SetLevel(_items[i].Level);
        }
    }
}
