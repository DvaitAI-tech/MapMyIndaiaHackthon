// IPlaceSearch over GET /v1/search/text. Pure .NET, no UnityEngine.
//
// One call is one request, and nothing is sent for text shorter than MinQueryLength.
// Caching follows the terms like MapplsPlaceSource: an answer is held in memory for its
// Cache-Control max-age and never longer; an answer without one is not held at all.
// Nothing is written to disk. The typed text never appears in an error message or a log.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls
{
    public sealed class MapplsPlaceSearch : IPlaceSearch
    {
        /// <summary>Shorter text (after trimming) gives an empty list without a request.</summary>
        public const int MinQueryLength = 2;

        sealed class Entry
        {
            public PlaceMatch[] Matches;
            public double ExpiresAt, WallStoredAt, WallExpiresAt, LastUsed;
        }

        const int Capacity = 8;

        readonly IJsonFetcher _fetcher;
        readonly Func<double> _clockSeconds;
        readonly Func<double> _wallSeconds;
        readonly object _gate = new object();
        readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
        readonly List<string> _scratchKeys = new List<string>();
        int _requestCount;

        /// <param name="clockSeconds">Clock for tests. When null, a monotonic clock AND the wall clock
        /// are used and an answer is dropped as soon as either says its lifetime is over.</param>
        public MapplsPlaceSearch(IJsonFetcher fetcher, Func<double> clockSeconds = null)
        {
            _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
            if (clockSeconds == null)
            {
                Stopwatch watch = Stopwatch.StartNew();
                _clockSeconds = () => watch.Elapsed.TotalSeconds;
                _wallSeconds = () => DateTime.UtcNow.Ticks / (double)TimeSpan.TicksPerSecond;
            }
            else
            {
                _clockSeconds = clockSeconds;
                _wallSeconds = clockSeconds;
            }
        }

        /// <summary>Network requests actually sent (for tests and rate-limit accounting).</summary>
        public int RequestCount { get { return Volatile.Read(ref _requestCount); } }

        public async Task<IReadOnlyList<PlaceMatch>> SearchAsync(string query, GeoPoint near, int maxCount, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            query = PlacesHttp.TidyQuery(query);
            if (query.Length < MinQueryLength || maxCount <= 0) return new PlaceMatch[0];

            // A bias point that is not a position is left out rather than refused: the search
            // itself does not need one.
            bool hasNear = !double.IsNaN(near.Lat) && !double.IsNaN(near.Lng) &&
                           Math.Abs(near.Lat) <= 90.0 && Math.Abs(near.Lng) <= 180.0;
            int limit = Math.Min(maxCount, PlacesHttp.MaxLimit);
            string url = PlacesHttp.TextSearchUrl(query, hasNear ? near : (GeoPoint?)null, limit);

            try
            {
                PlaceMatch[] all = Held(url);
                if (all == null)
                {
                    Interlocked.Increment(ref _requestCount);
                    JsonFetchResult response = await _fetcher.GetJsonAsync(url, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (response.Status != 200) throw PlacesHttp.SearchStatusError(response.Status);

                    byte[] body = response.Body;
                    all = await Task.Run(() => PlaceSearchParser.Parse(MapplsHttp.GunzipIfNeeded(body)).ToArray(), ct).ConfigureAwait(false);
                    if (response.MaxAgeSeconds > 0) Hold(url, all, response.MaxAgeSeconds);
                }

                // `all` may be held for later callers: hand out copies.
                var result = new List<PlaceMatch>(Math.Min(all.Length, maxCount));
                for (int i = 0; i < all.Length && result.Count < maxCount; i++)
                {
                    PlaceMatch m = all[i];
                    result.Add(new PlaceMatch { Id = m.Id, Name = m.Name, Address = m.Address, Position = m.Position });
                }
                return result;
            }
            catch (MapplsException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                // The inner exception keeps the detail; the message stays free of URLs and typed text.
                throw new MapplsException("The search could not be completed. Try again.", e);
            }
        }

        PlaceMatch[] Held(string url)
        {
            lock (_gate)
            {
                DropExpired();
                if (!_entries.TryGetValue(url, out Entry entry)) return null;
                entry.LastUsed = _clockSeconds();
                return entry.Matches;
            }
        }

        void Hold(string url, PlaceMatch[] matches, double maxAgeSeconds)
        {
            lock (_gate)
            {
                double now = _clockSeconds(), wall = _wallSeconds();
                _entries[url] = new Entry
                {
                    Matches = matches, LastUsed = now, ExpiresAt = now + maxAgeSeconds,
                    WallStoredAt = wall, WallExpiresAt = wall + maxAgeSeconds,
                };
                while (_entries.Count > Capacity)
                {
                    string oldestKey = null;
                    double oldest = double.MaxValue;
                    foreach (KeyValuePair<string, Entry> pair in _entries)
                        if (pair.Value.LastUsed < oldest && pair.Key != url) { oldest = pair.Value.LastUsed; oldestKey = pair.Key; }
                    if (oldestKey == null) break;
                    _entries.Remove(oldestKey);
                }
            }
        }

        void DropExpired()
        {
            double now = _clockSeconds(), wall = _wallSeconds();
            _scratchKeys.Clear();
            foreach (KeyValuePair<string, Entry> pair in _entries)
            {
                Entry e = pair.Value;
                // Over by either clock, or the wall clock was set back to before the answer arrived.
                if (now >= e.ExpiresAt || wall >= e.WallExpiresAt || wall < e.WallStoredAt) _scratchKeys.Add(pair.Key);
            }
            for (int i = 0; i < _scratchKeys.Count; i++) _entries.Remove(_scratchKeys[i]);
        }
    }
}
