// Arithmetic behind the place labels: how big a label is in the world so that it keeps the same
// size in the view, and which labels may show their plate without covering each other.
// No scene state, so it is unit-tested directly.
//
// LABEL UNITS: a label is laid out in its own units. The shorter side of the view is always
// `shortSideUnits` units long (1080 by default, so on a 1080 px wide phone a unit is a pixel).
// A label therefore covers the same part of the view at any distance, model scale or area, on
// a phone and on glasses alike.
namespace ArMap.App
{
    public static class LabelLayout
    {
        /// <summary>Level of a label whose plate is hidden (only its dot is drawn).</summary>
        public const int Collapsed = -1;

        /// <summary>One label as seen from the viewer. X and Y are the label's ground/roof point
        /// in label units along the view's right and up axes (any common origin).</summary>
        public struct Item
        {
            public float X;
            public float Y;
            /// <summary>Plate size in label units.</summary>
            public float Width;
            public float Height;
            /// <summary>False when the point is behind the viewer: collapsed, blocks nobody.</summary>
            public bool InView;
            /// <summary>In: the level shown now. Out: the level to show (0 = lowest, Collapsed = dot only).</summary>
            public int Level;
        }

        /// <summary>Size of the view in label units for a width/height aspect.</summary>
        public static void ViewSizeUnits(float aspect, float shortSideUnits, out float width, out float height)
        {
            if (!(aspect > 0f)) aspect = 1f;
            if (aspect < 1f)
            {
                width = shortSideUnits;
                height = shortSideUnits / aspect;
            }
            else
            {
                height = shortSideUnits;
                width = shortSideUnits * aspect;
            }
        }

        /// <summary>World metres covered by one label unit at a depth in front of the viewer.
        /// projectionM11 is element [1,1] of the projection matrix (cotangent of half the vertical
        /// field of view), which is also right for the off-centre matrices AR runtimes supply.</summary>
        public static float WorldPerUnit(float depth, float projectionM11, float viewHeightUnits)
        {
            if (!(projectionM11 > 1e-6f) || !(viewHeightUnits > 1e-6f)) return 0f;
            return 2f * depth / (projectionM11 * viewHeightUnits);
        }

        /// <summary>Height of the bottom of the plate above the label's point, label units.</summary>
        public static float PlateBottom(float baseLift, float levelStep, int level)
        {
            return baseLift + levelStep * (level < 0 ? 0 : level);
        }

        /// <summary>
        /// Decides the level of every label. Items are in priority order (most important first).
        /// Each label takes the lowest level at which its plate is clear of every plate already
        /// placed; if none of maxLevels is free its plate is hidden (Collapsed).
        /// Hysteresis, so labels do not flicker while the viewer moves: a level other than the
        /// current one is only taken when it is clear by `margin` units, and the current level is
        /// kept until it overlaps by more than `stickiness` units.
        /// Allocation-free.
        /// </summary>
        public static void Resolve(Item[] items, int count, float baseLift, float levelStep, int maxLevels, float margin, float stickiness)
        {
            if (items == null) return;
            if (count > items.Length) count = items.Length;
            for (int i = 0; i < count; i++)
            {
                if (!items[i].InView)
                {
                    items[i].Level = Collapsed;
                    continue;
                }
                int current = items[i].Level;
                int chosen = Collapsed;
                for (int level = 0; level < maxLevels; level++)
                {
                    float grow = level == current ? -stickiness : margin;
                    if (IsFree(items, i, level, grow, baseLift, levelStep))
                    {
                        chosen = level;
                        break;
                    }
                }
                items[i].Level = chosen;
            }
        }

        // True when item i's plate at `level`, grown by `grow` on every side, touches none of the
        // plates of the items before it.
        static bool IsFree(Item[] items, int i, int level, float grow, float baseLift, float levelStep)
        {
            float bottom = items[i].Y + PlateBottom(baseLift, levelStep, level) - grow;
            float top = bottom + items[i].Height + 2f * grow;
            float halfWidth = items[i].Width * 0.5f + grow;
            for (int j = 0; j < i; j++)
            {
                if (items[j].Level < 0) continue;
                float dx = items[i].X - items[j].X;
                if (dx < 0f) dx = -dx;
                if (dx >= halfWidth + items[j].Width * 0.5f) continue;
                float otherBottom = items[j].Y + PlateBottom(baseLift, levelStep, items[j].Level);
                float otherTop = otherBottom + items[j].Height;
                if (bottom < otherTop && top > otherBottom) return false;
            }
            return true;
        }
    }
}
