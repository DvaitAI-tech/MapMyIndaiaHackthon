using NUnit.Framework;

namespace ArMap.App.Tests
{
    public class MapViewMathTests
    {
        [Test]
        public void RadiusSteps_AreTheAgreedListAndDefaultIsOneOfThem()
        {
            CollectionAssert.AreEqual(new[] { 50f, 100f, 150f, 250f, 500f }, MapViewMath.RadiusStepsM);
            Assert.AreEqual(150f, MapViewMath.DefaultRadiusM);
            Assert.AreEqual(2, MapViewMath.NearestRadiusIndex(MapViewMath.DefaultRadiusM));
            Assert.AreEqual(2f, MapViewMath.DefaultModelWidthM);
        }

        [Test]
        public void ScaleFor_IsModelWidthOverDiameter()
        {
            Assert.AreEqual(1f / 150f, MapViewMath.ScaleFor(150f, 2f), 1e-7f);
            Assert.AreEqual(1f / 50f, MapViewMath.ScaleFor(50f, 2f), 1e-7f);
            Assert.AreEqual(1f / 500f, MapViewMath.ScaleFor(500f, 2f), 1e-7f);
            // The model is exactly modelWidth wide on the floor whatever the radius.
            foreach (float radius in MapViewMath.RadiusStepsM)
                Assert.AreEqual(3.2f, 2f * radius * MapViewMath.ScaleFor(radius, 3.2f), 1e-4f);
        }

        [Test]
        public void ScaleDenominator_MatchesScale()
        {
            Assert.AreEqual(150f, MapViewMath.ScaleDenominator(150f, 2f), 1e-3f);
            Assert.AreEqual(1f, MapViewMath.ScaleFor(250f, 1.5f) * MapViewMath.ScaleDenominator(250f, 1.5f), 1e-5f);
        }

        [Test]
        public void ChangingAreaKeepsModelWidthAndChangesScale()
        {
            const float width = 2f;
            float before = MapViewMath.ScaleFor(150f, width);
            float after = MapViewMath.ScaleFor(250f, width);
            Assert.Less(after, before);
            Assert.AreEqual(2f * 150f * before, 2f * 250f * after, 1e-4f);
        }

        [Test]
        public void Zoom_StepsBy1_25AndClampsBetween0_3And6Metres()
        {
            Assert.AreEqual(2.5f, MapViewMath.ZoomedModelWidth(2f, MapViewMath.ZoomStepFactor), 1e-5f);
            Assert.AreEqual(1.6f, MapViewMath.ZoomedModelWidth(2f, 1f / MapViewMath.ZoomStepFactor), 1e-5f);

            float width = MapViewMath.DefaultModelWidthM;
            for (int i = 0; i < 40; i++) width = MapViewMath.ZoomedModelWidth(width, MapViewMath.ZoomStepFactor);
            Assert.AreEqual(6f, width, 1e-5f);
            Assert.IsFalse(MapViewMath.CanZoomIn(width));
            Assert.IsTrue(MapViewMath.CanZoomOut(width));

            for (int i = 0; i < 40; i++) width = MapViewMath.ZoomedModelWidth(width, 1f / MapViewMath.ZoomStepFactor);
            Assert.AreEqual(0.3f, width, 1e-5f);
            Assert.IsFalse(MapViewMath.CanZoomOut(width));
            Assert.IsTrue(MapViewMath.CanZoomIn(width));
        }

        [Test]
        public void Zoom_IgnoresNonsenseFactors()
        {
            Assert.AreEqual(2f, MapViewMath.ZoomedModelWidth(2f, 0f));
            Assert.AreEqual(2f, MapViewMath.ZoomedModelWidth(2f, -3f));
            Assert.AreEqual(2f, MapViewMath.ZoomedModelWidth(2f, float.NaN));
            Assert.AreEqual(2f, MapViewMath.ZoomedModelWidth(2f, float.PositiveInfinity));
        }

        [Test]
        public void RadiusIndex_StepsAndClamps()
        {
            Assert.AreEqual(3, MapViewMath.StepRadiusIndex(2, +1));
            Assert.AreEqual(1, MapViewMath.StepRadiusIndex(2, -1));
            Assert.AreEqual(0, MapViewMath.StepRadiusIndex(0, -1));
            Assert.AreEqual(4, MapViewMath.StepRadiusIndex(4, +1));
            Assert.AreEqual(0, MapViewMath.NearestRadiusIndex(10f));
            Assert.AreEqual(1, MapViewMath.NearestRadiusIndex(110f));
            Assert.AreEqual(4, MapViewMath.NearestRadiusIndex(5000f));
        }

        [Test]
        public void FormatInfo_ShowsDiameterAreaScaleAndModelWidth()
        {
            Assert.AreEqual("300 m across · 7.1 ha · 1:150 · model 2.0 m", MapViewMath.FormatInfo(150f, 2f));
            Assert.AreEqual("100 m across · 7854 m² · 1:50 · model 2.0 m", MapViewMath.FormatInfo(50f, 2f));
            Assert.AreEqual("1000 m across · 78.5 ha · 1:167 · model 6.0 m", MapViewMath.FormatInfo(500f, 6f));
            Assert.AreEqual("200 m across · 3.1 ha · 1:667 · model 30 cm", MapViewMath.FormatInfo(100f, 0.3f));
        }
    }
}
