// Which place is the viewer looking at? Pure arithmetic, unit-tested, allocation-free.
//
// The gaze is a ray (the centre of the phone screen now; a head, controller or hand ray on glasses)
// and every place is a point, both in the SAME frame (the place frame: metres, x east, y up,
// z north). The place looked at is the one whose point is nearest to the ray, if that is within
// `pickRadius` metres. The distance is measured to the ray, not to where the ray meets the
// ground: a label on a 40 m roof seen at an angle is 40 m away from that ground point but exactly
// on the ray.
//
// Hysteresis, so the label does not flicker between two places or at the edge of the radius:
//   * the current place is kept until its distance exceeds `releaseRadius` (larger than pickRadius);
//   * while it is kept, another place takes over only when it is clearly nearer:
//     its distance is below `switchRatio` times the current one's.
using UnityEngine;

namespace ArMap.App
{
    public static class GazePicker
    {
        public const int None = -1;

        /// <summary>Distance from a point to a ray. direction must be normalised. Points behind
        /// the origin are measured to the origin.</summary>
        public static float DistanceToRay(Vector3 origin, Vector3 direction, Vector3 point)
        {
            Vector3 to = point - origin;
            float along = Vector3.Dot(to, direction);
            if (along <= 0f) return to.magnitude;
            return (to - direction * along).magnitude;
        }

        /// <summary>Index of the place looked at, or None.</summary>
        /// <param name="points">Place points; the first `count` are used.</param>
        /// <param name="current">The index picked last time, or None.</param>
        public static int Pick(Vector3 origin, Vector3 direction, Vector3[] points, int count,
            float pickRadius, float releaseRadius, float switchRatio, int current)
        {
            if (points == null || count <= 0) return None;
            if (count > points.Length) count = points.Length;
            float length = direction.magnitude;
            if (!(length > 1e-6f) || !(pickRadius > 0f)) return None;
            direction /= length;
            if (releaseRadius < pickRadius) releaseRadius = pickRadius;

            int best = None;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                float d = DistanceToRay(origin, direction, points[i]);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }

            if (current >= 0 && current < count)
            {
                float currentDistance = DistanceToRay(origin, direction, points[current]);
                if (currentDistance <= releaseRadius)
                {
                    bool clearlyNearer = best != current && bestDistance <= pickRadius
                        && bestDistance < currentDistance * Mathf.Clamp01(switchRatio);
                    return clearlyNearer ? best : current;
                }
            }
            return bestDistance <= pickRadius ? best : None;
        }

        /// <summary>Pick radius in place-frame metres for an area: a fraction of the area's radius,
        /// never below a floor (so a 50 m area is not fiddly).</summary>
        public static float PickRadius(float areaRadiusM, float fraction, float minimumM)
        {
            return Mathf.Max(minimumM, areaRadiusM * fraction);
        }
    }
}
