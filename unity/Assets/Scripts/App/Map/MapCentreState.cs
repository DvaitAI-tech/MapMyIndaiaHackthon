// Which place the map is centred on. Two centres are kept apart:
//   Selected - what the next load uses (the start point, or the last place picked in the search)
//   Shown    - the centre of the map that is on the floor now, if any
// and the rules between them live here, so they are unit-tested without a scene:
//   * Select: a new centre is only a change when it is another point (same point = name update).
//   * MarkShown: tells whether the map now shown REPLACES a map of another place. That is the
//     moment consumers must drop everything tied to the old place (the game starts a new round).
//     A first placement, or the same centre again (area change), is not a replacement.
//   * Revert: a load failed while a map is on the floor. That map stays, so the selection goes
//     back to it. With nothing on the floor the selection stays, so a retry loads the same place.
using ArMap.Mappls;

namespace ArMap.App
{
    public sealed class MapCentreState
    {
        /// <summary>Two points closer than this in both axes are the same centre (about 0.1 m).</summary>
        public const double SameToleranceDeg = 1e-6;
        public const string FallbackName = "Selected place";

        public GeoPoint Selected { get; private set; }
        public string SelectedName { get; private set; }
        /// <summary>True while a map is on the floor.</summary>
        public bool HasShown { get; private set; }
        public GeoPoint Shown { get; private set; }
        public string ShownName { get; private set; }

        public MapCentreState(GeoPoint start, string name)
        {
            Selected = start;
            SelectedName = CleanName(name);
        }

        /// <summary>Makes a point the centre of the next load. Returns true when it is another
        /// point than the one selected before. An unusable point (NaN, outside the globe) is
        /// ignored and gives false.</summary>
        public bool Select(GeoPoint centre, string name)
        {
            if (!IsValid(centre)) return false;
            bool moved = !Same(centre, Selected);
            Selected = centre;
            SelectedName = CleanName(name);
            return moved;
        }

        /// <summary>A map centred on this point is now on the floor. Returns true when it replaced
        /// a map of another place.</summary>
        public bool MarkShown(GeoPoint centre, string name)
        {
            bool replaced = HasShown && !Same(centre, Shown);
            HasShown = true;
            Shown = centre;
            ShownName = CleanName(name);
            return replaced;
        }

        /// <summary>The map was taken off the floor.</summary>
        public void MarkRemoved()
        {
            HasShown = false;
        }

        /// <summary>A load failed. Returns true when the selection went back to the shown map.</summary>
        public bool Revert()
        {
            if (!HasShown || Same(Selected, Shown)) return false;
            Selected = Shown;
            SelectedName = ShownName;
            return true;
        }

        public static bool Same(GeoPoint a, GeoPoint b)
        {
            return System.Math.Abs(a.Lat - b.Lat) < SameToleranceDeg && System.Math.Abs(a.Lng - b.Lng) < SameToleranceDeg;
        }

        public static bool IsValid(GeoPoint p)
        {
            return p.Lat >= -90.0 && p.Lat <= 90.0 && p.Lng >= -180.0 && p.Lng <= 180.0;
        }

        static string CleanName(string name)
        {
            return string.IsNullOrWhiteSpace(name) ? FallbackName : name.Trim();
        }
    }
}
