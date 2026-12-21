// Crops decoded tiles to a radius and merges them into one LayerMesh per layer+material.
// Mirrors main() in tools/scene_tile_to_glb.py, extended to several tiles.
// Pure .NET, no UnityEngine, no LINQ. One instance per LoadAsync; not thread-safe.
using System;
using System.Collections.Generic;

namespace ArMap.Mappls
{
    public sealed class LocalSceneBuilder
    {
        sealed class Accumulator
        {
            public string Layer, Material;
            public float[] Positions = new float[3 * 256]; // centre-relative, still in the TILE frame
            public int PositionCount;                       // floats used
            public int[] Indices = new int[3 * 256];
            public int IndexCount;
        }

        readonly double _radiusSq;
        readonly float _radiusM;
        readonly List<Accumulator> _order = new List<Accumulator>();
        readonly Dictionary<string, Accumulator> _byKey = new Dictionary<string, Accumulator>();
        float _maxHeight;

        // Scratch buffers reused across batches and tiles.
        double[] _xyz;
        int[] _indices;
        int[] _remap;

        public LocalSceneBuilder(float radiusM)
        {
            _radiusM = radiusM;
            _radiusSq = (double)radiusM * radiusM;
        }

        /// <summary>Adds every triangle of <paramref name="tile"/> whose centroid lies within the radius
        /// of the centre. <paramref name="centreX"/>/<paramref name="centreZ"/> are the centre in THIS
        /// tile's frame (metres east / south of its north-west corner); for a neighbour tile they lie
        /// outside 0..extentM.</summary>
        public void AddTile(SceneTile tile, double centreX, double centreZ)
        {
            SceneBatch[] batches = tile.Batches;
            for (int b = 0; b < batches.Length; b++)
            {
                SceneBatch batch = batches[b];
                if (!SceneBatchDecoder.IsMeshLayer(batch.Layer)) continue;
                int vertexCount = batch.VertexCount, indexCount = batch.IndexCount;
                if (vertexCount == 0 || indexCount == 0) continue;

                SceneBatchDecoder.DecodePositions(tile, batch, ref _xyz);
                SceneBatchDecoder.DecodeIndices(tile, batch, ref _indices);
                double[] xyz = _xyz;
                int[] indices = _indices;

                // `absolute` batches (bridges) carry y as elevation above sea level, the rest are
                // heights above terrain. As in the reference: drop the batch onto its own lowest point.
                double yShift = 0;
                if (batch.Absolute)
                {
                    double min = double.MaxValue;
                    for (int o = 1, end = vertexCount * 3; o < end; o += 3) if (xyz[o] < min) min = xyz[o];
                    yShift = min;
                }

                Accumulator acc = null;
                bool remapReady = false;
                for (int i = 0; i < indexCount; i += 3)
                {
                    int a = indices[i] * 3, c = indices[i + 1] * 3, e = indices[i + 2] * 3;
                    double dx = (xyz[a] + xyz[c] + xyz[e]) / 3.0 - centreX;
                    double dz = (xyz[a + 2] + xyz[c + 2] + xyz[e + 2]) / 3.0 - centreZ;
                    if (dx * dx + dz * dz > _radiusSq) continue;

                    if (!remapReady)
                    {
                        if (_remap == null || _remap.Length < vertexCount) _remap = new int[Math.Max(vertexCount, 4096)];
                        for (int k = 0; k < vertexCount; k++) _remap[k] = -1;
                        remapReady = true;
                        acc = GetAccumulator(batch.Layer, batch.Material);
                    }
                    if (acc.IndexCount + 3 > acc.Indices.Length) Array.Resize(ref acc.Indices, acc.Indices.Length * 2);
                    for (int k = 0; k < 3; k++)
                    {
                        int source = indices[i + k];
                        int target = _remap[source];
                        if (target < 0)
                        {
                            if (acc.PositionCount + 3 > acc.Positions.Length) Array.Resize(ref acc.Positions, acc.Positions.Length * 2);
                            target = acc.PositionCount / 3;
                            _remap[source] = target;
                            int o = source * 3;
                            float y = (float)(xyz[o + 1] - yShift);
                            acc.Positions[acc.PositionCount] = (float)(xyz[o] - centreX);
                            acc.Positions[acc.PositionCount + 1] = y;
                            acc.Positions[acc.PositionCount + 2] = (float)(xyz[o + 2] - centreZ);
                            acc.PositionCount += 3;
                            if (y > _maxHeight) _maxHeight = y;
                        }
                        acc.Indices[acc.IndexCount++] = target;
                    }
                }
            }
        }

        /// <summary>True when nothing fell inside the radius.</summary>
        public bool IsEmpty { get { return _order.Count == 0; } }

        public LocalScene Build(GeoPoint centre)
        {
            var layers = new List<LayerMesh>(_order.Count);
            for (int i = 0; i < _order.Count; i++)
            {
                Accumulator acc = _order[i];
                var mesh = new LayerMesh
                {
                    Layer = acc.Layer,
                    Material = acc.Material,
                    Positions = new float[acc.PositionCount],
                    Indices = new int[acc.IndexCount],
                };
                TileFrameToLocalFrame(acc.Positions, acc.PositionCount, acc.Indices, acc.IndexCount, mesh.Positions, mesh.Indices);
                layers.Add(mesh);
            }
            return new LocalScene { Centre = centre, RadiusM = _radiusM, Layers = layers, MaxHeightM = _maxHeight };
        }

        /// <summary>THE one place where the tile frame becomes the local frame of Contracts.cs.
        /// Tile frame: x east, y up, z SOUTH (right-handed, counter-clockwise front faces).
        /// Local frame: x east, y up, z NORTH (Unity, left-handed, clockwise front faces).
        /// Negating z mirrors the geometry, which reverses the apparent winding, so the second and
        /// third index of every triangle are swapped to keep the faces pointing outwards.</summary>
        public static void TileFrameToLocalFrame(float[] tilePositions, int positionCount, int[] tileIndices, int indexCount,
            float[] localPositions, int[] localIndices)
        {
            for (int o = 0; o < positionCount; o += 3)
            {
                localPositions[o] = tilePositions[o];
                localPositions[o + 1] = tilePositions[o + 1];
                localPositions[o + 2] = -tilePositions[o + 2];
            }
            for (int i = 0; i < indexCount; i += 3)
            {
                localIndices[i] = tileIndices[i];
                localIndices[i + 1] = tileIndices[i + 2];
                localIndices[i + 2] = tileIndices[i + 1];
            }
        }

        Accumulator GetAccumulator(string layer, string material)
        {
            string key = layer + "\n" + material;
            if (!_byKey.TryGetValue(key, out Accumulator acc))
            {
                acc = new Accumulator { Layer = layer, Material = material };
                _byKey.Add(key, acc);
                _order.Add(acc);
            }
            return acc;
        }
    }
}
