// Edit-mode tests for LocalScene.Buildings and LocalScene.Roads. No network: scene tiles and
// vector tiles are built in memory. The same file runs under plain NUnit outside Unity
// (tools/mappls-harness/tests).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ArMap.Mappls.Tests
{
    public class BuildingsAndRoadsTests
    {
        const int TX = SceneDecodeTests.TX, TY = SceneDecodeTests.TY;

        static SceneDecodeTests.Batch Building(string layer, string material, double[] xyz, int[] indices, string featuresJson)
        {
            return new SceneDecodeTests.Batch { Layer = layer, Material = material, Xyz = xyz, Indices = indices, FeaturesJson = featuresJson };
        }

        /// <summary>A flat triangle with corners (x0,z0), (x0,z1), (x1,z0) at height y, tile frame.</summary>
        static double[] Triangle(double x0, double z0, double x1, double z1, double y)
        {
            return new[] { x0, y, z0, x0, y, z1, x1, y, z0 };
        }

        static double[] Join(params double[][] parts)
        {
            var all = new List<double>();
            foreach (double[] part in parts) all.AddRange(part);
            return all.ToArray();
        }

        static LocalScene Crop(byte[] tileBytes, double centreX, double centreZ, float radius, bool withFeatures = true)
        {
            var builder = new LocalSceneBuilder(radius);
            builder.AddTile(Mst1Parser.Parse(tileBytes, withFeatures), centreX, centreZ);
            return builder.Build(new GeoPoint(0, 0));
        }

        static BuildingInfo ById(LocalScene scene, string id)
        {
            foreach (BuildingInfo b in scene.Buildings) if (b.Id == id) return b;
            Assert.Fail("no building " + id);
            return null;
        }

        // ---- buildings ---------------------------------------------------------------------------

        [Test]
        public void Buildings_OneBoxPerFeatureInTheRadius_InTheLocalFrame()
        {
            // A: 10..16 m east and 20..28 m SOUTH of the centre. B: far outside the radius.
            double[] xyz = Join(Triangle(110, 120, 116, 128, 9), Triangle(600, 100, 610, 110, 30));
            byte[] tile = SceneDecodeTests.Tile(1, 2000, Building("building", "facade.a", xyz, new[] { 0, 1, 2, 3, 4, 5 },
                "[{\"mid\":\"A\",\"h\":9,\"i0\":0,\"in\":3},{\"mid\":\"B\",\"h\":30,\"i0\":3,\"in\":3}]"));
            LocalScene scene = Crop(tile, 100, 100, 50f);

            Assert.That(scene.Buildings.Count, Is.EqualTo(1));
            BuildingInfo a = scene.Buildings[0];
            Assert.That(a.Id, Is.EqualTo("A"));
            Assert.That(a.HeightM, Is.EqualTo(9f));
            Assert.That(a.MinX, Is.EqualTo(10f).Within(1e-4));
            Assert.That(a.MaxX, Is.EqualTo(16f).Within(1e-4));
            Assert.That(a.MinZ, Is.EqualTo(-28f).Within(1e-4), "20..28 m south is z -28..-20 in the local frame (z north)");
            Assert.That(a.MaxZ, Is.EqualTo(-20f).Within(1e-4));
            Assert.That(a.CentreX, Is.EqualTo(13f).Within(1e-4));
            Assert.That(a.CentreZ, Is.EqualTo(-24f).Within(1e-4));

            // The box is the bounds of the mesh the same crop produced.
            float[] p = scene.Layers[0].Positions;
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int o = 0; o < p.Length; o += 3)
            {
                minX = Math.Min(minX, p[o]); maxX = Math.Max(maxX, p[o]);
                minZ = Math.Min(minZ, p[o + 2]); maxZ = Math.Max(maxZ, p[o + 2]);
            }
            Assert.That(new[] { a.MinX, a.MaxX, a.MinZ, a.MaxZ }, Is.EqualTo(new[] { minX, maxX, minZ, maxZ }));
        }

        [Test]
        public void Buildings_BoxCoversOnlyTheTrianglesThatSurviveTheCrop()
        {
            // One building of two triangles: the first near the centre, the second beyond the radius.
            double[] xyz = Join(Triangle(120, 100, 130, 110, 6), Triangle(170, 100, 190, 110, 6));
            byte[] tile = SceneDecodeTests.Tile(1, 2000, Building("building", "facade.a", xyz, new[] { 0, 1, 2, 3, 4, 5 },
                "[{\"mid\":\"CUT\",\"h\":6,\"i0\":0,\"in\":6}]"));
            LocalScene scene = Crop(tile, 100, 100, 50f);
            Assert.That(scene.Layers[0].TriangleCount, Is.EqualTo(1));
            BuildingInfo cut = ById(scene, "CUT");
            Assert.That(cut.MinX, Is.EqualTo(20f).Within(1e-4));
            Assert.That(cut.MaxX, Is.EqualTo(30f).Within(1e-4), "the triangle at 70..90 m was cropped away and must not widen the box");
        }

        [Test]
        public void Buildings_SameIdInWallsAndRoof_IsOneEntry()
        {
            byte[] tile = SceneDecodeTests.Tile(1, 2000,
                Building("building", "facade.a", Triangle(100, 100, 110, 110, 12), new[] { 0, 1, 2 }, "[{\"mid\":\"M\",\"h\":12,\"i0\":0,\"in\":3}]"),
                Building("roof", "roof.flat", Triangle(95, 90, 105, 100, 12), new[] { 0, 1, 2 }, "[{\"mid\":\"M\",\"h\":12,\"i0\":0,\"in\":3},{\"mid\":\"GONE\",\"h\":3,\"i0\":0,\"in\":0}]"),
                // A road feature is not a building, whatever its range says.
                new SceneDecodeTests.Batch { Xyz = SceneDecodeTests.UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 2 } });
            LocalScene scene = Crop(tile, 100, 100, 50f);
            Assert.That(scene.Buildings.Count, Is.EqualTo(1));
            BuildingInfo m = scene.Buildings[0];
            Assert.That(new[] { m.MinX, m.MaxX, m.MinZ, m.MaxZ }, Is.EqualTo(new[] { -5f, 10f, -10f, 10f }).Within(1e-4));
            Assert.That(m.HeightM, Is.EqualTo(12f));
        }

        [Test]
        public void Buildings_NoIdAndNoHeight_AreStillReported()
        {
            byte[] tile = SceneDecodeTests.Tile(1, 2000, Building("building", "facade.a",
                Join(Triangle(100, 100, 104, 104, 7.5), Triangle(110, 100, 114, 104, 3)), new[] { 0, 1, 2, 3, 4, 5 },
                "[{\"mid\":null,\"h\":null,\"i0\":0,\"in\":3},{\"h\":3,\"i0\":3,\"in\":3},{\"mid\":\"BAD\",\"h\":1,\"i0\":3,\"in\":300}]"));
            LocalScene scene = Crop(tile, 100, 100, 50f);
            Assert.That(scene.Buildings.Count, Is.EqualTo(2), "two features without an id are two buildings; a range outside the batch is ignored");
            Assert.That(scene.Buildings[0].Id, Is.Null);
            Assert.That(scene.Buildings[0].HeightM, Is.EqualTo(7.5f), "without h the height is the top of the building's geometry");
            Assert.That(scene.Buildings[1].HeightM, Is.EqualTo(3f));
        }

        [Test]
        public void Buildings_AreEmptyNotNull_WhenThereIsNoPerBuildingData()
        {
            byte[] tile = SceneDecodeTests.Tile(1, 2000, Building("building", "facade.a", Triangle(100, 100, 110, 110, 12), new[] { 0, 1, 2 }, null));
            Assert.That(Crop(tile, 100, 100, 50f, withFeatures: false).Buildings, Is.Empty);
            Assert.That(Crop(tile, 100, 100, 50f, withFeatures: true).Buildings.Count, Is.EqualTo(1));
            byte[] roadsOnly = SceneDecodeTests.Tile(1, 2000, new SceneDecodeTests.Batch { Xyz = SceneDecodeTests.UpTriangle(100, 0, 100), Indices = new[] { 0, 1, 2 } });
            LocalScene scene = Crop(roadsOnly, 100, 100, 50f);
            Assert.That(scene.Buildings, Is.Empty);
            Assert.That(scene.Roads, Is.Empty);
        }

        [Test]
        public void Buildings_FromTheSceneSource_MergeAcrossTiles()
        {
            double e = TileMath.TileExtentM(TY, TileMath.SceneZoom);
            var fetcher = new SceneDecodeTests.FakeFetcher();
            // Centre 20 m west of the east edge. The same building has a part in each tile:
            // 10..15 m west of the centre here, and 25..30 m east of it in the eastern neighbour.
            fetcher.Put(TX, TY, SceneDecodeTests.Tile(1, e, Building("building", "facade.a",
                Triangle(e - 35, e / 2, e - 30, e / 2 + 4, 8), new[] { 0, 1, 2 }, "[{\"mid\":\"SPLIT\",\"h\":8,\"i0\":0,\"in\":3}]")));
            fetcher.Put(TX + 1, TY, SceneDecodeTests.Tile(1, e, Building("roof", "roof.flat",
                Triangle(5, e / 2, 10, e / 2 + 4, 8), new[] { 0, 1, 2 }, "[{\"mid\":\"SPLIT\",\"h\":8,\"i0\":0,\"in\":3}]")));
            // The default source parses features: that is what the app gets.
            LocalScene scene = SceneDecodeTests.Load(new MapplsSceneSource(fetcher), SceneDecodeTests.PointInTile(1 - 20 / e, 0.5), 50f);
            Assert.That(scene.Buildings.Count, Is.EqualTo(1));
            Assert.That(scene.Buildings[0].MinX, Is.EqualTo(-15f).Within(0.1));
            Assert.That(scene.Buildings[0].MaxX, Is.EqualTo(30f).Within(0.1));
            Assert.That(scene.Buildings[0].MinZ, Is.EqualTo(-4f).Within(0.1));
            Assert.That(scene.Buildings[0].MaxZ, Is.EqualTo(0f).Within(0.1));
            Assert.That(scene.Roads, Is.Empty, "this transport has no road tiles");
            Assert.That(fetcher.Requests.Count, Is.EqualTo(2));
        }

        // ---- synthetic vector tiles ----------------------------------------------------------------

        internal sealed class Road
        {
            public string Mid = "R1", Class = "minor", Structure;
            public int Type = 2; // LineString
            public int[][] Lines;
        }

        static int[] Line(params int[] xy) { return xy; }

        static void Varint(Stream s, ulong v)
        {
            while (v >= 0x80) { s.WriteByte((byte)(v | 0x80)); v >>= 7; }
            s.WriteByte((byte)v);
        }

        static void Bytes(Stream s, int field, byte[] body)
        {
            Varint(s, (ulong)(field << 3 | 2));
            Varint(s, (ulong)body.Length);
            s.Write(body, 0, body.Length);
        }

        static void Number(Stream s, int field, ulong v)
        {
            Varint(s, (ulong)(field << 3));
            Varint(s, v);
        }

        static ulong Zig(int v) { return (uint)((v << 1) ^ (v >> 31)); }

        static byte[] StringValue(string text)
        {
            var s = new MemoryStream();
            Bytes(s, 1, Encoding.UTF8.GetBytes(text));
            return s.ToArray();
        }

        static byte[] Layer(string name, int extent, int version, Road[] roads)
        {
            var keys = new List<string>();
            var values = new List<string>();
            var layer = new MemoryStream();
            Bytes(layer, 1, Encoding.UTF8.GetBytes(name));
            foreach (Road road in roads)
            {
                var tags = new MemoryStream();
                // A numeric property first: the reader must skip values that are not strings.
                Varint(tags, (ulong)Index(keys, "lanes"));
                Varint(tags, 0);
                foreach (KeyValuePair<string, string> pair in new[] {
                    new KeyValuePair<string, string>("mid", road.Mid), new KeyValuePair<string, string>("class", road.Class),
                    new KeyValuePair<string, string>("structure", road.Structure) })
                {
                    if (pair.Value == null) continue;
                    Varint(tags, (ulong)Index(keys, pair.Key));
                    Varint(tags, (ulong)(1 + Index(values, pair.Value)));
                }
                var geometry = new MemoryStream();
                int x = 0, y = 0;
                foreach (int[] line in road.Lines)
                {
                    Varint(geometry, 1 << 3 | 1); // MoveTo, once
                    Varint(geometry, Zig(line[0] - x)); Varint(geometry, Zig(line[1] - y));
                    Varint(geometry, (ulong)((line.Length / 2 - 1) << 3 | 2)); // LineTo
                    for (int i = 2; i < line.Length; i += 2) { Varint(geometry, Zig(line[i] - line[i - 2])); Varint(geometry, Zig(line[i + 1] - line[i - 1])); }
                    x = line[line.Length - 2]; y = line[line.Length - 1];
                }
                var feature = new MemoryStream();
                Number(feature, 1, 7);
                Bytes(feature, 2, tags.ToArray());
                Number(feature, 3, (ulong)road.Type);
                Bytes(feature, 4, geometry.ToArray());
                Bytes(layer, 2, feature.ToArray());
            }
            // Keys and values AFTER the features: the order inside a layer is not guaranteed.
            foreach (string key in keys) Bytes(layer, 3, Encoding.UTF8.GetBytes(key));
            var lanes = new MemoryStream();
            Number(lanes, 4, 2); // int_value
            Bytes(layer, 4, lanes.ToArray());
            foreach (string value in values) Bytes(layer, 4, StringValue(value));
            Number(layer, 5, (ulong)extent);
            Number(layer, 15, (ulong)version);
            return layer.ToArray();
        }

        static int Index(List<string> list, string item)
        {
            int i = list.IndexOf(item);
            if (i < 0) { i = list.Count; list.Add(item); }
            return i;
        }

        /// <summary>A vector tile with a `poi` layer to skip and a `road` layer.</summary>
        internal static byte[] Mvt(int extent, int version, params Road[] roads)
        {
            var tile = new MemoryStream();
            Bytes(tile, 3, Layer("poi", extent, 2, new[] { new Road { Mid = "P", Lines = new[] { Line(1, 1, 2, 2) } } }));
            Bytes(tile, 3, Layer("road", extent, version, roads));
            return tile.ToArray();
        }

        /// <summary>Roads around a centre in the middle of zoom-15 tile (2 TX, 2 TY), with a tile of
        /// 1000 units that is 1000 m wide: one unit is one metre, the centre is at (500, 500).</summary>
        static List<RoadPath> Build(float radius, IReadOnlyDictionary<string, double> drawn, params Road[] roads)
        {
            var builder = new RoadNetworkBuilder(radius, TX + 0.25, TY + 0.25, 2000, drawn);
            builder.AddTile(VectorTileReader.ReadRoads(Mvt(1000, 2, roads)), 2 * TX, 2 * TY);
            return builder.Build();
        }

        static double Length(RoadPath path)
        {
            double sum = 0;
            for (int i = 2; i < path.Points.Length; i += 2)
                sum += Math.Sqrt(Math.Pow(path.Points[i] - path.Points[i - 2], 2) + Math.Pow(path.Points[i + 1] - path.Points[i - 1], 2));
            return sum;
        }

        static int EndsAt(List<RoadPath> roads, float x, float z)
        {
            int count = 0;
            foreach (RoadPath r in roads)
            {
                if (r.Points[0] == x && r.Points[1] == z) count++;
                if (r.Points[r.Points.Length - 2] == x && r.Points[r.Points.Length - 1] == z) count++;
            }
            return count;
        }

        // ---- vector tile reader --------------------------------------------------------------------

        [Test]
        public void VectorTile_ReadsTheRoadLayerOnly()
        {
            RoadTile tile = VectorTileReader.ReadRoads(Mvt(4096, 2,
                new Road { Mid = "MR1", Class = "tertiary", Lines = new[] { Line(10, 20, 30, 20, 30, -64) } },
                new Road { Mid = "MR2", Class = "path", Structure = "bridge", Lines = new[] { Line(0, 0, 5, 5), Line(100, 100, 90, 110, 80, 100) } },
                new Road { Mid = "POLY", Type = 3, Lines = new[] { Line(0, 0, 5, 5, 5, 0) } }));
            Assert.That(tile.Extent, Is.EqualTo(4096));
            Assert.That(tile.Roads.Length, Is.EqualTo(2), "the poi layer and the polygon feature are not roads");
            Assert.That(tile.Roads[0].Mid, Is.EqualTo("MR1"));
            Assert.That(tile.Roads[0].Class, Is.EqualTo("tertiary"));
            Assert.That(tile.Roads[0].Structure, Is.Null);
            Assert.That(tile.Roads[0].Lines[0], Is.EqualTo(new[] { 10, 20, 30, 20, 30, -64 }));
            Assert.That(tile.Roads[1].Structure, Is.EqualTo("bridge"));
            Assert.That(tile.Roads[1].Lines.Length, Is.EqualTo(2));
            Assert.That(tile.Roads[1].Lines[1], Is.EqualTo(new[] { 100, 100, 90, 110, 80, 100 }));
            Assert.That(VectorTileReader.ReadRoads(new byte[0]).Roads, Is.Empty);
        }

        [Test]
        public void VectorTile_RefusesUnknownVersionAndDamagedData()
        {
            MapplsException e = Assert.Throws<MapplsException>(() => VectorTileReader.ReadRoads(Mvt(4096, 3, new Road { Lines = new[] { Line(0, 0, 5, 5) } })));
            Assert.That(e.Message, Does.Contain("version 3"));
            byte[] good = Mvt(4096, 2, new Road { Lines = new[] { Line(0, 0, 5, 5) } });
            byte[] cut = new byte[good.Length - 9];
            Array.Copy(good, cut, cut.Length);
            Assert.Throws<MapplsException>(() => VectorTileReader.ReadRoads(cut));
            Assert.Throws<MapplsException>(() => VectorTileReader.ReadRoads(new byte[] { 0x1a, 0xff, 0xff, 0xff, 0xff, 0x0f, 1, 2 }));
        }

        // ---- road builder --------------------------------------------------------------------------

        [Test]
        public void Roads_AreInTheLocalFrame_ClippedToTheRadius_AndSubdivided()
        {
            // From the centre 100 m NORTH (tile y decreases) and, as a second road, 30 m east then 30 m south.
            List<RoadPath> roads = Build(50f, null,
                new Road { Mid = "N", Lines = new[] { Line(500, 500, 500, 400) } },
                new Road { Mid = "E", Lines = new[] { Line(520, 510, 550, 510, 550, 540) } });
            Assert.That(roads.Count, Is.EqualTo(2));

            RoadPath north = roads[0];
            Assert.That(north.Points[0], Is.EqualTo(0f).Within(1e-4));
            Assert.That(north.Points[1], Is.EqualTo(0f).Within(1e-4));
            Assert.That(north.Points[north.Points.Length - 2], Is.EqualTo(0f).Within(1e-4));
            Assert.That(north.Points[north.Points.Length - 1], Is.EqualTo(50f).Within(1e-3), "north is +z, and the road stops at the radius");
            Assert.That(north.PointCount, Is.EqualTo(6), "50 m in steps of at most 10 m");
            Assert.That(north.WidthM, Is.EqualTo(0f), "unknown without the scene's road areas");

            RoadPath east = roads[1];
            Assert.That(east.Points[0], Is.EqualTo(20f).Within(1e-4));
            Assert.That(east.Points[1], Is.EqualTo(-10f).Within(1e-4), "10 m south of the centre is z -10");
            // (50, -10) is 50.99 m out: the road leaves the circle on its first leg and never comes back in.
            Assert.That(Length(east), Is.EqualTo(Math.Sqrt(2500 - 100) - 20).Within(1e-3));

            foreach (RoadPath r in roads)
            {
                Assert.That(r.PointCount, Is.GreaterThanOrEqualTo(2));
                for (int i = 0; i < r.Points.Length; i += 2)
                {
                    Assert.That(Math.Sqrt(r.Points[i] * r.Points[i] + r.Points[i + 1] * r.Points[i + 1]), Is.LessThanOrEqualTo(50.001));
                    if (i > 0)
                        Assert.That(Math.Sqrt(Math.Pow(r.Points[i] - r.Points[i - 2], 2) + Math.Pow(r.Points[i + 1] - r.Points[i - 1], 2)), Is.LessThanOrEqualTo(10.001));
                }
            }
        }

        [Test]
        public void Roads_ThatLeaveAndReEnterTheCircle_BecomeSeparatePaths()
        {
            // A U shape: in at the west, out past the radius in the north, back in further east.
            List<RoadPath> roads = Build(50f, null, new Road { Lines = new[] { Line(480, 500, 480, 420, 520, 420, 520, 500) } });
            Assert.That(roads.Count, Is.EqualTo(2));
            Assert.That(roads[0].Points[0], Is.EqualTo(-20f).Within(1e-4));
            Assert.That(roads[1].Points[roads[1].Points.Length - 2], Is.EqualTo(20f).Within(1e-4));
            Assert.That(roads[1].Points[roads[1].Points.Length - 1], Is.EqualTo(0f).Within(1e-4));
        }

        [Test]
        public void Roads_ThatMeet_ShareAnEndPointExactly_AndOvershootStubsAreDropped()
        {
            // A runs west-east through the junction at the centre, where it has a vertex.
            // B comes from the north and, as in the live tiles, runs 1 m past the junction.
            // C starts on the junction and goes south-east.
            List<RoadPath> roads = Build(100f, null,
                new Road { Mid = "A", Lines = new[] { Line(460, 500, 500, 500, 540, 500) } },
                new Road { Mid = "B", Lines = new[] { Line(500, 470, 500, 500, 500, 501) } },
                new Road { Mid = "C", Lines = new[] { Line(500, 500, 530, 530) } });
            Assert.That(roads.Count, Is.EqualTo(4), "A is cut in two at the junction; B's 1 m stub is gone");
            Assert.That(EndsAt(roads, 0f, 0f), Is.EqualTo(4), "all four paths end on the very same point");
            foreach (RoadPath r in roads) Assert.That(Length(r), Is.GreaterThan(RoadNetworkBuilder.StubMaxM));

            // Vertices within the node tolerance are one node; farther apart they are not.
            var near = new RoadNetworkBuilder(100f, TX + 0.25, TY + 0.25, 2000, null);
            near.AddTile(VectorTileReader.ReadRoads(Mvt(10000, 2, // 0.1 m per unit
                new Road { Mid = "A", Lines = new[] { Line(4600, 5000, 5000, 5000) } },
                new Road { Mid = "B", Lines = new[] { Line(5003, 5000, 5400, 5000) } },   // starts 0.3 m from A's end
                new Road { Mid = "C", Lines = new[] { Line(5000, 5020, 5000, 5400) } })), // starts 2 m from it
                2 * TX, 2 * TY);
            List<RoadPath> joined = near.Build();
            Assert.That(joined.Count, Is.EqualTo(3));
            Assert.That(joined[0].Points[joined[0].Points.Length - 2], Is.EqualTo(joined[1].Points[0]), "A's end and B's start are one node");
            Assert.That(joined[0].Points[joined[0].Points.Length - 1], Is.EqualTo(joined[1].Points[1]));
            Assert.That(EndsAt(joined, joined[2].Points[0], joined[2].Points[1]), Is.EqualTo(1), "2 m apart is not a junction");
        }

        [Test]
        public void Roads_AcrossATileEdge_ContinueWithoutOverlap()
        {
            // The centre is 20 m west of the edge between two zoom-15 tiles. Each tile holds the road
            // up to 10 units past the edge (the tile buffer).
            var builder = new RoadNetworkBuilder(50f, TX + 0.49, TY + 0.25, 2000, null);
            builder.AddTile(VectorTileReader.ReadRoads(Mvt(1000, 2, new Road { Mid = "W", Lines = new[] { Line(900, 500, 1010, 500) } })), 2 * TX, 2 * TY);
            builder.AddTile(VectorTileReader.ReadRoads(Mvt(1000, 2, new Road { Mid = "W", Lines = new[] { Line(-10, 500, 100, 500) } })), 2 * TX + 1, 2 * TY);
            List<RoadPath> roads = builder.Build();
            Assert.That(roads.Count, Is.EqualTo(2));
            Assert.That(Length(roads[0]) + Length(roads[1]), Is.EqualTo(100.0).Within(1e-3), "-50..+50 m once, not twice where the buffers overlap");
            Assert.That(roads[0].Points[roads[0].Points.Length - 2], Is.EqualTo(20f).Within(1e-3));
            Assert.That(roads[1].Points[0], Is.EqualTo(roads[0].Points[roads[0].Points.Length - 2]), "the two halves share the point on the edge");
            Assert.That(roads[1].Points[1], Is.EqualTo(roads[0].Points[roads[0].Points.Length - 1]));
        }

        [Test]
        public void Roads_OnlyDrawnGroundRoads_WithTheWidthOfTheirRibbon()
        {
            var drawn = new Dictionary<string, double> { { "LONG", 480.0 }, { "SHORT", 500.0 }, { "CUT", 9999.0 }, { "BRIDGE", 100.0 }, { "OTHER", 30.0 } };
            List<RoadPath> roads = Build(200f, drawn,
                new Road { Mid = "LONG", Class = "minor", Lines = new[] { Line(450, 480, 530, 480) } },          // 80 m, 480 m2
                new Road { Mid = "SHORT", Class = "minor", Lines = new[] { Line(450, 520, 460, 520) } },         // too short to measure
                new Road { Mid = "CUT", Class = "minor", Lines = new[] { Line(900, 500, 1010, 500) } },          // cut by the tile edge
                new Road { Mid = "OTHER", Class = "path", Lines = new[] { Line(450, 540, 455, 540) } },          // no measured road of its class
                new Road { Mid = "BRIDGE", Class = "minor", Structure = "bridge", Lines = new[] { Line(450, 560, 530, 560) } },
                new Road { Mid = "TUNNEL", Class = "minor", Structure = "tunnel", Lines = new[] { Line(450, 570, 530, 570) } },
                new Road { Mid = "NOTDRAWN", Class = "minor", Lines = new[] { Line(450, 580, 530, 580) } });
            Assert.That(roads.Count, Is.EqualTo(3), "bridge, tunnel, the road the scene does not draw and the one outside the radius are left out");
            Assert.That(roads[0].WidthM, Is.EqualTo(6.0f), "480 m2 over 80 m");
            Assert.That(roads[1].WidthM, Is.EqualTo(6.0f), "the median of its class");
            Assert.That(roads[2].WidthM, Is.EqualTo(0f), "unknown");
        }

        // ---- through the scene source ----------------------------------------------------------------

        sealed class RoadFetcher : ITileFetcher, IBaseTileFetcher
        {
            public readonly SceneDecodeTests.FakeFetcher Scene = new SceneDecodeTests.FakeFetcher();
            public readonly Dictionary<string, byte[]> Base = new Dictionary<string, byte[]>();
            public readonly List<string> BaseRequests = new List<string>();
            public Exception Fail;
            public double MaxAge = 60;

            public Task<TileFetchResult> GetSceneTileAsync(int x, int y, CancellationToken ct) { return Scene.GetSceneTileAsync(x, y, ct); }

            public Task<TileFetchResult> GetBaseTileAsync(int zoom, int x, int y, CancellationToken ct)
            {
                string key = zoom + "/" + x + "/" + y;
                lock (BaseRequests) BaseRequests.Add(key);
                if (Fail != null) return Task.FromException<TileFetchResult>(Fail);
                Base.TryGetValue(key, out byte[] body); // missing = 204
                return Task.FromResult(new TileFetchResult(body, MaxAge));
            }
        }

        /// <summary>A scene tile with one road triangle whose first corner is 15 m east and 25 m north
        /// of the centre, and a vector tile with a road from that corner 38 m east. The centre is in
        /// the middle of zoom-15 tile (2 TX, 2 TY).</summary>
        static RoadFetcher SceneWithARoad(out GeoPoint centre, out double unitM)
        {
            double e = TileMath.TileExtentM(TY, TileMath.SceneZoom);
            centre = SceneDecodeTests.PointInTile(0.25, 0.25);
            var fetcher = new RoadFetcher();
            fetcher.Scene.Put(TX, TY, SceneDecodeTests.Tile(1, e, new SceneDecodeTests.Batch
            {
                Xyz = SceneDecodeTests.UpTriangle(e / 4 + 20, 0, e / 4 - 20), // corners at -5/+5 around it
                Indices = new[] { 0, 1, 2 },
                FeaturesJson = "[{\"mid\":\"MRTEST\",\"h\":0,\"i0\":0,\"in\":3}]",
            }));
            unitM = e / 2 / 4096;
            int u = 2048 + (int)Math.Round(15 / unitM), v = 2048 - (int)Math.Round(25 / unitM);
            fetcher.Base["15/" + 2 * TX + "/" + 2 * TY] = Mvt(4096, 2,
                new Road { Mid = "MRTEST", Class = "minor", Lines = new[] { Line(u, v, u + (int)Math.Round(38 / unitM), v) } },
                new Road { Mid = "MRNOTINSCENE", Class = "minor", Lines = new[] { Line(2048, 2048, 2100, 2100) } });
            return fetcher;
        }

        [Test]
        public void Load_PutsRoadsOnTheSceneMesh()
        {
            RoadFetcher fetcher = SceneWithARoad(out GeoPoint centre, out double unitM);
            var source = new MapplsSceneSource(fetcher);
            LocalScene scene = SceneDecodeTests.Load(source, centre, 100f);

            Assert.That(fetcher.BaseRequests, Is.EqualTo(new[] { "15/" + 2 * TX + "/" + 2 * TY }), "one road tile for a circle inside one tile");
            Assert.That(source.LastRoadsProblem, Is.Null);
            Assert.That(scene.Roads.Count, Is.EqualTo(1), "the road the scene does not draw is left out");
            RoadPath road = scene.Roads[0];
            // The mesh corner the road starts on, as the scene builder placed it.
            LayerMesh mesh = scene.Layers[0];
            float cornerX = float.MaxValue, cornerZ = float.MinValue;
            for (int o = 0; o < mesh.Positions.Length; o += 3) { cornerX = Math.Min(cornerX, mesh.Positions[o]); cornerZ = Math.Max(cornerZ, mesh.Positions[o + 2]); }
            Assert.That(cornerX, Is.EqualTo(15f).Within(0.06));
            Assert.That(cornerZ, Is.EqualTo(25f).Within(0.06));
            Assert.That(unitM, Is.LessThan(0.27), "a road tile unit is about a quarter of a metre");
            Assert.That(road.Points[0], Is.EqualTo(cornerX).Within(0.2), "same frame as the mesh, to within the two tiles' rounding");
            Assert.That(road.Points[1], Is.EqualTo(cornerZ).Within(0.2), "north of the centre in both");
            Assert.That(road.Points[road.Points.Length - 2], Is.EqualTo(53f).Within(0.2));
            Assert.That(road.Points[road.Points.Length - 1], Is.EqualTo(road.Points[1]));
            Assert.That(road.PointCount, Is.EqualTo(5));
            Assert.That(road.WidthM, Is.EqualTo(1.3f), "50 m2 of ribbon over 38 m of line");

            // Held for its Cache-Control lifetime: a second load sends nothing.
            SceneDecodeTests.Load(source, centre, 100f);
            Assert.That(fetcher.BaseRequests.Count, Is.EqualTo(1));
            Assert.That(fetcher.Scene.Requests.Count, Is.EqualTo(1));
        }

        [Test]
        public void Load_RoadFailureNeverFailsTheScene()
        {
            RoadFetcher fetcher = SceneWithARoad(out GeoPoint centre, out _);
            fetcher.Fail = new MapplsException("Too many map requests (HTTP 429). Wait a minute and try again.");
            var source = new MapplsSceneSource(fetcher);
            LocalScene scene = SceneDecodeTests.Load(source, centre, 100f);
            Assert.That(scene.Layers.Count, Is.EqualTo(1));
            Assert.That(scene.Roads, Is.Empty);
            Assert.That(source.LastRoadsProblem, Does.Contain("429"));

            fetcher.Fail = new InvalidOperationException("transport bug");
            Assert.That(SceneDecodeTests.Load(new MapplsSceneSource(fetcher), centre, 100f).Roads, Is.Empty);

            // Damaged and unsupported road tiles, and a tile with no data (204).
            fetcher.Fail = null;
            string key = "15/" + 2 * TX + "/" + 2 * TY;
            fetcher.Base[key] = new byte[] { 0x1a, 0xff, 0xff, 0xff, 0xff, 0x0f, 1, 2 };
            Assert.That(SceneDecodeTests.Load(new MapplsSceneSource(fetcher), centre, 100f).Roads, Is.Empty);
            fetcher.Base[key] = Mvt(4096, 9, new Road { Lines = new[] { Line(0, 0, 5, 5) } });
            source = new MapplsSceneSource(fetcher);
            Assert.That(SceneDecodeTests.Load(source, centre, 100f).Roads, Is.Empty);
            Assert.That(source.LastRoadsProblem, Does.Contain("version 9"));
            fetcher.Base.Remove(key);
            source = new MapplsSceneSource(fetcher);
            scene = SceneDecodeTests.Load(source, centre, 100f);
            Assert.That(scene.Roads, Is.Empty);
            Assert.That(scene.Roads, Is.Not.Null);
            Assert.That(source.LastRoadsProblem, Is.Null);
        }

        [Test]
        public void Load_SceneFailureIsStillAnError_AndCancellationStillCancels()
        {
            RoadFetcher fetcher = SceneWithARoad(out GeoPoint centre, out _);
            fetcher.Scene.Tiles.Clear(); // every scene tile answers 204
            Assert.Throws<MapplsException>(() => SceneDecodeTests.Load(new MapplsSceneSource(fetcher), centre, 100f));

            var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            RoadFetcher again = SceneWithARoad(out centre, out _);
            GeoPoint at = centre;
            Assert.That(() => Task.Run(() => new MapplsSceneSource(again).LoadAsync(at, 100f, cancelled.Token)).GetAwaiter().GetResult(),
                Throws.InstanceOf<OperationCanceledException>());
        }

        [Test]
        public void Load_RequestsOnlyTheRoadTilesTheCircleTouches()
        {
            double e = TileMath.TileExtentM(TY, TileMath.SceneZoom);
            var fetcher = new RoadFetcher();
            fetcher.Scene.Put(TX, TY, SceneDecodeTests.Tile(1, e, new SceneDecodeTests.Batch { Xyz = SceneDecodeTests.UpTriangle(e / 2, 0, e / 2), Indices = new[] { 0, 1, 2 } }));
            // The middle of the scene tile is the corner of four zoom-15 tiles.
            SceneDecodeTests.Load(new MapplsSceneSource(fetcher), SceneDecodeTests.PointInTile(0.5, 0.5), 50f);
            fetcher.BaseRequests.Sort(StringComparer.Ordinal);
            Assert.That(fetcher.BaseRequests, Is.EqualTo(new[] {
                "15/" + (2 * TX) + "/" + (2 * TY), "15/" + (2 * TX) + "/" + (2 * TY + 1),
                "15/" + (2 * TX + 1) + "/" + (2 * TY), "15/" + (2 * TX + 1) + "/" + (2 * TY + 1) }));

            // 60 m inside one of them, radius 50: that one only.
            var one = new RoadFetcher();
            one.Scene.Put(TX, TY, SceneDecodeTests.Tile(1, e, new SceneDecodeTests.Batch { Xyz = SceneDecodeTests.UpTriangle(e / 2 + 60, 0, e / 2 + 60), Indices = new[] { 0, 1, 2 } }));
            SceneDecodeTests.Load(new MapplsSceneSource(one), SceneDecodeTests.PointInTile(0.5 + 60 / e, 0.5 + 60 / e), 50f);
            Assert.That(one.BaseRequests, Is.EqualTo(new[] { "15/" + (2 * TX + 1) + "/" + (2 * TY + 1) }));
        }

        [Test]
        public void BaseTileUrl_HasNoKey()
        {
            Assert.That(MapplsHttp.BaseTileUrl(15, 23417, 13670), Is.EqualTo("https://api.mappls.world/v1/tiles/base/15/23417/13670.mvt"));
        }
    }
}
