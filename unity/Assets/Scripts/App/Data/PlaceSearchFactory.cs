// The single place that decides where typed place searches are answered.
using ArMap.Mappls;

namespace ArMap.App
{
    public static class PlaceSearchFactory
    {
        /// <summary>Call once on the main thread and keep the result.</summary>
        /// <param name="useFake">True for a built-in list of Delhi places (no network, no key).</param>
        public static IPlaceSearch Create(bool useFake)
        {
            if (useFake) return new FakePlaceSearch();
            return MapplsServices.CreatePlaceSearch();
        }
    }
}
