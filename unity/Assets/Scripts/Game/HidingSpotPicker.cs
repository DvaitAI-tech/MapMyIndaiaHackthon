// M4: chooses the building the monster hides behind and the ground point it stands on.
// Map-root local frame (metres, x east, z north, origin = miniature centre); Vector2 is (x, z).
// Plain class with an injected random source: unit-tested on hand-made BuildingInfo lists.
//
// The spot is on the line camera -> building centre, just past the building's box, so the box is
// between the viewer and the monster at the moment of the pick. "Just past" means on the edge of
// the box grown by the monster's radius plus a small gap, so the creature never touches the wall.
//
// Rules for a candidate, relaxed in this order when nothing passes:
//   A. the spot is inside the usable radius (never relaxed);
//   B. the spot is not inside any other building box (never relaxed; first tried with half a
//      monster radius of clearance, then with none);
//   C. the spot is at least `minSeparation` from the previous spot (dropped third);
//   D. the building is not the one just used (dropped last).
// Within every step tall buildings (>= the monster's height) are tried first, then buildings at
// least half that tall, then any building.
//
// Cost: one pass over the buildings to sort them into the three height tiers, then at most
// AttemptsPerTier candidates per tier and step, each checked against every box. It runs when a
// monster spawns or starts a move, never per frame, and allocates only when its index buffers grow.
using System.Collections.Generic;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.Game
{
    public struct HidingSpot
    {
        /// <summary>Ground point (x east, y = z north) where the monster stands.</summary>
        public Vector2 Point;
        /// <summary>The building it hides behind.</summary>
        public BuildingInfo Building;
        /// <summary>Unit vector from the viewer through the building to the spot.</summary>
        public Vector2 Away;
    }

    public sealed class HidingSpotPicker
    {
        public const int AttemptsPerTier = 16;
        const int Tiers = 3;

        readonly int[][] _tier = { new int[64], new int[64], new int[64] };
        readonly int[] _count = new int[Tiers];

        /// <summary>The point behind <paramref name="building"/> as seen from
        /// <paramref name="viewer"/>, <paramref name="gap"/> metres clear of its box. A viewer on
        /// the building's centre counts as standing at the map centre.</summary>
        public static Vector2 SpotBehind(BuildingInfo building, Vector2 viewer, float gap, out Vector2 away)
        {
            var centre = new Vector2(building.CentreX, building.CentreZ);
            Vector2 d = centre - viewer;
            if (d.sqrMagnitude < 1e-4f) d = centre;
            if (d.sqrMagnitude < 1e-4f) d = new Vector2(0f, 1f);
            d.Normalize();
            away = d;
            float halfX = Mathf.Max(0f, (building.MaxX - building.MinX) * 0.5f) + Mathf.Max(0f, gap);
            float halfZ = Mathf.Max(0f, (building.MaxZ - building.MinZ) * 0.5f) + Mathf.Max(0f, gap);
            float tx = Mathf.Abs(d.x) > 1e-6f ? halfX / Mathf.Abs(d.x) : float.MaxValue;
            float tz = Mathf.Abs(d.y) > 1e-6f ? halfZ / Mathf.Abs(d.y) : float.MaxValue;
            return centre + d * Mathf.Min(tx, tz);
        }

        /// <summary>Index of a building whose box, grown by <paramref name="clearance"/>, strictly
        /// contains the point; -1 when there is none. <paramref name="ignore"/> is skipped.</summary>
        public static int FindContaining(IReadOnlyList<BuildingInfo> buildings, Vector2 point, float clearance,
            BuildingInfo ignore = null)
        {
            if (buildings == null) return -1;
            for (int i = 0; i < buildings.Count; i++)
            {
                BuildingInfo b = buildings[i];
                if (b == null || ReferenceEquals(b, ignore)) continue;
                if (point.x > b.MinX - clearance && point.x < b.MaxX + clearance
                    && point.y > b.MinZ - clearance && point.y < b.MaxZ + clearance) return i;
            }
            return -1;
        }

        /// <summary>Picks a hiding spot. False when there are no buildings or no spot passes rules
        /// A and B; the caller then falls back to <see cref="SpawnPointPicker"/>.</summary>
        /// <param name="viewer">The camera on the ground plane, or null when unknown (then the
        /// monster hides on the side facing away from the map centre).</param>
        /// <param name="avoidBuilding">The building just used, or null.</param>
        /// <param name="avoidPoint">The previous spot, or null.</param>
        /// <param name="standOff">Gap between the monster's bound and the wall.</param>
        public bool TryPick(IReadOnlyList<BuildingInfo> buildings, float radiusM, Vector2? viewer,
            BuildingInfo avoidBuilding, Vector2? avoidPoint, float minSeparation, float monsterHeight,
            float monsterRadius, float standOff, System.Random random, out HidingSpot spot)
        {
            spot = default;
            if (buildings == null || buildings.Count == 0 || random == null) return false;
            float usable = SpawnPointPicker.UsableRadius(radiusM);
            if (usable <= 0f) return false;
            float usableSqr = usable * usable;
            monsterRadius = Mathf.Max(0f, monsterRadius);
            float gap = monsterRadius + Mathf.Max(0f, standOff);
            Vector2 eye = viewer ?? Vector2.zero;

            // One pass: sort by height, dropping buildings that cannot work under any relaxation.
            _count[0] = _count[1] = _count[2] = 0;
            for (int i = 0; i < buildings.Count; i++)
            {
                BuildingInfo b = buildings[i];
                if (b == null) continue;
                float cx = b.CentreX, cz = b.CentreZ;
                if (cx * cx + cz * cz > usableSqr) continue;
                // A sliver narrower than the monster's radius hides nothing.
                if (b.MaxX - b.MinX < monsterRadius || b.MaxZ - b.MinZ < monsterRadius) continue;
                int tier = b.HeightM >= monsterHeight ? 0 : b.HeightM >= monsterHeight * 0.5f ? 1 : 2;
                Add(tier, i);
            }
            if (_count[0] + _count[1] + _count[2] == 0) return false;

            // The same cap as SpawnPointPicker: a separation the area cannot offer is not asked for.
            float separation = avoidPoint.HasValue ? Mathf.Clamp(minSeparation, 0f, usable * 0.75f) : 0f;
            float separationSqr = separation * separation;

            for (int step = 0; step < 4; step++)
            {
                float clearance = step == 0 ? monsterRadius * 0.5f : 0f;
                bool keepSeparation = step < 2 && avoidPoint.HasValue;
                bool allowAvoided = step == 3;
                if (step == 2 && !avoidPoint.HasValue) continue;   // same as step 1
                if (step == 3 && avoidBuilding == null) continue;  // same as step 2

                for (int tier = 0; tier < Tiers; tier++)
                {
                    int count = _count[tier];
                    if (count == 0) continue;
                    int[] indices = _tier[tier];
                    // Few buildings: try each once from a random start. Many: random samples.
                    bool all = count <= AttemptsPerTier;
                    int attempts = all ? count : AttemptsPerTier;
                    int start = random.Next(count);
                    for (int a = 0; a < attempts; a++)
                    {
                        BuildingInfo b = buildings[indices[all ? (start + a) % count : random.Next(count)]];
                        if (!allowAvoided && ReferenceEquals(b, avoidBuilding)) continue;
                        Vector2 point = SpotBehind(b, eye, gap, out Vector2 away);
                        if (point.sqrMagnitude > usableSqr) continue;
                        if (keepSeparation && (point - avoidPoint.Value).sqrMagnitude < separationSqr) continue;
                        if (FindContaining(buildings, point, clearance, b) >= 0) continue;
                        spot = new HidingSpot { Point = point, Building = b, Away = away };
                        return true;
                    }
                }
            }
            return false;
        }

        void Add(int tier, int index)
        {
            int[] buffer = _tier[tier];
            if (_count[tier] == buffer.Length)
            {
                System.Array.Resize(ref buffer, buffer.Length * 2);
                _tier[tier] = buffer;
            }
            buffer[_count[tier]++] = index;
        }
    }
}
