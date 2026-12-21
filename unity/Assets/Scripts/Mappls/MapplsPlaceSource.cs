// IPlaceSource over GET /v1/search/nearby. Pure .NET, no UnityEngine.
//
// One call is one request (the API has no next page: it answers the nearest `limit`, at most 50).
// Places are projected with TileMath.GeoToLocal, the projection of the scene meshes, so a place
// lands on its building in the LocalScene loaded for the same centre.
//
// Caching follows the terms exactly like SceneTileCache: an answer is held in memory for its
// Cache-Control max-age and never longer; an answer without one is not held at all (only callers
// already waiting for that same request share it). Nothing is written to disk.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls
{
    public sealed class MapplsPlaceSource : IPlaceSource
    {
        sealed class Entry
        {
            public Task<PlaceInfo[]> Task;
            // Set when the download completes. Two clocks: see Expired().
            public double ExpiresAt = double.PositiveInfinity;
            public double WallStoredAt, WallExpiresAt = double.PositiveInfinity;
            public double LastUsed;
        }

        const int Capacity = 8;
        // The API measures distance its own way and rounds it; ask slightly wider than the radius
        // and let the local-frame distance decide, so nothing just inside the circle is lost.
        const int RadiusPadM = 1;

        readonly IJsonFetcher _fetcher;
        readonly Func<double> _clockSeconds;
        readonly Func<double> _wallSeconds;
        readonly object _gate = new object();
        readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
        readonly List<string> _scratchKeys = new List<string>();
        int _requestCount;

        /// <param name="clockSeconds">Clock for tests. When null, a monotonic clock AND the wall clock
        /// are used and an answer is dropped as soon as either says its lifetime is over (a
        /// monotonic clock can stand still while the phone sleeps).</param>
        public MapplsPlaceSource(IJsonFetcher fetcher, Func<double> clockSeconds = null)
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

        public async Task<IReadOnlyList<PlaceInfo>> LoadNearbyAsync(GeoPoint centre, float radiusM, int maxCount, CancellationToken ct)
        {
            if (double.IsNaN(centre.Lat) || double.IsNaN(centre.Lng) ||
                Math.Abs(centre.Lat) > TileMath.MaxLatitude || Math.Abs(centre.Lng) > 180.0)
                throw new MapplsException("That location is not a valid position on the map.");
            if (!(radiusM > 0f) || float.IsInfinity(radiusM))
                throw new MapplsException("The place search radius must be a positive number of metres.");
            ct.ThrowIfCancellationRequested();
            if (maxCount <= 0) return new PlaceInfo[0];

            // The API accepts whole metres from 10 to 50,000. A smaller radius asks for 10 m and is
            // cut to size below; a larger one gets what the API's largest radius gives.
            int apiRadius = (int)Math.Min(PlacesHttp.MaxRadiusM, Math.Ceiling((double)radiusM) + RadiusPadM);
            if (apiRadius < PlacesHttp.MinRadiusM) apiRadius = PlacesHttp.MinRadiusM;
            int limit = Math.Min(maxCount, PlacesHttp.MaxLimit);
            string url = PlacesHttp.NearbyUrl(centre, apiRadius, limit);

            try
            {
                PlaceInfo[] all = await GetAsync(url, centre, ct).ConfigureAwait(false);

                // `all` is sorted nearest first and may be shared with other callers: copy what fits.
                var result = new List<PlaceInfo>(Math.Min(all.Length, maxCount));
                for (int i = 0; i < all.Length && result.Count < maxCount; i++)
                {
                    PlaceInfo p = all[i];
                    if (p.DistanceM > radiusM) break;
                    result.Add(new PlaceInfo
                    {
                        Id = p.Id, Name = p.Name, Category = p.Category, Address = p.Address, Hours = p.Hours,
                        Position = p.Position, X = p.X, Z = p.Z, DistanceM = p.DistanceM,
                    });
                }
                return result;
            }
            catch (MapplsException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                throw new MapplsException("Nearby places could not be loaded: " + e.Message, e);
            }
        }

        /// <summary>Drops everything whose cache lifetime has run out.</summary>
        public void Purge()
        {
            lock (_gate) DropExpired();
        }

        async Task<PlaceInfo[]> GetAsync(string url, GeoPoint centre, CancellationToken ct)
        {
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                Entry entry;
                lock (_gate)
                {
                    DropExpired();
                    if (!_entries.TryGetValue(url, out entry))
                    {
                        entry = new Entry();
                        _entries.Add(url, entry);
                        entry.Task = DownloadAsync(url, centre, entry, ct);
                    }
                    entry.LastUsed = _clockSeconds();
                }
                try
                {
                    return await entry.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && attempt < 2)
                {
                    // The download we were sharing was cancelled by its first caller, not by us: start over.
                }
            }
        }

        async Task<PlaceInfo[]> DownloadAsync(string url, GeoPoint centre, Entry entry, CancellationToken ct)
        {
            // Leave the lock (and the caller's thread) before doing any work.
            await Task.Yield();
            try
            {
                Interlocked.Increment(ref _requestCount);
                JsonFetchResult response = await _fetcher.GetJsonAsync(url, ct).ConfigureAwait(false);
                if (response.Status != 200) throw PlacesHttp.StatusError(response.Status);

                byte[] body = response.Body;
                PlaceInfo[] places = await Task.Run(() => Project(NearbyParser.Parse(MapplsHttp.GunzipIfNeeded(body)), centre), ct).ConfigureAwait(false);
                lock (_gate)
                {
                    if (response.MaxAgeSeconds > 0)
                    {
                        entry.ExpiresAt = _clockSeconds() + response.MaxAgeSeconds;
                        entry.WallStoredAt = _wallSeconds();
                        entry.WallExpiresAt = entry.WallStoredAt + response.MaxAgeSeconds;
                        EnforceCapacity();
                    }
                    else Remove(url, entry); // not cacheable: only callers already waiting get it
                }
                return places;
            }
            catch
            {
                lock (_gate) Remove(url, entry);
                throw;
            }
        }

        /// <summary>Sets X, Z and DistanceM in the local frame of <paramref name="centre"/> and sorts
        /// nearest first (the API's order is kept between places at the same distance).</summary>
        public static PlaceInfo[] Project(List<PlaceInfo> places, GeoPoint centre)
        {
            var keys = new double[places.Count];
            var order = new int[places.Count];
            for (int i = 0; i < places.Count; i++)
            {
                PlaceInfo p = places[i];
                TileMath.GeoToLocal(centre, p.Position, out double east, out double north);
                p.X = (float)east;
                p.Z = (float)north;
                double distance = Math.Sqrt(east * east + north * north);
                p.DistanceM = (float)distance;
                keys[i] = distance;
                order[i] = i;
            }
            // Insertion sort: at most 50 items, already nearly sorted, and it is stable.
            for (int i = 1; i < order.Length; i++)
            {
                int moving = order[i];
                int j = i - 1;
                while (j >= 0 && keys[order[j]] > keys[moving]) { order[j + 1] = order[j]; j--; }
                order[j + 1] = moving;
            }
            var sorted = new PlaceInfo[order.Length];
            for (int i = 0; i < order.Length; i++) sorted[i] = places[order[i]];
            return sorted;
        }

        void Remove(string key, Entry entry)
        {
            if (_entries.TryGetValue(key, out Entry current) && ReferenceEquals(current, entry)) _entries.Remove(key);
        }

        bool Expired(Entry entry, double now, double wall)
        {
            // Over by either clock, or the wall clock was set back to before the answer arrived.
            return now >= entry.ExpiresAt || wall >= entry.WallExpiresAt ||
                   (!double.IsPositiveInfinity(entry.WallExpiresAt) && wall < entry.WallStoredAt);
        }

        void DropExpired()
        {
            double now = _clockSeconds(), wall = _wallSeconds();
            _scratchKeys.Clear();
            foreach (KeyValuePair<string, Entry> pair in _entries)
                if (Expired(pair.Value, now, wall)) _scratchKeys.Add(pair.Key);
            for (int i = 0; i < _scratchKeys.Count; i++) _entries.Remove(_scratchKeys[i]);
        }

        void EnforceCapacity()
        {
            while (_entries.Count > Capacity)
            {
                string oldestKey = null;
                double oldest = double.MaxValue;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    // Only completed downloads can be evicted; in-flight ones have waiters.
                    if (double.IsPositiveInfinity(pair.Value.ExpiresAt)) continue;
                    if (pair.Value.LastUsed < oldest) { oldest = pair.Value.LastUsed; oldestKey = pair.Key; }
                }
                if (oldestKey == null) return;
                _entries.Remove(oldestKey);
            }
        }
    }
}
