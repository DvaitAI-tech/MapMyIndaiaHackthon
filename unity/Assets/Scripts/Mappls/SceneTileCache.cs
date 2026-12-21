// In-session, in-memory tile cache. Nothing is written to disk.
// A tile is held for exactly its Cache-Control max-age and is never requested again while held;
// concurrent requests for the same tile share one download. Pure .NET, no UnityEngine.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls
{
    public sealed class SceneTileCache
    {
        sealed class Entry
        {
            public Task<SceneTile> Task;
            public double ExpiresAt = double.PositiveInfinity; // set when the download completes
            public double LastUsed;
        }

        readonly ITileFetcher _fetcher;
        readonly Func<double> _clockSeconds;
        readonly int _capacity;
        readonly bool _withFeatures;
        readonly object _gate = new object();
        readonly Dictionary<long, Entry> _entries = new Dictionary<long, Entry>();
        readonly List<long> _scratchKeys = new List<long>();
        int _requestCount;

        /// <param name="clockSeconds">Monotonic clock, injectable for tests.</param>
        /// <param name="capacity">Most tiles held at once (a zoom-14 tile is about 4 MB decompressed).</param>
        /// <param name="withFeatures">Also parse per-building feature ranges (verification tools only).</param>
        public SceneTileCache(ITileFetcher fetcher, Func<double> clockSeconds = null, int capacity = 6, bool withFeatures = false)
        {
            _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
            if (clockSeconds == null)
            {
                Stopwatch watch = Stopwatch.StartNew();
                clockSeconds = () => watch.Elapsed.TotalSeconds;
            }
            _clockSeconds = clockSeconds;
            _capacity = Math.Max(1, capacity);
            _withFeatures = withFeatures;
        }

        /// <summary>Network requests actually sent (for tests and rate-limit accounting).</summary>
        public int RequestCount { get { return Volatile.Read(ref _requestCount); } }

        /// <summary>The parsed tile, or null when the server has no scene data there (204).</summary>
        public async Task<SceneTile> GetAsync(int x, int y, CancellationToken ct)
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

        async Task<SceneTile> DownloadAsync(int x, int y, long key, Entry entry, CancellationToken ct)
        {
            // Leave the lock (and the caller's thread) before doing any work.
            await Task.Yield();
            try
            {
                Interlocked.Increment(ref _requestCount);
                TileFetchResult result = await _fetcher.GetSceneTileAsync(x, y, ct).ConfigureAwait(false);
                SceneTile tile = null;
                if (result.Body != null)
                {
                    byte[] body = result.Body;
                    bool withFeatures = _withFeatures;
                    // The header is several hundred KB of JSON: parse it off the calling thread.
                    tile = await Task.Run(() => Mst1Parser.Parse(MapplsHttp.GunzipIfNeeded(body), withFeatures), ct).ConfigureAwait(false);
                }
                lock (_gate)
                {
                    if (result.MaxAgeSeconds > 0)
                    {
                        entry.ExpiresAt = _clockSeconds() + result.MaxAgeSeconds;
                        EnforceCapacity();
                    }
                    else Remove(key, entry); // not cacheable: only callers already waiting get it
                }
                return tile;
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
}
