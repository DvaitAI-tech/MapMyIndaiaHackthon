// ILocalSceneSource over scene tiles: works out which tiles the circle touches, gets them through
// the cache, and decodes/crops/merges on a worker thread. Pure .NET, no UnityEngine.
//
// Roads are a second, optional source (zoom-15 base vector tiles, requested alongside the scene
// tiles). Nothing about them can fail a load: on any road problem the scene comes back with
// empty Roads and LastRoadsProblem says why.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls
{
    public sealed class MapplsSceneSource : ILocalSceneSource
    {
        /// <summary>Largest radius served. Radius plus overhang margin stays below half a tile width
        /// (up to about 61 degrees latitude), so the circle touches at most 2x2 tiles and one load
        /// is at most four requests (no bulk download).</summary>
        public const float MaxRadiusM = 500f;

        /// <summary>Roads, areas and water are clipped at the tile edge, but a building is stored whole
        /// in ONE tile and hangs over the edge into its neighbour (up to 79 m measured on the four
        /// tiles around Okhla). A neighbour tile is therefore requested when the centre is closer
        /// than radius + this margin to the shared edge, not just closer than the radius; otherwise
        /// parts of buildings near the user would be missing.</summary>
        public const float DefaultOverhangMarginM = 80f;

        // The neighbour decision uses the computed tile width, inflated by this much, so a tile is
        // requested slightly too early rather than missed. The header's extentM must agree within it.
        const double ExtentTolerance = 0.01;

        /// <summary>Most road tiles one load may request. A circle of MaxRadiusM touches at most
        /// 2x2 zoom-15 tiles up to about 35 degrees latitude and 3x3 up to about 60; beyond that the
        /// scene simply has no roads.</summary>
        public const int MaxRoadTiles = 9;

        readonly SceneTileCache _cache;
        readonly RoadTileCache _roads;
        readonly float _overhangMarginM;
        volatile string _lastRoadsProblem;

        /// <summary>Tiles are parsed with their per-feature data (LocalScene.Buildings needs it).
        /// Roads are served when the transport also implements IBaseTileFetcher.</summary>
        public MapplsSceneSource(ITileFetcher fetcher) : this(new SceneTileCache(fetcher, null, 6, true)) { }

        /// <param name="overhangMarginM">See DefaultOverhangMarginM. 0 gives the plain "closer than the
        /// radius to an edge" rule.</param>
        /// <param name="roads">Where road tiles come from. Null: taken from the scene cache's
        /// transport when that implements IBaseTileFetcher, otherwise LocalScene.Roads stays empty.</param>
        public MapplsSceneSource(SceneTileCache cache, float overhangMarginM = DefaultOverhangMarginM, RoadTileCache roads = null)
        {
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _overhangMarginM = Math.Max(0f, overhangMarginM);
            if (roads == null && cache.Fetcher is IBaseTileFetcher baseFetcher) roads = new RoadTileCache(baseFetcher);
            _roads = roads;
        }

        public SceneTileCache Cache { get { return _cache; } }

        /// <summary>Null when this source has no road transport.</summary>
        public RoadTileCache RoadCache { get { return _roads; } }

        /// <summary>Why the most recent load returned no roads although roads are served, or null.
        /// Diagnostics only; never contains a key.</summary>
        public string LastRoadsProblem { get { return _lastRoadsProblem; } }

        public async Task<LocalScene> LoadAsync(GeoPoint centre, float radiusM, CancellationToken ct)
        {
            if (double.IsNaN(centre.Lat) || double.IsNaN(centre.Lng) ||
                Math.Abs(centre.Lat) > TileMath.MaxLatitude || Math.Abs(centre.Lng) > 180.0)
                throw new MapplsException("That location is not a valid position on the map.");
            if (!(radiusM > 0f) || radiusM > MaxRadiusM)
                throw new MapplsException("The map radius must be between 0 and " + MaxRadiusM + " m.");

            try
            {
                const int zoom = TileMath.SceneZoom;
                int tilesPerAxis = 1 << zoom;
                TileMath.TileFraction(centre.Lat, centre.Lng, zoom, out double fx, out double fy);
                int tx = (int)Math.Floor(fx), ty = (int)Math.Floor(fy);
                if (tx >= tilesPerAxis) tx = tilesPerAxis - 1;
                if (ty >= tilesPerAxis) ty = tilesPerAxis - 1;

                // Which of the 3x3 tiles around the centre does the circle reach? Work in tile units.
                double expectedExtent = TileMath.ApproxTileExtentM(centre.Lat, zoom);
                double reach = (radiusM + _overhangMarginM) / expectedExtent * (1.0 + ExtentTolerance);
                var tileX = new int[4];
                var tileY = new int[4];
                var tasks = new Task<SceneTile>[4];
                int count = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = tx + dx, ny = ty + dy;
                        if (ny < 0 || ny >= tilesPerAxis) continue; // off the top or bottom of the world
                        // Distance from the centre to the nearest point of that tile's square.
                        double gapX = dx < 0 ? fx - tx : dx > 0 ? (tx + 1) - fx : 0.0;
                        double gapY = dy < 0 ? fy - ty : dy > 0 ? (ty + 1) - fy : 0.0;
                        if (gapX * gapX + gapY * gapY > reach * reach) continue;
                        if (count == 4) throw new MapplsException("The map radius is too large for this location.");
                        tileX[count] = nx; // unwrapped: used for the frame offset
                        tileY[count] = ny;
                        int wrappedX = ((nx % tilesPerAxis) + tilesPerAxis) % tilesPerAxis; // across the antimeridian
                        tasks[count] = _cache.GetAsync(wrappedX, ny, ct);
                        count++;
                    }
                }

                // Road tiles travel at the same time as the scene tiles, so they add no waiting.
                string roadsProblem = null;
                int roadCount = 0;
                int[] roadX = null, roadY = null;
                Task<RoadTile>[] roadTasks = null;
                if (_roads != null)
                {
                    try
                    {
                        roadCount = StartRoadTiles(fx, fy, radiusM, expectedExtent, ct, out roadX, out roadY, out roadTasks);
                        if (roadCount < 0) { roadCount = 0; roadTasks = null; roadsProblem = "the area covers too many road tiles at this latitude"; }
                    }
                    catch (Exception e) when (!(e is OperationCanceledException))
                    {
                        roadCount = 0;
                        roadTasks = null;
                        roadsProblem = e.Message;
                    }
                }

                var tiles = new SceneTile[count];
                for (int i = 0; i < count; i++) tiles[i] = await tasks[i].ConfigureAwait(false);

                RoadTile[] roadTiles = null;
                if (roadTasks != null)
                {
                    try
                    {
                        roadTiles = new RoadTile[roadCount];
                        for (int i = 0; i < roadCount; i++) roadTiles[i] = await roadTasks[i].ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception e)
                    {
                        roadTiles = null; // the scene is still good without roads
                        roadsProblem = e.Message;
                    }
                }

                // CPU part off the caller's thread.
                return await Task.Run(() =>
                {
                    var builder = new LocalSceneBuilder(radiusM) { CollectRoadAreas = roadTiles != null };
                    for (int i = 0; i < count; i++)
                    {
                        SceneTile tile = tiles[i];
                        if (tile == null) continue; // 204: no scene data in that tile
                        ct.ThrowIfCancellationRequested();
                        if (Math.Abs(tile.ExtentM - expectedExtent) > expectedExtent * ExtentTolerance)
                            throw new MapplsException("Scene tile reports a width of " + tile.ExtentM.ToString("F1") +
                                " m where about " + expectedExtent.ToString("F1") + " m was expected; refusing to guess its scale.");
                        // Web Mercator is linear in tile units, so the centre expressed in this tile's own
                        // frame is (fraction - tile index) * extent, also for neighbours (negative or > extent).
                        builder.AddTile(tile, (fx - tileX[i]) * tile.ExtentM, (fy - tileY[i]) * tile.ExtentM);
                    }
                    if (builder.IsEmpty)
                        throw new MapplsException("Mappls has no 3D map data within " + radiusM.ToString("F0") + " m of this location.");

                    List<RoadPath> roads = null;
                    if (roadTiles != null)
                    {
                        try
                        {
                            var roadBuilder = new RoadNetworkBuilder(radiusM, fx, fy, TileMath.TileExtentM(ty, zoom), builder.RoadAreas);
                            for (int i = 0; i < roadCount; i++) roadBuilder.AddTile(roadTiles[i], roadX[i], roadY[i]);
                            roads = roadBuilder.Build();
                        }
                        catch (Exception e)
                        {
                            roads = null;
                            roadsProblem = e.Message;
                        }
                    }
                    _lastRoadsProblem = roadsProblem;
                    return builder.Build(centre, roads);
                }, ct).ConfigureAwait(false);
            }
            catch (MapplsException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                throw new MapplsException("The 3D map could not be loaded: " + e.Message, e);
            }
        }

        /// <summary>Requests every zoom-15 tile whose square the circle touches, west to east within
        /// north to south. Returns how many, or -1 when that would be more than MaxRoadTiles.</summary>
        int StartRoadTiles(double fx, double fy, float radiusM, double sceneExtentM, CancellationToken ct,
            out int[] tileX, out int[] tileY, out Task<RoadTile>[] tasks)
        {
            int factor = 1 << (RoadTile.Zoom - TileMath.SceneZoom);
            int tilesPerAxis = 1 << RoadTile.Zoom;
            double cx = fx * factor, cy = fy * factor;
            double reach = radiusM / (sceneExtentM / factor) * (1.0 + ExtentTolerance);
            tileX = new int[MaxRoadTiles];
            tileY = new int[MaxRoadTiles];
            tasks = new Task<RoadTile>[MaxRoadTiles];
            int count = 0;
            for (int y = (int)Math.Floor(cy - reach), lastY = (int)Math.Floor(cy + reach); y <= lastY; y++)
            {
                if (y < 0 || y >= tilesPerAxis) continue;
                for (int x = (int)Math.Floor(cx - reach), lastX = (int)Math.Floor(cx + reach); x <= lastX; x++)
                {
                    double gapX = x > cx ? x - cx : x + 1 < cx ? cx - (x + 1) : 0.0;
                    double gapY = y > cy ? y - cy : y + 1 < cy ? cy - (y + 1) : 0.0;
                    if (gapX * gapX + gapY * gapY > reach * reach) continue;
                    if (count == MaxRoadTiles) return -1;
                    tileX[count] = x; // unwrapped: used for the frame offset
                    tileY[count] = y;
                    count++;
                }
            }
            // Only now send anything: a refused area costs no request.
            for (int i = 0; i < count; i++)
            {
                int wrappedX = ((tileX[i] % tilesPerAxis) + tilesPerAxis) % tilesPerAxis;
                Task<RoadTile> task = _roads.GetAsync(wrappedX, tileY[i], ct);
                // If the scene tiles fail first nobody awaits this task: mark its error as seen.
                task.ContinueWith(t => { Exception ignored = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                tasks[i] = task;
            }
            return count;
        }
    }
}
