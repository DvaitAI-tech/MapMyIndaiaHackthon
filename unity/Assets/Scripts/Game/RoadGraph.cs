// M4: the road network the monster walks on, built once per scene from LocalScene.Roads.
// Map-root local frame (metres, x east, z north); Vector2 is (x, z). No Unity objects.
//
// Every road point becomes a node. Points closer than JoinToleranceM (0.5 m, the contract's
// tolerance for paths that meet) become ONE node, which is what joins two paths at a shared end
// point (and also at a shared interior point, should the data give one). Points outside the limit
// radius are left out, with the segments that touch them, so a route can never leave the shown
// area: the limit disc is convex, and every segment kept has both ends inside it.
//
// Build allocates (once per scene load). TryFindRoute does not: Dijkstra with a lazy binary heap
// over arrays sized at build time, run only when a move starts.
using System.Collections.Generic;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.Game
{
    public sealed class RoadGraph
    {
        public const float JoinToleranceM = 0.5f;

        float[] _x, _z;
        int _nodeCount;
        // Adjacency in compressed rows: neighbours of node n are _adj[_first[n] .. _first[n + 1]).
        int[] _first, _adj;
        float[] _adjLength;
        // Search scratch.
        float[] _dist;
        int[] _prev;
        float[] _heapKey;
        int[] _heapNode;
        int _heapCount;

        RoadGraph() { }

        public int NodeCount => _nodeCount;
        /// <summary>Number of undirected segments.</summary>
        public int EdgeCount => _adj.Length / 2;
        public Vector2 Node(int index) => new Vector2(_x[index], _z[index]);

        /// <summary>Number of segments that meet at the node.</summary>
        public int Degree(int index) => _first[index + 1] - _first[index];

        /// <summary>Builds the graph, or returns null when no segment lies inside
        /// <paramref name="limitRadiusM"/> (then there is nothing to walk on).</summary>
        public static RoadGraph Build(IReadOnlyList<RoadPath> roads, float limitRadiusM)
        {
            if (roads == null || roads.Count == 0 || !(limitRadiusM > 0f)) return null;
            float limitSqr = limitRadiusM * limitRadiusM;
            var xs = new List<float>(256);
            var zs = new List<float>(256);
            var next = new List<int>(256);              // next node in the same grid cell, -1 at the end
            var cells = new Dictionary<long, int>(256); // grid cell -> first node in it
            var edges = new List<int>(512);             // node pairs

            for (int r = 0; r < roads.Count; r++)
            {
                RoadPath road = roads[r];
                if (road == null || road.Points == null) continue;
                float[] p = road.Points;
                int previous = -1;
                for (int k = 0; k + 1 < p.Length; k += 2)
                {
                    float x = p[k], z = p[k + 1];
                    if (float.IsNaN(x) || float.IsNaN(z) || x * x + z * z > limitSqr)
                    {
                        previous = -1; // the segment into and out of this point is dropped
                        continue;
                    }
                    int node = FindOrAdd(x, z, xs, zs, next, cells);
                    if (previous >= 0 && previous != node)
                    {
                        edges.Add(previous);
                        edges.Add(node);
                    }
                    previous = node;
                }
            }
            if (edges.Count == 0) return null;

            int n = xs.Count;
            var graph = new RoadGraph
            {
                _x = xs.ToArray(),
                _z = zs.ToArray(),
                _nodeCount = n,
                _first = new int[n + 1],
                _adj = new int[edges.Count],
                _adjLength = new float[edges.Count],
                _dist = new float[n],
                _prev = new int[n],
                // Lazy heap: at most one entry per relaxation, plus the start.
                _heapKey = new float[edges.Count + 1],
                _heapNode = new int[edges.Count + 1],
            };
            for (int e = 0; e < edges.Count; e++) graph._first[edges[e] + 1]++;
            for (int i = 0; i < n; i++) graph._first[i + 1] += graph._first[i];
            var fill = new int[n];
            for (int e = 0; e < edges.Count; e += 2)
            {
                int a = edges[e], b = edges[e + 1];
                float dx = graph._x[a] - graph._x[b], dz = graph._z[a] - graph._z[b];
                float length = Mathf.Sqrt(dx * dx + dz * dz);
                int ia = graph._first[a] + fill[a]++;
                graph._adj[ia] = b;
                graph._adjLength[ia] = length;
                int ib = graph._first[b] + fill[b]++;
                graph._adj[ib] = a;
                graph._adjLength[ib] = length;
            }
            return graph;
        }

        static long CellKey(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

        static int FindOrAdd(float x, float z, List<float> xs, List<float> zs, List<int> next, Dictionary<long, int> cells)
        {
            int cx = Mathf.FloorToInt(x / JoinToleranceM), cz = Mathf.FloorToInt(z / JoinToleranceM);
            const float tolSqr = JoinToleranceM * JoinToleranceM;
            for (int ix = cx - 1; ix <= cx + 1; ix++)
            {
                for (int iz = cz - 1; iz <= cz + 1; iz++)
                {
                    if (!cells.TryGetValue(CellKey(ix, iz), out int node)) continue;
                    for (; node >= 0; node = next[node])
                    {
                        float dx = xs[node] - x, dz = zs[node] - z;
                        if (dx * dx + dz * dz <= tolSqr) return node;
                    }
                }
            }
            int added = xs.Count;
            xs.Add(x);
            zs.Add(z);
            long key = CellKey(cx, cz);
            next.Add(cells.TryGetValue(key, out int head) ? head : -1);
            cells[key] = added;
            return added;
        }

        /// <summary>The node nearest to the point (a scan over all nodes; call it per move, not per
        /// frame).</summary>
        public int Nearest(Vector2 point, out float distance)
        {
            int best = -1;
            float bestSqr = float.MaxValue;
            for (int i = 0; i < _nodeCount; i++)
            {
                float dx = _x[i] - point.x, dz = _z[i] - point.y;
                float sqr = dx * dx + dz * dz;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    best = i;
                }
            }
            distance = best >= 0 ? Mathf.Sqrt(bestSqr) : float.MaxValue;
            return best;
        }

        /// <summary>
        /// Route for a walker: <paramref name="from"/>, then the road nodes from the one nearest
        /// <paramref name="from"/> to the one nearest <paramref name="to"/> that the roads actually
        /// connect it with, then <paramref name="to"/>. Written into <paramref name="waypoints"/>
        /// (cleared first; untouched contents are undefined when the answer is false).
        /// False when walking makes no sense: the roads are further than
        /// <paramref name="maxStepOffM"/> from either end, both ends are nearest to the same road
        /// point, or the road part is longer than <paramref name="maxRouteM"/>.
        /// </summary>
        public bool TryFindRoute(Vector2 from, Vector2 to, float maxStepOffM, float maxRouteM, List<Vector2> waypoints)
        {
            if (waypoints == null) return false;
            waypoints.Clear();
            int start = Nearest(from, out float startDistance);
            if (start < 0 || startDistance > maxStepOffM) return false;

            // Shortest road distance from `start` to everything it is connected to.
            for (int i = 0; i < _nodeCount; i++)
            {
                _dist[i] = float.MaxValue;
                _prev[i] = -1;
            }
            _heapCount = 0;
            _dist[start] = 0f;
            Push(0f, start);
            while (_heapCount > 0)
            {
                Pop(out float key, out int node);
                if (key > _dist[node]) continue; // an older, longer entry
                for (int e = _first[node]; e < _first[node + 1]; e++)
                {
                    int other = _adj[e];
                    float candidate = key + _adjLength[e];
                    if (candidate < _dist[other])
                    {
                        _dist[other] = candidate;
                        _prev[other] = node;
                        Push(candidate, other);
                    }
                }
            }

            // Leave the road at the reachable node nearest the destination.
            int goal = -1;
            float goalSqr = float.MaxValue;
            for (int i = 0; i < _nodeCount; i++)
            {
                if (_dist[i] == float.MaxValue) continue;
                float dx = _x[i] - to.x, dz = _z[i] - to.y;
                float sqr = dx * dx + dz * dz;
                if (sqr < goalSqr)
                {
                    goalSqr = sqr;
                    goal = i;
                }
            }
            if (goal < 0 || goal == start) return false;
            if (goalSqr > maxStepOffM * maxStepOffM || _dist[goal] > maxRouteM) return false;

            waypoints.Add(from);
            int firstRoad = waypoints.Count;
            for (int node = goal; node >= 0; node = _prev[node]) waypoints.Add(new Vector2(_x[node], _z[node]));
            waypoints.Reverse(firstRoad, waypoints.Count - firstRoad);
            waypoints.Add(to);
            return true;
        }

        void Push(float key, int node)
        {
            int i = _heapCount++;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (_heapKey[parent] <= key) break;
                _heapKey[i] = _heapKey[parent];
                _heapNode[i] = _heapNode[parent];
                i = parent;
            }
            _heapKey[i] = key;
            _heapNode[i] = node;
        }

        void Pop(out float key, out int node)
        {
            key = _heapKey[0];
            node = _heapNode[0];
            int last = --_heapCount;
            if (last == 0) return;
            float lastKey = _heapKey[last];
            int lastNode = _heapNode[last];
            int i = 0;
            while (true)
            {
                int child = 2 * i + 1;
                if (child >= last) break;
                if (child + 1 < last && _heapKey[child + 1] < _heapKey[child]) child++;
                if (_heapKey[child] >= lastKey) break;
                _heapKey[i] = _heapKey[child];
                _heapNode[i] = _heapNode[child];
                i = child;
            }
            _heapKey[i] = lastKey;
            _heapNode[i] = lastNode;
        }
    }

    /// <summary>Moves a point along a list of waypoints at whatever distance per step the caller
    /// gives it. Fill <see cref="Points"/>, call <see cref="Restart"/>, then
    /// <see cref="Advance"/>. No allocation once the list has grown.</summary>
    public sealed class PathWalker
    {
        readonly List<Vector2> _points = new List<Vector2>(64);
        int _segment;
        float _along;

        public List<Vector2> Points => _points;
        public Vector2 Position { get; private set; }
        /// <summary>Unit travel direction of the last segment walked; zero before the first step.</summary>
        public Vector2 Direction { get; private set; }
        public bool Done { get; private set; } = true;

        public void Restart()
        {
            _segment = 0;
            _along = 0f;
            Direction = Vector2.zero;
            Position = _points.Count > 0 ? _points[0] : Vector2.zero;
            Done = _points.Count < 2;
        }

        public void Advance(float distance)
        {
            if (!(distance > 0f)) return;
            while (!Done)
            {
                Vector2 a = _points[_segment], b = _points[_segment + 1];
                Vector2 d = b - a;
                float length = d.magnitude;
                if (length > 1e-4f) Direction = d / length;
                float left = length - _along;
                if (distance < left)
                {
                    _along += distance;
                    Position = a + Direction * _along;
                    return;
                }
                distance -= Mathf.Max(0f, left);
                Position = b;
                _along = 0f;
                _segment++;
                if (_segment >= _points.Count - 1) Done = true;
            }
        }
    }
}
