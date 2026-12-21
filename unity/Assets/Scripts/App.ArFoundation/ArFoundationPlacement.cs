// AR Foundation implementation of IArPlacement. This assembly is the only app code that
// references AR Foundation; it is provider-neutral (ARCore now, any AR Foundation provider later).
// A runtime without AR Foundation gets its own IArPlacement implementation instead of this file.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace ArMap.App.ArFoundation
{
    public sealed class ArFoundationPlacement : MonoBehaviour, IArPlacement
    {
        [SerializeField] ARPlaneManager planeManager;
        [SerializeField] ARRaycastManager raycastManager;
        [SerializeField] ARAnchorManager anchorManager;
        [Tooltip("The AR camera (phone) or head transform.")]
        [SerializeField] Transform viewer;

        readonly List<ARRaycastHit> _hits = new List<ARRaycastHit>(8);
        ARPlane _lastHitPlane;
        Vector3 _lastHitPosition;
        bool _planesVisible = true;

        public void Configure(ARPlaneManager planes, ARRaycastManager raycasts, ARAnchorManager anchors, Transform viewerTransform)
        {
            planeManager = planes;
            raycastManager = raycasts;
            anchorManager = anchors;
            viewer = viewerTransform;
        }

        const string UnsupportedText = "AR is not supported on this device.";
        const string NeedsInstallText = "Google Play Services for AR must be installed or updated, then restart the app.";
        const string NoCameraText = "Camera permission is needed. Allow it in Settings, then restart the app.";

        public string StartupProblem
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // Only meaningful once the session has had a chance to ask for the permission.
                if (ARSession.state >= ARSessionState.Ready && ARSession.state < ARSessionState.SessionTracking
                    && Time.timeSinceLevelLoad > 5f
                    && !UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera))
                    return NoCameraText;
#endif
                switch (ARSession.state)
                {
                    case ARSessionState.Unsupported: return UnsupportedText;
                    case ARSessionState.NeedsInstall: return NeedsInstallText;
                    default: return null;
                }
            }
        }

        public bool IsFloorDetected
        {
            get
            {
                if (planeManager == null) return false;
                // Struct enumerator: no allocation.
                foreach (ARPlane plane in planeManager.trackables)
                {
                    if (IsFloor(plane)) return true;
                }
                return false;
            }
        }

        public Vector3 ViewerPosition => viewer != null ? viewer.position : Vector3.zero;

        public bool TryRaycastFloor(Vector2 screenPoint, out Pose pose)
        {
            _hits.Clear();
            if (raycastManager == null || !raycastManager.Raycast(screenPoint, _hits, TrackableType.PlaneWithinPolygon))
            {
                pose = default;
                return false;
            }
            return TakeFirstFloorHit(out pose);
        }

        public bool TryRaycastFloor(Ray worldRay, out Pose pose)
        {
            _hits.Clear();
            if (raycastManager == null || !raycastManager.Raycast(worldRay, _hits, TrackableType.PlaneWithinPolygon))
            {
                pose = default;
                return false;
            }
            return TakeFirstFloorHit(out pose);
        }

        public Transform CreateAnchor(Pose pose)
        {
            if (anchorManager == null) return null;

            // Prefer an anchor attached to the plane that was hit: it follows the plane as the
            // runtime refines the floor height.
            if (_lastHitPlane != null && (pose.position - _lastHitPosition).sqrMagnitude < 1e-6f)
            {
                ARAnchor attached = anchorManager.AttachAnchor(_lastHitPlane, pose);
                if (attached != null) return Keep(attached);
            }

            var go = new GameObject("Map Anchor");
            go.transform.SetPositionAndRotation(pose.position, pose.rotation);
            ARAnchor anchor = go.AddComponent<ARAnchor>();
            if (!anchor.enabled) // AR Foundation disables the component when the subsystem refuses it.
            {
                Destroy(go);
                return null;
            }
            return Keep(anchor);
        }

        // The map is parented under the anchor. If the runtime drops the anchor (session reset),
        // AR Foundation must not destroy the GameObject and the map with it; ReleaseAnchor does that.
        static Transform Keep(ARAnchor anchor)
        {
            anchor.destroyOnRemoval = false;
            return anchor.transform;
        }

        public void ReleaseAnchor(Transform anchor)
        {
            if (anchor != null) Destroy(anchor.gameObject);
        }

        public void SetPlaneVisualsVisible(bool visible)
        {
            _planesVisible = visible;
            if (planeManager == null) return;
            // Only the visuals are hidden. The manager stays enabled: disabling it stops the plane
            // subsystem, and the map anchor is attached to one of these planes.
            foreach (ARPlane plane in planeManager.trackables)
                plane.gameObject.SetActive(visible);
        }

        void OnEnable()
        {
            if (planeManager != null) planeManager.trackablesChanged.AddListener(OnPlanesChanged);
        }

        void OnDisable()
        {
            if (planeManager != null) planeManager.trackablesChanged.RemoveListener(OnPlanesChanged);
        }

        // Planes that arrive after the visuals were hidden must not pop up.
        void OnPlanesChanged(ARTrackablesChangedEventArgs<ARPlane> args)
        {
            if (_planesVisible) return;
            foreach (ARPlane plane in args.added)
                plane.gameObject.SetActive(false);
        }

        bool TakeFirstFloorHit(out Pose pose)
        {
            for (int i = 0; i < _hits.Count; i++) // closest first
            {
                ARRaycastHit hit = _hits[i];
                var plane = hit.trackable as ARPlane;
                if (plane != null && !IsFloor(plane)) continue;
                _lastHitPlane = plane;
                _lastHitPosition = hit.pose.position;
                pose = hit.pose;
                return true;
            }
            pose = default;
            return false;
        }

        static bool IsFloor(ARPlane plane)
        {
            return plane != null
                && plane.alignment == PlaneAlignment.HorizontalUp
                && plane.trackingState != TrackingState.None
                && plane.subsumedBy == null;
        }
    }
}
