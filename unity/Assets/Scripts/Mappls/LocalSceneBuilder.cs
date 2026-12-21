// Crops decoded tiles to a radius and merges them into one LayerMesh per layer+material.
// Also gives one BuildingInfo per building that keeps geometry inside the radius, and the ground
// area of every road the tiles draw (both need tiles parsed with features).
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

        sealed class BuildingAccumulator
        {
            public string Id;
            // Centre-relative metres in the TILE frame (z south), of the triangles that survived the crop.
            public double MinX = double.MaxValue, MaxX = double.MinValue, MinZ = double.MaxValue, MaxZ = double.MinValue;
            public double H = double.NaN; // header h; NaN when the tile gives none
            public double TopY = double.MinValue;
        }

        readonly double _radiusSq;
        readonly float _radiusM;
        readonly List<Accumulator> _order = new List<Accumulator>();
        readonly Dictionary<string, Accumulator> _byKey = new Dictionary<string, Accumulator>();
        float _maxHeight;
        readonly List<BuildingAccumulator> _buildings = new List<BuildingAccumulator>();
        readonly Dictionary<string, BuildingAccumulator> _buildingById = new Dictionary<string, BuildingAccumulator>();
        Dictionary<string, double> _roadAreas;

        // Scratch buffers reused across batches and tiles.
        double[] _xyz;
        int[] _indices;
        int[] _remap;
        byte[] _kept; // per triangle of the current building batch: 1 = survived the crop

        public LocalSceneBuilder(float radiusM)
        {
            _radiusM = radiusM;
            _radiusSq = (double)radiusM * radiusM;
        }

        /// <summary>Set before AddTile to also sum, per Mappls ID, the ground area of every feature of
        /// the `road` layer (whole tiles, not cropped). The road builder uses it to keep only roads
        /// that are drawn and to measure their width.</summary>
        public bool CollectRoadAreas;

        /// <summary>Square metres by road Mappls ID; null when CollectRoadAreas was off or no tile
        /// carried per-feature data for its roads.</summary>
        public IReadOnlyDictionary<string, double> RoadAreas { get { return _roadAreas; } }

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

                SceneFeature[] features = batch.Features;
                if (CollectRoadAreas && features != null && batch.Layer == "road") AddRoadAreas(features, xyz, indices, indexCount);

                // Buildings: remember which triangles survive, to box each feature afterwards.
                byte[] kept = null;
                if (features != null && (batch.Layer == "building" || batch.Layer == "roof"))
                {
                    int triangleCount = indexCount / 3;
                    if (_kept == null || _kept.Length < triangleCount) _kept = new byte[Math.Max(triangleCount, 8192)];
                    else Array.Clear(_kept, 0, triangleCount);
                    kept = _kept;
                }

                Accumulator acc = null;
                bool remapReady = false;
                for (int i = 0; i < indexCount; i += 3)
                {
                    int a = indices[i] * 3, c = indices[i + 1] * 3, e = indices[i + 2] * 3;
                    double dx = (xyz[a] + xyz[c] + xyz[e]) / 3.0 - centreX;
                    double dz = (xyz[a + 2] + xyz[c + 2] + xyz[e + 2]) / 3.0 - centreZ;
                    if (dx * dx + dz * dz > _radiusSq) continue;
                    if (kept != null) kept[i / 3] = 1;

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

                if (kept != null && acc != null) AddBuildings(features, kept, xyz, indices, indexCount, centreX, centreZ, yShift);
            }
        }

        /// <summary>One box per feature of a building or roof batch that kept at least one triangle:
        /// the x/z bounds of the kept triangles only, so the box lies on drawn geometry. The same
        /// Mappls ID in another batch (walls and roof) or another tile extends the same box.</summary>
        void AddBuildings(SceneFeature[] features, byte[] kept, double[] xyz, int[] indices, int indexCount,
            double centreX, double centreZ, double yShift)
        {
            for (int f = 0; f < features.Length; f++)
            {
                SceneFeature feature = features[f];
                if (feature.In <= 0 || feature.I0 < 0 || (long)feature.I0 + feature.In > indexCount) continue; // not a range of this batch
                int firstTriangle = feature.I0 / 3, lastTriangle = (feature.I0 + feature.In - 1) / 3;
                BuildingAccumulator box = null;
                for (int t = firstTriangle; t <= lastTriangle; t++)
                {
                    if (kept[t] == 0) continue;
                    if (box == null)
                    {
                        if (feature.Mid == null || !_buildingById.TryGetValue(feature.Mid, out box))
                        {
                            box = new BuildingAccumulator { Id = feature.Mid };
                            _buildings.Add(box);
                            if (feature.Mid != null) _buildingById.Add(feature.Mid, box);
                        }
                        if (!double.IsNaN(feature.H) && !(box.H >= feature.H)) box.H = feature.H;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        int o = indices[t * 3 + k] * 3;
                        double x = xyz[o] - centreX, y = xyz[o + 1] - yShift, z = xyz[o + 2] - centreZ;
                        if (x < box.MinX) box.MinX = x;
                        if (x > box.MaxX) box.MaxX = x;
                        if (z < box.MinZ) box.MinZ = z;
                        if (z > box.MaxZ) box.MaxZ = z;
                        if (y > box.TopY) box.TopY = y;
                    }
                }
            }
        }

        void AddRoadAreas(SceneFeature[] features, double[] xyz, int[] indices, int indexCount)
        {
            if (_roadAreas == null) _roadAreas = new Dictionary<string, double>();
            for (int f = 0; f < features.Length; f++)
            {
                SceneFeature feature = features[f];
                if (feature.Mid == null || feature.In <= 0 || feature.I0 < 0 || (long)feature.I0 + feature.In > indexCount) continue;
                double area = 0;
                for (int i = feature.I0 - feature.I0 % 3, end = feature.I0 + feature.In; i + 2 < end; i += 3)
                {
                    int a = indices[i] * 3, c = indices[i + 1] * 3, e = indices[i + 2] * 3;
                    area += 0.5 * Math.Abs((xyz[c] - xyz[a]) * (xyz[e + 2] - xyz[a + 2]) - (xyz[e] - xyz[a]) * (xyz[c + 2] - xyz[a + 2]));
                }
                _roadAreas.TryGetValue(feature.Mid, out double sum);
                _roadAreas[feature.Mid] = sum + area;
            }
        }

        /// <summary>True when nothing fell inside the radius.</summary>
        public bool IsEmpty { get { return _order.Count == 0; } }

        /// <param name="roads">Road centre-lines already in the local frame, or null for none.</param>
        public LocalScene Build(GeoPoint centre, IReadOnlyList<RoadPath> roads = null)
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
            var scene = new LocalScene { Centre = centre, RadiusM = _radiusM, Layers = layers, MaxHeightM = _maxHeight };
            if (_buildings.Count > 0)
            {
                var buildings = new BuildingInfo[_buildings.Count];
                for (int i = 0; i < buildings.Length; i++)
                {
                    BuildingAccumulator box = _buildings[i];
                    // Tile frame to local frame, the same conversion as TileFrameToLocalFrame: z is
                    // negated, so the box's southern edge (largest tile z) becomes its MinZ.
                    buildings[i] = new BuildingInfo
                    {
                        Id = box.Id,
                        MinX = (float)box.MinX,
                        MaxX = (float)box.MaxX,
                        MinZ = (float)-box.MaxZ,
                        MaxZ = (float)-box.MinZ,
                        HeightM = (float)(double.IsNaN(box.H) ? box.TopY : box.H),
                    };
                }
                scene.Buildings = buildings;
            }
            if (roads != null) scene.Roads = roads;
            return scene;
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
