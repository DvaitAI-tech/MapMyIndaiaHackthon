// EditMode tests for M4 (hide and run): the hiding-spot picker, the road graph and walker, the
// monster's brain and the IMonster pose calls. All on hand-made LocalScene fixtures, in the
// map-root local frame: metres, x east, z north; Vector2 is (x, z).
using System.Collections.Generic;
using ArMap.Mappls;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace ArMap.Game.Tests
{
    static class Fixtures
    {
        public const float MonsterHeight = 15f;
        public const float MonsterRadius = 4.2f;
        public const float StandOff = 1.5f;
        public const float Gap = MonsterRadius + StandOff;

        public static BuildingInfo Box(float minX, float minZ, float maxX, float maxZ, float height = 30f, string id = null)
            => new BuildingInfo { Id = id, MinX = minX, MinZ = minZ, MaxX = maxX, MaxZ = maxZ, HeightM = height };

        public static RoadPath Road(params float[] xz) => new RoadPath { Points = xz, WidthM = 6f };

        /// <summary>A straight road with a point every <paramref name="step"/> metres.</summary>
        public static RoadPath Line(Vector2 from, Vector2 to, float step = 10f)
        {
            int segments = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(from, to) / step));
            var points = new float[(segments + 1) * 2];
            for (int i = 0; i <= segments; i++)
            {
                Vector2 p = Vector2.Lerp(from, to, i / (float)segments);
                points[i * 2] = p.x;
                points[i * 2 + 1] = p.y;
            }
            return new RoadPath { Points = points, WidthM = 6f };
        }

        public static LocalScene Scene(float radius, BuildingInfo[] buildings = null, RoadPath[] roads = null)
        {
            var scene = new LocalScene { RadiusM = radius, Layers = new LayerMesh[0] };
            if (buildings != null) scene.Buildings = buildings;
            if (roads != null) scene.Roads = roads;
            return scene;
        }

        public static bool InsideAnyBox(IReadOnlyList<BuildingInfo> buildings, Vector2 p)
            => HidingSpotPicker.FindContaining(buildings, p, 0f) >= 0;

        /// <summary>True when the straight line from a to b passes through the box.</summary>
        public static bool SegmentCrossesBox(Vector2 a, Vector2 b, BuildingInfo box)
        {
            for (int i = 1; i < 200; i++)
            {
                Vector2 p = Vector2.Lerp(a, b, i / 200f);
                if (p.x > box.MinX && p.x < box.MaxX && p.y > box.MinZ && p.y < box.MaxZ) return true;
            }
            return false;
        }
    }

    public class HidingSpotPickerTests
    {
        static bool Pick(IReadOnlyList<BuildingInfo> buildings, float radius, Vector2? viewer, int seed, out HidingSpot spot,
            BuildingInfo avoidBuilding = null, Vector2? avoidPoint = null, float minSeparation = 25f)
            => new HidingSpotPicker().TryPick(buildings, radius, viewer, avoidBuilding, avoidPoint, minSeparation,
                Fixtures.MonsterHeight, Fixtures.MonsterRadius, Fixtures.StandOff, new System.Random(seed), out spot);

        [Test]
        public void SpotBehind_IsOnTheSideFacingAwayFromTheViewer()
        {
            BuildingInfo b = Fixtures.Box(-10f, 40f, 10f, 60f);

            // Viewer in the south: the spot is north of the north wall, by the gap.
            Vector2 p = HidingSpotPicker.SpotBehind(b, new Vector2(0f, -50f), Fixtures.Gap, out Vector2 away);
            Assert.AreEqual(0f, p.x, 1e-3f);
            Assert.AreEqual(60f + Fixtures.Gap, p.y, 1e-3f);
            Assert.AreEqual(0f, away.x, 1e-4f);
            Assert.AreEqual(1f, away.y, 1e-4f);

            // Viewer in the east: the spot is west of the west wall.
            p = HidingSpotPicker.SpotBehind(b, new Vector2(100f, 50f), Fixtures.Gap, out away);
            Assert.AreEqual(-10f - Fixtures.Gap, p.x, 1e-3f);
            Assert.AreEqual(50f, p.y, 1e-3f);
            Assert.AreEqual(-1f, away.x, 1e-4f);

            // Viewer on a diagonal: past the far corner, still the full gap clear of the box.
            p = HidingSpotPicker.SpotBehind(b, new Vector2(-100f, -50f), Fixtures.Gap, out away);
            Assert.AreEqual(10f + Fixtures.Gap, p.x, 1e-3f);
            Assert.AreEqual(60f + Fixtures.Gap, p.y, 1e-3f);
            Assert.AreEqual(1f, away.magnitude, 1e-4f);
        }

        [Test]
        public void SpotBehind_FromAnyDirection_TheBoxIsBetweenViewerAndSpot_AndTheSpotIsClearOfIt()
        {
            BuildingInfo b = Fixtures.Box(12f, -31f, 40f, -14f);
            var centre = new Vector2(b.CentreX, b.CentreZ);
            for (int i = 0; i < 72; i++)
            {
                float angle = i * 5f * Mathf.Deg2Rad;
                Vector2 viewer = centre + new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * 120f;
                Vector2 p = HidingSpotPicker.SpotBehind(b, viewer, Fixtures.Gap, out Vector2 away);
                Assert.IsTrue(Fixtures.SegmentCrossesBox(viewer, p, b), "box between viewer and spot, angle " + i * 5);
                Assert.Greater(Vector2.Dot(p - centre, centre - viewer), 0f, "far side, angle " + i * 5);
                // Not inside the box grown by (almost) the gap: the bound never touches the wall.
                Assert.AreEqual(-1, HidingSpotPicker.FindContaining(new[] { b }, p, Fixtures.Gap - 0.01f));
                Assert.AreEqual(0, HidingSpotPicker.FindContaining(new[] { b }, p, Fixtures.Gap + 0.01f));
                Assert.AreEqual((centre - viewer).normalized.x, away.x, 1e-4f);
            }
        }

        [Test]
        public void SpotBehind_ViewerOnTheCentre_OrUnknown_UsesTheSideAwayFromTheMapCentre()
        {
            BuildingInfo b = Fixtures.Box(20f, 20f, 40f, 40f);
            Vector2 p = HidingSpotPicker.SpotBehind(b, new Vector2(30f, 30f), Fixtures.Gap, out Vector2 away);
            Assert.Greater(p.x, 40f);
            Assert.Greater(p.y, 40f);
            Assert.AreEqual(0.70710678f, away.x, 1e-4f);

            // No viewer at all: the same answer through TryPick.
            Assert.IsTrue(Pick(new[] { b }, 150f, null, 1, out HidingSpot spot));
            Assert.AreEqual(p.x, spot.Point.x, 1e-3f);
            Assert.AreEqual(p.y, spot.Point.y, 1e-3f);

            // A building on the map centre itself still gives a finite spot.
            p = HidingSpotPicker.SpotBehind(Fixtures.Box(-5f, -5f, 5f, 5f), Vector2.zero, Fixtures.Gap, out away);
            Assert.IsFalse(float.IsNaN(p.x) || float.IsNaN(p.y));
            Assert.AreEqual(1f, away.magnitude, 1e-4f);
        }

        [Test]
        public void TryPick_OneBuilding_HidesBehindIt()
        {
            BuildingInfo b = Fixtures.Box(-10f, 40f, 10f, 60f);
            var viewer = new Vector2(0f, -120f);
            Assert.IsTrue(Pick(new[] { b }, 150f, viewer, 3, out HidingSpot spot));
            Assert.AreSame(b, spot.Building);
            Assert.AreEqual(0f, spot.Point.x, 1e-3f);
            Assert.AreEqual(60f + Fixtures.Gap, spot.Point.y, 1e-3f);
            Assert.IsTrue(Fixtures.SegmentCrossesBox(viewer, spot.Point, b));
        }

        [Test]
        public void TryPick_PrefersABuildingTallEnoughToHideTheMonster()
        {
            var buildings = new List<BuildingInfo>();
            for (int i = 0; i < 12; i++) buildings.Add(Fixtures.Box(-110f + i * 18f, -60f, -100f + i * 18f, -50f, height: 6f));
            BuildingInfo tall = Fixtures.Box(-10f, 40f, 10f, 60f, height: 15f);
            buildings.Insert(5, tall);
            for (int seed = 0; seed < 50; seed++)
            {
                Assert.IsTrue(Pick(buildings, 150f, new Vector2(0f, -140f), seed, out HidingSpot spot));
                Assert.AreSame(tall, spot.Building, "seed " + seed);
            }
        }

        [Test]
        public void TryPick_MediumBeforeLow_WhenNothingIsTall()
        {
            BuildingInfo low = Fixtures.Box(-60f, 0f, -50f, 10f, height: 4f);
            BuildingInfo medium = Fixtures.Box(50f, 0f, 60f, 10f, height: 9f);
            for (int seed = 0; seed < 20; seed++)
            {
                Assert.IsTrue(Pick(new[] { low, medium }, 150f, new Vector2(0f, -140f), seed, out HidingSpot spot));
                Assert.AreSame(medium, spot.Building);
            }
            // Only low buildings: still a hiding spot, not a failure.
            Assert.IsTrue(Pick(new[] { low }, 150f, new Vector2(0f, -140f), 1, out HidingSpot onlyLow));
            Assert.AreSame(low, onlyLow.Building);
        }

        [Test]
        public void TryPick_NeverStandsInsideAnotherBuildingsBox()
        {
            // Seen from the south, the spot behind `front` is inside `behind`.
            BuildingInfo front = Fixtures.Box(-10f, 20f, 10f, 30f);
            BuildingInfo behind = Fixtures.Box(-15f, 31f, 15f, 50f);
            var viewer = new Vector2(0f, -120f);
            Vector2 blocked = HidingSpotPicker.SpotBehind(front, viewer, Fixtures.Gap, out _);
            Assert.IsTrue(Fixtures.InsideAnyBox(new[] { behind }, blocked), "fixture: the spot behind 'front' is covered");

            for (int seed = 0; seed < 30; seed++)
            {
                Assert.IsTrue(Pick(new[] { front, behind }, 150f, viewer, seed, out HidingSpot spot));
                Assert.AreSame(behind, spot.Building, "seed " + seed);
                Assert.IsFalse(Fixtures.InsideAnyBox(new[] { front, behind }, spot.Point));
            }

            // The covered building alone with its cover avoided: no spot at all (the caller falls back).
            BuildingInfo wall = Fixtures.Box(-200f, 31f, 200f, 300f); // too far out to be a candidate itself
            Assert.IsFalse(Pick(new[] { front, wall }, 150f, viewer, 1, out _));
        }

        [Test]
        public void TryPick_KeepsClearOfNeighbours_WhenAnotherBuildingAllowsIt()
        {
            // The spot behind `tight` is 1 m from a neighbour's wall (inside the half-radius
            // clearance, outside the box); `free` has nothing near. Both are equally tall.
            BuildingInfo tight = Fixtures.Box(-60f, 20f, -40f, 30f);
            BuildingInfo neighbour = Fixtures.Box(-70f, 30f + Fixtures.Gap + 1f, -30f, 30f + Fixtures.Gap + 3f, height: 3f);
            BuildingInfo free = Fixtures.Box(40f, 20f, 60f, 30f);
            var viewer = new Vector2(0f, -140f);
            for (int seed = 0; seed < 30; seed++)
            {
                Assert.IsTrue(Pick(new[] { tight, neighbour, free }, 150f, viewer, seed, out HidingSpot spot));
                Assert.AreNotSame(tight, spot.Building, "seed " + seed);
            }
            // Without `free` the tight spot is accepted: outside every box is the hard rule.
            Assert.IsTrue(Pick(new[] { tight, neighbour }, 150f, viewer, 1, out HidingSpot only));
            Assert.AreSame(tight, only.Building);
        }

        [Test]
        public void TryPick_DoesNotReuseTheBuildingJustUsed_UnlessItIsTheOnlyOne()
        {
            BuildingInfo a = Fixtures.Box(-60f, 0f, -50f, 10f);
            BuildingInfo b = Fixtures.Box(50f, 0f, 60f, 10f);
            var viewer = new Vector2(0f, -140f);
            for (int seed = 0; seed < 30; seed++)
            {
                Assert.IsTrue(Pick(new[] { a, b }, 150f, viewer, seed, out HidingSpot spot, avoidBuilding: a));
                Assert.AreSame(b, spot.Building);
            }
            Assert.IsTrue(Pick(new[] { a }, 150f, viewer, 1, out HidingSpot same, avoidBuilding: a));
            Assert.AreSame(a, same.Building);
        }

        [Test]
        public void TryPick_KeepsTheMinimumDistanceFromTheLastSpot_WhenItCan()
        {
            BuildingInfo near = Fixtures.Box(-10f, 0f, 0f, 10f);
            BuildingInfo far = Fixtures.Box(60f, 0f, 70f, 10f);
            var viewer = new Vector2(0f, -140f);
            Vector2 last = HidingSpotPicker.SpotBehind(near, viewer, Fixtures.Gap, out _) + new Vector2(8f, 0f);
            for (int seed = 0; seed < 30; seed++)
            {
                Assert.IsTrue(Pick(new[] { near, far }, 150f, viewer, seed, out HidingSpot spot, avoidPoint: last));
                Assert.AreSame(far, spot.Building);
                Assert.GreaterOrEqual(Vector2.Distance(spot.Point, last), 25f);
            }
            // Only the near one: the distance rule gives way.
            Assert.IsTrue(Pick(new[] { near }, 150f, viewer, 1, out HidingSpot fallback, avoidPoint: last));
            Assert.AreSame(near, fallback.Building);
        }

        [Test]
        public void TryPick_StaysInsideTheUsableRadius()
        {
            // Centre inside 80 % of the radius, but the spot behind it would be outside.
            BuildingInfo edge = Fixtures.Box(-5f, 28f, 5f, 38f);
            Assert.IsFalse(Pick(new[] { edge }, 50f, new Vector2(0f, -100f), 1, out _));
            // Seen from the north the spot is on the inner side: fine.
            Assert.IsTrue(Pick(new[] { edge }, 50f, new Vector2(0f, 100f), 1, out HidingSpot spot));
            Assert.IsTrue(SpawnPointPicker.IsInside(spot.Point, 50f));
            // Centre outside the usable radius: never a candidate.
            Assert.IsFalse(Pick(new[] { Fixtures.Box(41f, -5f, 49f, 5f) }, 50f, new Vector2(100f, 0f), 1, out _));
        }

        [Test]
        public void TryPick_NoUsableBuilding_IsFalse()
        {
            var viewer = new Vector2(0f, -100f);
            Assert.IsFalse(Pick(null, 150f, viewer, 1, out _));
            Assert.IsFalse(Pick(new BuildingInfo[0], 150f, viewer, 1, out _));
            Assert.IsFalse(Pick(new BuildingInfo[] { null }, 150f, viewer, 1, out _));
            // A sliver narrower than the monster hides nothing.
            Assert.IsFalse(Pick(new[] { Fixtures.Box(0f, 0f, 1f, 30f) }, 150f, viewer, 1, out _));
            Assert.IsFalse(Pick(new[] { Fixtures.Box(0f, 0f, 20f, 20f) }, 0f, viewer, 1, out _));
            Assert.IsFalse(new HidingSpotPicker().TryPick(new[] { Fixtures.Box(0f, 0f, 20f, 20f) }, 150f, viewer, null, null,
                0f, 15f, 4.2f, 1.5f, null, out _));
        }

        [Test]
        public void TryPick_DenseCity_EverySpotIsInsideTheAreaAndOutsideEveryBox()
        {
            // A 500 m area with blocks of 14 m buildings and 6..12 m gaps: some spots are covered
            // by the next building and must be rejected.
            var buildings = new List<BuildingInfo>();
            var layout = new System.Random(99);
            for (float x = -480f; x < 480f; x += 24f)
                for (float z = -480f; z < 480f; z += 22f)
                    buildings.Add(Fixtures.Box(x, z, x + 12f + (float)layout.NextDouble() * 6f, z + 10f + (float)layout.NextDouble() * 6f,
                        height: 4f + (float)layout.NextDouble() * 30f));
            Assert.Greater(buildings.Count, 1500);

            var picker = new HidingSpotPicker();
            var random = new System.Random(5);
            Vector2? last = null;
            BuildingInfo lastBuilding = null;
            int tall = 0;
            for (int i = 0; i < 200; i++)
            {
                float angle = i * 0.7f;
                var viewer = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * 700f;
                Assert.IsTrue(picker.TryPick(buildings, 500f, viewer, lastBuilding, last, 25f, Fixtures.MonsterHeight,
                    Fixtures.MonsterRadius, Fixtures.StandOff, random, out HidingSpot spot), "pick " + i);
                Assert.IsTrue(SpawnPointPicker.IsInside(spot.Point, 500f), "inside: " + spot.Point);
                Assert.IsFalse(Fixtures.InsideAnyBox(buildings, spot.Point), "in a box: " + spot.Point);
                Assert.AreNotSame(lastBuilding, spot.Building);
                if (last.HasValue) Assert.GreaterOrEqual(Vector2.Distance(spot.Point, last.Value), 25f - 1e-3f);
                Assert.IsTrue(Fixtures.SegmentCrossesBox(viewer, spot.Point, spot.Building));
                if (spot.Building.HeightM >= Fixtures.MonsterHeight) tall++;
                last = spot.Point;
                lastBuilding = spot.Building;
            }
            Assert.AreEqual(200, tall, "tall buildings are plentiful here, so every pick uses one");
        }

        [Test]
        public void FindContaining_UsesTheClearance_AndSkipsTheIgnoredBuilding()
        {
            BuildingInfo a = Fixtures.Box(0f, 0f, 10f, 10f);
            var list = new[] { null, a };
            Assert.AreEqual(1, HidingSpotPicker.FindContaining(list, new Vector2(5f, 5f), 0f));
            Assert.AreEqual(-1, HidingSpotPicker.FindContaining(list, new Vector2(12f, 5f), 0f));
            Assert.AreEqual(1, HidingSpotPicker.FindContaining(list, new Vector2(12f, 5f), 2.5f));
            Assert.AreEqual(-1, HidingSpotPicker.FindContaining(list, new Vector2(10f, 5f), 0f), "on the wall is outside");
            Assert.AreEqual(-1, HidingSpotPicker.FindContaining(list, new Vector2(5f, 5f), 0f, a));
            Assert.AreEqual(-1, HidingSpotPicker.FindContaining(null, new Vector2(5f, 5f), 0f));
        }
    }

    public class RoadGraphTests
    {
        static readonly List<Vector2> Route = new List<Vector2>();

        static float Length(List<Vector2> points, int from, int to)
        {
            float sum = 0f;
            for (int i = from; i < to; i++) sum += Vector2.Distance(points[i], points[i + 1]);
            return sum;
        }

        [Test]
        public void NoRoads_NoGraph()
        {
            Assert.IsNull(RoadGraph.Build(null, 150f));
            Assert.IsNull(RoadGraph.Build(new RoadPath[0], 150f));
            Assert.IsNull(RoadGraph.Build(new RoadPath[] { null, new RoadPath(), Fixtures.Road(), Fixtures.Road(1f, 2f) }, 150f));
            Assert.IsNull(RoadGraph.Build(new[] { Fixtures.Road(0f, 0f, 10f, 0f) }, 0f));
            // Entirely outside the limit.
            Assert.IsNull(RoadGraph.Build(new[] { Fixtures.Road(200f, 0f, 210f, 0f) }, 150f));
            // Two points on the same spot are one node and no segment.
            Assert.IsNull(RoadGraph.Build(new[] { Fixtures.Road(5f, 5f, 5.1f, 5.1f) }, 150f));
        }

        [Test]
        public void PathsThatShareAnEndPointWithinHalfAMetre_AreJoined()
        {
            var roads = new[]
            {
                Fixtures.Road(0f, 0f, 10f, 0f, 20f, 0f),
                Fixtures.Road(20.3f, 0.3f, 20f, 10f, 20f, 20f), // starts 0.42 m from the first one's end
            };
            RoadGraph graph = RoadGraph.Build(roads, 150f);
            Assert.AreEqual(5, graph.NodeCount);
            Assert.AreEqual(4, graph.EdgeCount);
            int corner = graph.Nearest(new Vector2(20f, 0f), out float d);
            Assert.AreEqual(0f, d, 1e-4f);
            Assert.AreEqual(2, graph.Degree(corner));

            var from = new Vector2(-3f, 2f);
            var to = new Vector2(23f, 21f);
            Assert.IsTrue(graph.TryFindRoute(from, to, 45f, 300f, Route));
            CollectionAssert.AreEqual(new[]
            {
                from, new Vector2(0f, 0f), new Vector2(10f, 0f), new Vector2(20f, 0f),
                new Vector2(20f, 10f), new Vector2(20f, 20f), to,
            }, Route);
        }

        [Test]
        public void PathsFurtherApartThanTheTolerance_AreNotJoined()
        {
            var roads = new[]
            {
                Fixtures.Road(0f, 0f, 10f, 0f, 20f, 0f),
                Fixtures.Road(20.8f, 0f, 30f, 0f, 40f, 0f),
            };
            RoadGraph graph = RoadGraph.Build(roads, 150f);
            Assert.AreEqual(6, graph.NodeCount);
            // The route stops at the end of the first path: the second is not connected to it.
            Assert.IsTrue(graph.TryFindRoute(new Vector2(0f, 3f), new Vector2(40f, 3f), 45f, 300f, Route));
            Assert.AreEqual(new Vector2(20f, 0f), Route[Route.Count - 2]);
            // With a short step-off allowance that gap cannot be bridged: no route.
            Assert.IsFalse(graph.TryFindRoute(new Vector2(0f, 3f), new Vector2(40f, 3f), 10f, 300f, Route));
        }

        [Test]
        public void JoinsAtStartPoints_ReversedPaths_AndCrossings()
        {
            // A T junction where three paths end, drawn in different directions, and a fourth path
            // whose interior point lies on the junction.
            var roads = new[]
            {
                Fixtures.Road(-30f, 0f, -15f, 0f, 0f, 0f),       // ends at the junction
                Fixtures.Road(0.2f, 0.1f, 15f, 0f, 30f, 0f),     // starts at it
                Fixtures.Road(0f, 30f, 0f, 15f, -0.1f, 0.2f),    // ends at it, drawn north to south
                Fixtures.Road(-20f, -20f, 0.1f, -0.1f, 20f, 20f) // passes through it
            };
            RoadGraph graph = RoadGraph.Build(roads, 150f);
            Assert.AreEqual(9, graph.NodeCount);
            int junction = graph.Nearest(Vector2.zero, out _);
            Assert.AreEqual(5, graph.Degree(junction));

            Assert.IsTrue(graph.TryFindRoute(new Vector2(-30f, 2f), new Vector2(2f, 30f), 45f, 300f, Route));
            CollectionAssert.AreEqual(new[]
            {
                new Vector2(-30f, 2f), new Vector2(-30f, 0f), new Vector2(-15f, 0f), new Vector2(0f, 0f),
                new Vector2(0f, 15f), new Vector2(0f, 30f), new Vector2(2f, 30f),
            }, Route);
        }

        [Test]
        public void TakesTheShorterWayRoundALoop()
        {
            // A 40 x 20 rectangle of four paths; from the south-west corner to the north-east one
            // both ways are 60 m, to a point on the north side the west side is shorter.
            var roads = new[]
            {
                Fixtures.Line(new Vector2(0f, 0f), new Vector2(40f, 0f)),
                Fixtures.Line(new Vector2(40f, 0f), new Vector2(40f, 20f)),
                Fixtures.Line(new Vector2(40f, 20f), new Vector2(0f, 20f)),
                Fixtures.Line(new Vector2(0f, 20f), new Vector2(0f, 0f)),
            };
            RoadGraph graph = RoadGraph.Build(roads, 150f);
            Assert.AreEqual(12, graph.NodeCount);
            Assert.AreEqual(12, graph.EdgeCount);

            Assert.IsTrue(graph.TryFindRoute(new Vector2(0f, -2f), new Vector2(10f, 22f), 45f, 300f, Route));
            Assert.AreEqual(30f, Length(Route, 1, Route.Count - 2), 1e-3f); // up the west side, 10 m east
            Assert.AreEqual(new Vector2(0f, 10f), Route[2]);

            Assert.IsTrue(graph.TryFindRoute(new Vector2(0f, -2f), new Vector2(30f, 22f), 45f, 300f, Route));
            Assert.AreEqual(50f, Length(Route, 1, Route.Count - 2), 1e-3f);
        }

        [Test]
        public void PointsOutsideTheLimit_AreLeftOut_WithTheirSegments()
        {
            // Runs east out of the limit and comes back further north.
            var roads = new[] { Fixtures.Road(0f, 0f, 40f, 0f, 60f, 0f, 60f, 20f, 40f, 20f, 0f, 20f) };
            RoadGraph graph = RoadGraph.Build(roads, 50f);
            Assert.AreEqual(4, graph.NodeCount);
            Assert.AreEqual(2, graph.EdgeCount);
            for (int i = 0; i < graph.NodeCount; i++) Assert.LessOrEqual(graph.Node(i).magnitude, 50f);
            // The two halves are no longer connected through the outside.
            Assert.IsTrue(graph.TryFindRoute(new Vector2(0f, -1f), new Vector2(42f, 21f), 45f, 300f, Route));
            Assert.AreEqual(new Vector2(40f, 0f), Route[Route.Count - 2]);
            foreach (Vector2 p in Route) Assert.LessOrEqual(p.magnitude, 50f);
        }

        [Test]
        public void NoRoute_WhenWalkingMakesNoSense()
        {
            RoadGraph graph = RoadGraph.Build(new[] { Fixtures.Line(new Vector2(-100f, 0f), new Vector2(100f, 0f)) }, 150f);
            // Both ends nearest to the same road point.
            Assert.IsFalse(graph.TryFindRoute(new Vector2(1f, 5f), new Vector2(-1f, -5f), 45f, 300f, Route));
            // The road is too far from the start, or from the destination.
            Assert.IsFalse(graph.TryFindRoute(new Vector2(0f, 60f), new Vector2(80f, 5f), 45f, 300f, Route));
            Assert.IsFalse(graph.TryFindRoute(new Vector2(0f, 5f), new Vector2(80f, 60f), 45f, 300f, Route));
            // The road part is longer than allowed.
            Assert.IsFalse(graph.TryFindRoute(new Vector2(-100f, 5f), new Vector2(100f, 5f), 45f, 150f, Route));
            Assert.IsTrue(graph.TryFindRoute(new Vector2(-100f, 5f), new Vector2(100f, 5f), 45f, 200f, Route));
            Assert.IsFalse(graph.TryFindRoute(new Vector2(-100f, 5f), new Vector2(100f, 5f), 45f, 200f, null));
        }

        [Test]
        public void RepeatedSearches_OnOneGraph_AreIndependent()
        {
            var roads = new[]
            {
                Fixtures.Line(new Vector2(-100f, 0f), new Vector2(100f, 0f)),
                Fixtures.Line(new Vector2(0f, -100f), new Vector2(0f, 100f)),
            };
            RoadGraph graph = RoadGraph.Build(roads, 150f);
            Assert.AreEqual(4, graph.Degree(graph.Nearest(Vector2.zero, out _)));
            var first = new List<Vector2>();
            Assert.IsTrue(graph.TryFindRoute(new Vector2(-100f, 2f), new Vector2(2f, 100f), 45f, 300f, first));
            Assert.IsTrue(graph.TryFindRoute(new Vector2(100f, 2f), new Vector2(2f, -100f), 45f, 300f, Route));
            Assert.AreEqual(200f, Length(Route, 1, Route.Count - 2), 1e-3f);
            Assert.IsTrue(graph.TryFindRoute(new Vector2(-100f, 2f), new Vector2(2f, 100f), 45f, 300f, Route));
            CollectionAssert.AreEqual(first, Route);
        }

        [Test]
        public void Walker_FollowsThePointsAtTheGivenDistancePerStep()
        {
            var walker = new PathWalker();
            walker.Points.AddRange(new[] { new Vector2(0f, 0f), new Vector2(10f, 0f), new Vector2(10f, 0f), new Vector2(10f, 5f) });
            walker.Restart();
            Assert.IsFalse(walker.Done);
            Assert.AreEqual(Vector2.zero, walker.Position);

            walker.Advance(4f);
            Assert.AreEqual(new Vector2(4f, 0f), walker.Position);
            Assert.AreEqual(new Vector2(1f, 0f), walker.Direction);

            walker.Advance(0f);
            walker.Advance(-3f);
            walker.Advance(float.NaN);
            Assert.AreEqual(new Vector2(4f, 0f), walker.Position);

            walker.Advance(8f); // round the corner, over the repeated point
            Assert.AreEqual(10f, walker.Position.x, 1e-4f);
            Assert.AreEqual(2f, walker.Position.y, 1e-4f);
            Assert.AreEqual(new Vector2(0f, 1f), walker.Direction);
            Assert.IsFalse(walker.Done);

            walker.Advance(100f);
            Assert.IsTrue(walker.Done);
            Assert.AreEqual(new Vector2(10f, 5f), walker.Position);
            walker.Advance(1f);
            Assert.AreEqual(new Vector2(10f, 5f), walker.Position);
        }

        [Test]
        public void Walker_WithFewerThanTwoPoints_IsDoneAtOnce()
        {
            var walker = new PathWalker();
            walker.Restart();
            Assert.IsTrue(walker.Done);
            walker.Advance(5f);
            walker.Points.Add(new Vector2(3f, 4f));
            walker.Restart();
            Assert.IsTrue(walker.Done);
            Assert.AreEqual(new Vector2(3f, 4f), walker.Position);
        }
    }

    public class MonsterBrainTests
    {
        const float Dt = 0.05f;
        static readonly Vector2 South = new Vector2(0f, -200f);

        static MonsterBrainSettings Settings(float patrolAfter = 0f, float peek = 0f)
            => new MonsterBrainSettings { patrolAfterSeconds = patrolAfter, peekMetres = peek };

        static MonsterBrain Brain(LocalScene scene, MonsterBrainSettings settings = null, int seed = 11)
        {
            var brain = new MonsterBrain(settings ?? Settings(), new System.Random(seed));
            brain.SetBody(Fixtures.MonsterHeight, Fixtures.MonsterRadius);
            brain.SetScene(scene, 150f);
            return brain;
        }

        // Two tall buildings north of an east-west road, 100 m apart.
        static readonly BuildingInfo West = Fixtures.Box(-60f, 10f, -40f, 25f, id: "west");
        static readonly BuildingInfo East = Fixtures.Box(40f, 10f, 60f, 25f, id: "east");

        static LocalScene TwoBuildings(bool withRoad)
            => Fixtures.Scene(150f, new[] { West, East },
                withRoad ? new[] { Fixtures.Line(new Vector2(-100f, 0f), new Vector2(100f, 0f)) } : null);

        static void Run(MonsterBrain brain, float seconds, Vector2? viewer, System.Action<MonsterBrain> each = null)
        {
            for (float t = 0f; t < seconds; t += Dt)
            {
                brain.Tick(Dt, viewer);
                each?.Invoke(brain);
            }
        }

        [Test]
        public void Begin_HidesBehindABuilding_OnTheSideAwayFromTheViewer_FacingBack()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: false));
            Vector2 point = brain.Begin(South, null, 0f, new Vector2(10f, 10f));
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreEqual(MoveKind.None, brain.Move);
            Assert.AreEqual(1f, brain.Emerged);
            Assert.AreEqual(point, brain.Position);
            Assert.IsNotNull(brain.SpotBuilding);
            Assert.IsTrue(Fixtures.SegmentCrossesBox(South, point, brain.SpotBuilding));
            Assert.Greater(point.y, 25f, "north of the building when the viewer is in the south");
            // It looks back towards the viewer: roughly south (yaw 180), a little to one side.
            Assert.AreEqual(180f, Mathf.Abs(brain.HeadingDegrees), 20f);
        }

        [Test]
        public void Begin_WithoutBuildings_UsesThePreferredPoint_ThenFreeGround()
        {
            MonsterBrain brain = Brain(Fixtures.Scene(150f));
            Assert.AreEqual(new Vector2(10f, 10f), brain.Begin(South, null, 0f, new Vector2(10f, 10f)));
            Assert.IsNull(brain.SpotBuilding);
            Assert.AreEqual(MonsterState.Hiding, brain.State);

            // Preferred point outside the area, or none: a picked ground point inside it.
            Vector2 p = brain.Begin(South, null, 0f, new Vector2(500f, 0f));
            Assert.IsTrue(SpawnPointPicker.IsInside(p, 150f));
            var died = new Vector2(20f, 20f);
            for (int i = 0; i < 50; i++)
            {
                p = brain.Begin(South, died, 25f);
                Assert.IsTrue(SpawnPointPicker.IsInside(p, 150f));
                Assert.GreaterOrEqual(Vector2.Distance(p, died), 25f - 1e-3f);
            }
        }

        [Test]
        public void NullScene_StillGivesAMonsterThatCanBurrow()
        {
            var brain = new MonsterBrain(null, null);
            brain.SetScene(null, 50f);
            Vector2 start = brain.Begin(null, null, 0f, new Vector2(10f, 10f));
            Assert.AreEqual(new Vector2(10f, 10f), start);
            Assert.IsFalse(brain.HasRoads);
            brain.NotifyHit(null);
            Assert.AreEqual(MoveKind.Burrow, brain.Move);
            Run(brain, 2f, null, b => Assert.LessOrEqual(b.Position.magnitude, 50f));
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreNotEqual(start, brain.Position);
        }

        [Test]
        public void Hit_WithoutRoads_BurrowsToAnotherBuilding()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: false));
            Vector2 start = brain.Begin(South, null, 0f);
            BuildingInfo first = brain.SpotBuilding;

            brain.NotifyHit(South);
            Assert.AreEqual(MonsterState.Fleeing, brain.State);
            Assert.AreEqual(MoveKind.Burrow, brain.Move);
            Assert.AreNotSame(first, brain.SpotBuilding);

            // Going down: still on the old point, shrinking.
            brain.Tick(0.2f, South);
            Assert.AreEqual(start, brain.Position);
            Assert.Less(brain.Emerged, 0.6f);
            Assert.Greater(brain.Emerged, 0.5f);
            // Past the low point: on the new spot, growing.
            brain.Tick(0.3f, South);
            Assert.AreEqual(brain.Spot, brain.Position);
            Assert.AreNotEqual(start, brain.Position);
            Assert.Less(brain.Emerged, 0.2f);
            brain.Tick(0.5f, South);
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreEqual(MoveKind.None, brain.Move);
            Assert.AreEqual(1f, brain.Emerged);
            Assert.GreaterOrEqual(Vector2.Distance(start, brain.Position), 25f);
            Assert.IsTrue(Fixtures.SegmentCrossesBox(South, brain.Position, brain.SpotBuilding));
        }

        [Test]
        public void Hit_WithRoads_WalksAlongTheRoadToTheNewSpot_AtFleeSpeed_FacingTheWay()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: true));
            Vector2 start = brain.Begin(South, null, 0f);
            BuildingInfo first = brain.SpotBuilding;
            brain.NotifyHit(South);
            Assert.AreEqual(MonsterState.Fleeing, brain.State);
            Assert.AreEqual(MoveKind.Walk, brain.Move);
            BuildingInfo target = brain.SpotBuilding;
            Assert.AreNotSame(first, target);
            Vector2 goal = brain.Spot;

            Vector2 previous = start;
            float travelled = 0f, seconds = 0f;
            bool onRoad = false;
            while (brain.Move == MoveKind.Walk && seconds < 60f)
            {
                brain.Tick(Dt, South);
                seconds += Dt;
                Vector2 step = brain.Position - previous;
                Assert.LessOrEqual(step.magnitude, 12f * Dt + 1e-3f, "never faster than the flee speed");
                Assert.AreEqual(1f, brain.Emerged);
                Assert.LessOrEqual(brain.Position.magnitude, 150f);
                if (Mathf.Abs(brain.Position.y) < 0.01f && step.magnitude > 0.1f)
                {
                    onRoad = true;
                    // On the east-west road: heading is due east (90) or due west (-90).
                    Assert.AreEqual(90f, Mathf.Abs(brain.HeadingDegrees), 0.5f);
                    Assert.AreEqual(Mathf.Sign(goal.x - start.x), Mathf.Sign(step.x));
                }
                travelled += step.magnitude;
                previous = brain.Position;
            }
            Assert.IsTrue(onRoad, "part of the way is on the road");
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreEqual(goal, brain.Position);
            // Down to the road (~31 m), ~100 m along it, back up (~31 m): far more than the 100 m
            // straight line, and walked at 12 m/s.
            Assert.Greater(travelled, 140f);
            Assert.AreEqual(travelled / 12f, seconds, 0.2f);
        }

        [Test]
        public void HitWhileFleeing_ChangesNothing()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: true));
            brain.Begin(South, null, 0f);
            brain.NotifyHit(South);
            Run(brain, 1f, South);
            Vector2 goal = brain.Spot;
            Vector2 position = brain.Position;
            brain.NotifyHit(South);
            brain.NotifyRevealed();
            Assert.AreEqual(goal, brain.Spot);
            Assert.AreEqual(position, brain.Position);
            Assert.AreEqual(MoveKind.Walk, brain.Move);
            Run(brain, 30f, South);
            Assert.AreEqual(goal, brain.Position);
        }

        [Test]
        public void Reveal_MakesItRun_AfterTheDelay()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: false)); // delay 1.2 s by default
            Vector2 start = brain.Begin(South, null, 0f);
            brain.NotifyRevealed();
            Run(brain, 1.0f, South);
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreEqual(start, brain.Position);
            brain.NotifyRevealed(); // pressing again does not restart the delay
            Run(brain, 0.3f, South);
            Assert.AreEqual(MonsterState.Fleeing, brain.State);
            Run(brain, 2f, South);
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreNotEqual(start, brain.Position);
            // The reveal was used up: it does not run again by itself.
            Vector2 second = brain.Position;
            Run(brain, 5f, South);
            Assert.AreEqual(second, brain.Position);
        }

        [Test]
        public void Undisturbed_WithRoads_ItPatrolsSlowly_ThenHidesAgain()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: true), Settings(patrolAfter: 5f));
            Vector2 start = brain.Begin(South, null, 0f);
            Run(brain, 4.5f, South);
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Run(brain, 1f, South);
            Assert.AreEqual(MonsterState.Patrolling, brain.State);
            Assert.AreEqual(MoveKind.Walk, brain.Move);

            Vector2 previous = brain.Position;
            float seconds = 0f;
            while (brain.State == MonsterState.Patrolling && seconds < 120f)
            {
                brain.Tick(Dt, South);
                seconds += Dt;
                Assert.LessOrEqual((brain.Position - previous).magnitude, 5f * Dt + 1e-3f, "patrol speed");
                previous = brain.Position;
            }
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.GreaterOrEqual(Vector2.Distance(start, brain.Position), 25f);
            Assert.Greater(seconds, 25f, "over 140 m at 5 m/s");
        }

        [Test]
        public void HitOnPatrol_TurnsItIntoAFlee()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: true), Settings(patrolAfter: 1f));
            brain.Begin(South, null, 0f);
            Run(brain, 3f, South);
            Assert.AreEqual(MonsterState.Patrolling, brain.State);
            Vector2 at = brain.Position;
            brain.NotifyHit(South);
            Assert.AreEqual(MonsterState.Fleeing, brain.State);
            Assert.AreEqual(at, brain.Position);
            for (int i = 0; i < 800 && brain.State == MonsterState.Fleeing; i++)
            {
                brain.Tick(Dt, South);
                Assert.LessOrEqual(brain.Position.magnitude, 150f);
            }
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreEqual(brain.Spot, brain.Position);
            Assert.IsFalse(Fixtures.InsideAnyBox(new[] { West, East }, brain.Position));
        }

        [Test]
        public void RevealOnPatrol_TurnsItIntoAFlee_AfterTheDelay()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: true), Settings(patrolAfter: 1f));
            brain.Begin(South, null, 0f);
            Run(brain, 3f, South);
            Assert.AreEqual(MonsterState.Patrolling, brain.State);
            brain.NotifyRevealed();
            Run(brain, 1f, South);
            Assert.AreEqual(MonsterState.Patrolling, brain.State);
            Run(brain, 0.4f, South);
            Assert.AreEqual(MonsterState.Fleeing, brain.State);
        }

        [Test]
        public void NoRoads_NoPatrol()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: false), Settings(patrolAfter: 1f));
            Vector2 start = brain.Begin(South, null, 0f);
            Run(brain, 30f, South, b => Assert.AreEqual(MonsterState.Hiding, b.State));
            Assert.AreEqual(start, brain.Position);

            // Roads that do not lead to the other building: it stays as well.
            var scene = Fixtures.Scene(150f, new[] { West, East }, new[] { Fixtures.Road(-20f, -100f, -10f, -100f) });
            brain = Brain(scene, Settings(patrolAfter: 1f));
            Assert.IsTrue(brain.HasRoads);
            start = brain.Begin(South, null, 0f);
            BuildingInfo building = brain.SpotBuilding;
            Run(brain, 30f, South, b => Assert.AreEqual(MonsterState.Hiding, b.State));
            Assert.AreEqual(start, brain.Position);
            Assert.AreSame(building, brain.SpotBuilding);
            // ... and a hit there burrows, because the road is of no use.
            brain.NotifyHit(South);
            Assert.AreEqual(MoveKind.Burrow, brain.Move);
        }

        [Test]
        public void Peek_SwaysSidewaysAlongTheWall_AndComesBack()
        {
            MonsterBrain brain = Brain(Fixtures.Scene(150f, new[] { Fixtures.Box(-10f, 40f, 10f, 60f) }), Settings(peek: 4f));
            Vector2 spot = brain.Begin(South, null, 0f);
            float furthest = 0f;
            bool returned = false;
            Run(brain, 30f, South, b =>
            {
                Vector2 offset = b.Position - spot;
                Assert.AreEqual(0f, offset.y, 1e-3f, "sideways only: the viewer is due south");
                Assert.LessOrEqual(Mathf.Abs(offset.x), 4f + 1e-3f);
                if (Mathf.Abs(offset.x) > furthest) furthest = Mathf.Abs(offset.x);
                if (furthest > 3.9f && offset == Vector2.zero) returned = true;
                Assert.AreEqual(MonsterState.Hiding, b.State);
            });
            Assert.Greater(furthest, 3.9f, "it peeked");
            Assert.IsTrue(returned, "and came back to its spot");
        }

        [Test]
        public void Peek_NeverIntoABuilding()
        {
            // Walls 2 m to either side of the spot: both peek targets are inside a box.
            BuildingInfo hide = Fixtures.Box(-10f, 40f, 10f, 60f);
            Vector2 spot = HidingSpotPicker.SpotBehind(hide, South, Fixtures.Gap, out _);
            var scene = Fixtures.Scene(150f, new[]
            {
                hide,
                Fixtures.Box(spot.x + 2f, spot.y - 1f, spot.x + 3.5f, spot.y + 1f, height: 2f),
                Fixtures.Box(spot.x - 3.5f, spot.y - 1f, spot.x - 2f, spot.y + 1f, height: 2f),
            });
            MonsterBrain brain = Brain(scene, Settings(peek: 3f));
            Assert.AreEqual(spot, brain.Begin(South, null, 0f));
            Run(brain, 30f, South, b => Assert.AreEqual(spot, b.Position));
        }

        [Test]
        public void AreaChange_HidingMonsterStays_UnlessABuildingNowCoversIt()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: false));
            Vector2 spot = brain.Begin(South, null, 0f);

            // Same buildings in a larger area (new objects, as a reload gives): nothing moves.
            var larger = Fixtures.Scene(250f, new[]
            {
                Fixtures.Box(-60f, 10f, -40f, 25f), Fixtures.Box(40f, 10f, 60f, 25f), Fixtures.Box(180f, 0f, 200f, 20f),
            });
            brain.SetScene(larger, 250f);
            brain.SceneChanged(South);
            Assert.AreEqual(spot, brain.Position);
            Assert.AreEqual(MonsterState.Hiding, brain.State);

            // A scene where a building stands on the spot: moved out at once, to a real hiding spot.
            var covering = Fixtures.Scene(250f, new[]
            {
                Fixtures.Box(-60f, 10f, -40f, 25f), Fixtures.Box(40f, 10f, 60f, 25f),
                Fixtures.Box(spot.x - 8f, spot.y - 8f, spot.x + 8f, spot.y + 8f),
            });
            brain.SetScene(covering, 250f);
            brain.SceneChanged(South);
            Assert.AreNotEqual(spot, brain.Position);
            Assert.IsFalse(Fixtures.InsideAnyBox(covering.Buildings, brain.Position));
            Assert.IsTrue(SpawnPointPicker.IsInside(brain.Position, 250f));
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreEqual(MoveKind.None, brain.Move);
            Assert.AreEqual(1f, brain.Emerged);
            Assert.IsNotNull(brain.SpotBuilding);
        }

        [Test]
        public void AreaChange_WhileMoving_HeadsForASpotOfTheNewScene()
        {
            MonsterBrain brain = Brain(TwoBuildings(withRoad: true));
            brain.Begin(South, null, 0f);
            brain.NotifyHit(South);
            Run(brain, 2f, South);
            Assert.AreEqual(MoveKind.Walk, brain.Move);
            Vector2 at = brain.Position;

            // The new, smaller scene has one building and no roads.
            BuildingInfo only = Fixtures.Box(-10f, -30f, 10f, -15f);
            var smaller = Fixtures.Scene(100f, new[] { only });
            brain.SetScene(smaller, 100f);
            brain.SceneChanged(South);
            Assert.AreEqual(at, brain.Position, "no jump at the moment of the change");
            Assert.AreEqual(MonsterState.Fleeing, brain.State);
            Assert.AreEqual(MoveKind.Burrow, brain.Move);
            Run(brain, 2f, South, b => Assert.LessOrEqual(b.Position.magnitude, 100f));
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreSame(only, brain.SpotBuilding);
            Assert.IsTrue(SpawnPointPicker.IsInside(brain.Position, 100f));
        }

        // A town: a grid of streets every 60 m with four buildings in each block.
        static LocalScene Town(float radius)
        {
            var buildings = new List<BuildingInfo>();
            var roads = new List<RoadPath>();
            var layout = new System.Random(3);
            int n = Mathf.CeilToInt(radius / 60f);
            for (int i = -n; i <= n; i++)
            {
                // Each street is cut at every crossing, as the contract describes: paths that
                // meet share an end point.
                for (int j = -n; j < n; j++)
                {
                    roads.Add(Fixtures.Line(new Vector2(i * 60f, j * 60f), new Vector2(i * 60f, (j + 1) * 60f)));
                    roads.Add(Fixtures.Line(new Vector2(j * 60f, i * 60f), new Vector2((j + 1) * 60f, i * 60f)));
                }
            }
            for (int i = -n; i < n; i++)
                for (int j = -n; j < n; j++)
                    for (int k = 0; k < 4; k++)
                    {
                        float x = i * 60f + 8f + (k % 2) * 24f, z = j * 60f + 8f + (k / 2) * 24f;
                        buildings.Add(Fixtures.Box(x, z, x + 14f + (float)layout.NextDouble() * 6f, z + 14f + (float)layout.NextDouble() * 6f,
                            height: 5f + (float)layout.NextDouble() * 30f));
                    }
            return Fixtures.Scene(radius, buildings.ToArray(), roads.ToArray());
        }

        [Test]
        public void LongGame_NeverLeavesTheArea_AndAlwaysHidesOutsideTheBoxes()
        {
            foreach (float radius in new[] { 50f, 150f, 500f })
            {
                LocalScene scene = Town(radius);
                var brain = new MonsterBrain(Settings(patrolAfter: 4f, peek: 4f), new System.Random(21));
                brain.SetBody(Fixtures.MonsterHeight, Fixtures.MonsterRadius);
                brain.SetScene(scene, radius);
                Assert.IsTrue(brain.HasRoads);
                brain.Begin(new Vector2(0f, -radius * 1.5f), null, 0f);

                var events = new System.Random(8);
                int walks = 0, burrows = 0, arrivals = 0;
                MoveKind lastMove = MoveKind.None;
                for (int frame = 0; frame < 20000; frame++)
                {
                    float angle = frame * 0.002f;
                    var viewer = new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle)) * radius * 1.5f;
                    int roll = events.Next(400);
                    if (roll == 0) brain.NotifyHit(viewer);
                    else if (roll == 1) brain.NotifyRevealed();
                    brain.Tick(1f / 30f, viewer);

                    Assert.LessOrEqual(brain.Position.magnitude, radius + 1e-3f, "left the area, radius " + radius);
                    Assert.IsTrue(brain.Emerged >= 0f && brain.Emerged <= 1f);
                    Assert.IsFalse(float.IsNaN(brain.HeadingDegrees));
                    if (brain.Move != lastMove)
                    {
                        if (brain.Move == MoveKind.Walk) walks++;
                        else if (brain.Move == MoveKind.Burrow) burrows++;
                        else
                        {
                            arrivals++;
                            Assert.AreEqual(MonsterState.Hiding, brain.State);
                            Assert.IsTrue(SpawnPointPicker.IsInside(brain.Spot, radius), "spot outside the usable area");
                            Assert.IsFalse(Fixtures.InsideAnyBox(scene.Buildings, brain.Spot), "hides inside a box");
                            Assert.AreEqual(brain.Spot, brain.Position);
                        }
                        lastMove = brain.Move;
                    }
                }
                Assert.Greater(arrivals, 10, "radius " + radius);
                Assert.Greater(walks, 5, "it used the roads, radius " + radius);
                TestContext.WriteLine($"radius {radius}: {scene.Buildings.Count} buildings, {brain.Roads.NodeCount} road nodes, "
                    + $"{walks} walks, {burrows} burrows, {arrivals} arrivals");
            }
        }

        [Test]
        public void Tick_DoesNotAllocate_EvenWhenAMoveStarts()
        {
            LocalScene scene = Town(500f);
            var brain = new MonsterBrain(Settings(patrolAfter: 3f, peek: 4f), new System.Random(4));
            brain.SetBody(Fixtures.MonsterHeight, Fixtures.MonsterRadius);
            brain.SetScene(scene, 500f);
            Vector2? viewer = new Vector2(0f, -700f);
            brain.Begin(viewer, null, 0f);
            // Warm up: let the route and index buffers reach their size.
            for (int i = 0; i < 6000; i++)
            {
                if (i % 150 == 0) brain.NotifyHit(viewer);
                brain.Tick(1f / 30f, viewer);
            }
            Assert.That(() =>
            {
                for (int i = 0; i < 3000; i++)
                {
                    if (i % 200 == 0) brain.NotifyHit(viewer);
                    if (i % 333 == 0) brain.NotifyRevealed();
                    brain.Tick(1f / 30f, viewer);
                }
            }, Is.Not.AllocatingGCMemory());
        }
    }

    public class MonsterPoseTests
    {
        static MonsterController Create(GameObject root)
        {
            var go = new GameObject("Monster");
            go.transform.SetParent(root.transform, false);
            var monster = go.AddComponent<MonsterController>();
            monster.Initialize(new Vector3(10f, 0f, 10f), 15f, null, null, false, 3f);
            return monster;
        }

        [Test]
        public void MoveTo_SetsTheLocalPositionAndHeading_InTheMapRootFrame()
        {
            var root = new GameObject("map root");
            try
            {
                // A zoomed, rotated, moved map root: the local frame must not care.
                root.transform.SetPositionAndRotation(new Vector3(3f, 1f, -2f), Quaternion.Euler(0f, 40f, 0f));
                root.transform.localScale = Vector3.one * 0.02f;
                IMonster monster = Create(root);
                monster.MoveTo(new Vector3(-30f, 0f, 45f), 90f);
                Assert.AreEqual(new Vector3(-30f, 0f, 45f), monster.LocalPosition);
                // Heading 90 = facing east: the creature's forward (+z) is the map's +x.
                Vector3 forward = monster.Transform.localRotation * Vector3.forward;
                Assert.AreEqual(1f, forward.x, 1e-4f);
                Assert.AreEqual(0f, forward.z, 1e-4f);
                monster.MoveTo(new Vector3(-30f, 0f, 45f), 0f);
                forward = monster.Transform.localRotation * Vector3.forward;
                Assert.AreEqual(1f, forward.z, 1e-4f);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AMovedMonster_IsHitWhereItStandsNow()
        {
            var root = new GameObject("map root");
            try
            {
                IMonster monster = Create(root);
                var eye = new Vector3(0f, 30f, -80f);
                Vector3 oldChest = new Vector3(10f, 7f, 10f), newChest = new Vector3(-40f, 7f, 20f);
                TapResult Tap(Vector3 target) => MonsterHitTest.Evaluate(eye, (target - eye).normalized,
                    monster.LocalPosition, monster.HeightMetres, monster.RadiusMetres, 0f, null);

                Assert.AreEqual(TapResult.Hit, Tap(oldChest));
                Assert.AreEqual(TapResult.Miss, Tap(newChest));
                monster.MoveTo(new Vector3(-40f, 0f, 20f), 135f);
                Assert.AreEqual(TapResult.Miss, Tap(oldChest));
                Assert.AreEqual(TapResult.Hit, Tap(newChest));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void SetEmerged_ShrinksTheCreatureAndItsTargetBound()
        {
            var root = new GameObject("map root");
            try
            {
                IMonster monster = Create(root);
                float full = monster.HeightMetres;
                Assert.AreEqual(1f, monster.Emerged);
                Assert.AreEqual(15f * 1.03f, full, 1e-3f);

                monster.SetEmerged(0.5f);
                Assert.AreEqual(0.5f, monster.Emerged);
                Assert.AreEqual(full * 0.5f, monster.HeightMetres, 1e-4f);
                Assert.AreEqual(0.5f, monster.Transform.localScale.y, 1e-5f);
                Assert.AreEqual(new Vector3(10f, 0f, 10f), monster.LocalPosition, "the feet stay on the ground point");

                // Fully burrowed: nothing to hit.
                monster.SetEmerged(-1f);
                Assert.AreEqual(0f, monster.Emerged);
                var eye = new Vector3(0f, 30f, -80f);
                Assert.AreEqual(TapResult.Miss, MonsterHitTest.Evaluate(eye, (new Vector3(10f, 1f, 10f) - eye).normalized,
                    monster.LocalPosition, monster.HeightMetres, monster.RadiusMetres, 0.05f, null));

                monster.SetEmerged(7f);
                Assert.AreEqual(1f, monster.Emerged);
                Assert.AreEqual(Vector3.one, monster.Transform.localScale);
                Assert.AreEqual(full, monster.HeightMetres, 1e-4f);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void TheSilhouette_MovesWithTheMonster()
        {
            var root = new GameObject("map root");
            try
            {
                MonsterController monster = Create(root);
                monster.SetRevealed(true);
                monster.MoveTo(new Vector3(60f, 0f, -20f), 45f);
                monster.SetEmerged(0.8f);
                Assert.IsTrue(monster.IsRevealed);
                int silhouettes = 0;
                foreach (MeshRenderer renderer in monster.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (renderer.sharedMaterial == null || renderer.sharedMaterial.shader.name != MonsterController.RevealShaderName) continue;
                    silhouettes++;
                    Assert.IsTrue(renderer.enabled);
                    // Under the monster's root, so within the creature's size of its new position.
                    Vector3 local = root.transform.InverseTransformPoint(renderer.transform.position);
                    Assert.Less(Vector2.Distance(new Vector2(local.x, local.z), new Vector2(60f, -20f)), 8f);
                }
                Assert.AreEqual(9, silhouettes);
                Assert.AreEqual(MonsterController.BoundRadiusFor(15f), monster.RadiusMetres, 1e-5f);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
