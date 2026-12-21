// The single entry point the AR side calls.
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ArMap.Mappls
{
    public static class MapplsServices
    {
        /// <summary>Call once on the main thread and keep the result: the tile cache lives in the
        /// returned object. Never throws; a missing or wrong key surfaces as a MapplsException from
        /// LoadAsync, where the UI already handles errors.</summary>
        public static ILocalSceneSource CreateSceneSource()
        {
            ITileFetcher fetcher;
            try
            {
                fetcher = new UnityTileFetcher(MapplsKeyStore.LoadPublishableKey(), Application.identifier);
            }
            catch (MapplsException e)
            {
                fetcher = new FailingTileFetcher(e);
            }
            return new MapplsSceneSource(fetcher);
        }

        /// <summary>Call once on the main thread and keep the result. Never throws; problems
        /// surface as a MapplsException from LoadNearbyAsync.</summary>
        public static IPlaceSource CreatePlaceSource()
        {
            IJsonFetcher fetcher;
            try
            {
                fetcher = new UnityJsonFetcher(MapplsKeyStore.LoadPublishableKey(), Application.identifier);
            }
            catch (MapplsException e)
            {
                fetcher = new FailingJsonFetcher(e);
            }
            return new MapplsPlaceSource(fetcher);
        }

        /// <summary>Typed place search. Call once on the main thread and keep the result. Never
        /// throws; problems surface as a MapplsException from SearchAsync.</summary>
        public static IPlaceSearch CreatePlaceSearch()
        {
            IJsonFetcher fetcher;
            try
            {
                fetcher = new UnityJsonFetcher(MapplsKeyStore.LoadPublishableKey(), Application.identifier);
            }
            catch (MapplsException e)
            {
                fetcher = new FailingJsonFetcher(e);
            }
            return new MapplsPlaceSearch(fetcher);
        }

        sealed class FailingJsonFetcher : IJsonFetcher
        {
            readonly MapplsException _error;
            public FailingJsonFetcher(MapplsException error) { _error = error; }

            public Task<JsonFetchResult> GetJsonAsync(string url, CancellationToken ct)
            {
                return Task.FromException<JsonFetchResult>(new MapplsException(_error.Message, _error));
            }
        }

        sealed class FailingTileFetcher : ITileFetcher
        {
            readonly MapplsException _error;
            public FailingTileFetcher(MapplsException error) { _error = error; }

            public Task<TileFetchResult> GetSceneTileAsync(int x, int y, CancellationToken ct)
            {
                // A fresh exception per call so stack traces do not pile up on a shared instance.
                return Task.FromException<TileFetchResult>(new MapplsException(_error.Message, _error));
            }
        }
    }
}
