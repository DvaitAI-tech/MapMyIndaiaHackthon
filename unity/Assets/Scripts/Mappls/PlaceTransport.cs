// Transport seam for the JSON endpoints (places). Pure .NET, no UnityEngine.
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls
{
    /// <summary>What a transport returns for one JSON request that reached the server.</summary>
    public readonly struct JsonFetchResult
    {
        /// <summary>HTTP status. The caller decides what a non-200 means for its endpoint.</summary>
        public readonly long Status;
        /// <summary>The response body (UTF-8 JSON, possibly still gzip), or null when there was none.</summary>
        public readonly byte[] Body;
        /// <summary>Cache-Control max-age in seconds; 0 when the response may not be kept.</summary>
        public readonly double MaxAgeSeconds;

        public JsonFetchResult(long status, byte[] body, double maxAgeSeconds)
        {
            Status = status;
            Body = body;
            MaxAgeSeconds = maxAgeSeconds;
        }
    }

    /// <summary>GETs one JSON document from the Mappls API with the key and bundle id headers.
    /// Implementations: UnityJsonFetcher (the app) and HttpClientJsonFetcher (desktop harness).
    /// Any HTTP status is a result; only a request that never got an answer is a MapplsException.
    /// Cancellation is OperationCanceledException.</summary>
    public interface IJsonFetcher
    {
        Task<JsonFetchResult> GetJsonAsync(string url, CancellationToken ct);
    }

    public static class PlacesHttp
    {
        // Verified against the live API on 2026-12-10 (HTTP 400 outside these ranges).
        public const int MinRadiusM = 10;
        public const int MaxRadiusM = 50000;
        /// <summary>The most places one nearby call returns. There is no next page.</summary>
        public const int MaxLimit = 50;

        /// <summary>The key travels in a header, never in the URL, so URLs are safe to log.
        /// The API takes whole metres for the radius.</summary>
        public static string NearbyUrl(GeoPoint centre, int radiusM, int limit)
        {
            if (radiusM < MinRadiusM) radiusM = MinRadiusM;
            if (radiusM > MaxRadiusM) radiusM = MaxRadiusM;
            if (limit < 1) limit = 1;
            if (limit > MaxLimit) limit = MaxLimit;
            return MapplsHttp.BaseUrl + "/v1/search/nearby?near=" +
                   centre.Lat.ToString("0.#######", CultureInfo.InvariantCulture) + "%2C" +
                   centre.Lng.ToString("0.#######", CultureInfo.InvariantCulture) +
                   "&radius=" + radiusM.ToString(CultureInfo.InvariantCulture) +
                   "&limit=" + limit.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>User-presentable error for a non-200 answer of a places endpoint.</summary>
        public static MapplsException StatusError(long status)
        {
            switch (status)
            {
                case 400:
                    return new MapplsException("Mappls did not accept the place search (HTTP 400).");
                case 404:
                    return new MapplsException("Mappls has no place information for this (HTTP 404).");
                case 429:
                    return new MapplsException("Too many place requests (HTTP 429). Wait a minute and try again.");
                default:
                    if (status >= 200 && status < 300)
                        return new MapplsException("Mappls sent no place information (HTTP " + status + ").");
                    return MapplsHttp.StatusError(status);
            }
        }
    }
}
