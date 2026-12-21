// EditMode tests for the label where you look: the pick rule (GazePicker) and what the label
// layer does with it. Place frame throughout: metres, x east, y up, z north.
using System.Collections.Generic;
using ArMap.Mappls;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace ArMap.App.Tests
{
    public class GazePickerTests
    {
        // A viewer 100 m up, looking straight down at (x, z).
        static Vector3 Above(float x, float z) => new Vector3(x, 100f, z);
        static readonly Vector3 Down = Vector3.down;

        static int Pick(float x, float z, Vector3[] points, int current, float pick = 10f, float release = 14f, float ratio = 0.6f)
        {
            return GazePicker.Pick(Above(x, z), Down, points, points.Length, pick, release, ratio, current);
        }

        [Test]
        public void DistanceToRay_IsThePerpendicularDistance()
        {
            Assert.AreEqual(3f, GazePicker.DistanceToRay(Vector3.zero, Vector3.forward, new Vector3(3f, 0f, 50f)), 1e-5f);
            Assert.AreEqual(5f, GazePicker.DistanceToRay(Vector3.zero, Vector3.forward, new Vector3(3f, 4f, 2f)), 1e-5f);
            Assert.AreEqual(0f, GazePicker.DistanceToRay(Vector3.zero, Vector3.forward, new Vector3(0f, 0f, 7f)), 1e-5f);
        }

        [Test]
        public void DistanceToRay_BehindTheViewerIsMeasuredToTheViewer()
        {
            // On the line, but behind the origin: 10 m away, not 0.
            Assert.AreEqual(10f, GazePicker.DistanceToRay(Vector3.zero, Vector3.forward, new Vector3(0f, 0f, -10f)), 1e-5f);
        }

        [Test]
        public void Pick_TakesTheNearestPlaceWithinThePickRadius()
        {
            var points = new[] { new Vector3(0f, 0f, 0f), new Vector3(30f, 0f, 0f), new Vector3(0f, 0f, 40f) };
            Assert.AreEqual(0, Pick(2f, 1f, points, GazePicker.None));
            Assert.AreEqual(1, Pick(27f, 3f, points, GazePicker.None));
            Assert.AreEqual(2, Pick(-4f, 44f, points, GazePicker.None));
        }

        [Test]
        public void Pick_GivesNoneWhenNothingIsNear()
        {
            var points = new[] { new Vector3(0f, 0f, 0f), new Vector3(30f, 0f, 0f) };
            Assert.AreEqual(GazePicker.None, Pick(15f, 30f, points, GazePicker.None));
            Assert.AreEqual(GazePicker.None, Pick(-10.5f, 0f, points, GazePicker.None), "just outside the pick radius");
            Assert.AreEqual(0, Pick(-9.5f, 0f, points, GazePicker.None), "just inside");
        }

        [Test]
        public void Pick_KeepsThePickedPlaceUntilTheReleaseRadius()
        {
            var points = new[] { new Vector3(0f, 0f, 0f) };
            Assert.AreEqual(GazePicker.None, Pick(12f, 0f, points, GazePicker.None), "12 m away is not picked");
            Assert.AreEqual(0, Pick(12f, 0f, points, 0), "but it is kept: inside the release radius");
            Assert.AreEqual(0, Pick(13.9f, 0f, points, 0));
            Assert.AreEqual(GazePicker.None, Pick(14.1f, 0f, points, 0));
        }

        [Test]
        public void Pick_SwitchesOnlyToAClearlyNearerPlace()
        {
            var points = new[] { new Vector3(0f, 0f, 0f), new Vector3(10f, 0f, 0f) };
            // Half way: B is not nearer at all.
            Assert.AreEqual(0, Pick(5f, 0f, points, 0));
            // 6 m from A, 4 m from B: nearer, but 4 is not below 0.6 * 6.
            Assert.AreEqual(0, Pick(6f, 0f, points, 0));
            // 7 m from A, 3 m from B: 3 < 4.2, B takes over.
            Assert.AreEqual(1, Pick(7f, 0f, points, 0));
            // And back the same way only when A is clearly nearer again.
            Assert.AreEqual(1, Pick(5f, 0f, points, 1));
            Assert.AreEqual(1, Pick(4f, 0f, points, 1));
            Assert.AreEqual(0, Pick(3f, 0f, points, 1));
        }

        [Test]
        public void Pick_DoesNotFlickerWhenTheGazeShakesBetweenTwoPlaces()
        {
            var points = new[] { new Vector3(0f, 0f, 0f), new Vector3(10f, 0f, 0f) };
            int current = Pick(4.6f, 0f, points, GazePicker.None);
            Assert.AreEqual(0, current);
            int changes = 0;
            // A hand-held phone: the gaze point wobbles +-1 m around the middle of the two.
            for (int i = 0; i < 200; i++)
            {
                float x = 5f + Mathf.Sin(i * 1.7f) * 1f;
                int next = Pick(x, Mathf.Cos(i * 2.3f) * 0.5f, points, current);
                if (next != current) changes++;
                current = next;
            }
            Assert.AreEqual(0, changes);
            Assert.AreEqual(0, current);
        }

        [Test]
        public void Pick_WithoutHysteresisInputsBehavesAsNearestInRadius()
        {
            var points = new[] { new Vector3(0f, 0f, 0f), new Vector3(10f, 0f, 0f) };
            // A stale index (the list changed) is ignored.
            Assert.AreEqual(1, Pick(6f, 0f, points, 7));
            Assert.AreEqual(1, Pick(6f, 0f, points, -5));
            // A release radius below the pick radius counts as the pick radius.
            Assert.AreEqual(0, GazePicker.Pick(Above(9f, 20f), Down, new[] { new Vector3(0f, 0f, 20f) }, 1, 10f, 1f, 0.6f, 0));
        }

        [Test]
        public void Pick_MeasuresToTheRay_SoARoofLabelSeenAtAnAngleIsPicked()
        {
            // A label on a 40 m roof at (20, 10). The viewer looks at it from the south at 45
            // degrees: the ray meets the GROUND 40 m further north, far outside the pick radius.
            var roof = new Vector3(20f, 40f, 10f);
            var direction = new Vector3(0f, -1f, 1f).normalized;
            Vector3 origin = roof - direction * 80f;
            var points = new[] { new Vector3(-30f, 0f, -30f), roof };
            Assert.AreEqual(1, GazePicker.Pick(origin, direction, points, 2, 6f, 8f, 0.6f, GazePicker.None));

            // Where that ray meets the ground there is nothing, although a ground-plane test at the
            // roof's foot (20, 10) would have missed the roof by 40 m.
            Vector3 ground = origin + direction * (origin.y / -direction.y);
            Assert.AreEqual(50f, ground.z, 1e-3f);
        }

        [Test]
        public void Pick_PlacesBehindTheViewerAreNotPicked()
        {
            var points = new[] { new Vector3(0f, 0f, -30f) };
            // On the line of sight, but behind: 30 m from the viewer, outside a 10 m radius.
            Assert.AreEqual(GazePicker.None, GazePicker.Pick(Vector3.zero, Vector3.forward, points, 1, 10f, 14f, 0.6f, GazePicker.None));
        }

        [Test]
        public void Pick_NonsenseInputGivesNone()
        {
            var points = new[] { Vector3.zero };
            Assert.AreEqual(GazePicker.None, GazePicker.Pick(Above(0f, 0f), Vector3.zero, points, 1, 10f, 14f, 0.6f, 0));
            Assert.AreEqual(GazePicker.None, GazePicker.Pick(Above(0f, 0f), Down, points, 0, 10f, 14f, 0.6f, 0));
            Assert.AreEqual(GazePicker.None, GazePicker.Pick(Above(0f, 0f), Down, null, 1, 10f, 14f, 0.6f, 0));
            Assert.AreEqual(GazePicker.None, GazePicker.Pick(Above(0f, 0f), Down, points, 1, 0f, 14f, 0.6f, GazePicker.None));
            // A count above the array is cut to it.
            Assert.AreEqual(0, GazePicker.Pick(Above(0f, 0f), Down, points, 9, 10f, 14f, 0.6f, GazePicker.None));
            // The direction need not be normalised.
            Assert.AreEqual(0, GazePicker.Pick(Above(1f, 0f), Down * 25f, points, 1, 10f, 14f, 0.6f, GazePicker.None));
        }

        [Test]
        public void PickRadius_ScalesWithTheAreaAndHasAFloor()
        {
            Assert.AreEqual(18f, GazePicker.PickRadius(150f, 0.12f, 4f), 1e-4f);
            Assert.AreEqual(60f, GazePicker.PickRadius(500f, 0.12f, 4f), 1e-4f);
            Assert.AreEqual(6f, GazePicker.PickRadius(50f, 0.12f, 4f), 1e-4f);
            Assert.AreEqual(4f, GazePicker.PickRadius(20f, 0.12f, 4f), 1e-4f);
        }

        [Test]
        public void Pick_DoesNotAllocate()
        {
            var points = new Vector3[12];
            for (int i = 0; i < points.Length; i++) points[i] = new Vector3(i * 9f, i % 3 * 10f, i * 4f);
            int current = GazePicker.None;
            Assert.That(() => { current = GazePicker.Pick(Above(20f, 9f), Down, points, points.Length, 10f, 14f, 0.6f, current); },
                Is.Not.AllocatingGCMemory());
        }
    }

    public class PlaceLabelLayerGazeTests
    {
        GameObject _frame, _camera, _layerGo, _reticle;
        PlaceLabelLayer _layer;

        [SetUp]
        public void SetUp()
        {
            _frame = new GameObject("test place frame");
            _frame.transform.localScale = Vector3.one * 0.02f; // 1:50
            _camera = new GameObject("test camera");
            var cam = _camera.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            cam.aspect = 9f / 20f;
            _camera.transform.position = new Vector3(0f, 1.3f, -1.3f);
            _reticle = new GameObject("test reticle");
            _reticle.SetActive(false);
            _layerGo = new GameObject("test labels");
            _layer = _layerGo.AddComponent<PlaceLabelLayer>();
            _layer.Configure(cam, Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), null, _reticle);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_layerGo);
            Object.DestroyImmediate(_reticle);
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

        // Points the camera at a point given in the place frame (metres).
        void LookAt(float x, float y, float z)
        {
            _camera.transform.LookAt(_frame.transform.TransformPoint(new Vector3(x, y, z)));
            _layer.UpdateGaze();
            _layer.Refresh(true);
        }

        [Test]
        public void ThePlaceLookedAt_GetsTheHighlightedLabel_AndTheOthersShowDots()
        {
            _camera.transform.LookAt(_frame.transform.TransformPoint(new Vector3(30f, 0f, 0f)));
            _layer.Show(_frame.transform, Places(("Chai Point", "Cafe", -30f, 0f), ("Metro Gate 2", null, 30f, 0f)), null, 50f);

            Assert.AreEqual(1, _layer.GazeIndex);
            Assert.AreEqual("Metro Gate 2", _layer.GazePlace.Name);
            PlaceLabelView gaze = _layer.GazeLabel;
            Assert.IsNotNull(gaze);
            Assert.IsTrue(gaze.Root.activeSelf);
            Assert.IsTrue(gaze.PlateVisible);
            Assert.AreEqual("Metro Gate 2", gaze.NameText);
            Assert.AreEqual("30 m", gaze.DetailText);
            // It stands on the place's point and faces the viewer.
            Assert.AreEqual(0f, Vector3.Distance(new Vector3(0.6f, 0f, 0f), gaze.Transform.position), 1e-5f);
            Assert.Less(Quaternion.Angle(_camera.transform.rotation, gaze.Transform.rotation), 0.01f);

            // The looked-at place's own label gives way; the other one is a dot without a plate.
            Assert.IsFalse(_layer.GetLabel(1).Canvas.enabled);
            Assert.IsTrue(_layer.GetLabel(0).Root.activeSelf);
            Assert.IsFalse(_layer.GetLabel(0).PlateVisible);
        }

        [Test]
        public void Gaze_ShowsNameCategoryAndDistanceFromTheCentre()
        {
            _camera.transform.LookAt(_frame.transform.TransformPoint(new Vector3(-30f, 0f, 0f)));
            _layer.Show(_frame.transform, Places(("Chai Point", "Cafe", -30f, 0f), ("Metro Gate 2", null, 30f, 0f)), null, 50f);
            Assert.AreEqual("Chai Point", _layer.GazeLabel.NameText);
            Assert.AreEqual("Cafe · 30 m", _layer.GazeLabel.DetailText);
        }

        [Test]
        public void Gaze_FollowsTheViewAndHidesWhenNothingIsNear()
        {
            _camera.transform.LookAt(_frame.transform.TransformPoint(new Vector3(30f, 0f, 0f)));
            _layer.Show(_frame.transform, Places(("A", null, -30f, 0f), ("B", null, 30f, 0f)), null, 50f);
            Assert.AreEqual(1, _layer.GazeIndex);

            LookAt(-30f, 0f, 0f);
            Assert.AreEqual(0, _layer.GazeIndex);
            Assert.AreEqual("A", _layer.GazeLabel.NameText);
            Assert.IsFalse(_layer.GetLabel(0).Canvas.enabled);
            Assert.IsTrue(_layer.GetLabel(1).Canvas.enabled, "the place no longer looked at has its dot back");

            LookAt(0f, 0f, 0f); // 30 m from both, pick radius 6 m
            Assert.AreEqual(GazePicker.None, _layer.GazeIndex);
            Assert.IsNull(_layer.GazePlace);
            Assert.IsFalse(_layer.GazeLabel.Root.activeSelf);
            Assert.IsTrue(_layer.GetLabel(0).Canvas.enabled);
            Assert.IsTrue(_layer.GetLabel(1).Canvas.enabled);
        }

        [Test]
        public void Gaze_PickRadiusFollowsTheAreaRadius_AtEveryZoom()
        {
            List<PlaceInfo> places = Places(("A", null, 0f, 0f));
            _layer.Show(_frame.transform, places, null, 50f);
            Assert.AreEqual(6f, _layer.GazePickRadius, 1e-4f);
            _layer.Show(_frame.transform, places, null, 500f);
            Assert.AreEqual(60f, _layer.GazePickRadius, 1e-4f);

            // Zoom changes the frame's scale only. Looking 5 m (real) beside the place picks it at
            // any model size, because the test is done in the frame's metres.
            _layer.Show(_frame.transform, places, null, 50f);
            foreach (float scale in new[] { 0.003f, 0.02f, 0.12f })
            {
                _frame.transform.localScale = Vector3.one * scale;
                LookAt(5f, 0f, 0f);
                Assert.AreEqual(0, _layer.GazeIndex, "scale " + scale);
                LookAt(20f, 0f, 0f);
                Assert.AreEqual(GazePicker.None, _layer.GazeIndex, "scale " + scale);
            }
        }

        [Test]
        public void Gaze_PicksALabelOnARoof()
        {
            _layer.Show(_frame.transform, Places(("Ground", null, -20f, -20f), ("Roof Bar", "Bar", 20f, 10f)), new[] { 0f, 40f }, 50f);
            LookAt(20f, 40f, 10f);
            Assert.AreEqual(1, _layer.GazeIndex);
            Assert.AreEqual(0f, Vector3.Distance(_frame.transform.TransformPoint(new Vector3(20f, 40f, 10f)), _layer.GazeLabel.Transform.position), 1e-5f);
        }

        [Test]
        public void Gaze_UsesTheSuppliedRay_WhenThereIsOne()
        {
            _camera.transform.LookAt(_frame.transform.TransformPoint(new Vector3(30f, 0f, 0f)));
            _layer.Show(_frame.transform, Places(("A", null, -30f, 0f), ("B", null, 30f, 0f)), null, 50f);
            Assert.AreEqual(1, _layer.GazeIndex);

            // Glasses: a hand ray pointing straight down at A, whatever the camera looks at.
            Vector3 aWorld = _frame.transform.TransformPoint(new Vector3(-30f, 0f, 0f));
            _layer.GazeRay = () => new Ray(aWorld + Vector3.up, Vector3.down);
            _layer.UpdateGaze();
            Assert.AreEqual(0, _layer.GazeIndex);
        }

        [Test]
        public void Reticle_IsShownOnlyWhileThereArePlaces()
        {
            Assert.IsFalse(_reticle.activeSelf);
            _layer.Show(_frame.transform, Places(("A", null, 0f, 0f)), null, 50f);
            Assert.IsTrue(_reticle.activeSelf);
            _layer.Clear();
            Assert.IsFalse(_reticle.activeSelf);
            Assert.AreEqual(GazePicker.None, _layer.GazeIndex);

            _layer.Show(_frame.transform, new List<PlaceInfo>(), null, 50f);
            Assert.IsFalse(_reticle.activeSelf);
        }

        [Test]
        public void NewList_DropsTheOldGaze()
        {
            _camera.transform.LookAt(_frame.transform.TransformPoint(new Vector3(30f, 0f, 0f)));
            _layer.Show(_frame.transform, Places(("A", null, -30f, 0f), ("B", null, 30f, 0f)), null, 50f);
            Assert.AreEqual("B", _layer.GazeLabel.NameText);

            // Another place: the same index now means something else.
            _layer.Show(_frame.transform, Places(("C", null, -30f, 0f), ("D", "Shop", 30f, 0f)), null, 50f);
            Assert.AreEqual(1, _layer.GazeIndex);
            Assert.AreEqual("D", _layer.GazeLabel.NameText);
            Assert.AreEqual("Shop · 30 m", _layer.GazeLabel.DetailText);
        }

        [Test]
        public void GazeOff_NothingIsHighlighted_AndPlatesModeShowsPlates()
        {
            _camera.transform.LookAt(_frame.transform.TransformPoint(new Vector3(30f, 0f, 0f)));
            _layer.Show(_frame.transform, Places(("A", null, -30f, 0f), ("B", null, 30f, 0f)), null, 50f);
            Assert.AreEqual(1, _layer.GazeIndex);

            _layer.SetMode(false, PlaceLabelLayer.OtherLabels.Plates);
            Assert.AreEqual(GazePicker.None, _layer.GazeIndex);
            Assert.IsFalse(_layer.GazeLabel.Root.activeSelf);
            Assert.IsFalse(_reticle.activeSelf);
            Assert.IsTrue(_layer.GetLabel(1).Canvas.enabled);
            Assert.IsTrue(_layer.GetLabel(1).PlateVisible);

            _layer.SetMode(true, PlaceLabelLayer.OtherLabels.Hidden);
            Assert.AreEqual(1, _layer.GazeIndex);
            Assert.IsTrue(_layer.GazeLabel.Root.activeSelf);
            Assert.IsFalse(_layer.GetLabel(0).Canvas.enabled, "hidden mode draws only the highlighted label");
        }

        [Test]
        public void SteadyGaze_DoesNotAllocate()
        {
            _camera.transform.LookAt(_frame.transform.TransformPoint(new Vector3(30f, 0f, 0f)));
            _layer.Show(_frame.transform, Places(("A", null, -30f, 0f), ("B", null, 30f, 0f), ("C", "Cafe", 0f, 30f)), null, 50f);
            _layer.UpdateGaze();
            _layer.Refresh(true);
            Assert.That(() =>
            {
                _layer.UpdateGaze();
                _layer.Refresh(true);
                _layer.Refresh(false);
            }, Is.Not.AllocatingGCMemory());
        }
    }
}
