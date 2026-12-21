// "How tall is the model at this point?" so a place label can sit on the roof instead of inside
// the building. Works on the contract's plain arrays (local frame: metres, x east, y up, z north),
// no Unity objects, so it is unit-tested directly.
//
// Brute force on purpose: it runs once per place per load (about a dozen places against at most
// a few thousand triangles), never per frame.
using System.Collections.Generic;
using ArMap.Mappls;

namespace ArMap.App
{
    public static class SceneHeightLookup
    {
        /// <summary>Top surface of the building/roof layers at (x, z), metres above ground.
        /// 0 where there is no building. Vertical faces (walls) are ignored.</summary>
        public static float HeightAt(IReadOnlyList<LayerMesh> layers, float x, float z)
        {
            float best = 0f;
            if (layers == null) return best;
            for (int i = 0; i < layers.Count; i++)
            {
                LayerMesh layer = layers[i];
                if (layer == null || !IsSolid(layer.Layer)) continue;
                float h = HeightAt(layer, x, z);
                if (h > best) best = h;
            }
            return best;
        }

        /// <summary>Like HeightAt, but also looks searchM metres to each side and takes the tallest.
        /// Place points are often on the entrance or the kerb, a step outside the footprint.</summary>
        public static float HeightNear(IReadOnlyList<LayerMesh> layers, float x, float z, float searchM)
        {
            float best = HeightAt(layers, x, z);
            if (!(searchM > 0f)) return best;
            const float d = 0.70710678f;
            best = Max(best, HeightAt(layers, x + searchM, z));
            best = Max(best, HeightAt(layers, x - searchM, z));
            best = Max(best, HeightAt(layers, x, z + searchM));
            best = Max(best, HeightAt(layers, x, z - searchM));
            best = Max(best, HeightAt(layers, x + searchM * d, z + searchM * d));
            best = Max(best, HeightAt(layers, x - searchM * d, z + searchM * d));
            best = Max(best, HeightAt(layers, x + searchM * d, z - searchM * d));
            best = Max(best, HeightAt(layers, x - searchM * d, z - searchM * d));
            return best;
        }

        /// <summary>One height per place, in the order given. Null scene or layers gives zeros.</summary>
        public static float[] HeightsFor(LocalScene scene, IReadOnlyList<PlaceInfo> places, float searchM)
        {
            int count = places == null ? 0 : places.Count;
            var heights = new float[count];
            IReadOnlyList<LayerMesh> layers = scene == null ? null : scene.Layers;
            if (layers == null) return heights;
            for (int i = 0; i < count; i++)
            {
                PlaceInfo place = places[i];
                if (place != null) heights[i] = HeightNear(layers, place.X, place.Z, searchM);
            }
            return heights;
        }

        static bool IsSolid(string layer) => layer == "building" || layer == "roof";

        static float Max(float a, float b) => a > b ? a : b;

        static float HeightAt(LayerMesh layer, float x, float z)
        {
            float[] p = layer.Positions;
            int[] idx = layer.Indices;
            float best = 0f;
            if (p == null || idx == null) return best;
            int vertexCount = p.Length / 3;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                int ia = idx[t], ib = idx[t + 1], ic = idx[t + 2];
                if ((uint)ia >= (uint)vertexCount || (uint)ib >= (uint)vertexCount || (uint)ic >= (uint)vertexCount) continue;
                ia *= 3; ib *= 3; ic *= 3;
                float ax = p[ia], az = p[ia + 2];
                float bx = p[ib], bz = p[ib + 2];
                float cx = p[ic], cz = p[ic + 2];

                // Bounding box first: almost every triangle is rejected here.
                if ((x < ax && x < bx && x < cx) || (x > ax && x > bx && x > cx)) continue;
                if ((z < az && z < bz && z < cz) || (z > az && z > bz && z > cz)) continue;

                float det = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
                if (det > -1e-6f && det < 1e-6f) continue; // a wall seen from above: no area
                float w0 = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / det;
                float w1 = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / det;
                float w2 = 1f - w0 - w1;
                const float eps = -1e-4f;
                if (w0 < eps || w1 < eps || w2 < eps) continue;

                float y = w0 * p[ia + 1] + w1 * p[ib + 1] + w2 * p[ic + 1];
                if (y > best) best = y;
            }
            return best;
        }
    }
}
