// UnityWebRequest transport for the app. This file and its two siblings in Unity/ are the only
// files of the data layer that reference UnityEngine (none references AR Foundation).
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace ArMap.Mappls
{
    public sealed class UnityTileFetcher : ITileFetcher, IBaseTileFetcher
    {
        readonly string _key;
        readonly string _bundleId;
        readonly SynchronizationContext _mainContext;
        readonly int _mainThreadId;

        /// <summary>Must be constructed on Unity's main thread. Requests may then be started from any
        /// thread; they are marshalled to the main thread, where UnityWebRequest has to live.</summary>
        public UnityTileFetcher(string publishableKey, string bundleId)
        {
            _key = MapplsKeyRules.RequirePublishable(publishableKey);
            _bundleId = bundleId;
            _mainContext = SynchronizationContext.Current;
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        public Task<TileFetchResult> GetSceneTileAsync(int x, int y, CancellationToken ct)
        {
            return Get(MapplsHttp.SceneTileUrl(x, y), ct);
        }

        /// <summary>Road centre-lines: one tile of the base vector tileset. Same key and bundle id
        /// headers, same Cache-Control handling as scene tiles.</summary>
        public Task<TileFetchResult> GetBaseTileAsync(int zoom, int x, int y, CancellationToken ct)
        {
            return Get(MapplsHttp.BaseTileUrl(zoom, x, y), ct);
        }

        Task<TileFetchResult> Get(string url, CancellationToken ct)
        {
            var completion = new TaskCompletionSource<TileFetchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Thread.CurrentThread.ManagedThreadId == _mainThreadId || _mainContext == null)
                Send(url, ct, completion);
            else
                _mainContext.Post(_ => Send(url, ct, completion), null);
            return completion.Task;
        }

        // Main thread only.
        void Send(string url, CancellationToken ct, TaskCompletionSource<TileFetchResult> completion)
        {
            if (ct.IsCancellationRequested) { completion.TrySetCanceled(ct); return; }

            UnityWebRequest request = null;
            try
            {
                // The key goes in a header, never in the URL. Accept-Encoding is left to the platform,
                // which asks for gzip and undoes it; GunzipIfNeeded in the cache covers one that does not.
                request = UnityWebRequest.Get(url);
                request.timeout = MapplsHttp.TimeoutSeconds;
                request.SetRequestHeader(MapplsHttp.KeyHeader, _key);
                if (!string.IsNullOrEmpty(_bundleId)) request.SetRequestHeader(MapplsHttp.BundleIdHeader, _bundleId);

                UnityWebRequest sent = request;
                bool finished = false;
                CancellationTokenRegistration registration = default;
                UnityWebRequestAsyncOperation operation = sent.SendWebRequest();
                operation.completed += _ =>
                {
                    finished = true;
                    registration.Dispose();
                    try { Finish(sent, ct, completion); }
                    finally { sent.Dispose(); }
                };
                if (!finished && ct.CanBeCanceled)
                {
                    // Abort has to happen on the main thread and never after Dispose.
                    registration = ct.Register(() =>
                    {
                        if (_mainContext != null) _mainContext.Post(_ => { if (!finished) sent.Abort(); }, null);
                    });
                }
            }
            catch (Exception e)
            {
                if (request != null) request.Dispose();
                completion.TrySetException(e as MapplsException ?? new MapplsException("The map request could not be started.", e));
            }
        }

        static void Finish(UnityWebRequest request, CancellationToken ct, TaskCompletionSource<TileFetchResult> completion)
        {
            try
            {
                if (ct.IsCancellationRequested) { completion.TrySetCanceled(ct); return; }

                long status = request.responseCode;
                if (request.result == UnityWebRequest.Result.ConnectionError || status == 0)
                {
                    // request.error is a short transport message ("Cannot resolve destination host"); it holds no key.
                    completion.TrySetException(new MapplsException("Could not reach the Mappls map service (" + request.error + "). Check the internet connection."));
                    return;
                }
                if (status == 204)
                {
                    completion.TrySetResult(new TileFetchResult(null, MapplsHttp.ParseMaxAge(request.GetResponseHeader("Cache-Control"))));
                    return;
                }
                if (status < 200 || status >= 300 || request.result != UnityWebRequest.Result.Success)
                {
                    completion.TrySetException(MapplsHttp.StatusError(status));
                    return;
                }

                byte[] body = request.downloadHandler != null ? request.downloadHandler.data : null;
                if (body == null || body.Length == 0)
                {
                    completion.TrySetException(new MapplsException("The Mappls map service sent an empty tile."));
                    return;
                }
                completion.TrySetResult(new TileFetchResult(body, MapplsHttp.ParseMaxAge(request.GetResponseHeader("Cache-Control"))));
            }
            catch (Exception e)
            {
                completion.TrySetException(e as MapplsException ?? new MapplsException("The map request failed unexpectedly.", e));
            }
        }
    }
}
