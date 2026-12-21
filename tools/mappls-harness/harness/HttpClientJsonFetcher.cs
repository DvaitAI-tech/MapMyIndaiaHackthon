// Desktop transport for the JSON endpoints. Not part of the Unity project.
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls.Harness
{
    public sealed class HttpClientJsonFetcher : IJsonFetcher, IDisposable
    {
        readonly HttpClient _http;
        readonly string _key;
        readonly string _bundleId;
        public int LiveRequests;

        public HttpClientJsonFetcher(string key, string bundleId)
        {
            _key = key;
            _bundleId = bundleId;
            _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip })
            {
                Timeout = TimeSpan.FromSeconds(MapplsHttp.TimeoutSeconds),
            };
        }

        public async Task<JsonFetchResult> GetJsonAsync(string url, CancellationToken ct)
        {
            Interlocked.Increment(ref LiveRequests);
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.TryAddWithoutValidation(MapplsHttp.KeyHeader, _key);
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (!string.IsNullOrEmpty(_bundleId)) request.Headers.TryAddWithoutValidation(MapplsHttp.BundleIdHeader, _bundleId);
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException e)
                {
                    throw new MapplsException("Could not reach the Mappls place service (" + e.Message + ").", e);
                }
                using (response)
                {
                    string cacheControl = response.Headers.CacheControl != null ? response.Headers.CacheControl.ToString() : null;
                    // The URL holds no key (it travels in a header), so it is safe to print.
                    Console.WriteLine("  GET " + url.Substring(MapplsHttp.BaseUrl.Length) + " -> HTTP " + (int)response.StatusCode +
                                      ", Cache-Control: " + (cacheControl ?? "<none>"));
                    byte[] body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    return new JsonFetchResult((int)response.StatusCode, body, MapplsHttp.ParseMaxAge(cacheControl));
                }
            }
        }

        public void Dispose() { _http.Dispose(); }
    }
}
