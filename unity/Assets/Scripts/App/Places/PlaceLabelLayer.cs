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
// THE LABEL WHERE YOU LOOK (gazeLabel, on by default): a few times a second the gaze ray (centre
// of the view; any ray on glasses, see GazeRay) is tested against the place points (GazePicker,
// with hysteresis). The place looked at gets one large highlighted label with its name, category
// and distance from the centre; nothing near the ray = no highlighted label. `reticle` (a small
// mark in the middle of the screen) is shown while there are places to look at and turns to the
// highlight colour while one is picked.
//
// What the OTHER places show is `otherLabels`:
//   Dots    (default) only their dot, so the view stays clear and the dots say where to look
//   Plates  their name plates as before, decluttered (LabelLayout.Resolve, a few times a second:
//           overlapping plates are staggered upwards, nearest place first, or collapse to a dot)
//   Hidden  nothing
//
// Offsets above the point (pin, stagger) are along the view's up axis, not the world's: looking
// steeply down at a floor model a world-vertical stack would collapse onto itself.
//
// No input here at all. Selecting a label later goes through ISelectInput (tap now, ray on glasses).
using System;
using System.Collections.Generic;
using ArMap.Mappls;
using UnityEngine;
using UnityEngine.UI;

namespace ArMap.App
{
    public sealed class PlaceLabelLayer : MonoBehaviour
    {
        public enum OtherLabels { Dots, Plates, Hidden }

        [Tooltip("The viewer's camera (phone camera or headset). Empty = Camera.main.")]
        [SerializeField] Camera viewCamera;
        [SerializeField] PlaceLabelStyle style = new PlaceLabelStyle();
        [Tooltip("Seconds between crowding checks. Positions and sizes are still updated every frame.")]
        [SerializeField, Range(0.05f, 1f)] float declutterInterval = 0.2f;
        [Tooltip("Labels closer to the viewer than this (metres along the view) are hidden.")]
        [SerializeField] float minDepth = 0.05f;

        [Header("Label where you look")]
        [Tooltip("On: the place at the centre of the view gets a large highlighted label.")]
        [SerializeField] bool gazeLabel = true;
        [Tooltip("What the places that are not looked at show.")]
        [SerializeField] OtherLabels otherLabels = OtherLabels.Dots;
        [SerializeField] PlaceLabelStyle gazeStyle = PlaceLabelStyle.Highlighted();
        [Tooltip("A place is picked when the gaze ray passes within this fraction of the area radius of it.")]
        [SerializeField, Range(0.02f, 0.5f)] float gazePickFraction = 0.12f;
        [Tooltip("Lower limit of that distance, real-world metres.")]
        [SerializeField, Min(0f)] float gazeMinPickMetres = 4f;
        [Tooltip("The picked place is kept until the ray is this many times the pick distance away.")]
        [SerializeField, Range(1f, 3f)] float gazeReleaseFactor = 1.4f;
        [Tooltip("Another place takes over only when its distance is below this fraction of the picked one's.")]
        [SerializeField, Range(0.1f, 1f)] float gazeSwitchRatio = 0.6f;
        [Tooltip("Seconds between gaze checks.")]
        [SerializeField, Range(0.05f, 1f)] float gazeInterval = 0.15f;
        [Tooltip("Optional. Mark in the middle of the screen, shown while there are places to look at.")]
        [SerializeField] GameObject reticle;
        [SerializeField] Color reticleIdleColor = new Color(1f, 1f, 1f, 0.75f);
        [SerializeField] Color reticleLockedColor = new Color(1f, 0.86f, 0.2f, 1f);

        readonly List<PlaceLabelView> _views = new List<PlaceLabelView>();
        LabelLayout.Item[] _items = new LabelLayout.Item[0];
        Vector3[] _points = new Vector3[0];
        PlaceInfo[] _places = new PlaceInfo[0];
        Transform _frame;
        int _count;
        float _nextDeclutter;

        PlaceLabelView _gazeView;
        Graphic[] _reticleGraphics;
        int _gazeIndex = GazePicker.None;
        float _gazePickRadius;
        float _nextGaze;
        bool _reticleLocked;

        /// <summary>Number of labels being shown (plates or dots).</summary>
        public int Count => _count;
        public PlaceLabelStyle Style => style;
        public PlaceLabelStyle GazeStyle => gazeStyle;
        /// <summary>The i-th label, in the order the places were given. For tests and later picking.</summary>
        public PlaceLabelView GetLabel(int index) => _views[index];

        /// <summary>Index (as for GetLabel) of the place being looked at, or GazePicker.None.</summary>
        public int GazeIndex => _gazeIndex;
        /// <summary>The place being looked at, or null.</summary>
        public PlaceInfo GazePlace => _gazeIndex >= 0 ? _places[_gazeIndex] : null;
        /// <summary>The highlighted label. Null until a place has been looked at once.</summary>
        public PlaceLabelView GazeLabel => _gazeView;
        /// <summary>Distance from the gaze ray, in place-frame metres, within which a place is picked.</summary>
        public float GazePickRadius => _gazePickRadius;

        /// <summary>Where the viewer is looking, as a world ray. Null (default) = the centre of
        /// the view camera. Glasses set this to the head, controller or hand ray.</summary>
        public Func<Ray> GazeRay { get; set; }

        /// <summary>Wires the layer from code (scene builder, tests).</summary>
        public void Configure(Camera viewerCamera, Font font, Material material, GameObject reticleMark = null)
        {
            viewCamera = viewerCamera;
            style.font = font;
            style.material = material;
            gazeStyle.font = font;
            gazeStyle.material = material;
            reticle = reticleMark;
            _reticleGraphics = null;
        }

        /// <summary>Switches the gaze label and what the other places show. Applies at once.</summary>
        public void SetMode(bool lookAtLabel, OtherLabels others)
        {
            gazeLabel = lookAtLabel;
            otherLabels = others;
            if (!gazeLabel) SetGaze(GazePicker.None);
            RefreshReticle();
            if (_count > 0)
            {
                UpdateGaze();
                Refresh(true);
            }
        }

        /// <summary>Replaces the labels. places are in priority order (the first wins a contested
        /// spot). heights may be null or shorter than places; missing entries count as 0.
        /// areaRadiusM is the radius the places were loaded for (it sizes the gaze pick distance);
        /// 0 or less = the distance of the farthest place.</summary>
        public void Show(Transform placeFrame, IReadOnlyList<PlaceInfo> places, IReadOnlyList<float> heights = null, float areaRadiusM = 0f)
        {
            _frame = placeFrame;
            int wanted = places == null || placeFrame == null ? 0 : places.Count;
            if (_items.Length < wanted)
            {
                _items = new LabelLayout.Item[wanted];
                _points = new Vector3[wanted];
                _places = new PlaceInfo[wanted];
            }

            int count = 0;
            float farthest = 0f;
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
                _points[count] = view.LocalPoint;
                _places[count] = place;
                farthest = Mathf.Max(farthest, Mathf.Sqrt(place.X * place.X + place.Z * place.Z));
                count++;
            }
            for (int i = count; i < _views.Count; i++) _views[i].Root.SetActive(false);
            for (int i = count; i < _places.Length; i++) _places[i] = null;
            _count = count;
            _gazePickRadius = GazePicker.PickRadius(areaRadiusM > 0f ? areaRadiusM : farthest, gazePickFraction, gazeMinPickMetres);

            SetGaze(GazePicker.None); // the indices belong to the old list
            RefreshReticle();
            UpdateGaze();
            Refresh(true);
        }

        /// <summary>Removes every label. The objects are kept for the next Show.</summary>
        public void Clear()
        {
            for (int i = 0; i < _views.Count; i++) _views[i].Root.SetActive(false);
            for (int i = 0; i < _places.Length; i++) _places[i] = null;
            _count = 0;
            _frame = null;
            SetGaze(GazePicker.None);
            RefreshReticle();
        }

        void Awake()
        {
            if (viewCamera == null) viewCamera = Camera.main;
            RefreshReticle();
        }

        void OnDisable()
        {
            if (reticle != null && reticle.activeSelf) reticle.SetActive(false);
        }

        void OnEnable() => RefreshReticle();

        void LateUpdate()
        {
            if (_count == 0) return;
            float now = Time.unscaledTime;
            if (gazeLabel && now >= _nextGaze) UpdateGaze();
            Refresh(now >= _nextDeclutter);
        }

        // ---- Gaze ----------------------------------------------------------------------------

        /// <summary>Re-decides which place is looked at. LateUpdate calls this a few times a
        /// second; tests call it directly. No allocation unless the picked place changes (then the
        /// highlighted label's text is laid out).</summary>
        public void UpdateGaze()
        {
            _nextGaze = Time.unscaledTime + gazeInterval;
            if (!gazeLabel || _count == 0 || _frame == null)
            {
                SetGaze(GazePicker.None);
                return;
            }

            Ray ray;
            if (GazeRay != null) ray = GazeRay();
            else if (viewCamera != null) ray = viewCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            else
            {
                SetGaze(GazePicker.None);
                return;
            }

            // The one conversion into the place frame; the picker works in its metres.
            Vector3 origin = _frame.InverseTransformPoint(ray.origin);
            Vector3 direction = _frame.InverseTransformDirection(ray.direction);
            SetGaze(GazePicker.Pick(origin, direction, _points, _count,
                _gazePickRadius, _gazePickRadius * gazeReleaseFactor, gazeSwitchRatio, _gazeIndex));
        }

        void SetGaze(int index)
        {
            if (index == _gazeIndex) return;
            _gazeIndex = index;
            if (index < 0)
            {
                if (_gazeView != null && _gazeView.Root.activeSelf) _gazeView.Root.SetActive(false);
            }
            else
            {
                if (_gazeView == null)
                {
                    _gazeView = new PlaceLabelView(transform, gazeStyle);
                    _gazeView.Root.name = "Gaze Label";
                    _gazeView.Canvas.sortingOrder = 1000; // over every other label
                }
                PlaceInfo place = _places[index];
                _gazeView.LocalPoint = _points[index];
                _gazeView.SetContent(place.Name, place.Category, place.DistanceM);
                _gazeView.SetLevel(0);
                if (!_gazeView.Root.activeSelf) _gazeView.Root.SetActive(true);
            }
            RefreshReticle();
        }

        // Shown while there is something to look at; coloured while a place is picked.
        void RefreshReticle()
        {
            if (reticle == null) return;
            bool show = gazeLabel && _count > 0 && enabled && gameObject.activeInHierarchy;
            if (reticle.activeSelf != show) reticle.SetActive(show);
            if (!show) return;
            bool locked = _gazeIndex >= 0;
            if (_reticleGraphics == null)
            {
                _reticleGraphics = reticle.GetComponentsInChildren<Graphic>(true);
                _reticleLocked = !locked; // force the first colouring
            }
            if (locked == _reticleLocked) return;
            _reticleLocked = locked;
            Color colour = locked ? reticleLockedColor : reticleIdleColor;
            for (int i = 0; i < _reticleGraphics.Length; i++) _reticleGraphics[i].color = colour;
        }

        // ---- Placement -----------------------------------------------------------------------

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
            bool othersDrawn = otherLabels != OtherLabels.Hidden;

            for (int i = 0; i < _count; i++)
            {
                PlaceLabelView view = _views[i];
                Vector3 world = _frame.TransformPoint(view.LocalPoint);
                Vector3 offset = world - camPosition;
                float depth = Vector3.Dot(offset, camForward);
                bool inView = depth > minDepth;
                // The place looked at is drawn by the highlighted label instead of its own.
                bool drawn = inView && othersDrawn && i != _gazeIndex;
                if (view.Canvas.enabled != drawn) view.Canvas.enabled = drawn;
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

            if (_gazeIndex >= 0 && _gazeView != null)
            {
                Vector3 world = _frame.TransformPoint(_gazeView.LocalPoint);
                float depth = Vector3.Dot(world - camPosition, camForward);
                bool inView = depth > minDepth;
                if (_gazeView.Canvas.enabled != inView) _gazeView.Canvas.enabled = inView;
                if (inView)
                {
                    LabelLayout.ViewSizeUnits(aspect, gazeStyle.shortSideUnits, out _, out float gazeUnitsHigh);
                    float worldPerUnit = LabelLayout.WorldPerUnit(depth, m11, gazeUnitsHigh);
                    _gazeView.Transform.SetPositionAndRotation(world, camRotation);
                    _gazeView.Transform.localScale = new Vector3(worldPerUnit, worldPerUnit, worldPerUnit);
                }
            }

            if (!declutter) return;
            _nextDeclutter = Time.unscaledTime + declutterInterval;
            if (otherLabels == OtherLabels.Plates)
            {
                LabelLayout.Resolve(_items, _count, style.pinLength, style.LevelStep, style.maxLevels, style.appearMargin, style.keepOverlap);
                for (int i = 0; i < _count; i++) _views[i].SetLevel(_items[i].Level);
            }
            else
            {
                for (int i = 0; i < _count; i++)
                {
                    _items[i].Level = LabelLayout.Collapsed;
                    _views[i].SetLevel(LabelLayout.Collapsed);
                }
            }
        }
    }
}
