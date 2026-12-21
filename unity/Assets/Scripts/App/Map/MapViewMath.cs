// All the arithmetic behind "how much area" and "how big on the floor". No Unity scene state,
// so it is unit-tested directly.
//
// The view is described by two numbers:
//   radius      - real-world metres around the centre that are loaded (the area control)
//   model width - how wide that area is drawn on the floor, in metres (the zoom control)
// and the map root's scale follows from them: scale = modelWidth / (2 * radius).
using System.Globalization;
using UnityEngine;

namespace ArMap.App
{
    public static class MapViewMath
    {
        /// <summary>Radii the area control steps through, metres. 500 is the data layer's maximum.</summary>
        public static readonly float[] RadiusStepsM = { 50f, 100f, 150f, 250f, 500f };

        public const float DefaultRadiusM = 150f;
        public const float DefaultModelWidthM = 2f;
        public const float MinModelWidthM = 0.3f;
        /// <summary>Raised from 6 m to 12 m on 2026-12-21: at 12 m a 50 m radius is drawn at about 1:8.</summary>
        public const float MaxModelWidthM = 12f;
        /// <summary>One press of Zoom + multiplies the model width by this; Zoom − divides by it.</summary>
        public const float ZoomStepFactor = 1.25f;

        /// <summary>Uniform scale of the map root: real metres -> metres on the floor.</summary>
        public static float ScaleFor(float radiusM, float modelWidthM)
        {
            return modelWidthM / (2f * Mathf.Max(radiusM, 0.001f));
        }

        /// <summary>The N in "1:N".</summary>
        public static float ScaleDenominator(float radiusM, float modelWidthM)
        {
            return 2f * radiusM / Mathf.Max(modelWidthM, 0.0001f);
        }

        public static float ClampModelWidth(float modelWidthM)
        {
            return Mathf.Clamp(modelWidthM, MinModelWidthM, MaxModelWidthM);
        }

        /// <summary>Model width after multiplying by a zoom factor (above 1 = bigger), clamped.</summary>
        public static float ZoomedModelWidth(float modelWidthM, float factor)
        {
            if (!(factor > 0f) || float.IsInfinity(factor)) return ClampModelWidth(modelWidthM);
            return ClampModelWidth(modelWidthM * factor);
        }

        public static bool CanZoomIn(float modelWidthM) => modelWidthM < MaxModelWidthM - 1e-4f;
        public static bool CanZoomOut(float modelWidthM) => modelWidthM > MinModelWidthM + 1e-4f;

        /// <summary>Index of the step closest to a radius (used for the serialized start value).</summary>
        public static int NearestRadiusIndex(float radiusM)
        {
            int best = 0;
            for (int i = 1; i < RadiusStepsM.Length; i++)
            {
                if (Mathf.Abs(RadiusStepsM[i] - radiusM) < Mathf.Abs(RadiusStepsM[best] - radiusM)) best = i;
            }
            return best;
        }

        /// <summary>Index after stepping by delta (+1 larger area, -1 smaller), clamped to the list.</summary>
        public static int StepRadiusIndex(int index, int delta)
        {
            return Mathf.Clamp(index + delta, 0, RadiusStepsM.Length - 1);
        }

        /// <summary>Area of the loaded circle in square metres.</summary>
        public static float AreaSquareMetres(float radiusM) => Mathf.PI * radiusM * radiusM;

        /// <summary>For example "300 m across · 7.1 ha · 1:150 · model 2.0 m".</summary>
        public static string FormatInfo(float radiusM, float modelWidthM)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            float area = AreaSquareMetres(radiusM);
            string areaText = area >= 10000f
                ? (area / 10000f).ToString("F1", c) + " ha"
                : area.ToString("F0", c) + " m²";
            string widthText = modelWidthM >= 1f
                ? modelWidthM.ToString("F1", c) + " m"
                : (modelWidthM * 100f).ToString("F0", c) + " cm";
            return (2f * radiusM).ToString("F0", c) + " m across · " + areaText
                + " · 1:" + ScaleDenominator(radiusM, modelWidthM).ToString("F0", c)
                + " · model " + widthText;
        }
    }
}
