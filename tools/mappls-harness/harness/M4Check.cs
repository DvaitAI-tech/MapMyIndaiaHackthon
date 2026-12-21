// Checks of LocalScene.Buildings and LocalScene.Roads against the meshes of the same scene.
// The BUILDINGS and ROADS lines have the same shape as tools/scene_ground_truth.py and
// tools/road_ground_truth.py print, so they can be diffed.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace ArMap.Mappls.Harness
{
    static class M4Check
    {
        public static void Run(LocalScene scene)
        {
            Buildings(scene);
            Roads(scene);
        }

        static string F(string format, params object[] args) { return string.Format(CultureInfo.InvariantCulture, format, args); }

        static void Buildings(LocalScene scene)
        {
            IReadOnlyList<BuildingInfo> boxes = scene.Buildings;
            double sumX = 0, sumZ = 0, sumH = 0, maxH = 0;
            int withId = 0;
            var ids = new HashSet<string>();
            foreach (BuildingInfo b in boxes)
            {
                sumX += b.MinX + b.MaxX; sumZ += b.MinZ + b.MaxZ; sumH += b.HeightM;
                if (b.HeightM > maxH) maxH = b.HeightM;
                if (b.Id != null) { withId++; ids.Add(b.Id); }
            }
            Console.WriteLine(F("BUILDINGS {0}, sum of x bounds {1:F1}, sum of z bounds {2:F1}, sum of heights {3:F1}, tallest {4:F2}",
                boxes.Count, sumX, sumZ, sumH, maxH));
            Console.WriteLine("  with an id: " + withId + ", distinct ids: " + ids.Count);
            if (boxes.Count == 0) return;

            // Every vertex of the building and roof meshes must lie inside at least one box, and every
            // box must be tight: each of its four sides touched by a building vertex inside the box.
            const float eps = 1e-3f;
            int vertices = 0, covered = 0;
            var touched = new int[boxes.Count]; // bit per side
            var inside = new int[boxes.Count];
            var top = new float[boxes.Count];
            // Coarse grid over the boxes so the test is not boxes x vertices.
            const float cell = 25f;
            var grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < boxes.Count; i++)
            {
                BuildingInfo b = boxes[i];
                for (int gx = (int)MathF.Floor((b.MinX - eps) / cell); gx <= (int)MathF.Floor((b.MaxX + eps) / cell); gx++)
                    for (int gz = (int)MathF.Floor((b.MinZ - eps) / cell); gz <= (int)MathF.Floor((b.MaxZ + eps) / cell); gz++)
                    {
                        long key = ((long)gx << 32) ^ (uint)gz;
                        if (!grid.TryGetValue(key, out List<int> list)) grid.Add(key, list = new List<int>());
                        list.Add(i);
                    }
            }
            foreach (LayerMesh m in scene.Layers)
            {
                if (m.Layer != "building" && m.Layer != "roof") continue;
                for (int o = 0; o < m.Positions.Length; o += 3)
                {
                    float x = m.Positions[o], y = m.Positions[o + 1], z = m.Positions[o + 2];
                    vertices++;
                    bool any = false;
                    long key = ((long)(int)MathF.Floor(x / cell) << 32) ^ (uint)(int)MathF.Floor(z / cell);
                    if (grid.TryGetValue(key, out List<int> list))
                    {
                        foreach (int i in list)
                        {
                            BuildingInfo b = boxes[i];
                            if (x < b.MinX - eps || x > b.MaxX + eps || z < b.MinZ - eps || z > b.MaxZ + eps) continue;
                            any = true;
                            inside[i]++;
                            if (y > top[i]) top[i] = y;
                            if (MathF.Abs(x - b.MinX) <= eps) touched[i] |= 1;
                            if (MathF.Abs(x - b.MaxX) <= eps) touched[i] |= 2;
                            if (MathF.Abs(z - b.MinZ) <= eps) touched[i] |= 4;
                            if (MathF.Abs(z - b.MaxZ) <= eps) touched[i] |= 8;
                        }
                    }
                    if (any) covered++;
                }
            }
            int tight = 0, empty = 0, outside = 0, lower = 0;
            float widest = 0, worstOut = 0;
            for (int i = 0; i < boxes.Count; i++)
            {
                BuildingInfo b = boxes[i];
                if (touched[i] == 15) tight++;
                if (inside[i] < 3) empty++;
                widest = MathF.Max(widest, MathF.Max(b.MaxX - b.MinX, b.MaxZ - b.MinZ));
                // Nearest point of the box to the centre must be within the radius (it holds a kept triangle's centroid).
                float nx = b.MinX > 0 ? b.MinX : b.MaxX < 0 ? b.MaxX : 0, nz = b.MinZ > 0 ? b.MinZ : b.MaxZ < 0 ? b.MaxZ : 0;
                float d = MathF.Sqrt(nx * nx + nz * nz);
                if (d > scene.RadiusM) { outside++; worstOut = MathF.Max(worstOut, d - scene.RadiusM); }
                if (top[i] < b.HeightM - 0.01f) lower++;
            }
            Console.WriteLine(F("  on geometry: {0} of {1} building+roof mesh vertices lie inside a box; {2} of {3} boxes are tight " +
                "(a mesh vertex on each of the 4 sides); boxes holding fewer than 3 mesh vertices: {4}", covered, vertices, tight, boxes.Count, empty));
            Console.WriteLine(F("  boxes whose nearest point is outside the radius: {0} (worst {1:F2} m); largest box side {2:F1} m; " +
                "boxes where no mesh vertex inside reaches HeightM: {3}", outside, worstOut, widest, lower));
        }

        static void Roads(LocalScene scene)
        {
            IReadOnlyList<RoadPath> roads = scene.Roads;
            if (roads.Count == 0) { Console.WriteLine("ROADS 0 paths"); return; }
            int points = 0;
            double total = 0, step = 0, far = 0;
            var ends = new Dictionary<long, int>();
            var widths = new List<float>();
            foreach (RoadPath r in roads)
            {
                points += r.PointCount;
                widths.Add(r.WidthM);
                for (int i = 0; i < r.Points.Length; i += 2)
                {
                    far = Math.Max(far, Math.Sqrt((double)r.Points[i] * r.Points[i] + (double)r.Points[i + 1] * r.Points[i + 1]));
                    if (i == 0) continue;
                    double d = Math.Sqrt(Sq(r.Points[i] - r.Points[i - 2]) + Sq(r.Points[i + 1] - r.Points[i - 1]));
                    total += d;
                    step = Math.Max(step, d);
                }
                foreach (int o in new[] { 0, r.Points.Length - 2 })
                {
                    long key = ((long)Math.Round(r.Points[o] * 1000.0) << 32) ^ (uint)(int)Math.Round(r.Points[o + 1] * 1000.0);
                    ends.TryGetValue(key, out int c);
                    ends[key] = c + 1;
                }
            }
            Console.WriteLine(F("ROADS {0} paths, {1} points, total length {2:F1} m, longest step {3:F2} m, farthest point {4:F2} m",
                roads.Count, points, total, step, far));
            int shared = 0, rim = 0;
            foreach (RoadPath r in roads)
            {
                foreach (int o in new[] { 0, r.Points.Length - 2 })
                {
                    long key = ((long)Math.Round(r.Points[o] * 1000.0) << 32) ^ (uint)(int)Math.Round(r.Points[o + 1] * 1000.0);
                    if (ends[key] > 1) shared++;
                    else if (Math.Abs(Math.Sqrt((double)r.Points[o] * r.Points[o] + (double)r.Points[o + 1] * r.Points[o + 1]) - scene.RadiusM) < 0.01) rim++;
                }
            }
            Console.WriteLine("path ends " + 2 * roads.Count + ": " + shared + " shared with another path (identical floats), " + rim +
                              " on the crop circle, " + (2 * roads.Count - shared - rim) + " dead ends");

            // Alignment with the road ribbons of THIS scene (cropped by triangle centroid, so a point
            // right at the rim can be off the last kept triangle).
            var tris = new List<float>();
            foreach (LayerMesh m in scene.Layers)
            {
                if (m.Layer != "road") continue;
                for (int i = 0; i < m.Indices.Length; i++) { tris.Add(m.Positions[m.Indices[i] * 3]); tris.Add(m.Positions[m.Indices[i] * 3 + 2]); }
            }
            int on = 0, inner = 0, innerOn = 0;
            var off = new List<double>();
            foreach (RoadPath r in roads)
            {
                for (int i = 0; i < r.Points.Length; i += 2)
                {
                    double d = DistanceToTriangles(r.Points[i], r.Points[i + 1], tris);
                    off.Add(d);
                    if (d == 0) on++;
                    if (Math.Sqrt((double)r.Points[i] * r.Points[i] + (double)r.Points[i + 1] * r.Points[i + 1]) < scene.RadiusM - 15)
                    {
                        inner++;
                        if (d == 0) innerOn++;
                    }
                }
            }
            off.Sort();
            Console.WriteLine(F("ALIGNMENT against {0} road-layer triangles of the scene: {1} of {2} points on a ribbon ({3:F1}%), " +
                "distance off the ribbon: median {4:F2} m, p99 {5:F2} m, max {6:F2} m; more than 15 m inside the rim: {7} of {8} on a ribbon",
                tris.Count / 6, on, off.Count, 100.0 * on / off.Count, off[off.Count / 2], off[(int)(off.Count * 0.99)], off[off.Count - 1], innerOn, inner));
            widths.Sort();
            var sample = new List<string>();
            for (int i = 0; i < widths.Count; i += Math.Max(1, widths.Count / 12)) sample.Add(widths[i].ToString("F1", CultureInfo.InvariantCulture));
            Console.WriteLine("WIDTHS " + string.Join(" ", sample));
        }

        static double Sq(double v) { return v * v; }

        static double DistanceToTriangles(double x, double z, List<float> t)
        {
            double best = double.MaxValue;
            for (int i = 0; i < t.Count; i += 6)
            {
                bool neg = false, pos = false;
                for (int k = 0; k < 3; k++)
                {
                    double ax = t[i + k * 2], az = t[i + k * 2 + 1], bx = t[i + (k + 1) % 3 * 2], bz = t[i + (k + 1) % 3 * 2 + 1];
                    double abx = bx - ax, abz = bz - az, apx = x - ax, apz = z - az;
                    double side = abx * apz - abz * apx;
                    if (side < 0) neg = true; else if (side > 0) pos = true;
                    double len = abx * abx + abz * abz;
                    double u = len > 0 ? Math.Min(1, Math.Max(0, (apx * abx + apz * abz) / len)) : 0;
                    double d = Math.Sqrt(Sq(apx - u * abx) + Sq(apz - u * abz));
                    if (d < best) best = d;
                }
                if (!(neg && pos)) return 0;
            }
            return best;
        }
    }
}
