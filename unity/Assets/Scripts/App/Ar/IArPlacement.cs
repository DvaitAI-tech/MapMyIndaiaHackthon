// The only surface the app uses to talk to an AR runtime. Phase 1 implements it with
// AR Foundation + ARCore (Scripts/App.ArFoundation). Phase 2 (Snapdragon Spaces glasses)
// supplies another implementation; nothing else in ArMap.App may reference an AR SDK.
using UnityEngine;

namespace ArMap.App
{
    public interface IArPlacement
    {
        /// <summary>Null while AR is starting or running normally. Otherwise a short message the user
        /// can act on (device unsupported, AR services missing, camera permission denied). The same
        /// string instance is returned while the problem is unchanged.</summary>
        string StartupProblem { get; }

        /// <summary>True once at least one upward-facing horizontal surface is tracked.</summary>
        bool IsFloorDetected { get; }

        /// <summary>World position of the viewer (phone camera or headset).</summary>
        Vector3 ViewerPosition { get; }

        /// <summary>Raycast from a screen point (handheld). Pose is in world space, on the floor.</summary>
        bool TryRaycastFloor(Vector2 screenPoint, out Pose pose);

        /// <summary>Raycast along a world ray (controller, hand or gaze ray on glasses).</summary>
        bool TryRaycastFloor(Ray worldRay, out Pose pose);

        /// <summary>Creates a tracked anchor at the pose. The returned transform is kept in place by
        /// the AR runtime; parent content under it. Returns null if the runtime refuses.</summary>
        Transform CreateAnchor(Pose pose);

        /// <summary>Destroys an anchor made by CreateAnchor. Children must be detached first.</summary>
        void ReleaseAnchor(Transform anchor);

        /// <summary>Shows or hides the detected-surface visuals. Surface tracking keeps running
        /// either way, so anchors attached to a surface keep being refined.</summary>
        void SetPlaneVisualsVisible(bool visible);
    }
}
