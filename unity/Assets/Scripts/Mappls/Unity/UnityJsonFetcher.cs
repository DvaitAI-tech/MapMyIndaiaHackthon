// UnityWebRequest transport for the JSON endpoints (places). Same pattern as UnityTileFetcher.
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace ArMap.Mappls
{
    public sealed class UnityJsonFetcher : IJsonFetcher
    {
        readonly string _key;
        readonly string _bundleId;
        readonly SynchronizationContext _mainContext;
        readonly int _mainThreadId;

        /// <summary>Must be constructed on Unity's main thread. Requests may then be started from any
        /// thread; they are marshalled to the main thread, where UnityWebRequest has to live.</summary>
        public UnityJsonFetcher(string publishableKey, string bundleId)
        {
            _key = MapplsKeyRules.RequirePublishable(publishableKey);
            _bundleId = bundleId;
            _mainContext = SynchronizationContext.Current;
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        public Task<JsonFetchResult> GetJsonAsync(string url, CancellationToken ct)
        {
            var completion = new TaskCompletionSource<JsonFetchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Thread.CurrentThread.ManagedThreadId == _mainThreadId || _mainContext == null)
                Send(url, ct, completion);
            else
                _mainContext.Post(_ => Send(url, ct, completion), null);
            return completion.Task;
        }

        // Main thread only.
        void Send(string url, CancellationToken ct, TaskCompletionSource<JsonFetchResult> completion)
        {
            if (ct.IsCancellationRequested) { completion.TrySetCanceled(ct); return; }

            UnityWebRequest request = null;
            try
            {
                // The key goes in a header, never in the URL.
                request = UnityWebRequest.Get(url);
                request.timeout = MapplsHttp.TimeoutSeconds;
                request.SetRequestHeader(MapplsHttp.KeyHeader, _key);
                request.SetRequestHeader("Accept", "application/json");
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
                completion.TrySetException(e as MapplsException ?? new MapplsException("The place request could not be started.", e));
            }
        }

        static void Finish(UnityWebRequest request, CancellationToken ct, TaskCompletionSource<JsonFetchResult> completion)
        {
            try
            {
                if (ct.IsCancellationRequested) { completion.TrySetCanceled(ct); return; }

                long status = request.responseCode;
                if (request.result == UnityWebRequest.Result.ConnectionError || status == 0)
                {
                    // request.error is a short transport message ("Cannot resolve destination host"); it holds no key.
                    completion.TrySetException(new MapplsException("Could not reach the Mappls place service (" + request.error + "). Check the internet connection."));
                    return;
                }
                // Any HTTP status is a result: the caller words the error for its endpoint.
                byte[] body = request.downloadHandler != null ? request.downloadHandler.data : null;
                completion.TrySetResult(new JsonFetchResult(status, body, MapplsHttp.ParseMaxAge(request.GetResponseHeader("Cache-Control"))));
            }
            catch (Exception e)
            {
                completion.TrySetException(e as MapplsException ?? new MapplsException("The place request failed unexpectedly.", e));
            }
        }
    }
}
