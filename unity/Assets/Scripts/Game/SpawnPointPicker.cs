// Chooses the ground point where the next monster stands. Map-root local frame (metres, x east,
// z north, origin = miniature centre); plain arrays and an injected random source, so it is
// unit-tested without a scene. Runs once per respawn, never per frame.
//
// Rules, in order of importance:
//   1. inside the shown radius, with a margin so the monster never stands on the rim;
//   2. at least `minSeparation` metres from the previous point, so "a different point" is visible;
//   3. not inside a building (and `clearance` metres clear of one), so it is not buried.
// If no sampled point satisfies all three, rule 3 is dropped, then rule 2.
using System.Collections.Generic;
using ArMap.App;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.Game
{
    public static class SpawnPointPicker
    {
        /// <summary>Monsters stand within this fraction of the shown radius.</summary>
        public const float UsableRadiusFraction = 0.8f;
        const int Attempts = 48;
        // Anything taller than this at a point counts as "a building is here".
        const float OccupiedHeightM = 0.5f;

        public static float UsableRadius(float radiusM) => Mathf.Max(0f, radiusM) * UsableRadiusFraction;

        /// <summary>True when (x, z) is inside the usable part of the shown area.</summary>
        public static bool IsInside(Vector2 point, float radiusM)
        {
            float usable = UsableRadius(radiusM);
            return point.sqrMagnitude <= usable * usable;
        }

        /// <summary>True when a building or roof covers the point or comes within clearance of it.</summary>
        public static bool IsOccupied(IReadOnlyList<LayerMesh> layers, Vector2 point, float clearance)
            => SceneHeightLookup.HeightNear(layers, point.x, point.y, clearance) > OccupiedHeightM;

        /// <summary>Picks a point (x = east, y = north). <paramref name="avoid"/> is the previous
        /// monster's point; pass null for the first monster.</summary>
        public static Vector2 Pick(IReadOnlyList<LayerMesh> layers, float radiusM, Vector2? avoid,
            float minSeparation, float clearance, System.Random random)
        {
            float usable = UsableRadius(radiusM);
            if (usable <= 0f || random == null) return Vector2.zero;
            // A separation as large as the area could never be satisfied: cap it at three quarters of
            // the usable radius, which leaves over 40 % of the disc free even from the centre.
            float separation = avoid.HasValue ? Mathf.Clamp(minSeparation, 0f, usable * 0.75f) : 0f;
            float separationSqr = separation * separation;

            bool haveFallback = false;
            Vector2 fallback = default;
            for (int i = 0; i < Attempts; i++)
            {
                // Uniform over the disc: sqrt on the radius.
                float r = usable * Mathf.Sqrt((float)random.NextDouble());
                float angle = (float)(random.NextDouble() * 2.0 * System.Math.PI);
                var candidate = new Vector2(Mathf.Sin(angle) * r, Mathf.Cos(angle) * r);
                if (avoid.HasValue && (candidate - avoid.Value).sqrMagnitude < separationSqr) continue;
                if (!IsOccupied(layers, candidate, clearance)) return candidate;
                if (!haveFallback)
                {
                    haveFallback = true;
                    fallback = candidate;
                }
            }
            if (haveFallback) return fallback;

            // Not one sample was far enough from the previous point (tiny area): go to the far side.
            Vector2 from = avoid ?? Vector2.zero;
            return from.sqrMagnitude > 1e-6f ? -from.normalized * usable : new Vector2(0f, usable);
        }
    }
}
