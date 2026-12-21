// Verification harness: runs the real data layer (cache + decoder + builder) against the live API
// and prints numbers in the same shape as tools/scene_ground_truth.py so the two can be diffed.
//
//   mappls-harness --env <path to .env> [--key mpk|msk] [--bundle <id>] [--dump-dir <dir>] [--reuse-dump] [--margin <m>] [--places <max>] [--fail-roads] [--no-roads] lat,lng,radius [...]
//
// --fail-roads    every road tile request fails: the scene must still load, with empty Roads.
// --no-roads      no road source at all (times the scene alone).
//
// --search <text> runs the real place search (one request per text, may be repeated) and lists the
//                 top 3 matches; --near lat,lng sets the bias point (default: the Okhla office).
//                 With --search alone no point is needed.
//
// --places <max>  also runs the real place source (one nearby request per point) and checks every
//                 place against the decoded scene: is its (X, Z) on a building footprint, and which.
//
// The key is read from .env and never printed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace ArMap.Mappls.Harness
{
    static class Program
    {
        static int Main(string[] args)
        {
            string env = null, which = "mpk", bundle = null, dump = null; bool reuse = false, failRoads = false, noRoads = false; int places = 0; float margin = MapplsSceneSource.DefaultOverhangMarginM;
            var points = new List<string>();
            var searches = new List<string>(); string near = "28.550716,77.268928";
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--env": env = args[++i]; break;
                    case "--key": which = args[++i]; break;
                    case "--bundle": bundle = args[++i]; break;
                    case "--dump-dir": dump = args[++i]; break;
                    case "--reuse-dump": reuse = true; break;
                    case "--fail-roads": failRoads = true; break;
                    case "--no-roads": noRoads = true; break;
                    case "--places": places = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                    case "--margin": margin = float.Parse(args[++i], CultureInfo.InvariantCulture); break;
                    case "--search": searches.Add(args[++i]); break;
                    case "--near": near = args[++i]; break;
                    default: points.Add(args[i]); break;
                }
            }
            if (env == null || (points.Count == 0 && searches.Count == 0)) { Console.Error.WriteLine("usage: --env <.env> [--key mpk|msk] [--bundle id] [--dump-dir dir] lat,lng,radius ..."); return 2; }

            string name = which == "msk" ? "MAPPLS_SECRET_KEY" : "MAPPLS_PUBLISHABLE_KEY";
            string key = null;
            foreach (string line in File.ReadAllLines(env))
                if (line.StartsWith(name + "=", StringComparison.Ordinal)) key = line.Substring(name.Length + 1).Trim();
            if (string.IsNullOrEmpty(key)) { Console.Error.WriteLine(name + " not found in .env"); return 2; }
            Console.WriteLine("key: " + name + " (" + key.Substring(0, 4) + "..., masked), bundle header: " + (bundle ?? "<not sent>"));

            if (searches.Count > 0)
            {
                string[] n = near.Split(',');
                using (var json = new HttpClientJsonFetcher(key, bundle))
                    SearchCheck.Run(new MapplsPlaceSearch(json), searches, new GeoPoint(double.Parse(n[0], CultureInfo.InvariantCulture), double.Parse(n[1], CultureInfo.InvariantCulture)));
                if (points.Count == 0) return 0;
            }

            using (var fetcher = new HttpClientTileFetcher(key, bundle) { DumpDir = dump, ReuseDump = reuse, FailRoads = failRoads })
            {
                // withFeatures as in the app (MapplsSceneSource(ITileFetcher)): Buildings and road widths need them.
                var cache = new SceneTileCache(fetcher, null, 6, true);
                var source = noRoads
                    ? new MapplsSceneSource(new SceneTileCache(new SceneOnly(fetcher), null, 6, true), margin)
                    : new MapplsSceneSource(cache, margin);
                if (noRoads) cache = source.Cache;
                Console.WriteLine("overhang margin " + margin + " m");
                foreach (string point in points)
                {
                    string[] p = point.Split(',');
                    double lat = double.Parse(p[0], CultureInfo.InvariantCulture), lng = double.Parse(p[1], CultureInfo.InvariantCulture);
                    float radius = float.Parse(p[2], CultureInfo.InvariantCulture);
                    Console.WriteLine();
                    Console.WriteLine("=== " + lat.ToString("F6", CultureInfo.InvariantCulture) + "," + lng.ToString("F6", CultureInfo.InvariantCulture) + " radius " + radius);
                    try
                    {
                        int before = cache.RequestCount;
                        Stopwatch watch = Stopwatch.StartNew();
                        LocalScene scene = source.LoadAsync(new GeoPoint(lat, lng), radius, CancellationToken.None).GetAwaiter().GetResult();
                        watch.Stop();
                        Report(scene);
                        M4Check.Run(scene);
                        if (source.RoadCache != null) Console.WriteLine("roads problem: " + (source.LastRoadsProblem ?? "none"));
                        Console.WriteLine("requests sent: " + (cache.RequestCount - before) + ", wall time " + watch.ElapsedMilliseconds + " ms");

                        int beforeSecond = cache.RequestCount;
                        watch.Restart();
                        source.LoadAsync(new GeoPoint(lat, lng), radius, CancellationToken.None).GetAwaiter().GetResult();
                        Console.WriteLine("second load of the same point: requests sent " + (cache.RequestCount - beforeSecond) + ", decode+crop " + watch.ElapsedMilliseconds + " ms");
                        // Steady state, tiles cached: decode + crop + buildings + roads.
                        const int rounds = 30;
                        watch.Restart();
                        for (int n = 0; n < rounds; n++) source.LoadAsync(new GeoPoint(lat, lng), radius, CancellationToken.None).GetAwaiter().GetResult();
                        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "TIMING mean of {0} cached loads: {1:F2} ms", rounds, watch.Elapsed.TotalMilliseconds / rounds));

                        TileMath.TileFraction(lat, lng, TileMath.SceneZoom, out double fx, out double fy);
                        SceneTile centreTile = cache.GetAsync((int)Math.Floor(fx), (int)Math.Floor(fy), CancellationToken.None).GetAwaiter().GetResult();
                        if (centreTile != null) CheckFeatureHeights(centreTile);
                        if (dump != null) TimeParse(dump, (int)Math.Floor(fx), (int)Math.Floor(fy));
                        if (places > 0)
                            using (var json = new HttpClientJsonFetcher(key, bundle))
                                PlacesCheck.Run(new MapplsPlaceSource(json), new GeoPoint(lat, lng), radius, places, scene, centreTile, fx - Math.Floor(fx), fy - Math.Floor(fy));
                    }
                    catch (MapplsException e)
                    {
                        Console.WriteLine("MapplsException: " + e.Message);
                    }
                }
                Console.WriteLine();
                Console.WriteLine("tiles loaded this session: " + cache.RequestCount + ", live HTTP requests: " + fetcher.LiveRequests);
            }
            return 0;
        }

        /// <summary>Hides the road half of the transport.</summary>
        sealed class SceneOnly : ITileFetcher
        {
            readonly ITileFetcher _inner;
            public SceneOnly(ITileFetcher inner) { _inner = inner; }
            public System.Threading.Tasks.Task<TileFetchResult> GetSceneTileAsync(int x, int y, CancellationToken ct) { return _inner.GetSceneTileAsync(x, y, ct); }
        }

        // What parsing the per-feature data costs once per downloaded tile.
        static void TimeParse(string dump, int x, int y)
        {
            string file = Path.Combine(dump, "14_" + x + "_" + y + ".mst");
            if (!File.Exists(file)) return;
            byte[] data = File.ReadAllBytes(file);
            double[] ms = new double[2];
            for (int round = 0; round < 6; round++)
            {
                for (int with = 0; with < 2; with++)
                {
                    Stopwatch watch = Stopwatch.StartNew();
                    Mst1Parser.Parse(data, with == 1);
                    if (round > 0) ms[with] += watch.Elapsed.TotalMilliseconds / 5;
                }
            }
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "TIMING header parse of the centre tile: {0:F1} ms without features, {1:F1} ms with features", ms[0], ms[1]));
        }

        static void Report(LocalScene scene)
        {
            var lines = new List<string>();
            int vertices = 0, triangles = 0, upFacing = 0, flat = 0, maxVerts = 0;
            float minY = float.MaxValue, maxR = 0;
            foreach (LayerMesh m in scene.Layers)
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture, "{0,-9} {1,-24} {2,6} triangles {3,6} vertices", m.Layer, m.Material, m.TriangleCount, m.VertexCount));
                vertices += m.VertexCount; triangles += m.TriangleCount;
                if (m.VertexCount > maxVerts) maxVerts = m.VertexCount;
                for (int o = 0; o < m.Positions.Length; o += 3)
                {
                    if (m.Positions[o + 1] < minY) minY = m.Positions[o + 1];
                    float r = MathF.Sqrt(m.Positions[o] * m.Positions[o] + m.Positions[o + 2] * m.Positions[o + 2]);
                    if (r > maxR) maxR = r;
                }
                // Ground layers must face up in the local frame: Unity front face = clockwise,
                // whose normal is cross(b-a, c-a).
                if (m.Layer == "road" || m.Layer == "area" || m.Layer == "water")
                {
                    for (int i = 0; i < m.Indices.Length; i += 3)
                    {
                        int a = m.Indices[i] * 3, b = m.Indices[i + 1] * 3, c = m.Indices[i + 2] * 3;
                        float ux = m.Positions[b] - m.Positions[a], uz = m.Positions[b + 2] - m.Positions[a + 2];
                        float vx = m.Positions[c] - m.Positions[a], vz = m.Positions[c + 2] - m.Positions[a + 2];
                        float ny = uz * vx - ux * vz;
                        flat++;
                        if (ny > 0) upFacing++;
                    }
                }
            }
            lines.Sort(StringComparer.Ordinal);
            foreach (string line in lines) Console.WriteLine(line);
            Console.WriteLine("TOTAL " + vertices + " vertices, " + triangles + " triangles, " + scene.Layers.Count + " layer meshes");
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "MaxHeightM {0:F2}, min y {1:F2}, farthest vertex {2:F1} m from centre, largest mesh {3} vertices", scene.MaxHeightM, minY, maxR, maxVerts));
            Console.WriteLine("ground triangles facing up (clockwise seen from above) in the local frame: " + upFacing + " of " + flat);
        }

        // Independent of the builder: top of each building's index range must equal the header's h.
        static void CheckFeatureHeights(SceneTile tile)
        {
            double[] xyz = null; int[] indices = null;
            int checkedCount = 0, equal = 0; double worst = 0; string worstMid = null;
            foreach (SceneBatch batch in tile.Batches)
            {
                if (batch.Layer != "building" || batch.Features == null) continue;
                SceneBatchDecoder.DecodePositions(tile, batch, ref xyz);
                SceneBatchDecoder.DecodeIndices(tile, batch, ref indices);
                foreach (SceneFeature f in batch.Features)
                {
                    if (f.In <= 0 || double.IsNaN(f.H)) continue;
                    double top = double.MinValue;
                    for (int i = f.I0; i < f.I0 + f.In; i++) top = Math.Max(top, xyz[indices[i] * 3 + 1]);
                    double diff = Math.Abs(top - f.H);
                    checkedCount++;
                    if (diff < 1e-6) equal++;
                    if (diff > worst) { worst = diff; worstMid = f.Mid; }
                }
            }
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "building heights in centre tile: {0} features checked, {1} with top y == h (within 1e-6 m), worst difference {2:F4} m{3}",
                checkedCount, equal, worst, worst > 1e-6 ? " at " + worstMid : ""));
        }
    }
}
