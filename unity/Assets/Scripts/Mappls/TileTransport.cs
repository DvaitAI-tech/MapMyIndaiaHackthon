// Transport seam and the pieces every transport shares. Pure .NET, no UnityEngine.
using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls
{
    /// <summary>What a transport returns for one tile request.</summary>
    public readonly struct TileFetchResult
    {
        /// <summary>The decompressed tile, or null when the server answered 204 (no scene data there).</summary>
        public readonly byte[] Body;
        /// <summary>Cache-Control max-age in seconds; 0 when the response may not be kept.</summary>
        public readonly double MaxAgeSeconds;

        public TileFetchResult(byte[] body, double maxAgeSeconds)
        {
            Body = body;
            MaxAgeSeconds = maxAgeSeconds;
        }
    }

    /// <summary>Fetches one zoom-14 scene tile. Implementations: UnityTileFetcher (the app) and
    /// HttpClientTileFetcher (desktop harness). Failures are MapplsException with a message a
    /// user can read; cancellation is OperationCanceledException.</summary>
    public interface ITileFetcher
    {
        Task<TileFetchResult> GetSceneTileAsync(int x, int y, CancellationToken ct);
    }

    /// <summary>Fetches one tile of the `base` VECTOR tileset (road centre-lines). Optional: a
    /// transport that also implements this gives the scene its Roads; one that does not gives a
    /// scene with empty Roads. Same result and error rules as ITileFetcher.</summary>
    public interface IBaseTileFetcher
    {
        Task<TileFetchResult> GetBaseTileAsync(int zoom, int x, int y, CancellationToken ct);
    }

    public static class MapplsHttp
    {
        public const string BaseUrl = "https://api.mappls.world";
        public const string KeyHeader = "X-Mappls-Key";
        public const string BundleIdHeader = "X-Mappls-Bundle-Id";
        public const int TimeoutSeconds = 30;

        /// <summary>The key travels in a header, never in the URL, so URLs are safe to log.
        /// look=14 is required: without it the tile answers 204.</summary>
        public static string SceneTileUrl(int x, int y)
        {
            return BaseUrl + "/v1/tiles/scene/" + TileMath.SceneZoom + "/" +
                   x.ToString(CultureInfo.InvariantCulture) + "/" + y.ToString(CultureInfo.InvariantCulture) +
                   ".mst?look=" + TileMath.SceneZoom;
        }

        /// <summary>One tile of the documented `base` vector tileset (Mapbox Vector Tile, gzip).
        /// No key in the URL. Asked without the dataset version parameter of the TileJSON, the
        /// live API marks it cacheable for 60 s only; the cache honours whatever it says.</summary>
        public static string BaseTileUrl(int zoom, int x, int y)
        {
            return BaseUrl + "/v1/tiles/base/" + zoom.ToString(CultureInfo.InvariantCulture) + "/" +
                   x.ToString(CultureInfo.InvariantCulture) + "/" + y.ToString(CultureInfo.InvariantCulture) + ".mvt";
        }

        /// <summary>Seconds a response may be kept according to its Cache-Control header.
        /// Missing header, no-store, no-cache or private without max-age all give 0.</summary>
        public static double ParseMaxAge(string cacheControl)
        {
            if (string.IsNullOrEmpty(cacheControl)) return 0;
            double maxAge = 0;
            string[] parts = cacheControl.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Equals("no-store", StringComparison.OrdinalIgnoreCase) ||
                    part.Equals("no-cache", StringComparison.OrdinalIgnoreCase))
                    return 0;
                if (part.StartsWith("max-age=", StringComparison.OrdinalIgnoreCase) &&
                    double.TryParse(part.Substring(8).Trim('"', ' '), NumberStyles.Integer, CultureInfo.InvariantCulture, out double seconds) &&
                    seconds > 0)
                    maxAge = seconds;
            }
            return maxAge;
        }

        /// <summary>User-presentable error for a non-success HTTP status.</summary>
        public static MapplsException StatusError(long status)
        {
            switch (status)
            {
                case 401:
                case 403:
                    return new MapplsException("Mappls refused the map key (HTTP " + status + "). Check the publishable key and the app id it is restricted to.");
                case 404:
                    return new MapplsException("Mappls has no 3D map for this location (HTTP 404).");
                case 429:
                    return new MapplsException("Too many map requests (HTTP 429). Wait a minute and try again.");
                default:
                    if (status >= 500) return new MapplsException("The Mappls map service is having trouble (HTTP " + status + "). Try again shortly.");
                    return new MapplsException("The map request failed (HTTP " + status + ").");
            }
        }

        public static bool IsGzip(byte[] data)
        {
            return data != null && data.Length > 2 && data[0] == 0x1f && data[1] == 0x8b;
        }

        /// <summary>Tiles arrive with Content-Encoding: gzip. Transports that do not undo it themselves
        /// hand the body here; anything not gzip is returned untouched.</summary>
        public static byte[] GunzipIfNeeded(byte[] data)
        {
            if (!IsGzip(data)) return data;
            try
            {
                using (var input = new MemoryStream(data, false))
                using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream(data.Length * 4))
                {
                    gzip.CopyTo(output, 81920);
                    return output.ToArray();
                }
            }
            catch (InvalidDataException e)
            {
                throw new MapplsException("Map data arrived damaged (could not decompress). Try again.", e);
            }
        }
    }

    /// <summary>The app may only use a publishable key. Shared by the runtime and the editor installer.</summary>
    public static class MapplsKeyRules
    {
        public const string PublishablePrefix = "mpk_";
        public const string SecretPrefix = "msk_";

        /// <summary>Returns the trimmed key, or throws MapplsException. The message never contains the key.</summary>
        public static string RequirePublishable(string key)
        {
            key = key == null ? "" : key.Trim();
            if (key.Length == 0)
                throw new MapplsException("The Mappls map key is missing from this build.");
            if (key.StartsWith(SecretPrefix, StringComparison.Ordinal))
                throw new MapplsException("This build contains a Mappls SECRET key (msk_). The app only accepts a publishable mpk_ key.");
            if (!key.StartsWith(PublishablePrefix, StringComparison.Ordinal))
                throw new MapplsException("The Mappls map key in this build is not a publishable mpk_ key.");
            return key;
        }
    }
}
