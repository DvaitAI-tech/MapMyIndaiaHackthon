// M5: puts the monsters of a round on different hiding spots, apart from each other.
// Map-root local frame (metres, x east, z north); Vector2 is (x, z). Plain static class on plain
// MonsterBrain objects, unit-tested without a scene.
//
// The single-monster pick is not touched: MonsterBrain.Begin still chooses a spot behind a building
// (HidingSpotPicker), or free ground when the scene has no usable building (SpawnPointPicker). It
// only knows ONE point to keep away from, so this class asks it several times, each time keeping
// away from another monster already placed, and keeps the best answer:
//   wanted   a building no other monster of the round hides behind, and at least `minSeparation`
//            from every one of them -> taken at once;
//   else     the pick with the largest distance to its nearest neighbour, preferring a building of
//            its own. On a tiny or empty scene that can mean closer than asked, or even the same
//            building: the round still starts with its full count.
// Runs when a round starts and when an area change leaves a monster outside the new area, never per
// frame. No allocation here (the pickers keep their own buffers).
using System.Collections.Generic;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.Game
{
    public static class RoundSpawner
    {
        public const int Attempts = 16;

        /// <summary>Places <paramref name="brain"/> (its scene and body must be set) and starts it
        /// Hiding. <paramref name="placed"/> are the monsters already standing; the brain itself
        /// and null entries are skipped. Returns the ground point.</summary>
        /// <param name="preferredWithoutBuildings">Tried first when the scene has no usable
        /// building (the M1 fixed offset). Pass it for the first monster only.</param>
        public static Vector2 Place(MonsterBrain brain, IReadOnlyList<MonsterBrain> placed, Vector2? viewer,
            float minSeparation, Vector2? preferredWithoutBuildings = null)
        {
            minSeparation = Mathf.Max(0f, minSeparation);
            int others = 0;
            if (placed != null)
            {
                for (int i = 0; i < placed.Count; i++)
                    if (placed[i] != null && !ReferenceEquals(placed[i], brain)) others++;
            }
            if (others == 0) return brain.Begin(viewer, null, 0f, preferredWithoutBuildings);

            float bestScore = float.NegativeInfinity;
            Vector2 bestSpot = default, bestAway = default;
            BuildingInfo bestBuilding = null;
            int turn = 0;
            for (int attempt = 0; attempt < Attempts; attempt++)
            {
                // The picker keeps away from one point: take the placed monsters in turn.
                MonsterBrain avoid = null;
                for (int step = 0; step < placed.Count && avoid == null; step++)
                {
                    MonsterBrain candidate = placed[(turn + step) % placed.Count];
                    if (candidate != null && !ReferenceEquals(candidate, brain))
                    {
                        avoid = candidate;
                        turn = (turn + step + 1) % placed.Count;
                    }
                }

                brain.Begin(viewer, avoid.Spot, minSeparation, attempt == 0 ? preferredWithoutBuildings : null);

                float nearest = float.MaxValue;
                bool sharesBuilding = false;
                for (int i = 0; i < placed.Count; i++)
                {
                    MonsterBrain other = placed[i];
                    if (other == null || ReferenceEquals(other, brain)) continue;
                    float d = Vector2.Distance(brain.Spot, other.Spot);
                    if (d < nearest) nearest = d;
                    if (brain.SpotBuilding != null && ReferenceEquals(brain.SpotBuilding, other.SpotBuilding)) sharesBuilding = true;
                }

                bool good = !sharesBuilding && nearest >= minSeparation;
                // Distance counts up to what was asked for; a shared building always loses to one
                // of its own.
                float score = Mathf.Min(nearest, minSeparation) - (sharesBuilding ? minSeparation + 1f : 0f);
                if (good || score > bestScore)
                {
                    bestScore = score;
                    bestSpot = brain.Spot;
                    bestAway = brain.SpotAway;
                    bestBuilding = brain.SpotBuilding;
                }
                if (good) return brain.Position;
            }
            return brain.BeginAt(bestSpot, bestAway, bestBuilding);
        }

        /// <summary>Smallest distance between two of the brains' spots; float.MaxValue for fewer
        /// than two.</summary>
        public static float SmallestGap(IReadOnlyList<MonsterBrain> brains)
        {
            float smallest = float.MaxValue;
            if (brains == null) return smallest;
            for (int i = 0; i < brains.Count; i++)
            {
                for (int k = i + 1; k < brains.Count; k++)
                {
                    if (brains[i] == null || brains[k] == null) continue;
                    float d = Vector2.Distance(brains[i].Spot, brains[k].Spot);
                    if (d < smallest) smallest = d;
                }
            }
            return smallest;
        }
    }
}
