using System.Collections.Generic;
using System.Threading;
using ArMap.Mappls;
using NUnit.Framework;
using UnityEngine;

namespace ArMap.App.Tests
{
    public class PlaceLabelTextTests
    {
        [Test]
        public void Truncate_LeavesShortTextAlone()
        {
            Assert.AreEqual("Cafe", PlaceLabelText.Truncate("Cafe", 10));
            Assert.AreEqual("Cafe", PlaceLabelText.Truncate("  Cafe ", 4));
            Assert.AreEqual("", PlaceLabelText.Truncate(null, 10));
        }

        [Test]
        public void Truncate_CutsToLengthWithEllipsis()
        {
            string cut = PlaceLabelText.Truncate("State Bank of India ATM", 10);
            Assert.AreEqual("State Ban…", cut);
            Assert.AreEqual(10, cut.Length);
            // No space left dangling before the ellipsis.
            Assert.AreEqual("State…", PlaceLabelText.Truncate("State Bank of India ATM", 7));
        }

        [Test]
        public void Truncate_DoesNotSplitSurrogatePair()
        {
            string text = "ab\U0001F600cd"; // a, b, high, low, c, d
            string cut = PlaceLabelText.Truncate(text, 4); // would keep a, b, high
            Assert.AreEqual("ab…", cut);
        }

        [Test]
        public void Distance_UsesMetresThenKilometres()
        {
            Assert.AreEqual("35 m", PlaceLabelText.Distance(35.4f));
            Assert.AreEqual("0 m", PlaceLabelText.Distance(-3f));
            Assert.AreEqual("0 m", PlaceLabelText.Distance(float.NaN));
            Assert.AreEqual("999 m", PlaceLabelText.Distance(999.4f));
            Assert.AreEqual("1.0 km", PlaceLabelText.Distance(999.6f));
            Assert.AreEqual("1.2 km", PlaceLabelText.Distance(1234f));
        }

        [Test]
        public void Detail_OmitsMissingCategory()
        {
            Assert.AreEqual("Cafe · 35 m", PlaceLabelText.Detail("Cafe", 35f, 18));
            Assert.AreEqual("35 m", PlaceLabelText.Detail(null, 35f, 18));
            Assert.AreEqual("35 m", PlaceLabelText.Detail("  ", 35f, 18));
        }

        [Test]
        public void Detail_ShortensOnlyTheCategory()
        {
            Assert.AreEqual("Electron… · 120 m", PlaceLabelText.Detail("Electronics and appliance store", 120f, 9));
        }
    }

    public class SceneHeightLookupTests
    {
        static LocalScene Fake()
        {
            return new FakeSceneSource().LoadAsync(new GeoPoint(28.550716, 77.268928), 50f, CancellationToken.None).Result;
        }

        [Test]
        public void HeightAt_IsBuildingTopInsideAFootprint()
        {
            LocalScene scene = Fake();
            Assert.AreEqual(36f, SceneHeightLookup.HeightAt(scene.Layers, 14f, 26f), 1e-3f);
            Assert.AreEqual(45f, SceneHeightLookup.HeightAt(scene.Layers, -30f, -18f), 1e-3f);
            Assert.AreEqual(6f, SceneHeightLookup.HeightAt(scene.Layers, -8f, -30f), 1e-3f);
        }

        [Test]
        public void HeightAt_IsZeroOnOpenGroundAndRoads()
        {
            LocalScene scene = Fake();
            Assert.AreEqual(0f, SceneHeightLookup.HeightAt(scene.Layers, 6f, -10f)); // on the road layer
            Assert.AreEqual(0f, SceneHeightLookup.HeightAt(scene.Layers, 0f, 10f));
            Assert.AreEqual(0f, SceneHeightLookup.HeightAt(scene.Layers, 400f, 400f));
            Assert.AreEqual(0f, SceneHeightLookup.HeightAt(null, 0f, 0f));
        }

        [Test]
        public void HeightNear_ReachesABuildingAStepAway()
        {
            LocalScene scene = Fake();
            // The box at (14, 26) is 18 m wide: its east wall is at x = 23.
            Assert.AreEqual(0f, SceneHeightLookup.HeightAt(scene.Layers, 24f, 26f));
            Assert.AreEqual(36f, SceneHeightLookup.HeightNear(scene.Layers, 24f, 26f, 1.5f), 1e-3f);
            Assert.AreEqual(0f, SceneHeightLookup.HeightNear(scene.Layers, 26f, 26f, 1.5f));
            Assert.AreEqual(0f, SceneHeightLookup.HeightNear(scene.Layers, 24f, 26f, 0f));
        }

        [Test]
        public void HeightAt_InterpolatesASlopedRoofAndIgnoresWalls()
        {
            var roof = new LayerMesh
            {
                Layer = "roof",
                // One sloped triangle (y 10 at x = 0, y 20 at x = 10) and one vertical wall triangle.
                Positions = new float[]
                {
                    0, 10, 0,   0, 10, 10,   10, 20, 0,
                    2, 0, 2,    2, 99, 2,    4, 99, 2,
                },
                Indices = new[] { 0, 1, 2, 3, 4, 5 },
            };
            var layers = new List<LayerMesh> { roof };
            Assert.AreEqual(12f, SceneHeightLookup.HeightAt(layers, 2f, 2f), 1e-3f);
            Assert.AreEqual(15f, SceneHeightLookup.HeightAt(layers, 5f, 1f), 1e-3f);
            Assert.AreEqual(0f, SceneHeightLookup.HeightAt(layers, 9f, 9f)); // outside the triangle
        }

        [Test]
        public void HeightAt_TakesTheTallestOfOverlappingSurfacesAndSkipsBadIndices()
        {
            var a = new LayerMesh
            {
                Layer = "building",
                Positions = new float[] { -5, 4, -5, -5, 4, 5, 5, 4, 5, 5, 4, -5 },
                Indices = new[] { 0, 1, 2, 0, 2, 3, 0, 1, 77 },
            };
            var b = new LayerMesh
            {
                Layer = "roof",
                Positions = new float[] { -1, 9, -1, -1, 9, 1, 1, 9, 1, 1, 9, -1 },
                Indices = new[] { 0, 1, 2, 0, 2, 3 },
            };
            var water = new LayerMesh
            {
                Layer = "water",
                Positions = new float[] { -5, 50, -5, -5, 50, 5, 5, 50, 5 },
                Indices = new[] { 0, 1, 2 },
            };
            var layers = new List<LayerMesh> { a, null, b, water };
            Assert.AreEqual(9f, SceneHeightLookup.HeightAt(layers, 0f, 0f), 1e-3f);
            Assert.AreEqual(4f, SceneHeightLookup.HeightAt(layers, 3f, -3f), 1e-3f);
        }

        [Test]
        public void HeightsFor_GivesOneHeightPerPlace()
        {
            LocalScene scene = Fake();
            var places = new List<PlaceInfo>
            {
                new PlaceInfo { Name = "a", X = 14f, Z = 26f },
                null,
                new PlaceInfo { Name = "b", X = 6f, Z = -10f },
            };
            float[] heights = SceneHeightLookup.HeightsFor(scene, places, 1.5f);
            Assert.AreEqual(new[] { 36f, 0f, 0f }, heights);
            Assert.AreEqual(3, SceneHeightLookup.HeightsFor(null, places, 1.5f).Length);
            Assert.AreEqual(0, SceneHeightLookup.HeightsFor(scene, null, 1.5f).Length);
        }
    }

    public class LabelLayoutTests
    {
        const float Lift = 36f, Step = 104f, Margin = 10f, Stick = 6f; // plates are 92 high: 12 between levels

        static LabelLayout.Item Item(float x, float y, int level = LabelLayout.Collapsed, float width = 200f)
        {
            return new LabelLayout.Item { X = x, Y = y, Width = width, Height = 92f, InView = true, Level = level };
        }

        static void Resolve(LabelLayout.Item[] items, int maxLevels = 3)
        {
            LabelLayout.Resolve(items, items.Length, Lift, Step, maxLevels, Margin, Stick);
        }

        [Test]
        public void WorldPerUnit_KeepsTheSameShareOfTheViewAtAnyDepth()
        {
            // 60 degree vertical field of view, portrait 9:20 view, 1080 units across the short side.
            float m11 = 1f / Mathf.Tan(30f * Mathf.Deg2Rad);
            LabelLayout.ViewSizeUnits(9f / 20f, 1080f, out float w, out float h);
            Assert.AreEqual(1080f, w, 1e-3f);
            Assert.AreEqual(2400f, h, 1e-2f);

            float at1 = LabelLayout.WorldPerUnit(1f, m11, h);
            float at3 = LabelLayout.WorldPerUnit(3f, m11, h);
            Assert.AreEqual(3f * at1, at3, 1e-7f);
            // The whole view height at depth 1 is 2 * tan(30 deg) metres.
            Assert.AreEqual(2f * Mathf.Tan(30f * Mathf.Deg2Rad), at1 * h, 1e-5f);
            Assert.AreEqual(0f, LabelLayout.WorldPerUnit(1f, 0f, h));
        }

        [Test]
        public void ViewSizeUnits_PutsTheUnitsOnTheShortSide()
        {
            LabelLayout.ViewSizeUnits(16f / 9f, 1080f, out float w, out float h);
            Assert.AreEqual(1080f, h, 1e-3f);
            Assert.AreEqual(1920f, w, 1e-2f);
        }

        [Test]
        public void Resolve_LabelsApartAllSitOnTheLowestLevel()
        {
            var items = new[] { Item(0f, 0f), Item(400f, 0f), Item(0f, 300f) };
            Resolve(items);
            Assert.AreEqual(0, items[0].Level);
            Assert.AreEqual(0, items[1].Level);
            Assert.AreEqual(0, items[2].Level);
        }

        [Test]
        public void Resolve_LabelsOnTheSamePointAreStaggeredThenCollapsed()
        {
            var items = new[] { Item(0f, 0f), Item(5f, 0f), Item(-5f, 3f), Item(0f, 1f), Item(2f, 2f) };
            Resolve(items);
            Assert.AreEqual(0, items[0].Level);
            Assert.AreEqual(1, items[1].Level);
            Assert.AreEqual(2, items[2].Level);
            Assert.AreEqual(LabelLayout.Collapsed, items[3].Level);
            Assert.AreEqual(LabelLayout.Collapsed, items[4].Level);
        }

        [Test]
        public void Resolve_ShownPlatesNeverOverlap()
        {
            // A dense random cloud: whatever is shown must be pairwise clear.
            var random = new System.Random(7);
            var items = new LabelLayout.Item[30];
            for (int i = 0; i < items.Length; i++)
                items[i] = Item((float)random.NextDouble() * 900f, (float)random.NextDouble() * 900f, LabelLayout.Collapsed, 120f + (float)random.NextDouble() * 280f);
            Resolve(items);

            int shown = 0;
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].Level < 0) continue;
                shown++;
                for (int j = 0; j < i; j++)
                {
                    if (items[j].Level < 0) continue;
                    Assert.IsFalse(Overlaps(items[i], items[j]), "labels " + j + " and " + i);
                }
            }
            Assert.Greater(shown, 3);
            Assert.Less(shown, items.Length);
        }

        static bool Overlaps(LabelLayout.Item a, LabelLayout.Item b)
        {
            float ab = a.Y + LabelLayout.PlateBottom(Lift, Step, a.Level), bb = b.Y + LabelLayout.PlateBottom(Lift, Step, b.Level);
            return Mathf.Abs(a.X - b.X) < (a.Width + b.Width) * 0.5f && ab < bb + b.Height && bb < ab + a.Height;
        }

        [Test]
        public void Resolve_HigherPriorityWinsTheSpot()
        {
            var items = new[] { Item(0f, 0f), Item(0f, 0f) };
            Resolve(items, 1);
            Assert.AreEqual(0, items[0].Level);
            Assert.AreEqual(LabelLayout.Collapsed, items[1].Level);
        }

        [Test]
        public void Resolve_HasHysteresis()
        {
            // Two 200 wide plates: they touch at a centre distance of 200.
            // Hidden label: it needs the 10 unit margin to appear on level 0.
            var items = new[] { Item(0f, 0f, 0), Item(205f, 0f, LabelLayout.Collapsed) };
            Resolve(items, 1);
            Assert.AreEqual(LabelLayout.Collapsed, items[1].Level);
            items[1].X = 211f;
            Resolve(items, 1);
            Assert.AreEqual(0, items[1].Level);

            // Shown label: it stays until it overlaps by more than the 6 unit tolerance.
            items[1].X = 196f;
            Resolve(items, 1);
            Assert.AreEqual(0, items[1].Level);
            items[1].X = 193f;
            Resolve(items, 1);
            Assert.AreEqual(LabelLayout.Collapsed, items[1].Level);
        }

        [Test]
        public void Resolve_ComesBackDownWhenTheLowerLevelIsFree()
        {
            var items = new[] { Item(0f, 0f, 0), Item(0f, 0f, 1) };
            Resolve(items);
            Assert.AreEqual(1, items[1].Level);
            items[1].X = 500f;
            Resolve(items);
            Assert.AreEqual(0, items[1].Level);
        }

        [Test]
        public void Resolve_LabelBehindTheViewerIsCollapsedAndBlocksNobody()
        {
            var items = new[] { Item(0f, 0f, 0), Item(0f, 0f) };
            items[0].InView = false;
            Resolve(items);
            Assert.AreEqual(LabelLayout.Collapsed, items[0].Level);
            Assert.AreEqual(0, items[1].Level);
        }
    }

    public class FakePlaceSourceTests
    {
        static readonly GeoPoint Centre = new GeoPoint(28.550716, 77.268928);

        static IReadOnlyList<PlaceInfo> Load(float radius, int max)
        {
            return new FakePlaceSource().LoadNearbyAsync(Centre, radius, max, CancellationToken.None).Result;
        }

        [Test]
        public void Places_AreNearestFirstCappedAndInsideTheRadius()
        {
            IReadOnlyList<PlaceInfo> all = Load(50f, 100);
            Assert.AreEqual(FakePlaceSource.TotalCount, all.Count);
            for (int i = 0; i < all.Count; i++)
            {
                Assert.IsFalse(string.IsNullOrEmpty(all[i].Name));
                Assert.IsFalse(string.IsNullOrEmpty(all[i].Id));
                Assert.AreEqual(Mathf.Sqrt(all[i].X * all[i].X + all[i].Z * all[i].Z), all[i].DistanceM, 1e-3f);
                if (i > 0) Assert.GreaterOrEqual(all[i].DistanceM, all[i - 1].DistanceM);
            }

            Assert.AreEqual(3, Load(50f, 3).Count);
            IReadOnlyList<PlaceInfo> near = Load(30f, 100);
            Assert.Less(near.Count, all.Count);
            foreach (PlaceInfo p in near) Assert.LessOrEqual(p.DistanceM, 30f);
        }

        [Test]
        public void Places_SitOnTheFakeBoxes()
        {
            LocalScene scene = new FakeSceneSource().LoadAsync(Centre, 50f, CancellationToken.None).Result;
            IReadOnlyList<PlaceInfo> all = Load(50f, 100);
            int onGround = 0;
            foreach (PlaceInfo p in all)
                if (SceneHeightLookup.HeightAt(scene.Layers, p.X, p.Z) <= 0f) onGround++;
            Assert.AreEqual(1, onGround, "only the road place is at ground level");
        }

        [Test]
        public void Places_NorthIsPositiveLatitude()
        {
            foreach (PlaceInfo p in Load(50f, 100))
            {
                if (p.Z > 1f) Assert.Greater(p.Position.Lat, Centre.Lat, p.Name);
                if (p.Z < -1f) Assert.Less(p.Position.Lat, Centre.Lat, p.Name);
                if (p.X > 1f) Assert.Greater(p.Position.Lng, Centre.Lng, p.Name);
            }
        }
    }

    public class PlaceLabelLayerTests
    {
        GameObject _frame, _camera, _layerGo;
        PlaceLabelLayer _layer;

        [SetUp]
        public void SetUp()
        {
            _frame = new GameObject("test place frame");
            _camera = new GameObject("test camera");
            var cam = _camera.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            cam.aspect = 9f / 20f;
            _camera.transform.position = new Vector3(0f, 1.3f, -1.3f);
            _camera.transform.LookAt(Vector3.zero);
            _layerGo = new GameObject("test labels");
            _layer = _layerGo.AddComponent<PlaceLabelLayer>();
            _layer.Configure(cam, Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), null);
            // These tests are about the always-on name plates; the label where you look has its own (GazeTests.cs).
            _layer.SetMode(false, PlaceLabelLayer.OtherLabels.Plates);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_layerGo);
            Object.DestroyImmediate(_camera);
            Object.DestroyImmediate(_frame);
        }

        static List<PlaceInfo> Places(params (string name, string category, float x, float z)[] entries)
        {
            var list = new List<PlaceInfo>();
            foreach (var e in entries)
                list.Add(new PlaceInfo { Id = e.name, Name = e.name, Category = e.category, X = e.x, Z = e.z, DistanceM = Mathf.Sqrt(e.x * e.x + e.z * e.z) });
            return list;
        }

        [Test]
        public void Show_MakesOneLabelPerPlaceWithBothLines()
        {
            _frame.transform.localScale = Vector3.one * 0.02f;
            _layer.Show(_frame.transform, Places(("Chai Point", "Cafe", -30f, 0f), ("Metro Gate 2", null, 30f, 0f)));

            Assert.AreEqual(2, _layer.Count);
            Assert.AreEqual("Chai Point", _layer.GetLabel(0).NameText);
            Assert.AreEqual("Cafe · 30 m", _layer.GetLabel(0).DetailText);
            Assert.AreEqual("30 m", _layer.GetLabel(1).DetailText);
            Assert.IsTrue(_layer.GetLabel(0).PlateVisible);
            Assert.IsTrue(_layer.GetLabel(1).PlateVisible);
        }

        [Test]
        public void Show_PlateIsNeverWiderThanTheLimitAndLongNamesAreCut()
        {
            _layer.Show(_frame.transform, Places(("WWWWWWWW WWWWWWWW WWWWWWWW WWWWWWWW WWWWWWWW", "MMMMMMMMMMMMMMMMMMMMMMMMMMMM", 0f, 0f)));
            PlaceLabelView label = _layer.GetLabel(0);
            Assert.LessOrEqual(label.PlateWidth, _layer.Style.plateMaxWidth);
            StringAssert.EndsWith(PlaceLabelText.Ellipsis, label.NameText);
            StringAssert.EndsWith("0 m", label.DetailText);
        }

        [Test]
        public void Labels_FollowTheFrameScaleInPositionButNotInSize()
        {
            List<PlaceInfo> places = Places(("A", null, 20f, 10f));
            var heights = new[] { 12f };

            _frame.transform.localScale = Vector3.one * 0.02f;
            _layer.Show(_frame.transform, places, heights);
            Transform label = _layer.GetLabel(0).Transform;
            Assert.AreEqual(0f, Vector3.Distance(new Vector3(0.4f, 0.24f, 0.2f), label.position), 1e-5f);
            float sizePerDepth = label.lossyScale.x / Depth(label.position);

            // Zoom: only the frame's scale changes, then the per-frame refresh runs.
            _frame.transform.localScale = Vector3.one * 0.002f;
            _layer.Refresh(false);
            Assert.AreEqual(0f, Vector3.Distance(new Vector3(0.04f, 0.024f, 0.02f), label.position), 1e-5f);
            Assert.AreEqual(sizePerDepth, label.lossyScale.x / Depth(label.position), sizePerDepth * 1e-4f);

            // The label is a billboard: it faces the same way as the viewer.
            Assert.Less(Quaternion.Angle(_camera.transform.rotation, label.rotation), 0.01f);
        }

        float Depth(Vector3 world)
        {
            return Vector3.Dot(world - _camera.transform.position, _camera.transform.forward);
        }

        [Test]
        public void Labels_OnTheSameBuildingAreStaggeredOrCollapsedNeverStacked()
        {
            _frame.transform.localScale = Vector3.one * 0.02f;
            _layer.Show(_frame.transform, Places(("One", "Cafe", 0f, 0f), ("Two", "ATM", 0.2f, 0f), ("Three", "Office", 0f, 0.2f),
                ("Four", "Shop", 0.1f, 0.1f), ("Five", "Shop", 0.1f, 0f)));

            Assert.AreEqual(0, _layer.GetLabel(0).Level);
            Assert.AreEqual(1, _layer.GetLabel(1).Level);
            Assert.AreEqual(2, _layer.GetLabel(2).Level);
            Assert.IsFalse(_layer.GetLabel(3).PlateVisible);
            Assert.IsFalse(_layer.GetLabel(4).PlateVisible);
            Assert.IsTrue(_layer.GetLabel(4).Root.activeSelf, "a collapsed label keeps its dot");
        }

        [Test]
        public void ClearAndShowAgain_ReuseTheLabelObjects()
        {
            _layer.Show(_frame.transform, Places(("A", null, 1f, 0f), ("B", null, -1f, 0f), ("C", null, 0f, 1f)));
            Assert.AreEqual(3, _layerGo.transform.childCount);

            _layer.Clear();
            Assert.AreEqual(0, _layer.Count);
            for (int i = 0; i < 3; i++) Assert.IsFalse(_layerGo.transform.GetChild(i).gameObject.activeSelf);

            _layer.Show(_frame.transform, Places(("D", null, 1f, 0f)));
            Assert.AreEqual(1, _layer.Count);
            Assert.AreEqual(3, _layerGo.transform.childCount);
            Assert.AreEqual("D", _layer.GetLabel(0).NameText);
            Assert.IsTrue(_layerGo.transform.GetChild(0).gameObject.activeSelf);
            Assert.IsFalse(_layerGo.transform.GetChild(1).gameObject.activeSelf);
        }

        [Test]
        public void Label_BehindTheViewerIsNotDrawn()
        {
            _layer.Show(_frame.transform, Places(("Behind", null, 0f, -50f), ("Ahead", null, 0f, 0f)));
            Assert.IsFalse(_layer.GetLabel(0).Canvas.enabled);
            Assert.IsTrue(_layer.GetLabel(1).Canvas.enabled);
            Assert.IsTrue(_layer.GetLabel(1).PlateVisible);
        }
    }
}
