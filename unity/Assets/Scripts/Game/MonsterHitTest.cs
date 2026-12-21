// "Did this tap hit the monster, and could the user actually see what they tapped?"
//
// Everything is in the MAP-ROOT LOCAL frame (metres, x east, y up, z north): the caller brings the
// world ray into that frame once (Transform.InverseTransformPoint / InverseTransformDirection of the
// map root, which handles the anchor pose, the heading and the uniform zoom scale), and from then on
// the monster's position and the LocalScene triangle arrays are used as they are. No physics, no
// colliders, no Unity objects: a tap is a rare event and a scene is at most a few thousand
// triangles, so a brute-force loop is cheap, allocation-free and unit-tested directly.
//
// What counts as an occluder matches what the renderer draws in front of the monster: the solid
// layers (building, roof, bridge) are opaque, write depth and are drawn with back faces culled
// (ArMap/Flat, Cull Back), so only FRONT faces block. A building cut open at the edge of the area
// is see-through from its open side on screen, and is see-through here too.
using System.Collections.Generic;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.Game
{
    public enum TapResult
    {
        /// <summary>The ray does not go near the monster.</summary>
        Miss,
        /// <summary>The ray goes to the monster but a building is in front of that part of it.</summary>
        Blocked,
        /// <summary>The ray reaches a visible part of the monster.</summary>
        Hit,
    }

    public static class MonsterHitTest
    {
        /// <summary>True for the layers that hide what is behind them.</summary>
        public static bool IsOccluder(string layer) => layer == "building" || layer == "roof" || layer == "bridge";

        /// <summary>
        /// THE one place where a world ray enters the map-root local frame. The map root is only ever
        /// moved, rotated and UNIFORMLY scaled (anchor pose, heading, zoom), so the origin takes the
        /// full inverse transform and the direction takes the inverse rotation and stays unit length.
        /// </summary>
        public static void ToMapLocal(Transform mapRoot, Ray worldRay, out Vector3 origin, out Vector3 direction)
        {
            origin = mapRoot.InverseTransformPoint(worldRay.origin);
            direction = mapRoot.InverseTransformDirection(worldRay.direction).normalized;
        }

        /// <summary>
        /// Tests one select ray against the monster and the scene.
        /// The monster is an upright capsule standing on <paramref name="feet"/>.
        /// <paramref name="aimAssistTan"/> is the tangent of the aim-assist angle: the ray may pass the
        /// capsule by that angle and still count (a fingertip is wider than a far-away monster).
        ///  - Ray through the capsule: the hit point is where the ray enters it; any occluder in front
        ///    of that point along the same ray blocks the tap. This is exactly the pixel the user tapped.
        ///  - Ray beside the capsule (aim assist): the aim point is the capsule surface nearest the
        ///    ray; it must be visible from the ray origin, so assist never reaches behind a building.
        /// <paramref name="direction"/> must be normalised.
        /// </summary>
        public static TapResult Evaluate(Vector3 origin, Vector3 direction, Vector3 feet, float height, float radius,
            float aimAssistTan, IReadOnlyList<LayerMesh> layers)
            => Evaluate(origin, direction, feet, height, radius, aimAssistTan, layers, out _);

        /// <summary>As above; <paramref name="aimDistance"/> is how far along the ray (local metres)
        /// the monster is reached or would be reached, for choosing between several monsters.
        /// Meaningless on a Miss.</summary>
        public static TapResult Evaluate(Vector3 origin, Vector3 direction, Vector3 feet, float height, float radius,
            float aimAssistTan, IReadOnlyList<LayerMesh> layers, out float aimDistance)
        {
            aimDistance = 0f;
            if (!(height > 0f) || !(radius > 0f)) return TapResult.Miss;
            float r = Mathf.Min(radius, height * 0.5f);
            Vector3 a = new Vector3(feet.x, feet.y + r, feet.z);
            Vector3 b = new Vector3(feet.x, feet.y + height - r, feet.z);

            ClosestRayToSegment(origin, direction, a, b, out float t, out Vector3 onAxis);
            Vector3 onRay = origin + direction * t;
            float distance = Vector3.Distance(onRay, onAxis);
            float assist = aimAssistTan > 0f ? aimAssistTan * t : 0f;
            if (distance > r + assist) return TapResult.Miss;

            Vector3 aimDirection;
            if (distance <= r)
            {
                // Entry point of the tapped ray into the capsule (exact for the sphere around the
                // nearest axis point, which is the capsule's cross-section there).
                aimDirection = direction;
                aimDistance = t - Mathf.Sqrt(r * r - distance * distance);
                if (aimDistance <= 0f)
                {
                    aimDistance = 0f;
                    return TapResult.Hit; // the viewer is touching the monster
                }
            }
            else
            {
                Vector3 surface = onAxis + (onRay - onAxis) * (r / distance);
                Vector3 toSurface = surface - origin;
                aimDistance = toSurface.magnitude;
                if (aimDistance <= 1e-6f) return TapResult.Hit;
                aimDirection = toSurface / aimDistance;
            }

            return TryHitOccluder(layers, origin, aimDirection, aimDistance, out _) ? TapResult.Blocked : TapResult.Hit;
        }

        /// <summary>
        /// M5, several monsters: which one does this select reach? Each live monster is tested on
        /// its own against the buildings (<see cref="Evaluate(Vector3, Vector3, Vector3, float, float, float, IReadOnlyList{LayerMesh}, out float)"/>);
        /// of those the ray reaches, the nearest along the ray wins. Only buildings block: a monster
        /// standing in front of another never shields it, the nearer one simply takes the hit.
        /// Returns the index into <paramref name="monsters"/>, or -1 with <paramref name="result"/>
        /// = Blocked (the ray went to a monster but every such monster is behind a building) or
        /// Miss. Null and dead entries are skipped. No allocation.
        /// </summary>
        public static int Select(Vector3 origin, Vector3 direction, IReadOnlyList<IMonster> monsters,
            float aimAssistTan, IReadOnlyList<LayerMesh> layers, out TapResult result)
        {
            result = TapResult.Miss;
            int best = -1;
            float bestDistance = float.MaxValue;
            if (monsters == null) return -1;
            for (int i = 0; i < monsters.Count; i++)
            {
                IMonster monster = monsters[i];
                if (monster == null || !monster.IsAlive) continue;
                TapResult one = Evaluate(origin, direction, monster.LocalPosition, monster.HeightMetres,
                    monster.RadiusMetres, aimAssistTan, layers, out float distance);
                if (one == TapResult.Hit)
                {
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = i;
                    }
                }
                else if (one == TapResult.Blocked && best < 0)
                {
                    result = TapResult.Blocked;
                }
            }
            if (best >= 0) result = TapResult.Hit;
            return best;
        }

        /// <summary>Nearest front-facing occluder triangle along the ray, closer than
        /// <paramref name="maxDistance"/>. <paramref name="direction"/> must be normalised.</summary>
        public static bool TryHitOccluder(IReadOnlyList<LayerMesh> layers, Vector3 origin, Vector3 direction,
            float maxDistance, out float hitDistance)
        {
            hitDistance = maxDistance;
            bool found = false;
            if (layers == null) return false;
            for (int i = 0; i < layers.Count; i++)
            {
                LayerMesh layer = layers[i];
                if (layer == null || !IsOccluder(layer.Layer)) continue;
                if (TryHitLayer(layer, origin, direction, ref hitDistance)) found = true;
            }
            return found;
        }

        // Möller–Trumbore against every triangle of one layer. `nearest` goes in as the furthest
        // distance that still counts and comes out as the nearest hit.
        static bool TryHitLayer(LayerMesh layer, Vector3 o, Vector3 d, ref float nearest)
        {
            float[] p = layer.Positions;
            int[] idx = layer.Indices;
            if (p == null || idx == null) return false;
            int vertexCount = p.Length / 3;
            bool found = false;
            for (int k = 0; k + 2 < idx.Length; k += 3)
            {
                int ia = idx[k], ib = idx[k + 1], ic = idx[k + 2];
                if ((uint)ia >= (uint)vertexCount || (uint)ib >= (uint)vertexCount || (uint)ic >= (uint)vertexCount) continue;
                ia *= 3; ib *= 3; ic *= 3;
                float ax = p[ia], ay = p[ia + 1], az = p[ia + 2];
                float e1x = p[ib] - ax, e1y = p[ib + 1] - ay, e1z = p[ib + 2] - az;
                float e2x = p[ic] - ax, e2y = p[ic + 1] - ay, e2z = p[ic + 2] - az;

                // h = d x e2
                float hx = d.y * e2z - d.z * e2y;
                float hy = d.z * e2x - d.x * e2z;
                float hz = d.x * e2y - d.y * e2x;
                // det = e1 . (d x e2) = -d . (e1 x e2). The contract's front faces are clockwise, so
                // in Unity's left-handed frame e1 x e2 points at the viewer of a front face and det
                // is positive exactly then. Back faces and edge-on triangles do not occlude.
                float det = e1x * hx + e1y * hy + e1z * hz;
                if (det < 1e-9f) continue;

                float sx = o.x - ax, sy = o.y - ay, sz = o.z - az;
                float u = sx * hx + sy * hy + sz * hz;
                if (u < 0f || u > det) continue;

                // q = s x e1
                float qx = sy * e1z - sz * e1y;
                float qy = sz * e1x - sx * e1z;
                float qz = sx * e1y - sy * e1x;
                float v = d.x * qx + d.y * qy + d.z * qz;
                if (v < 0f || u + v > det) continue;

                float t = (e2x * qx + e2y * qy + e2z * qz) / det;
                if (t <= 1e-4f || t >= nearest) continue;
                nearest = t;
                found = true;
            }
            return found;
        }

        // Closest approach between the ray origin + t * direction (t >= 0, direction normalised) and
        // the segment a..b. Returns t and the point on the segment.
        static void ClosestRayToSegment(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b,
            out float t, out Vector3 onSegment)
        {
            Vector3 seg = b - a;
            Vector3 w = origin - a;
            float e = Vector3.Dot(seg, seg);
            float c = Vector3.Dot(direction, w);
            if (e < 1e-12f)
            {
                t = Mathf.Max(0f, -c);
                onSegment = a;
                return;
            }
            float f = Vector3.Dot(seg, w);
            float bb = Vector3.Dot(direction, seg);
            float denom = e - bb * bb; // direction is unit length
            t = denom > 1e-9f * e ? Mathf.Max(0f, (bb * f - c * e) / denom) : 0f;
            float s = (bb * t + f) / e;
            if (s < 0f)
            {
                s = 0f;
                t = Mathf.Max(0f, -c);
            }
            else if (s > 1f)
            {
                s = 1f;
                t = Mathf.Max(0f, bb - c);
            }
            onSegment = a + seg * s;
        }
    }
}
