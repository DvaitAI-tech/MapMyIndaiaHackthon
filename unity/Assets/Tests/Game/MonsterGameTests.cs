// EditMode tests for the pure parts of the monster game: the tap ray test (monster bound +
// building occlusion), the health rules and the choice of the respawn point.
// Everything is in the map-root local frame: metres, x east, y up, z north.
using System.Collections.Generic;
using System.Threading;
using ArMap.App;
using ArMap.Mappls;
using NUnit.Framework;
using UnityEngine;

namespace ArMap.Game.Tests
{
    public class MonsterHitTestTests
    {
        const float Height = 15f;
        const float Radius = 4.2f;
        static readonly Vector3 Eye = new Vector3(0f, 5f, 0f);
        static readonly Vector3 Feet = new Vector3(0f, 0f, 60f);

        static Vector3 Towards(Vector3 from, Vector3 to) => (to - from).normalized;

        static TapResult Tap(Vector3 target, float assistTan, params LayerMesh[] layers)
            => MonsterHitTest.Evaluate(Eye, Towards(Eye, target), Feet, Height, Radius, assistTan, layers);

        // A vertical wall at z, from x0 to x1, ground to h. Front face looks south (towards -z) when
        // facingSouth, else north. Same vertex order as FakeSceneSource's box faces.
        static LayerMesh Wall(string layer, float z, float x0, float x1, float h, bool facingSouth = true)
        {
            float[] p = facingSouth
                ? new[] { x0, 0, z, x0, h, z, x1, h, z, x1, 0, z }
                : new[] { x1, 0, z, x1, h, z, x0, h, z, x0, 0, z };
            return new LayerMesh { Layer = layer, Material = "test", Positions = p, Indices = new[] { 0, 1, 2, 0, 2, 3 } };
        }

        // A horizontal slab at height y, front face up.
        static LayerMesh Slab(string layer, float y, float x0, float x1, float z0, float z1)
            => new LayerMesh
            {
                Layer = layer,
                Material = "test",
                Positions = new[] { x0, y, z0, x0, y, z1, x1, y, z1, x1, y, z0 },
                Indices = new[] { 0, 1, 2, 0, 2, 3 },
            };

        [Test]
        public void TapOnTheMonster_WithNothingInFront_Hits()
        {
            Assert.AreEqual(TapResult.Hit, Tap(new Vector3(0f, 7f, 60f), 0f));
            Assert.AreEqual(TapResult.Hit, Tap(new Vector3(0f, 7f, 60f), 0f, new LayerMesh[0]));
            Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(Eye, Towards(Eye, new Vector3(0f, 7f, 60f)), Feet, Height, Radius, 0f, null));
        }

        [Test]
        public void TapElsewhere_Misses()
        {
            Assert.AreEqual(TapResult.Miss, Tap(new Vector3(30f, 7f, 60f), 0f));
            Assert.AreEqual(TapResult.Miss, Tap(new Vector3(0f, 40f, 60f), 0f));
            // Just outside the bound, and just inside it.
            Assert.AreEqual(TapResult.Miss, Tap(new Vector3(Radius + 0.3f, 7f, 60f), 0f));
            Assert.AreEqual(TapResult.Hit, Tap(new Vector3(Radius - 0.3f, 7f, 60f), 0f));
        }

        [Test]
        public void MonsterBehindTheViewer_Misses()
        {
            Vector3 away = Towards(Eye, new Vector3(0f, 7f, -60f));
            Assert.AreEqual(TapResult.Miss, MonsterHitTest.Evaluate(Eye, away, Feet, Height, Radius, 0.05f, null));
        }

        [Test]
        public void BuildingInFront_Blocks_BuildingBehind_DoesNot()
        {
            LayerMesh front = Wall("building", 50f, -20f, 20f, 40f);
            LayerMesh behind = Wall("building", 70f, -20f, 20f, 40f);
            Vector3 chest = new Vector3(0f, 7f, 60f);
            Assert.AreEqual(TapResult.Blocked, Tap(chest, 0f, front));
            Assert.AreEqual(TapResult.Hit, Tap(chest, 0f, behind));
            Assert.AreEqual(TapResult.Blocked, Tap(chest, 0f, behind, front));
        }

        [Test]
        public void LowWall_HidesTheLegsOnly()
        {
            // 6 m wall, eye at 5 m, 10 m in front of a 15 m monster: the head shows above it.
            LayerMesh low = Wall("building", 50f, -20f, 20f, 6f);
            Assert.AreEqual(TapResult.Blocked, Tap(new Vector3(0f, 3f, 60f), 0f, low));
            Assert.AreEqual(TapResult.Hit, Tap(new Vector3(0f, 13f, 60f), 0f, low));
        }

        [Test]
        public void RoofAndBridgeOcclude_FlatLayersDoNot()
        {
            Vector3 chest = new Vector3(0f, 7f, 60f);
            Assert.AreEqual(TapResult.Blocked, Tap(chest, 0f, Wall("roof", 50f, -20f, 20f, 40f)));
            Assert.AreEqual(TapResult.Blocked, Tap(chest, 0f, Wall("bridge", 50f, -20f, 20f, 40f)));
            Assert.AreEqual(TapResult.Hit, Tap(chest, 0f, Wall("road", 50f, -20f, 20f, 40f)));
            Assert.AreEqual(TapResult.Hit, Tap(chest, 0f, Wall("area", 50f, -20f, 20f, 40f)));
            Assert.IsTrue(MonsterHitTest.IsOccluder("building"));
            Assert.IsFalse(MonsterHitTest.IsOccluder("water"));
            Assert.IsFalse(MonsterHitTest.IsOccluder(null));
        }

        [Test]
        public void BackFaces_AreSeeThrough_LikeTheRenderer()
        {
            // The wall's front looks north, away from the viewer: culled on screen, no occlusion here.
            Vector3 chest = new Vector3(0f, 7f, 60f);
            Assert.AreEqual(TapResult.Hit, Tap(chest, 0f, Wall("building", 50f, -20f, 20f, 40f, facingSouth: false)));
        }

        [Test]
        public void TryHitOccluder_ReturnsTheNearestFrontFaceDistance()
        {
            var layers = new[] { Wall("building", 70f, -20f, 20f, 40f), Wall("building", 50f, -20f, 20f, 40f) };
            var origin = new Vector3(0f, 5f, 0f);
            Assert.IsTrue(MonsterHitTest.TryHitOccluder(layers, origin, Vector3.forward, 1000f, out float distance));
            Assert.AreEqual(50f, distance, 1e-3f);
            // Nothing closer than 40 m.
            Assert.IsFalse(MonsterHitTest.TryHitOccluder(layers, origin, Vector3.forward, 40f, out _));
            // Looking the other way.
            Assert.IsFalse(MonsterHitTest.TryHitOccluder(layers, origin, Vector3.back, 1000f, out _));
            // Beside the wall.
            Assert.IsFalse(MonsterHitTest.TryHitOccluder(layers, new Vector3(25f, 5f, 0f), Vector3.forward, 1000f, out _));
        }

        [Test]
        public void MalformedLayers_AreSkipped()
        {
            var broken = new LayerMesh { Layer = "building", Positions = new float[9], Indices = new[] { 0, 1, 7 } };
            var empty = new LayerMesh { Layer = "building" };
            Assert.AreEqual(TapResult.Hit, Tap(new Vector3(0f, 7f, 60f), 0f, broken, empty, null));
        }

        [Test]
        public void AimAssist_WidensTheTargetWithDistance()
        {
            Vector3 beside = new Vector3(Radius + 2f, 7f, 60f);
            Assert.AreEqual(TapResult.Miss, Tap(beside, 0f));
            // tan = 0.05 at about 60 m allows 3 m.
            Assert.AreEqual(TapResult.Hit, Tap(beside, 0.05f));
            Assert.AreEqual(TapResult.Miss, Tap(new Vector3(Radius + 5f, 7f, 60f), 0.05f));
        }

        [Test]
        public void AimAssist_DoesNotReachBehindABuilding()
        {
            // The wall ends at x = 6 and hides the whole monster (x -4.2 .. 4.2). The tap goes past
            // the wall's edge through open air, within assist range of the hidden monster.
            LayerMesh wall = Wall("building", 50f, -20f, 6f, 40f);
            Vector3 pastTheEdge = new Vector3(7.8f, 7f, 60f);
            Assert.AreEqual(TapResult.Hit, Tap(pastTheEdge, 0.1f), "in range without the wall");
            Assert.AreEqual(TapResult.Blocked, Tap(pastTheEdge, 0.1f, wall));
        }

        [Test]
        public void HalfHiddenMonster_OnlyTheVisibleHalfCanBeHit()
        {
            // The wall ends at x = 0: the west half of the monster is hidden, the east half shows.
            LayerMesh wall = Wall("building", 50f, -20f, 0f, 40f);
            Assert.AreEqual(TapResult.Blocked, Tap(new Vector3(-2f, 7f, 60f), 0f, wall));
            Assert.AreEqual(TapResult.Hit, Tap(new Vector3(2.5f, 7f, 60f), 0f, wall));
            // A near miss on the visible side still counts with assist.
            Assert.AreEqual(TapResult.Hit, Tap(new Vector3(7.8f, 7f, 60f), 0.1f, wall));
        }

        [Test]
        public void LookingStraightDown_HitsTheHead_UnlessARoofCoversIt()
        {
            var above = new Vector3(1f, 100f, 60f);
            Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(above, Vector3.down, Feet, Height, Radius, 0f, null));
            var roof = new[] { Slab("roof", 30f, -10f, 10f, 50f, 70f) };
            Assert.AreEqual(TapResult.Blocked, MonsterHitTest.Evaluate(above, Vector3.down, Feet, Height, Radius, 0f, roof));
            // A slab below the monster's feet is behind it.
            var floor = new[] { Slab("roof", -1f, -10f, 10f, 50f, 70f) };
            Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(above, Vector3.down, Feet, Height, Radius, 0f, floor));
            Assert.AreEqual(TapResult.Miss, MonsterHitTest.Evaluate(new Vector3(9f, 100f, 60f), Vector3.down, Feet, Height, Radius, 0f, null));
        }

        [Test]
        public void DegenerateBound_Misses()
        {
            Vector3 d = Towards(Eye, new Vector3(0f, 7f, 60f));
            Assert.AreEqual(TapResult.Miss, MonsterHitTest.Evaluate(Eye, d, Feet, 0f, Radius, 0f, null));
            Assert.AreEqual(TapResult.Miss, MonsterHitTest.Evaluate(Eye, d, Feet, Height, 0f, 0f, null));
        }

        [Test]
        public void FakeScene_BuildingBetweenViewerAndMonster_Blocks()
        {
            // The fake scene has a 36 m tall box over x 5..23, z 20..32. The M1 monster stands at (10, 10).
            LocalScene scene = new FakeSceneSource().LoadAsync(new GeoPoint(0, 0), 150f, CancellationToken.None).Result;
            var feet = new Vector3(10f, 0f, 10f);
            var chest = new Vector3(10f, 7f, 10f);
            var south = new Vector3(5f, 20f, -60f);
            var north = new Vector3(12f, 10f, 80f);
            Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(south, Towards(south, chest), feet, Height, Radius, 0f, scene.Layers));
            Assert.AreEqual(TapResult.Blocked, MonsterHitTest.Evaluate(north, Towards(north, chest), feet, Height, Radius, 0f, scene.Layers));
            // From high enough in the north the monster shows over the roof.
            var high = new Vector3(12f, 400f, 80f);
            Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(high, Towards(high, chest), feet, Height, Radius, 0f, scene.Layers));
        }

        [Test]
        public void WorldRay_GoesThroughTheMapRootsPoseAndZoomScale()
        {
            // A miniature on a table: moved, turned 130 degrees about the vertical and shrunk to 1:150.
            var root = new GameObject("map root (test)");
            try
            {
                Transform t = root.transform;
                t.position = new Vector3(0.4f, -1.1f, 1.7f);
                t.rotation = Quaternion.Euler(0f, 130f, 0f);
                t.localScale = Vector3.one / 150f;

                LayerMesh[] wall = { Wall("building", 50f, -20f, 20f, 40f) };
                Vector3 chestWorld = t.TransformPoint(new Vector3(0f, 7f, 60f));
                Vector3 southWorld = t.TransformPoint(new Vector3(0f, 30f, -40f));   // the wall is in between
                Vector3 northWorld = t.TransformPoint(new Vector3(0f, 30f, 120f));   // behind the wall: back face

                MonsterHitTest.ToMapLocal(t, new Ray(southWorld, chestWorld - southWorld), out Vector3 o, out Vector3 d);
                Assert.AreEqual(1f, d.magnitude, 1e-4f);
                Assert.AreEqual(0f, Vector3.Distance(o, new Vector3(0f, 30f, -40f)), 1e-2f);
                Assert.AreEqual(TapResult.Blocked, MonsterHitTest.Evaluate(o, d, Feet, Height, Radius, 0f, wall));
                Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(o, d, Feet, Height, Radius, 0f, null));

                MonsterHitTest.ToMapLocal(t, new Ray(northWorld, chestWorld - northWorld), out o, out d);
                Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(o, d, Feet, Height, Radius, 0f, wall));

                // A world ray that misses by a few centimetres on the table misses in local metres too.
                Vector3 asideWorld = t.TransformPoint(new Vector3(12f, 7f, 60f));
                MonsterHitTest.ToMapLocal(t, new Ray(northWorld, asideWorld - northWorld), out o, out d);
                Assert.AreEqual(TapResult.Miss, MonsterHitTest.Evaluate(o, d, Feet, Height, Radius, 0f, wall));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }

    public class MonsterHealthTests
    {
        [Test]
        public void ThreeHitsKillAThreeHealthMonster()
        {
            var health = new MonsterHealth(3f);
            Assert.AreEqual(3f, health.Max);
            Assert.AreEqual(3f, health.Current);
            Assert.IsTrue(health.IsAlive);

            Assert.IsTrue(health.ApplyDamage(1f));
            Assert.AreEqual(2f, health.Current);
            Assert.IsTrue(health.ApplyDamage(1f));
            Assert.IsTrue(health.IsAlive);
            Assert.IsTrue(health.ApplyDamage(1f));
            Assert.AreEqual(0f, health.Current);
            Assert.IsFalse(health.IsAlive);
        }

        [Test]
        public void DeadStaysDead_AndHealthNeverGoesBelowZero()
        {
            var health = new MonsterHealth(3f);
            Assert.IsTrue(health.ApplyDamage(50f));
            Assert.AreEqual(0f, health.Current);
            Assert.IsFalse(health.ApplyDamage(1f));
            Assert.AreEqual(0f, health.Current);
        }

        [Test]
        public void ZeroNegativeAndNaNDamage_ChangeNothing()
        {
            var health = new MonsterHealth(3f);
            Assert.IsFalse(health.ApplyDamage(0f));
            Assert.IsFalse(health.ApplyDamage(-2f));
            Assert.IsFalse(health.ApplyDamage(float.NaN));
            Assert.AreEqual(3f, health.Current);
        }

        [Test]
        public void FractionalHits_AddUpToAKill()
        {
            var health = new MonsterHealth(1f);
            health.ApplyDamage(1f / 3f);
            health.ApplyDamage(1f / 3f);
            Assert.IsTrue(health.IsAlive);
            health.ApplyDamage(1f / 3f);
            Assert.IsFalse(health.IsAlive);
        }

        [Test]
        public void AMonsterAlwaysStartsAlive()
        {
            Assert.AreEqual(1f, new MonsterHealth(0f).Max);
            Assert.AreEqual(1f, new MonsterHealth(-5f).Max);
            Assert.AreEqual(1f, new MonsterHealth(float.NaN).Max);
            Assert.AreEqual(1f, new MonsterHealth(float.PositiveInfinity).Max);
            Assert.IsTrue(new MonsterHealth(0f).IsAlive);
        }
    }

    public class SpawnPointPickerTests
    {
        const float Clearance = 4.5f;

        static IReadOnlyList<LayerMesh> FakeLayers(float radius)
            => new FakeSceneSource().LoadAsync(new GeoPoint(0, 0), radius, CancellationToken.None).Result.Layers;

        [Test]
        public void Picks_AreInsideTheArea_AwayFromTheLastPoint_AndOffTheBuildings()
        {
            IReadOnlyList<LayerMesh> layers = FakeLayers(50f);
            var random = new System.Random(12345);
            var last = new Vector2(10f, 10f);
            for (int i = 0; i < 200; i++)
            {
                Vector2 p = SpawnPointPicker.Pick(layers, 50f, last, 25f, Clearance, random);
                Assert.IsTrue(SpawnPointPicker.IsInside(p, 50f), "inside: " + p);
                Assert.LessOrEqual(p.magnitude, 40f + 1e-3f);
                Assert.GreaterOrEqual(Vector2.Distance(p, last), 25f - 1e-3f, "separation: " + p);
                Assert.IsFalse(SpawnPointPicker.IsOccupied(layers, p, Clearance), "on a building: " + p);
                last = p;
            }
        }

        [Test]
        public void SameSeed_SamePoint()
        {
            IReadOnlyList<LayerMesh> layers = FakeLayers(150f);
            Vector2 a = SpawnPointPicker.Pick(layers, 150f, Vector2.zero, 25f, Clearance, new System.Random(7));
            Vector2 b = SpawnPointPicker.Pick(layers, 150f, Vector2.zero, 25f, Clearance, new System.Random(7));
            Assert.AreEqual(a, b);
        }

        [Test]
        public void FirstMonster_NeedsNoPreviousPoint()
        {
            Vector2 p = SpawnPointPicker.Pick(null, 100f, null, 25f, Clearance, new System.Random(1));
            Assert.IsTrue(SpawnPointPicker.IsInside(p, 100f));
        }

        [Test]
        public void IsOccupied_KnowsTheFakeBuildings()
        {
            IReadOnlyList<LayerMesh> layers = FakeLayers(150f);
            Assert.IsTrue(SpawnPointPicker.IsOccupied(layers, new Vector2(14f, 26f), 0f));    // centre of a box
            Assert.IsFalse(SpawnPointPicker.IsOccupied(layers, new Vector2(0f, 0f), 0f));     // on the road
            // 2 m south of the box x 5..23, z 20..32: free on its own, too close with clearance.
            Assert.IsFalse(SpawnPointPicker.IsOccupied(layers, new Vector2(14f, 18f), 0f));
            Assert.IsTrue(SpawnPointPicker.IsOccupied(layers, new Vector2(14f, 18f), Clearance));
            Assert.IsFalse(SpawnPointPicker.IsOccupied(null, new Vector2(14f, 26f), Clearance));
        }

        [Test]
        public void AreaFullOfBuildings_StillGivesAPointInsideAndAway()
        {
            // One roof over everything: no free ground anywhere.
            var roof = new LayerMesh
            {
                Layer = "roof",
                Material = "test",
                Positions = new[] { -500f, 10f, -500f, -500f, 10f, 500f, 500f, 10f, 500f, 500f, 10f, -500f },
                Indices = new[] { 0, 1, 2, 0, 2, 3 },
            };
            var last = new Vector2(5f, -5f);
            Vector2 p = SpawnPointPicker.Pick(new[] { roof }, 100f, last, 25f, Clearance, new System.Random(3));
            Assert.IsTrue(SpawnPointPicker.IsInside(p, 100f));
            Assert.GreaterOrEqual(Vector2.Distance(p, last), 25f - 1e-3f);
        }

        [Test]
        public void SeparationLargerThanTheArea_IsCapped()
        {
            var random = new System.Random(99);
            var last = Vector2.zero;
            for (int i = 0; i < 50; i++)
            {
                Vector2 p = SpawnPointPicker.Pick(null, 50f, last, 1000f, Clearance, random);
                Assert.IsTrue(SpawnPointPicker.IsInside(p, 50f));
                Assert.GreaterOrEqual(Vector2.Distance(p, last), 30f - 1e-3f); // 0.75 x usable radius (40 m)
                last = p;
            }
        }

        [Test]
        public void NoArea_GivesTheCentre()
        {
            Assert.AreEqual(Vector2.zero, SpawnPointPicker.Pick(null, 0f, null, 25f, Clearance, new System.Random(1)));
            Assert.IsFalse(SpawnPointPicker.IsInside(new Vector2(45f, 0f), 50f));
            Assert.IsTrue(SpawnPointPicker.IsInside(new Vector2(39f, 0f), 50f));
        }
    }
}
