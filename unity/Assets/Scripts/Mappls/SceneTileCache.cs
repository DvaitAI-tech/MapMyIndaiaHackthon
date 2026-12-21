// In-session, in-memory tile caches. Nothing is written to disk.
// A tile is held for exactly its Cache-Control max-age and is never requested again while held;
// concurrent requests for the same tile share one download. Pure .NET, no UnityEngine.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls
{
    /// <summary>The cache rules, for any parsed tile type. Thread-safe.</summary>
    public sealed class ExpiringTileCache<T> where T : class
    {
        /// <summary>What one download gives: the parsed tile (null = the server has nothing there)
        /// and how long it may be kept.</summary>
        public readonly struct Loaded
        {
            public readonly T Value;
            public readonly double MaxAgeSeconds;
            public Loaded(T value, double maxAgeSeconds) { Value = value; MaxAgeSeconds = maxAgeSeconds; }
        }

        public delegate Task<Loaded> Loader(int x, int y, CancellationToken ct);

        sealed class Entry
        {
            public Task<T> Task;
            public double ExpiresAt = double.PositiveInfinity; // set when the download completes
            public double LastUsed;
        }

        readonly Loader _loader;
        readonly Func<double> _clockSeconds;
        readonly int _capacity;
        readonly object _gate = new object();
        readonly Dictionary<long, Entry> _entries = new Dictionary<long, Entry>();
        readonly List<long> _scratchKeys = new List<long>();
        int _requestCount;

        /// <param name="clockSeconds">Monotonic clock, injectable for tests.</param>
        /// <param name="capacity">Most tiles held at once.</param>
        public ExpiringTileCache(Loader loader, Func<double> clockSeconds, int capacity)
        {
            _loader = loader ?? throw new ArgumentNullException(nameof(loader));
            if (clockSeconds == null)
            {
                Stopwatch watch = Stopwatch.StartNew();
                clockSeconds = () => watch.Elapsed.TotalSeconds;
            }
            _clockSeconds = clockSeconds;
            _capacity = Math.Max(1, capacity);
        }

        /// <summary>Downloads actually started (for tests and rate-limit accounting).</summary>
        public int RequestCount { get { return Volatile.Read(ref _requestCount); } }

        public async Task<T> GetAsync(int x, int y, CancellationToken ct)
        {
            long key = ((long)x << 32) | (uint)y;
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                Entry entry;
                lock (_gate)
                {
                    double now = _clockSeconds();
                    DropExpired(now);
                    if (!_entries.TryGetValue(key, out entry))
                    {
                        entry = new Entry();
                        _entries.Add(key, entry);
                        entry.Task = DownloadAsync(x, y, key, entry, ct);
                    }
                    entry.LastUsed = now;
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

        /// <summary>Drops everything whose cache lifetime has run out.</summary>
        public void Purge()
        {
            lock (_gate) DropExpired(_clockSeconds());
        }

        async Task<T> DownloadAsync(int x, int y, long key, Entry entry, CancellationToken ct)
        {
            // Leave the lock (and the caller's thread) before doing any work.
            await Task.Yield();
            try
            {
                Interlocked.Increment(ref _requestCount);
                Loaded loaded = await _loader(x, y, ct).ConfigureAwait(false);
                lock (_gate)
                {
                    if (loaded.MaxAgeSeconds > 0)
                    {
                        entry.ExpiresAt = _clockSeconds() + loaded.MaxAgeSeconds;
                        EnforceCapacity();
                    }
                    else Remove(key, entry); // not cacheable: only callers already waiting get it
                }
                return loaded.Value;
            }
            catch
            {
                lock (_gate) Remove(key, entry);
                throw;
            }
        }

        void Remove(long key, Entry entry)
        {
            if (_entries.TryGetValue(key, out Entry current) && ReferenceEquals(current, entry)) _entries.Remove(key);
        }

        void DropExpired(double now)
        {
            _scratchKeys.Clear();
            foreach (KeyValuePair<long, Entry> pair in _entries)
                if (now >= pair.Value.ExpiresAt) _scratchKeys.Add(pair.Key);
            for (int i = 0; i < _scratchKeys.Count; i++) _entries.Remove(_scratchKeys[i]);
        }

        void EnforceCapacity()
        {
            while (_entries.Count > _capacity)
            {
                long oldestKey = 0;
                double oldest = double.MaxValue;
                bool found = false;
                foreach (KeyValuePair<long, Entry> pair in _entries)
                {
                    // Only completed downloads can be evicted; in-flight ones have waiters.
                    if (double.IsPositiveInfinity(pair.Value.ExpiresAt)) continue;
                    if (pair.Value.LastUsed < oldest) { oldest = pair.Value.LastUsed; oldestKey = pair.Key; found = true; }
                }
                if (!found) return;
                _entries.Remove(oldestKey);
            }
        }
    }

    /// <summary>Zoom-14 scene tiles (MST1), parsed.</summary>
    public sealed class SceneTileCache
    {
        readonly ITileFetcher _fetcher;
        readonly bool _withFeatures;
        readonly ExpiringTileCache<SceneTile> _cache;

        /// <param name="clockSeconds">Monotonic clock, injectable for tests.</param>
        /// <param name="capacity">Most tiles held at once (a zoom-14 tile is about 4 MB decompressed).</param>
        /// <param name="withFeatures">Also parse the per-feature index ranges. Needed for
        /// LocalScene.Buildings and for road widths; without it both stay empty/unknown.</param>
        public SceneTileCache(ITileFetcher fetcher, Func<double> clockSeconds = null, int capacity = 6, bool withFeatures = false)
        {
            _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
            _withFeatures = withFeatures;
            _cache = new ExpiringTileCache<SceneTile>(LoadAsync, clockSeconds, capacity);
        }

        /// <summary>The transport, so a scene source can see what else it offers (road tiles).</summary>
        public ITileFetcher Fetcher { get { return _fetcher; } }

        /// <summary>Network requests actually sent (for tests and rate-limit accounting).</summary>
        public int RequestCount { get { return _cache.RequestCount; } }

        /// <summary>The parsed tile, or null when the server has no scene data there (204).</summary>
        public Task<SceneTile> GetAsync(int x, int y, CancellationToken ct) { return _cache.GetAsync(x, y, ct); }

        /// <summary>Drops everything whose cache lifetime has run out.</summary>
        public void Purge() { _cache.Purge(); }

        async Task<ExpiringTileCache<SceneTile>.Loaded> LoadAsync(int x, int y, CancellationToken ct)
        {
            TileFetchResult result = await _fetcher.GetSceneTileAsync(x, y, ct).ConfigureAwait(false);
            SceneTile tile = null;
            if (result.Body != null)
            {
                byte[] body = result.Body;
                bool withFeatures = _withFeatures;
                // The header is several hundred KB of JSON: parse it off the calling thread.
                tile = await Task.Run(() => Mst1Parser.Parse(MapplsHttp.GunzipIfNeeded(body), withFeatures), ct).ConfigureAwait(false);
            }
            return new ExpiringTileCache<SceneTile>.Loaded(tile, result.MaxAgeSeconds);
        }
    }

    /// <summary>Zoom-15 road tiles (the `road` layer of the base vector tileset), parsed.</summary>
    public sealed class RoadTileCache
    {
        readonly IBaseTileFetcher _fetcher;
        readonly ExpiringTileCache<RoadTile> _cache;

        /// <param name="capacity">A parsed road tile is a few tens of KB.</param>
        public RoadTileCache(IBaseTileFetcher fetcher, Func<double> clockSeconds = null, int capacity = 12)
        {
            _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
            _cache = new ExpiringTileCache<RoadTile>(LoadAsync, clockSeconds, capacity);
        }

        public int RequestCount { get { return _cache.RequestCount; } }

        /// <summary>The parsed tile, or null when the server has no data there (204).</summary>
        public Task<RoadTile> GetAsync(int x, int y, CancellationToken ct) { return _cache.GetAsync(x, y, ct); }

        async Task<ExpiringTileCache<RoadTile>.Loaded> LoadAsync(int x, int y, CancellationToken ct)
        {
            TileFetchResult result = await _fetcher.GetBaseTileAsync(RoadTile.Zoom, x, y, ct).ConfigureAwait(false);
            RoadTile tile = null;
            if (result.Body != null)
            {
                byte[] body = result.Body;
                tile = await Task.Run(() => VectorTileReader.ReadRoads(MapplsHttp.GunzipIfNeeded(body)), ct).ConfigureAwait(false);
            }
            return new ExpiringTileCache<RoadTile>.Loaded(tile, result.MaxAgeSeconds);
        }
    }
}
