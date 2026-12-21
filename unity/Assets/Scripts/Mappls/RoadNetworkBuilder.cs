// Road centre-lines for LocalScene.Roads, from the road layer of zoom-15 base vector tiles.
// Mirrors build_roads() in tools/road_ground_truth.py. Pure .NET, no UnityEngine, no LINQ.
// One instance per load; not thread-safe.
//
// Steps:
//   1. skip bridges and tunnels (a RoadPath lies on the ground) and, when the scene tiles say
//      which roads they draw, every road they do not draw as a ribbon (same Mappls ID)
//   2. cut each line at the tile square: tiles carry a buffer, without the cut they would overlap
//   3. to metres around the centre with the projection of TileMath.GeoToLocal
//   4. vertices closer than NodeToleranceM become one node; lines are cut at every node that
//      two vertices share, so paths that meet share an end point EXACTLY
//   5. dangling pieces shorter than StubMaxM are dropped: in the tiles every line runs about
//      1 m past its junction (measured at Okhla), which would leave a dead-end stub at each one
//   6. clip to the radius, then subdivide so that no step is longer than MaxStepM
//   7. width = area of the road's ribbon in the scene tiles / length of its line, for lines of
//      MinWidthLengthM or more that no tile edge cuts; otherwise the median of the widths
//      measured for its class in this load; otherwise 0 (unknown)
using System;
using System.Collections.Generic;

namespace ArMap.Mappls
{
    public sealed class RoadNetworkBuilder
    {
        public const double NodeToleranceM = 0.4;
        public const double StubMaxM = 1.5;
        public const double MaxStepM = 10.0;
        public const double MinPieceM = 0.25;
        public const double MinWidthLengthM = 15.0;

        sealed class Meta
        {
            public string Mid, Class;
            public double Width = double.NaN; // measured, or NaN
        }

        readonly double _radius, _centreFx, _centreFy, _extentM;
        readonly IReadOnlyDictionary<string, double> _drawnAreaByMid;

        // Runs: clipped lines in centre-relative metres, still in the TILE frame (x east, z SOUTH).
        readonly List<double[]> _runs = new List<double[]>();
        readonly List<Meta> _runMeta = new List<Meta>();
        readonly Dictionary<string, List<double>> _widthsByClass = new Dictionary<string, List<double>>();
        readonly List<double> _scratch = new List<double>(64);

        /// <param name="centreFx">The centre as a fractional tile coordinate at the SCENE zoom
        /// (TileMath.TileFraction), x and y.</param>
        /// <param name="extentM">Width of the centre's scene tile (TileMath.TileExtentM).</param>
        /// <param name="drawnAreaByMid">Ground area in square metres of each road the scene tiles
        /// draw, by Mappls ID (LocalSceneBuilder.RoadAreas), or null when that is not known: then
        /// no road is filtered out and every width is 0.</param>
        public RoadNetworkBuilder(float radiusM, double centreFx, double centreFy, double extentM,
            IReadOnlyDictionary<string, double> drawnAreaByMid)
        {
            _radius = radiusM;
            _centreFx = centreFx;
            _centreFy = centreFy;
            _extentM = extentM;
            _drawnAreaByMid = drawnAreaByMid;
        }

        /// <summary>Adds the roads of one zoom-15 tile. <paramref name="tileX"/> is NOT wrapped at
        /// the antimeridian: it is the tile's position relative to the centre.</summary>
        public void AddTile(RoadTile tile, int tileX, int tileY)
        {
            if (tile == null || tile.Roads == null) return;
            double ext = tile.Extent;
            // One step down from the scene zoom: half the tile index is the scene-zoom fraction.
            double zoomFactor = 1 << (RoadTile.Zoom - TileMath.SceneZoom);
            double metresPerUnit = _extentM / zoomFactor / ext;

            for (int f = 0; f < tile.Roads.Length; f++)
            {
                RoadFeature road = tile.Roads[f];
                if (road.Structure == "bridge" || road.Structure == "tunnel") continue;
                double area = 0;
                if (_drawnAreaByMid != null && (road.Mid == null || !_drawnAreaByMid.TryGetValue(road.Mid, out area))) continue;

                var meta = new Meta { Mid = road.Mid, Class = road.Class };
                if (_drawnAreaByMid != null)
                {
                    bool whole = true;
                    double units = 0;
                    for (int l = 0; l < road.Lines.Length && whole; l++)
                    {
                        int[] xy = road.Lines[l];
                        for (int i = 0; i < xy.Length; i += 2)
                        {
                            if (xy[i] <= 0 || xy[i] >= tile.Extent || xy[i + 1] <= 0 || xy[i + 1] >= tile.Extent) { whole = false; break; }
                            if (i > 0) units += Math.Sqrt(Sq(xy[i] - xy[i - 2]) + Sq(xy[i + 1] - xy[i - 1]));
                        }
                    }
                    double metres = units * metresPerUnit;
                    if (whole && metres >= MinWidthLengthM)
                    {
                        meta.Width = Math.Round(area / metres, 1);
                        string key = road.Class ?? "";
                        if (!_widthsByClass.TryGetValue(key, out List<double> widths)) _widthsByClass.Add(key, widths = new List<double>());
                        widths.Add(meta.Width);
                    }
                }

                for (int l = 0; l < road.Lines.Length; l++) ClipToTile(road.Lines[l], ext, tileX, tileY, zoomFactor, meta);
            }
        }

        /// <summary>The parts of one line inside the tile square 0..ext (Liang-Barsky per segment),
        /// converted to metres and kept when their bounding box reaches the circle.</summary>
        void ClipToTile(int[] xy, double ext, int tileX, int tileY, double zoomFactor, Meta meta)
        {
            List<double> run = _scratch;
            run.Clear();
            for (int i = 0; i + 3 < xy.Length; i += 2)
            {
                double ax = xy[i], ay = xy[i + 1], dx = xy[i + 2] - ax, dy = xy[i + 3] - ay;
                double t0 = 0, t1 = 1;
                if (!ClipEdge(-dx, ax, ref t0, ref t1) || !ClipEdge(dx, ext - ax, ref t0, ref t1) ||
                    !ClipEdge(-dy, ay, ref t0, ref t1) || !ClipEdge(dy, ext - ay, ref t0, ref t1))
                {
                    FlushRun(run, ext, tileX, tileY, zoomFactor, meta);
                    continue;
                }
                if (run.Count == 0 || t0 > 0)
                {
                    FlushRun(run, ext, tileX, tileY, zoomFactor, meta);
                    run.Add(ax + dx * t0);
                    run.Add(ay + dy * t0);
                }
                run.Add(ax + dx * t1);
                run.Add(ay + dy * t1);
                if (t1 < 1) FlushRun(run, ext, tileX, tileY, zoomFactor, meta);
            }
            FlushRun(run, ext, tileX, tileY, zoomFactor, meta);
        }

        static bool ClipEdge(double p, double q, ref double t0, ref double t1)
        {
            if (p == 0) return q >= 0;
            double t = q / p;
            if (p < 0)
            {
                if (t > t1) return false;
                if (t > t0) t0 = t;
            }
            else
            {
                if (t < t0) return false;
                if (t < t1) t1 = t;
            }
            return true;
        }

        void FlushRun(List<double> run, double ext, int tileX, int tileY, double zoomFactor, Meta meta)
        {
            if (run.Count >= 4)
            {
                var pts = new double[run.Count];
                double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
                for (int i = 0; i < pts.Length; i += 2)
                {
                    // Web Mercator is linear in tile units: the same maths as TileMath.GeoToLocal.
                    double x = ((tileX + run[i] / ext) / zoomFactor - _centreFx) * _extentM;
                    double z = ((tileY + run[i + 1] / ext) / zoomFactor - _centreFy) * _extentM; // metres SOUTH
                    pts[i] = x;
                    pts[i + 1] = z;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (z < minZ) minZ = z;
                    if (z > maxZ) maxZ = z;
                }
                double nearX = minX <= 0 && maxX >= 0 ? 0 : Math.Min(Math.Abs(minX), Math.Abs(maxX));
                double nearZ = minZ <= 0 && maxZ >= 0 ? 0 : Math.Min(Math.Abs(minZ), Math.Abs(maxZ));
                if (nearX * nearX + nearZ * nearZ <= _radius * _radius)
                {
                    _runs.Add(pts);
                    _runMeta.Add(meta);
                }
            }
            run.Clear();
        }

        public List<RoadPath> Build()
        {
            // ---- nodes ---------------------------------------------------------------------------
            var nodeX = new List<double>();
            var nodeZ = new List<double>();
            var grid = new Dictionary<long, List<int>>();
            var use = new List<int>(); // vertices on each node
            var sequences = new List<int[]>(_runs.Count);
            var sequenceMeta = new List<Meta>(_runs.Count);
            var sequence = new List<int>(64);
            for (int r = 0; r < _runs.Count; r++)
            {
                double[] pts = _runs[r];
                sequence.Clear();
                for (int i = 0; i < pts.Length; i += 2)
                {
                    int node = NodeOf(pts[i], pts[i + 1], nodeX, nodeZ, grid, use);
                    if (sequence.Count == 0 || sequence[sequence.Count - 1] != node) sequence.Add(node);
                }
                if (sequence.Count < 2) continue;
                for (int i = 0; i < sequence.Count; i++) use[sequence[i]]++;
                sequences.Add(sequence.ToArray());
                sequenceMeta.Add(_runMeta[r]);
            }

            // ---- cut at shared nodes -------------------------------------------------------------
            var pieces = new List<int[]>(sequences.Count * 2);
            var pieceMeta = new List<Meta>(sequences.Count * 2);
            var ends = new int[nodeX.Count]; // piece ends on each node
            for (int s = 0; s < sequences.Count; s++)
            {
                int[] nodes = sequences[s];
                int start = 0;
                for (int i = 1; i < nodes.Length; i++)
                {
                    if (i != nodes.Length - 1 && use[nodes[i]] < 2) continue;
                    var piece = new int[i - start + 1];
                    Array.Copy(nodes, start, piece, 0, piece.Length);
                    pieces.Add(piece);
                    pieceMeta.Add(sequenceMeta[s]);
                    ends[nodes[start]]++;
                    ends[nodes[i]]++;
                    start = i;
                }
            }

            // ---- drop stubs, clip to the circle, subdivide, convert to the local frame -------------
            var roads = new List<RoadPath>(pieces.Count);
            var part = new List<double>(64);
            var dense = new List<float>(128);
            double radiusSq = _radius * _radius;
            for (int k = 0; k < pieces.Count; k++)
            {
                int[] nodes = pieces[k];
                double length = 0;
                for (int i = 1; i < nodes.Length; i++)
                    length += Math.Sqrt(Sq(nodeX[nodes[i]] - nodeX[nodes[i - 1]]) + Sq(nodeZ[nodes[i]] - nodeZ[nodes[i - 1]]));
                if (length < StubMaxM && (ends[nodes[0]] == 1 || ends[nodes[nodes.Length - 1]] == 1)) continue;

                float width = WidthOf(pieceMeta[k]);
                part.Clear();
                for (int i = 0; i + 1 < nodes.Length; i++)
                {
                    double ax = nodeX[nodes[i]], az = nodeZ[nodes[i]];
                    double dx = nodeX[nodes[i + 1]] - ax, dz = nodeZ[nodes[i + 1]] - az;
                    double qa = dx * dx + dz * dz;
                    if (qa == 0) continue;
                    // |a + t d|^2 = r^2
                    double qb = 2 * (ax * dx + az * dz), qc = ax * ax + az * az - radiusSq;
                    double disc = qb * qb - 4 * qa * qc;
                    if (disc <= 0) { Emit(part, dense, width, roads); continue; }
                    double root = Math.Sqrt(disc);
                    double t0 = Math.Max(0.0, (-qb - root) / (2 * qa)), t1 = Math.Min(1.0, (-qb + root) / (2 * qa));
                    if (t0 >= t1) { Emit(part, dense, width, roads); continue; }
                    if (part.Count == 0 || t0 > 0)
                    {
                        Emit(part, dense, width, roads);
                        part.Add(ax + dx * t0);
                        part.Add(az + dz * t0);
                    }
                    part.Add(ax + dx * t1);
                    part.Add(az + dz * t1);
                    if (t1 < 1) Emit(part, dense, width, roads);
                }
                Emit(part, dense, width, roads);
            }
            return roads;
        }

        /// <summary>Finishes one clipped part: subdivides it and adds it as a RoadPath in the LOCAL
        /// frame. THE place where road z (south, as in the tiles) becomes local z (north).</summary>
        static void Emit(List<double> part, List<float> dense, float width, List<RoadPath> roads)
        {
            if (part.Count >= 4)
            {
                double length = 0;
                for (int i = 2; i < part.Count; i += 2) length += Math.Sqrt(Sq(part[i] - part[i - 2]) + Sq(part[i + 1] - part[i - 1]));
                if (length >= MinPieceM)
                {
                    dense.Clear();
                    dense.Add((float)part[0]);
                    dense.Add((float)-part[1]);
                    for (int i = 2; i < part.Count; i += 2)
                    {
                        double ax = part[i - 2], az = part[i - 1], dx = part[i] - ax, dz = part[i + 1] - az;
                        int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz) / MaxStepM));
                        for (int s = 1; s <= steps; s++)
                        {
                            dense.Add((float)(ax + dx * s / steps));
                            dense.Add((float)-(az + dz * s / steps));
                        }
                    }
                    roads.Add(new RoadPath { Points = dense.ToArray(), WidthM = width });
                }
            }
            part.Clear();
        }

        float WidthOf(Meta meta)
        {
            if (!double.IsNaN(meta.Width)) return (float)meta.Width;
            if (!_widthsByClass.TryGetValue(meta.Class ?? "", out List<double> widths) || widths.Count == 0) return 0f;
            if (widths.Count > 1) widths.Sort(); // sorting again later is harmless
            return (float)widths[widths.Count / 2];
        }

        /// <summary>The node within NodeToleranceM of the point (the nearest one), or a new node there.</summary>
        static int NodeOf(double x, double z, List<double> nodeX, List<double> nodeZ, Dictionary<long, List<int>> grid, List<int> use)
        {
            long cx = (long)Math.Floor(x / NodeToleranceM), cz = (long)Math.Floor(z / NodeToleranceM);
            int best = -1;
            double bestSq = NodeToleranceM * NodeToleranceM;
            for (long gx = cx - 1; gx <= cx + 1; gx++)
            {
                for (long gz = cz - 1; gz <= cz + 1; gz++)
                {
                    if (!grid.TryGetValue((gx << 32) ^ (gz & 0xffffffffL), out List<int> cell)) continue;
                    for (int i = 0; i < cell.Count; i++)
                    {
                        int n = cell[i];
                        double d = Sq(nodeX[n] - x) + Sq(nodeZ[n] - z);
                        if (d <= bestSq) { best = n; bestSq = d; }
                    }
                }
            }
            if (best >= 0) return best;
            best = nodeX.Count;
            nodeX.Add(x);
            nodeZ.Add(z);
            use.Add(0);
            long key = (cx << 32) ^ (cz & 0xffffffffL);
            if (!grid.TryGetValue(key, out List<int> home)) grid.Add(key, home = new List<int>(2));
            home.Add(best);
            return best;
        }

        static double Sq(double v) { return v * v; }
    }
}
