// The single place that decides where place information comes from.
using ArMap.Mappls;

namespace ArMap.App
{
    public static class PlaceSourceFactory
    {
        /// <summary>Call once on the main thread and keep the result.</summary>
        /// <param name="useFake">True for the built-in places that sit on the fake box scene (no network, no key).</param>
        public static IPlaceSource Create(bool useFake)
        {
            if (useFake) return new FakePlaceSource();
            return MapplsServices.CreatePlaceSource();
        }
    }
}
