// Desktop transport for the verification harness. Not part of the Unity project.
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls.Harness
{
    public sealed class HttpClientTileFetcher : ITileFetcher, IDisposable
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

        public async Task<TileFetchResult> GetSceneTileAsync(int x, int y, CancellationToken ct)
        {
            if (ReuseDump && DumpDir != null)
            {
                string file = Path.Combine(DumpDir, "14_" + x + "_" + y + ".mst");
                if (File.Exists(file))
                {
                    Console.WriteLine("  scene 14/" + x + "/" + y + " read from this session's dump (no request)");
                    return new TileFetchResult(File.ReadAllBytes(file), 3600);
                }
            }
            Interlocked.Increment(ref LiveRequests);
            using (var request = new HttpRequestMessage(HttpMethod.Get, MapplsHttp.SceneTileUrl(x, y)))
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
                    Console.WriteLine("  GET scene 14/" + x + "/" + y + " -> HTTP " + (int)response.StatusCode + ", Cache-Control: " + cacheControl);
                    if (response.StatusCode == HttpStatusCode.NoContent) return new TileFetchResult(null, maxAge);
                    if (!response.IsSuccessStatusCode) throw MapplsHttp.StatusError((int)response.StatusCode);
                    byte[] body = MapplsHttp.GunzipIfNeeded(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
                    if (DumpDir != null) File.WriteAllBytes(Path.Combine(DumpDir, "14_" + x + "_" + y + ".mst"), body);
                    return new TileFetchResult(body, maxAge);
                }
            }
        }

        public void Dispose() { _http.Dispose(); }
    }
}
