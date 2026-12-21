// The single place that decides where the 3D surroundings come from.
using ArMap.Mappls;

namespace ArMap.App
{
    public static class SceneSourceFactory
    {
        /// <summary>Call once on the main thread and keep the result: the real source owns the tile cache.</summary>
        /// <param name="useFake">True for the built-in box scene (no network, no key). Editor aid.</param>
        public static ILocalSceneSource Create(bool useFake)
        {
            if (useFake) return new FakeSceneSource();
            return MapplsServices.CreateSceneSource();
        }
    }
}
