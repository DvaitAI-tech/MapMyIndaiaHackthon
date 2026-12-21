// Desktop transport for the verification harness. Not part of the Unity project.
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls.Harness
{
    public sealed class HttpClientTileFetcher : ITileFetcher, IBaseTileFetcher, IDisposable
    {
        readonly HttpClient _http;
        readonly string _key;
        readonly string _bundleId;
        /// <summary>When set, every decompressed tile is also written here as z_x_y.mst so the Python
        /// ground-truth script can read the very same bytes. Delete the directory after the run.</summary>
        public string DumpDir;
        /// <summary>Read a tile already dumped in this session instead of requesting it again.</summary>
        public bool ReuseDump;
        public int LiveRequests;

        public HttpClientTileFetcher(string key, string bundleId)
        {
            _key = key;
            _bundleId = bundleId;
            _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip })
            {
                Timeout = TimeSpan.FromSeconds(MapplsHttp.TimeoutSeconds * 2),
            };
        }

        /// <summary>Set to make every road tile request fail, to show that the scene still loads.</summary>
        public bool FailRoads;

        public Task<TileFetchResult> GetSceneTileAsync(int x, int y, CancellationToken ct)
        {
            return Get(MapplsHttp.SceneTileUrl(x, y), "scene 14/" + x + "/" + y, "14_" + x + "_" + y + ".mst", ct);
        }

        public Task<TileFetchResult> GetBaseTileAsync(int zoom, int x, int y, CancellationToken ct)
        {
            if (FailRoads) throw new MapplsException("road tiles switched off for this run (--fail-roads)");
            return Get(MapplsHttp.BaseTileUrl(zoom, x, y), "base " + zoom + "/" + x + "/" + y, zoom + "_" + x + "_" + y + ".mvt", ct);
        }

        async Task<TileFetchResult> Get(string url, string what, string dumpName, CancellationToken ct)
        {
            if (ReuseDump && DumpDir != null)
            {
                string file = Path.Combine(DumpDir, dumpName);
                if (File.Exists(file))
                {
                    Console.WriteLine("  " + what + " read from this session's dump (no request)");
                    return new TileFetchResult(File.ReadAllBytes(file), 3600);
                }
            }
            Interlocked.Increment(ref LiveRequests);
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.TryAddWithoutValidation(MapplsHttp.KeyHeader, _key);
                if (!string.IsNullOrEmpty(_bundleId)) request.Headers.TryAddWithoutValidation(MapplsHttp.BundleIdHeader, _bundleId);
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException e)
                {
                    throw new MapplsException("Could not reach the Mappls map service (" + e.Message + ").", e);
                }
                using (response)
                {
                    string cacheControl = response.Headers.CacheControl != null ? response.Headers.CacheControl.ToString() : null;
                    double maxAge = MapplsHttp.ParseMaxAge(cacheControl);
                    Console.WriteLine("  GET " + what + " -> HTTP " + (int)response.StatusCode + ", Cache-Control: " + cacheControl);
                    if (response.StatusCode == HttpStatusCode.NoContent) return new TileFetchResult(null, maxAge);
                    if (!response.IsSuccessStatusCode) throw MapplsHttp.StatusError((int)response.StatusCode);
                    byte[] body = MapplsHttp.GunzipIfNeeded(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
                    if (DumpDir != null) File.WriteAllBytes(Path.Combine(DumpDir, dumpName), body);
                    return new TileFetchResult(body, maxAge);
                }
            }
        }

        public void Dispose() { _http.Dispose(); }
    }
}
