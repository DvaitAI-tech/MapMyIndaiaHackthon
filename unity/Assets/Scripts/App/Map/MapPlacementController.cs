// Flow: find the floor -> tap -> anchor -> load the surroundings -> show them on the floor ->
// load the places for the same centre and radius -> label them.
// Area control changes the loaded radius (reloads at the same anchor); zoom control changes only
// the map root's scale. Talks to AR only through IArPlacement and to input only through
// ISelectInput / IZoomInput.
//
// The centre is the start point until SetCentre is called (the place search): the new place is
// loaded at the same anchor with the same radius and zoom, or by the next tap when nothing is on
// the floor yet. The rules are MapCentreState.
//
// Places are a second, independent load: it starts once the model is shown, and its failure
// never touches the model (the message is shown for a few seconds, then the status hides again).
using System;
using System.Collections.Generic;
using System.Threading;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.App
{
    public sealed class MapPlacementController : MonoBehaviour
    {
        public const string SearchingText = "Move phone to find the floor";
        public const string ReadyText = "Tap the floor to place the map";
        public const string LoadingText = "Loading…";
        public const string NoFloorHitText = "Tap on the highlighted floor";
        public const string AnchorFailedText = "Could not anchor the map here. Try another spot.";
        public const string GenericLoadErrorText = "Could not load the map. Tap the floor to try again.";
        public const string GenericReloadErrorText = "Could not load that area.";
        public const string GenericPlacesErrorText = "Could not load place information.";
        public const string NoDataText = "No 3D map data for this place. Search another one.";

        enum State { Searching, Ready, Loading, Placed }

        [Header("Wiring")]
        [Tooltip("Component implementing IArPlacement (ArFoundationPlacement in phase 1).")]
        [SerializeField] MonoBehaviour placementProvider;
        [Tooltip("Component implementing ISelectInput (TouchGestureInput in phase 1).")]
        [SerializeField] MonoBehaviour selectInputProvider;
        [Tooltip("Optional component implementing IZoomInput (TouchGestureInput in phase 1).")]
        [SerializeField] MonoBehaviour zoomInputProvider;
        [SerializeField] LocalSceneRenderer sceneRenderer;
        [SerializeField] StatusView status;
        [Tooltip("Optional. Draws the place labels; it is handed the map root as its frame, nothing else of the model.")]
        [SerializeField] PlaceLabelLayer placeLabels;

        [Header("What to show")]
        [Tooltip("Start centre: MapmyIndia Head Office, Okhla Phase 3. The place search (SetCentre) replaces it at run time; GPS will later.")]
        [SerializeField] double centreLatitude = 28.550716;
        [SerializeField] double centreLongitude = 77.268928;
        [Tooltip("Name shown for the start centre.")]
        [SerializeField] string centreName = "MapmyIndia HO, Okhla";
        [Tooltip("Starting real-world radius around the centre, metres. Snapped to the nearest area step.")]
        [SerializeField] float radiusMetres = MapViewMath.DefaultRadiusM;
        [Tooltip("Starting width of the model on the floor, metres. Scale = this / (2 x radius).")]
        [SerializeField] float modelWidthMetres = MapViewMath.DefaultModelWidthM;

        [Header("Data source")]
        [Tooltip("Off (default): real Mappls data. On: built-in box scene, no network or key needed.")]
        [SerializeField] bool useFakeScene;

        [Header("Places")]
        [Tooltip("Most labels shown at once. The source returns the nearest ones first.")]
        [SerializeField, Range(0, 40)] int maxPlaces = 12;
        [Tooltip("A place this close (metres) to a building is lifted to that building's top, so entrance points do not end up at the foot of the wall.")]
        [SerializeField] float placeHeightSearchMetres = 1.5f;
        [Tooltip("How long a place-loading error stays on the status line, seconds.")]
        [SerializeField] float placesErrorSeconds = 4f;

        IArPlacement _placement;
        ISelectInput _selectInput;
        IZoomInput _zoomInput;
        ILocalSceneSource _source;
        IPlaceSource _placeSource;
        CancellationTokenSource _loadCts;
        CancellationTokenSource _placesCts;
        // A status message that hides itself: the text and when (unscaled time). Null = none.
        string _briefMessage;
        float _briefUntil;
        Transform _anchor;
        Transform _rendererHome;
        State _state;
        string _shownProblem;
        int _radiusIndex;
        // Radius of the scene whose meshes are currently built, 0 when none. The scale uses this
        // one, so the old model keeps its size while a new area is loading.
        float _shownRadius;
        MapCentreState _centre;

        /// <summary>Raised when the selected radius or the model width changes.</summary>
        public event Action ViewChanged;

        /// <summary>Raised whenever a map is shown on the floor: on first placement and after every
        /// area change (the meshes are rebuilt then). Carries the map-root transform (the same frame
        /// the place labels use) and the scene now built. Consumers (e.g. the game layer) should
        /// treat each call as "re-place against this map root"; it may fire several times for one
        /// anchor as the area or the place changes (see MapPlaceChanged). The App assembly never depends on any consumer.</summary>
        public event Action<Transform, LocalScene> MapShown;

        /// <summary>Raised when the map is taken off the floor (reset or a failed first load).</summary>
        public event Action MapRemoved;

        /// <summary>Raised when the selected centre or its name changes (SetCentre, or a failed
        /// load that put the selection back on the map still shown). For the overlay.</summary>
        public event Action CentreChanged;

        /// <summary>Raised immediately BEFORE MapShown when the map about to be announced replaced
        /// a map of ANOTHER place at the same anchor. MapShown alone means "same place, re-place
        /// against the new meshes" (area change); this one means "nothing of the old place is valid
        /// any more". Not raised on a first placement: MapRemoved has said that already.</summary>
        public event Action MapPlaceChanged;

        /// <summary>The map-root transform: the local frame (x east, y up, z north; origin = centre)
        /// that children scale and rotate with. Null until the renderer is wired.</summary>
        public Transform MapRoot => sceneRenderer != null ? sceneRenderer.transform : null;

        public bool IsPlaced => _state == State.Placed;
        /// <summary>Selected real-world radius, metres (what the next or current load uses).</summary>
        public float RadiusMetres => radiusMetres;
        /// <summary>Width of the model on the floor, metres.</summary>
        public float ModelWidthMetres => modelWidthMetres;
        public bool CanShrinkArea => _radiusIndex > 0;
        public bool CanGrowArea => _radiusIndex < MapViewMath.RadiusStepsM.Length - 1;
        /// <summary>Centre the next load uses (and, while a map is shown, the centre of that map).</summary>
        public GeoPoint Centre => CentreState.Selected;
        /// <summary>Display name of that centre. Never null or empty.</summary>
        public string PlaceName => CentreState.SelectedName;
        /// <summary>True when the built-in fake data is used instead of Mappls.</summary>
        public bool UseFakeData => useFakeScene;

        // Made on first use: other components may ask for the centre before our Awake has run.
        MapCentreState CentreState
        {
            get
            {
                if (_centre == null) _centre = new MapCentreState(new GeoPoint(centreLatitude, centreLongitude), centreName);
                return _centre;
            }
        }

        /// <summary>Wires the controller from code (scene builder, tests).</summary>
        public void Configure(MonoBehaviour placement, MonoBehaviour selectInput, MonoBehaviour zoomInput,
            LocalSceneRenderer mapRenderer, StatusView statusView, PlaceLabelLayer labels = null)
        {
            placementProvider = placement;
            selectInputProvider = selectInput;
            zoomInputProvider = zoomInput;
            sceneRenderer = mapRenderer;
            status = statusView;
            placeLabels = labels;
        }

        void Awake()
        {
            _placement = placementProvider as IArPlacement;
            _selectInput = selectInputProvider as ISelectInput;
            _zoomInput = zoomInputProvider as IZoomInput;
            if (_placement == null) Debug.LogError("MapPlacementController: placementProvider must implement IArPlacement.", this);
            if (_selectInput == null) Debug.LogError("MapPlacementController: selectInputProvider must implement ISelectInput.", this);
            _source = SceneSourceFactory.Create(useFakeScene);
            _placeSource = PlaceSourceFactory.Create(useFakeScene);
            _radiusIndex = MapViewMath.NearestRadiusIndex(radiusMetres);
            radiusMetres = MapViewMath.RadiusStepsM[_radiusIndex];
            modelWidthMetres = MapViewMath.ClampModelWidth(modelWidthMetres);
            // The user looks at the model without touching the screen.
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            if (sceneRenderer != null)
            {
                _rendererHome = sceneRenderer.transform.parent;
                sceneRenderer.gameObject.SetActive(false);
            }
        }

        void OnEnable()
        {
            if (_selectInput != null) _selectInput.Selected += OnSelected;
            if (_zoomInput != null) _zoomInput.ZoomBy += ZoomBy;
            EnterSearching();
        }

        void OnDisable()
        {
            if (_selectInput != null) _selectInput.Selected -= OnSelected;
            if (_zoomInput != null) _zoomInput.ZoomBy -= ZoomBy;
            CancelLoad();
        }

        void Update()
        {
            if (_briefMessage != null && Time.unscaledTime >= _briefUntil) EndBriefMessage();
            if (_state != State.Searching || _placement == null) return;

            // AR could not start (unsupported device, AR services missing, camera denied): say so
            // instead of asking the user to keep looking for a floor that will never appear.
            string problem = _placement.StartupProblem;
            if (!ReferenceEquals(problem, _shownProblem))
            {
                _shownProblem = problem;
                if (status != null)
                {
                    if (problem != null) status.ShowError(problem);
                    else status.ShowMessage(SearchingText);
                }
            }
            if (problem != null) return;

            if (_placement.IsFloorDetected)
            {
                _state = State.Ready;
                if (status != null) status.ShowMessage(ReadyText);
            }
        }

        // ---- Buttons -------------------------------------------------------------------------

        /// <summary>Hooked to the Reset button: removes the map and starts over. Area and zoom are kept.</summary>
        public void ResetPlacement()
        {
            CancelLoad();
            RemoveMap();
            EnterSearching();
        }

        /// <summary>"Area −": next smaller radius step.</summary>
        public void ShrinkArea() => SetRadiusIndex(MapViewMath.StepRadiusIndex(_radiusIndex, -1));

        /// <summary>"Area +": next larger radius step.</summary>
        public void GrowArea() => SetRadiusIndex(MapViewMath.StepRadiusIndex(_radiusIndex, +1));

        /// <summary>"Zoom +": model one step wider on the floor.</summary>
        public void ZoomIn() => ZoomBy(MapViewMath.ZoomStepFactor);

        /// <summary>"Zoom −": model one step narrower on the floor.</summary>
        public void ZoomOut() => ZoomBy(1f / MapViewMath.ZoomStepFactor);

        /// <summary>Continuous zoom (pinch). Changes only the scale; nothing is reloaded.</summary>
        public void ZoomBy(float factor)
        {
            float width = MapViewMath.ZoomedModelWidth(modelWidthMetres, factor);
            if (Mathf.Approximately(width, modelWidthMetres)) return;
            modelWidthMetres = width;
            ApplyScale();
            ViewChanged?.Invoke();
        }

        /// <summary>Changes the place the map shows. Radius and zoom are kept. With a map on the
        /// floor (or on its way) the new place is loaded at the same anchor; MapPlaceChanged and
        /// MapShown follow when it is there, and if it cannot be loaded the old map stays and the
        /// centre goes back to it. Before placement the new centre is what the next tap loads.
        /// The same point again only updates the name.</summary>
        public void SetCentre(GeoPoint centre, string placeName)
        {
            if (!MapCentreState.IsValid(centre)) return;
            bool moved = CentreState.Select(centre, placeName);
            CentreChanged?.Invoke();
            if (moved && _anchor != null) LoadAndShow();
        }

        void SetRadiusIndex(int index)
        {
            if (index == _radiusIndex) return;
            _radiusIndex = index;
            radiusMetres = MapViewMath.RadiusStepsM[index];
            ViewChanged?.Invoke();
            // A map is on the floor (or on its way): reload at the same anchor, no new tap.
            // Before placement the new radius is simply what the next tap loads.
            if (_anchor != null) LoadAndShow();
        }

        // ---- Placement -----------------------------------------------------------------------

        void EnterSearching()
        {
            _state = State.Searching;
            _shownProblem = null;
            if (_placement != null) _placement.SetPlaneVisualsVisible(true);
            if (status != null) status.ShowMessage(SearchingText);
        }

        void OnSelected(SelectArgs args)
        {
            if (_state != State.Ready || _placement == null) return;

            Pose hit;
            bool found = args.HasScreenPoint
                ? _placement.TryRaycastFloor(args.ScreenPoint, out hit)
                : _placement.TryRaycastFloor(args.Ray, out hit);
            if (!found)
            {
                if (status != null) status.ShowMessage(NoFloorHitText);
                return;
            }

            Quaternion heading = ComputeMapRotation(hit.position, _placement.ViewerPosition);
            Transform anchor = _placement.CreateAnchor(new Pose(hit.position, heading));
            if (anchor == null)
            {
                if (status != null) status.ShowError(AnchorFailedText);
                return;
            }

            _anchor = anchor;
            _placement.SetPlaneVisualsVisible(false);
            LoadAndShow();
        }

        /// <summary>
        /// THE one place that decides which way the map's +z (north) points in the room.
        /// Step 1: away from the viewer along the floor at placement time.
        /// Step 2: replace the body with a rotation derived from the compass heading.
        /// </summary>
        public static Quaternion ComputeMapRotation(Vector3 mapPosition, Vector3 viewerPosition)
        {
            Vector3 away = mapPosition - viewerPosition;
            away.y = 0f;
            if (away.sqrMagnitude < 1e-6f) return Quaternion.identity;
            return Quaternion.LookRotation(away.normalized, Vector3.up);
        }

        // Loads the selected radius and shows it under the current anchor. Used for the first
        // placement and for every area change; a newer call cancels the one in flight.
        async void LoadAndShow()
        {
            _state = State.Loading;
            if (status != null) status.ShowMessage(LoadingText);

            CancelLoad();
            var cts = new CancellationTokenSource();
            _loadCts = cts;
            float radius = radiusMetres;
            GeoPoint centre = CentreState.Selected;
            string placeName = CentreState.SelectedName;
            try
            {
                float started = Time.realtimeSinceStartup;
                LocalScene scene = await _source.LoadAsync(centre, radius, cts.Token);
                // Reset, another area or place change, disable or destroy while waiting: no longer wanted.
                if (this == null || cts.IsCancellationRequested || _loadCts != cts) return;
                // The Mappls source throws for a place without 3D data; this covers any other source.
                if (!HasGeometry(scene))
                {
                    OnLoadFailed(NoDataText);
                    return;
                }
                LogLoad(scene, Time.realtimeSinceStartup - started);

                ShowMap(scene, radius, centre, placeName);
                _state = State.Placed;
                if (status != null) status.Hide();
                LoadPlaces(scene, radius);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                if (this == null || _loadCts != cts) return;
                if (!(e is MapplsException)) Debug.LogException(e, this);
                else Debug.LogWarning("[ArMap] scene load failed: " + e.Message);
                OnLoadFailed(e is MapplsException ? e.Message : null);
            }
            finally
            {
                if (_loadCts == cts) _loadCts = null;
                cts.Dispose();
            }
        }

        // message: what to tell the user, or null for the generic text.
        void OnLoadFailed(string message)
        {
            if (_shownRadius > 0f)
            {
                // An area or place change failed: keep the map that is already on the floor, and
                // put the radius and the centre back to what that map shows.
                _radiusIndex = MapViewMath.NearestRadiusIndex(_shownRadius);
                radiusMetres = MapViewMath.RadiusStepsM[_radiusIndex];
                bool centreBack = CentreState.Revert();
                _state = State.Placed;
                ShowBriefError(message ?? GenericReloadErrorText);
                ViewChanged?.Invoke();
                if (centreBack) CentreChanged?.Invoke();
            }
            else
            {
                // Nothing on the floor. The selected centre stays, so another tap retries the same
                // place; for a place without data the user searches another one.
                RemoveMap();
                _state = State.Ready;
                if (_placement != null) _placement.SetPlaneVisualsVisible(true);
                if (status != null) status.ShowError(message ?? GenericLoadErrorText);
            }
        }

        /// <summary>False for a scene with nothing to draw (no layer has a triangle).</summary>
        public static bool HasGeometry(LocalScene scene)
        {
            if (scene == null || scene.Layers == null) return false;
            for (int i = 0; i < scene.Layers.Count; i++)
            {
                if (scene.Layers[i] != null && scene.Layers[i].TriangleCount > 0) return true;
            }
            return false;
        }

        // One line per load so a device log shows that the data path ran. Never includes the key.
        void LogLoad(LocalScene scene, float seconds)
        {
            int meshes = scene.Layers == null ? 0 : scene.Layers.Count;
            int triangles = 0;
            for (int i = 0; i < meshes; i++) triangles += scene.Layers[i].TriangleCount;
            Debug.Log($"[ArMap] scene loaded: {(useFakeScene ? "fake" : "mappls")}, centre {scene.Centre}, radius {scene.RadiusM:F0} m, "
                + $"{meshes} meshes, {triangles} triangles, max height {scene.MaxHeightM:F1} m, {seconds * 1000f:F0} ms");
        }

        // ---- Places ------------------------------------------------------------------------

        // Runs after a scene is on the floor. Independent of the scene load: whatever happens
        // here, the model stays. A newer scene load, a reset or a disable cancels it.
        async void LoadPlaces(LocalScene scene, float radius)
        {
            if (placeLabels == null || _placeSource == null || maxPlaces <= 0 || sceneRenderer == null) return;

            CancelPlaces();
            var cts = new CancellationTokenSource();
            _placesCts = cts;
            try
            {
                float started = Time.realtimeSinceStartup;
                IReadOnlyList<PlaceInfo> places = await _placeSource.LoadNearbyAsync(scene.Centre, radius, maxPlaces, cts.Token);
                if (this == null || cts.IsCancellationRequested || _placesCts != cts) return;

                int count = places == null ? 0 : places.Count;
                Debug.Log($"[ArMap] places loaded: {(useFakeScene ? "fake" : "mappls")}, radius {radius:F0} m, {count} places, "
                    + $"{(Time.realtimeSinceStartup - started) * 1000f:F0} ms");
                // Heights come from the scene that is on the floor; the label layer itself never
                // sees the model, only this list of numbers and the map root's transform.
                float[] heights = SceneHeightLookup.HeightsFor(scene, places, placeHeightSearchMetres);
                placeLabels.Show(sceneRenderer.transform, places, heights, radius);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                if (this == null || _placesCts != cts) return;
                if (!(e is MapplsException)) Debug.LogException(e, this);
                else Debug.LogWarning("[ArMap] places failed: " + e.Message);
                ShowBriefError(e is MapplsException ? e.Message : GenericPlacesErrorText);
            }
            finally
            {
                if (_placesCts == cts) _placesCts = null;
                cts.Dispose();
            }
        }

        void CancelPlaces()
        {
            CancellationTokenSource cts = _placesCts;
            _placesCts = null;
            if (cts != null) cts.Cancel();
        }

        void ShowBriefError(string message)
        {
            if (status == null) return;
            status.ShowError(message);
            _briefMessage = message;
            _briefUntil = Time.unscaledTime + Mathf.Max(0.5f, placesErrorSeconds);
        }

        // Hides the brief message unless something else has taken the status line since.
        void EndBriefMessage()
        {
            string message = _briefMessage;
            _briefMessage = null;
            if (status != null && _state == State.Placed && status.IsVisible && status.CurrentText == message) status.Hide();
        }

        // Meshes are rebuilt here and only here: on first placement and on an area change.
        void ShowMap(LocalScene scene, float radius, GeoPoint centre, string placeName)
        {
            if (sceneRenderer == null || _anchor == null) return;
            bool placeReplaced = CentreState.MarkShown(centre, placeName);
            // The labels belong to the scene being replaced; the new ones follow from LoadPlaces.
            if (placeLabels != null) placeLabels.Clear();
            Transform map = sceneRenderer.transform;
            map.SetParent(_anchor, false);
            map.localPosition = Vector3.zero;
            // The anchor was created with the heading, so the map just follows the anchor as the
            // runtime refines it.
            map.localRotation = Quaternion.identity;
            sceneRenderer.Build(scene);
            _shownRadius = radius;
            ApplyScale();
            sceneRenderer.gameObject.SetActive(true);
            // The map root is fully set up (parented, scaled, active): let the game layer place its
            // own children against it. Fired on first placement and on every area or place change.
            if (placeReplaced) MapPlaceChanged?.Invoke();
            MapShown?.Invoke(sceneRenderer.transform, scene);
        }

        // Zoom changes come through here: a transform write, no mesh work.
        void ApplyScale()
        {
            if (sceneRenderer == null || _shownRadius <= 0f) return;
            sceneRenderer.transform.localScale = Vector3.one * MapViewMath.ScaleFor(_shownRadius, modelWidthMetres);
        }

        void RemoveMap()
        {
            _shownRadius = 0f;
            CentreState.MarkRemoved();
            MapRemoved?.Invoke();
            if (placeLabels != null) placeLabels.Clear();
            if (sceneRenderer != null)
            {
                sceneRenderer.Clear();
                sceneRenderer.gameObject.SetActive(false);
                sceneRenderer.transform.SetParent(_rendererHome, false);
            }
            if (_anchor != null)
            {
                if (_placement != null) _placement.ReleaseAnchor(_anchor);
                _anchor = null;
            }
        }

        void CancelLoad()
        {
            CancellationTokenSource cts = _loadCts;
            _loadCts = null;
            if (cts != null) cts.Cancel();
            // Places always belong to one scene load: no scene load in flight, no places load either.
            CancelPlaces();
        }
    }
}
