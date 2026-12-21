// Edit-mode tests for the data layer. No network: tiles are built in memory.
// The same file runs under plain NUnit outside Unity (tools/mappls-harness/tests).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ArMap.Mappls.Tests
{
    public class SceneDecodeTests
    {
        // ---- synthetic MST1 tiles ----------------------------------------------------------------

        internal sealed class Batch
        {
            public string Layer = "road", Material = "road.asphalt";
            public bool Absolute;
            public double[] Xyz;       // tile-frame metres
            public int[] Indices;
            public int? VertexCountOverride;
            /// <summary>The JSON array of the batch's features; null = one feature "X" over all indices.</summary>
            public string FeaturesJson;
        }

        const double ScaleXZ = 0.1, ScaleY = 0.05;

        internal static byte[] Tile(int version, double extentM, params Batch[] batches)
        {
            var blob = new MemoryStream();
            var json = new StringBuilder();
            json.Append("{\"v\":").Append(version).Append(",\"minor\":1,\"somethingNew\":{\"a\":[1,2,{\"b\":null}]},\"extentM\":")
                .Append(extentM.ToString("R", CultureInfo.InvariantCulture)).Append(",\"batches\":[");
            for (int b = 0; b < batches.Length; b++)
            {
                Batch batch = batches[b];
                int vertexCount = batch.Xyz.Length / 3;
                long positionOffset = blob.Length;
                for (int i = 0; i < batch.Xyz.Length; i++)
                {
                    double scale = i % 3 == 1 ? ScaleY : ScaleXZ;
                    short stored = (short)Math.Round(batch.Xyz[i] / scale);
                    blob.WriteByte((byte)(stored & 0xff));
                    blob.WriteByte((byte)((stored >> 8) & 0xff));
                }
                long indexOffset = blob.Length;
                int previous = 0;
                foreach (int index in batch.Indices)
                {
                    int delta = index - previous;
                    previous = index;
                    int zigzag = (delta << 1) ^ (delta >> 31);
                    blob.WriteByte((byte)(zigzag & 0xff));
                    blob.WriteByte((byte)((zigzag >> 8) & 0xff));
                }
                if (b > 0) json.Append(',');
                json.Append("{\"layer\":\"").Append(batch.Layer).Append("\",\"material\":\"").Append(batch.Material)
                    .Append("\",\"absolute\":").Append(batch.Absolute ? "true" : "false")
                    .Append(",\"vertexCount\":").Append(batch.VertexCountOverride ?? vertexCount)
                    .Append(",\"indexCount\":").Append(batch.Indices.Length)
                    .Append(",\"attributes\":{\"position\":{\"o\":").Append(positionOffset)
                    .Append(",\"t\":\"i16\",\"n\":3,\"scale\":[0.1,0.05,0.1],\"offset\":[0,0,0]},\"normal\":{\"o\":0,\"t\":\"i8\",\"n\":2}}")
                    .Append(",\"indices\":{\"o\":").Append(indexOffset).Append(",\"t\":\"u16\",\"delta\":true}")
                    .Append(",\"features\":").Append(batch.FeaturesJson ?? "[{\"mid\":\"X\",\"h\":1.5,\"i0\":0,\"in\":" + batch.Indices.Length + "}]")
                    .Append(",\"texture\":null}");
            }
            json.Append("],\"instances\":[{\"model\":\"tree\"}],\"labels\":[]}");
            byte[] header = Encoding.UTF8.GetBytes(json.ToString());
            var tile = new MemoryStream();
            tile.Write(new[] { (byte)'M', (byte)'S', (byte)'T', (byte)'1' }, 0, 4);
            tile.Write(BitConverter.GetBytes((uint)header.Length), 0, 4);
            tile.Write(header, 0, header.Length);
            blob.WriteTo(tile);
            return tile.ToArray();
        }

        /// <summary>A ground triangle around (x, z) that faces UP in the tile frame
        /// (right-handed, z south, counter-clockwise front).</summary>
        internal static double[] UpTriangle(double x, double y, double z)
        {
            return new[] { x - 5, y, z - 5, x - 5, y, z + 5, x + 5, y, z - 5 };
        }

        static LocalScene Crop(byte[] tileBytes, double centreX, double centreZ, float radius)
        {
            var builder = new LocalSceneBuilder(radius);
            builder.AddTile(Mst1Parser.Parse(tileBytes), centreX, centreZ);
            return builder.Build(new GeoPoint(0, 0));
        }

        // ---- container ---------------------------------------------------------------------------

        [Test]
        public void Parse_ReadsOnlyWhatItNeeds()
        {
            SceneTile tile = Mst1Parser.Parse(Tile(1, 2000, new Batch { Xyz = UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 2 } }), true);
            Assert.That(tile.Version, Is.EqualTo(1));
            Assert.That(tile.ExtentM, Is.EqualTo(2000));
            Assert.That(tile.Batches.Length, Is.EqualTo(1));
            Assert.That(tile.Batches[0].Position.Components, Is.EqualTo(3));
            Assert.That(tile.Batches[0].Indices.Delta, Is.True);
            Assert.That(tile.Batches[0].Features.Length, Is.EqualTo(1));
            Assert.That(tile.Batches[0].Features[0].H, Is.EqualTo(1.5));
        }

        [Test]
        public void Parse_RefusesUnknownVersion()
        {
            byte[] data = Tile(2, 2000, new Batch { Xyz = UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 2 } });
            MapplsException e = Assert.Throws<MapplsException>(() => Mst1Parser.Parse(data));
            Assert.That(e.Message, Does.Contain("version 2"));
        }

        [Test]
        public void Parse_RefusesWrongSignatureAndTruncatedHeader()
        {
            byte[] data = Tile(1, 2000, new Batch { Xyz = UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 2 } });
            byte[] wrong = (byte[])data.Clone();
            wrong[3] = (byte)'2';
            Assert.Throws<MapplsException>(() => Mst1Parser.Parse(wrong));
            byte[] cut = new byte[40];
            Array.Copy(data, cut, 40);
            Assert.Throws<MapplsException>(() => Mst1Parser.Parse(cut));
            Assert.Throws<MapplsException>(() => Mst1Parser.Parse(null));
        }

        // ---- decode, crop, frame -----------------------------------------------------------------

        [Test]
        public void Crop_KeepsTrianglesByCentroid_AndConvertsToLocalFrame()
        {
            var xyz = new List<double>(UpTriangle(100, 0, 100));
            xyz.AddRange(UpTriangle(500, 0, 100)); // far outside the radius
            LocalScene scene = Crop(Tile(1, 2000, new Batch { Xyz = xyz.ToArray(), Indices = new[] { 3, 4, 5, 0, 1, 2 } }), 100, 100, 50f);

            Assert.That(scene.Layers.Count, Is.EqualTo(1));
            LayerMesh mesh = scene.Layers[0];
            Assert.That(mesh.Layer, Is.EqualTo("road"));
            Assert.That(mesh.Material, Is.EqualTo("road.asphalt"));
            Assert.That(mesh.TriangleCount, Is.EqualTo(1));
            Assert.That(mesh.VertexCount, Is.EqualTo(3));

            // First vertex of the triangle: tile (95, 0, 95) = 5 m west and 5 m NORTH of the centre.
            float[] p = mesh.Positions;
            int a = mesh.Indices[0] * 3, b = mesh.Indices[1] * 3, c = mesh.Indices[2] * 3;
            Assert.That(p[a], Is.EqualTo(-5f).Within(1e-4));
            Assert.That(p[a + 1], Is.EqualTo(0f).Within(1e-4));
            Assert.That(p[a + 2], Is.EqualTo(5f).Within(1e-4), "z must point north in the local frame");

            // Unity front face is clockwise; its normal is cross(b-a, c-a) and must still point up.
            float normalY = (p[b + 2] - p[a + 2]) * (p[c] - p[a]) - (p[b] - p[a]) * (p[c + 2] - p[a + 2]);
            Assert.That(normalY, Is.GreaterThan(0f), "winding must be flipped together with z");
        }

        [Test]
        public void Crop_AbsoluteBatchIsDroppedOntoItsLowestPoint()
        {
            double[] xyz = UpTriangle(100, 216, 100);
            xyz[4] = 226; // one vertex 10 m higher
            LocalScene scene = Crop(Tile(1, 2000, new Batch { Layer = "bridge", Material = "bridge.concrete", Absolute = true, Xyz = xyz, Indices = new[] { 0, 1, 2 } }), 100, 100, 50f);
            Assert.That(scene.MaxHeightM, Is.EqualTo(10f).Within(1e-3));
            float min = float.MaxValue;
            for (int o = 1; o < scene.Layers[0].Positions.Length; o += 3) min = Math.Min(min, scene.Layers[0].Positions[o]);
            Assert.That(min, Is.EqualTo(0f).Within(1e-3));
        }

        [Test]
        public void Crop_SkipsLayersThatAreNotMeshes_AndMergesSameMaterial()
        {
            byte[] data = Tile(1, 2000,
                new Batch { Xyz = UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 2 } },
                new Batch { Layer = "mystery", Material = "m", Xyz = UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 2 } },
                new Batch { Xyz = UpTriangle(110, 0, 100), Indices = new[] { 0, 1, 2 } },
                new Batch { Layer = "building", Material = "facade.a", Xyz = UpTriangle(100, 12, 100), Indices = new[] { 0, 1, 2 } });
            LocalScene scene = Crop(data, 100, 100, 50f);
            Assert.That(scene.Layers.Count, Is.EqualTo(2));
            Assert.That(scene.Layers[0].TriangleCount, Is.EqualTo(2));
            Assert.That(scene.Layers[0].VertexCount, Is.EqualTo(6));
            Assert.That(scene.Layers[0].Indices[3], Is.GreaterThanOrEqualTo(3), "second batch must be re-based");
            Assert.That(scene.Layers[1].Layer, Is.EqualTo("building"));
            Assert.That(scene.MaxHeightM, Is.EqualTo(12f).Within(1e-3));
        }

        [Test]
        public void Decode_RefusesIndexOutsideVertexRange()
        {
            byte[] high = Tile(1, 2000, new Batch { Xyz = UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 3 } });
            Assert.Throws<MapplsException>(() => Crop(high, 100, 100, 50f));
            byte[] negative = Tile(1, 2000, new Batch { Xyz = UpTriangle(100, 0, 100), Indices = new[] { 0, -1, 2 } });
            Assert.Throws<MapplsException>(() => Crop(negative, 100, 100, 50f));
            byte[] outsideBlob = Tile(1, 2000, new Batch { Xyz = UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 2 }, VertexCountOverride = 100000 });
            Assert.Throws<MapplsException>(() => Crop(outsideBlob, 100, 100, 50f));
        }

        // ---- tiles around a point, cache -----------------------------------------------------------

        internal sealed class FakeFetcher : ITileFetcher
        {
            public readonly Dictionary<long, byte[]> Tiles = new Dictionary<long, byte[]>();
            public readonly List<string> Requests = new List<string>();
            public double MaxAge = 3600;

            public Task<TileFetchResult> GetSceneTileAsync(int x, int y, CancellationToken ct)
            {
                lock (Requests) Requests.Add(x + "/" + y);
                Tiles.TryGetValue(((long)x << 32) | (uint)y, out byte[] body); // missing = 204
                return Task.FromResult(new TileFetchResult(body, MaxAge));
            }

            public void Put(int x, int y, byte[] tile) { Tiles[((long)x << 32) | (uint)y] = tile; }
        }

        internal const int TX = 11708, TY = 6835;

        internal static GeoPoint PointInTile(double fractionX, double fractionY)
        {
            double n = 1 << TileMath.SceneZoom;
            double lng = (TX + fractionX) / n * 360.0 - 180.0;
            double lat = Math.Atan(Math.Sinh(Math.PI * (1 - 2 * (TY + fractionY) / n))) * 180.0 / Math.PI;
            return new GeoPoint(lat, lng);
        }

        static double Extent { get { return TileMath.ApproxTileExtentM(PointInTile(0.5, 0.5).Lat, TileMath.SceneZoom); } }

        internal static LocalScene Load(MapplsSceneSource source, GeoPoint centre, float radius)
        {
            // Off the test thread so nothing depends on Unity's synchronization context.
            return Task.Run(() => source.LoadAsync(centre, radius, CancellationToken.None)).GetAwaiter().GetResult();
        }

        [Test]
        public void TileFraction_MatchesTheReferenceOnTheOkhlaPoint()
        {
            TileMath.TileFraction(28.550716, 77.268928, 14, out double fx, out double fy);
            Assert.That((int)fx, Is.EqualTo(11708));
            Assert.That((int)fy, Is.EqualTo(6835));
            // Reference prints "centre at local (1277.9, 541.1)" with extent 2148.64.
            Assert.That((fx - 11708) * 2148.64, Is.EqualTo(1277.94).Within(0.01));
            Assert.That((fy - 6835) * 2148.64, Is.EqualTo(541.06).Within(0.01));
            Assert.That(TileMath.ApproxTileExtentM(28.550716, 14), Is.EqualTo(2148.64).Within(2.0));
        }

        [Test]
        public void Load_PointInsideATile_RequestsOneTile()
        {
            double e = Extent;
            var fetcher = new FakeFetcher();
            fetcher.Put(TX, TY, Tile(1, e, new Batch { Xyz = UpTriangle(e / 2, 0, e / 2), Indices = new[] { 0, 1, 2 } }));
            LocalScene scene = Load(new MapplsSceneSource(fetcher), PointInTile(0.5, 0.5), 50f);
            Assert.That(fetcher.Requests.Count, Is.EqualTo(1));
            Assert.That(scene.Layers[0].TriangleCount, Is.EqualTo(1));
            Assert.That(scene.RadiusM, Is.EqualTo(50f));
        }

        [Test]
        public void Load_NearAnEdge_MergesTheNeighbourTile()
        {
            double e = Extent;
            var fetcher = new FakeFetcher();
            // Centre 20 m west of the east edge. One triangle 10 m west of the centre in the centre tile,
            // one 30 m east of the centre, which is 10 m inside the eastern neighbour.
            fetcher.Put(TX, TY, Tile(1, e, new Batch { Xyz = UpTriangle(e - 30, 0, e / 2), Indices = new[] { 0, 1, 2 } }));
            fetcher.Put(TX + 1, TY, Tile(1, e, new Batch { Xyz = UpTriangle(10, 0, e / 2), Indices = new[] { 0, 1, 2 } }));
            LocalScene scene = Load(new MapplsSceneSource(fetcher), PointInTile(1 - 20 / e, 0.5), 50f);

            Assert.That(fetcher.Requests.Count, Is.EqualTo(2));
            Assert.That(scene.Layers.Count, Is.EqualTo(1), "same layer+material from two tiles is one mesh");
            LayerMesh mesh = scene.Layers[0];
            Assert.That(mesh.TriangleCount, Is.EqualTo(2));
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int o = 0; o < mesh.Positions.Length; o += 3) { minX = Math.Min(minX, mesh.Positions[o]); maxX = Math.Max(maxX, mesh.Positions[o]); }
            Assert.That(minX, Is.EqualTo(-15f).Within(0.1));
            Assert.That(maxX, Is.EqualTo(35f).Within(0.1), "the neighbour's geometry continues east of the edge");
        }

        [Test]
        public void Load_NearACorner_RequestsFourTiles_AndToleratesEmptyOnes()
        {
            double e = Extent;
            var fetcher = new FakeFetcher();
            fetcher.Put(TX, TY, Tile(1, e, new Batch { Xyz = UpTriangle(20, 0, 20), Indices = new[] { 0, 1, 2 } }));
            // North-west neighbour: 10 m west and 10 m north of the shared corner. The other two answer 204.
            fetcher.Put(TX - 1, TY - 1, Tile(1, e, new Batch { Xyz = UpTriangle(e - 10, 0, e - 10), Indices = new[] { 0, 1, 2 } }));
            LocalScene scene = Load(new MapplsSceneSource(fetcher), PointInTile(20 / e, 20 / e), 50f);
            Assert.That(fetcher.Requests.Count, Is.EqualTo(4));
            Assert.That(scene.Layers[0].TriangleCount, Is.EqualTo(2));
            float maxZ = float.MinValue;
            for (int o = 2; o < scene.Layers[0].Positions.Length; o += 3) maxZ = Math.Max(maxZ, scene.Layers[0].Positions[o]);
            Assert.That(maxZ, Is.EqualTo(35f).Within(0.1), "the northern neighbour lies at +z");
        }

        [Test]
        public void Load_OverhangMargin_DecidesWhenTheNeighbourIsNeeded()
        {
            double e = Extent;
            GeoPoint centre = PointInTile(1 - 100 / e, 0.5); // 100 m from the east edge
            var plain = new FakeFetcher();
            plain.Put(TX, TY, Tile(1, e, new Batch { Xyz = UpTriangle(e - 100, 0, e / 2), Indices = new[] { 0, 1, 2 } }));
            Load(new MapplsSceneSource(new SceneTileCache(plain), 0f), centre, 50f);
            Assert.That(plain.Requests.Count, Is.EqualTo(1));

            var withMargin = new FakeFetcher();
            withMargin.Put(TX, TY, Tile(1, e, new Batch { Xyz = UpTriangle(e - 100, 0, e / 2), Indices = new[] { 0, 1, 2 } }));
            // A building stored in the eastern neighbour that hangs 60 m over the edge into this tile.
            withMargin.Put(TX + 1, TY, Tile(1, e, new Batch { Layer = "building", Material = "facade.a", Xyz = UpTriangle(-60, 9, e / 2), Indices = new[] { 0, 1, 2 } }));
            LocalScene scene = Load(new MapplsSceneSource(withMargin), centre, 50f);
            Assert.That(withMargin.Requests.Count, Is.EqualTo(2));
            Assert.That(scene.Layers.Count, Is.EqualTo(2));
        }

        [Test]
        public void Load_NothingInRange_IsAMapplsException()
        {
            var fetcher = new FakeFetcher(); // every tile answers 204
            MapplsException e = Assert.Throws<MapplsException>(() => Load(new MapplsSceneSource(fetcher), PointInTile(0.5, 0.5), 50f));
            Assert.That(e.Message, Does.Contain("no 3D map data"));
            Assert.Throws<MapplsException>(() => Load(new MapplsSceneSource(fetcher), PointInTile(0.5, 0.5), 0f));
            Assert.Throws<MapplsException>(() => Load(new MapplsSceneSource(fetcher), new GeoPoint(95, 0), 50f));
        }

        [Test]
        public void Cache_HoldsATileForItsMaxAge_AndNoLonger()
        {
            double e = Extent, now = 0;
            var fetcher = new FakeFetcher();
            fetcher.Put(TX, TY, Tile(1, e, new Batch { Xyz = UpTriangle(e / 2, 0, e / 2), Indices = new[] { 0, 1, 2 } }));
            var source = new MapplsSceneSource(new SceneTileCache(fetcher, () => now));
            GeoPoint centre = PointInTile(0.5, 0.5);

            Load(source, centre, 50f);
            Load(source, centre, 50f);
            now = 3599;
            Load(source, centre, 50f);
            Assert.That(fetcher.Requests.Count, Is.EqualTo(1), "a held tile is never requested again");
            now = 3601;
            Load(source, centre, 50f);
            Assert.That(fetcher.Requests.Count, Is.EqualTo(2), "an expired tile is dropped and requested again");

            fetcher.MaxAge = 0; // not cacheable
            now = 8000;
            Load(source, centre, 50f);
            Load(source, centre, 50f);
            Assert.That(fetcher.Requests.Count, Is.EqualTo(4));
        }

        // ---- small rules ---------------------------------------------------------------------------

        [Test]
        public void CacheControl_MaxAge()
        {
            Assert.That(MapplsHttp.ParseMaxAge("public, max-age=3600, stale-while-revalidate=86400"), Is.EqualTo(3600));
            Assert.That(MapplsHttp.ParseMaxAge("max-age=60"), Is.EqualTo(60));
            Assert.That(MapplsHttp.ParseMaxAge("no-store, max-age=3600"), Is.EqualTo(0));
            Assert.That(MapplsHttp.ParseMaxAge("no-cache"), Is.EqualTo(0));
            Assert.That(MapplsHttp.ParseMaxAge(null), Is.EqualTo(0));
            Assert.That(MapplsHttp.ParseMaxAge("public"), Is.EqualTo(0));
        }

        [Test]
        public void Key_OnlyPublishableIsAccepted_AndNeverEchoed()
        {
            Assert.That(MapplsKeyRules.RequirePublishable(" mpk_abc123\n"), Is.EqualTo("mpk_abc123"));
            MapplsException secret = Assert.Throws<MapplsException>(() => MapplsKeyRules.RequirePublishable("msk_topsecretvalue"));
            Assert.That(secret.Message, Does.Not.Contain("topsecretvalue"));
            Assert.Throws<MapplsException>(() => MapplsKeyRules.RequirePublishable(""));
            Assert.Throws<MapplsException>(() => MapplsKeyRules.RequirePublishable(null));
            Assert.Throws<MapplsException>(() => MapplsKeyRules.RequirePublishable("abc"));
        }

        [Test]
        public void SceneTileUrl_HasLookAndNoKey()
        {
            Assert.That(MapplsHttp.SceneTileUrl(11708, 6835), Is.EqualTo("https://api.mappls.world/v1/tiles/scene/14/11708/6835.mst?look=14"));
        }
    }
}
