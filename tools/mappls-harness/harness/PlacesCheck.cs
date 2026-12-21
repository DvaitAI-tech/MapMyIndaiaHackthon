// Runs the real place source and checks its local-frame positions against the decoded scene.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace ArMap.Mappls.Harness
{
    static class PlacesCheck
    {
        public static void Run(MapplsPlaceSource source, GeoPoint centre, float radius, int maxCount,
            LocalScene scene, SceneTile centreTile, double fracX, double fracY)
        {
            Console.WriteLine();
            Console.WriteLine("--- places within " + radius + " m, at most " + maxCount);
            IReadOnlyList<PlaceInfo> places = source.LoadNearbyAsync(centre, radius, maxCount, CancellationToken.None).GetAwaiter().GetResult();
            int first = source.RequestCount;
            source.LoadNearbyAsync(centre, radius, maxCount, CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine("places returned: " + places.Count + "; requests: first call " + first + ", same call again " + (source.RequestCount - first));

            int onBuilding = 0, within5 = 0, mirroredNorth = 0, mirroredEast = 0, shifted = 0;
            float previous = -1; bool sorted = true, inside = true;
            foreach (PlaceInfo p in places)
            {
                if (p.DistanceM < previous) sorted = false;
                if (p.DistanceM > radius) inside = false;
                previous = p.DistanceM;

                // (1) Against the LocalScene the AR side renders: footprint of building and roof meshes.
                double gap = GapToBuildings(scene, p.X, p.Z);
                if (gap == 0) onBuilding++;
                if (gap <= 5) within5++;
                // Controls: the same test with a deliberately wrong frame must score clearly worse.
                if (GapToBuildings(scene, p.X, -p.Z) == 0) mirroredNorth++;
                if (GapToBuildings(scene, -p.X, p.Z) == 0) mirroredEast++;
                if (GapToBuildings(scene, p.X + 15, p.Z + 15) == 0) shifted++;
                // (2) Which building, from the tile's own feature ranges (tile frame: z south).
                string building = centreTile == null ? "" : BuildingAt(centreTile, fracX * centreTile.ExtentM + p.X, fracY * centreTile.ExtentM - p.Z);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,6:F1} m  X {1,7:F1}  Z {2,7:F1}  {3,-22} {4}  | {5} | {6} | {7}",
                    p.DistanceM, p.X, p.Z,
                    gap == 0 ? "ON building" : "off, nearest " + gap.ToString("F1", CultureInfo.InvariantCulture) + " m",
                    building, p.Name, p.Category ?? "<no category>", p.Hours ?? "<no hours>"));
            }
            Console.WriteLine("frame check: " + onBuilding + " of " + places.Count + " places on a building footprint, " +
                              within5 + " within 5 m of one; nearest-first " + sorted + "; all within radius " + inside);
            Console.WriteLine("controls (wrong frames on purpose): north/south mirrored " + mirroredNorth + ", east/west mirrored " + mirroredEast +
                              ", shifted 15 m east and north " + shifted + " of " + places.Count + " on a footprint");
        }

        /// <summary>0 when (x, z) is inside the ground projection of a building or roof triangle,
        /// else the distance in metres to the nearest such triangle.</summary>
        static double GapToBuildings(LocalScene scene, double x, double z)
        {
            double best = double.MaxValue;
            foreach (LayerMesh m in scene.Layers)
            {
                if (m.Layer != "building" && m.Layer != "roof") continue;
                for (int i = 0; i < m.Indices.Length; i += 3)
                {
                    int a = m.Indices[i] * 3, b = m.Indices[i + 1] * 3, c = m.Indices[i + 2] * 3;
                    double d = TriangleDistance(x, z, m.Positions[a], m.Positions[a + 2], m.Positions[b], m.Positions[b + 2], m.Positions[c], m.Positions[c + 2]);
                    if (d < best) best = d;
                    if (best == 0) return 0;
                }
            }
            return best;
        }

        static string BuildingAt(SceneTile tile, double x, double z)
        {
            double[] xyz = null; int[] indices = null;
            foreach (SceneBatch batch in tile.Batches)
            {
                if ((batch.Layer != "roof" && batch.Layer != "building") || batch.Features == null) continue;
                SceneBatchDecoder.DecodePositions(tile, batch, ref xyz);
                SceneBatchDecoder.DecodeIndices(tile, batch, ref indices);
                foreach (SceneFeature f in batch.Features)
                {
                    for (int i = f.I0; i + 2 < f.I0 + f.In; i += 3)
                    {
                        int a = indices[i] * 3, b = indices[i + 1] * 3, c = indices[i + 2] * 3;
                        if (TriangleDistance(x, z, xyz[a], xyz[a + 2], xyz[b], xyz[b + 2], xyz[c], xyz[c + 2]) == 0)
                            return f.Mid + " h " + f.H.ToString("F1", CultureInfo.InvariantCulture);
                    }
                }
            }
            return "-";
        }

        static double TriangleDistance(double px, double pz, double ax, double az, double bx, double bz, double cx, double cz)
        {
            double d1 = Cross(px, pz, ax, az, bx, bz), d2 = Cross(px, pz, bx, bz, cx, cz), d3 = Cross(px, pz, cx, cz, ax, az);
            bool negative = d1 < 0 || d2 < 0 || d3 < 0, positive = d1 > 0 || d2 > 0 || d3 > 0;
            if (!(negative && positive) && (d1 != 0 || d2 != 0 || d3 != 0)) return 0; // inside a non-degenerate triangle
            return Math.Min(SegmentDistance(px, pz, ax, az, bx, bz), Math.Min(SegmentDistance(px, pz, bx, bz, cx, cz), SegmentDistance(px, pz, cx, cz, ax, az)));
        }

        static double Cross(double px, double pz, double ax, double az, double bx, double bz)
        {
            return (px - bx) * (az - bz) - (ax - bx) * (pz - bz);
        }

        static double SegmentDistance(double px, double pz, double ax, double az, double bx, double bz)
        {
            double vx = bx - ax, vz = bz - az, length = vx * vx + vz * vz;
            double t = length > 0 ? Math.Max(0, Math.Min(1, ((px - ax) * vx + (pz - az) * vz) / length)) : 0;
            double dx = px - (ax + t * vx), dz = pz - (az + t * vz);
            return Math.Sqrt(dx * dx + dz * dz);
        }
    }
}
