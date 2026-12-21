// ILocalSceneSource over scene tiles: works out which tiles the circle touches, gets them through
// the cache, and decodes/crops/merges on a worker thread. Pure .NET, no UnityEngine.
using System;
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

        readonly SceneTileCache _cache;
        readonly float _overhangMarginM;

        public MapplsSceneSource(ITileFetcher fetcher) : this(new SceneTileCache(fetcher)) { }

        /// <param name="overhangMarginM">See DefaultOverhangMarginM. 0 gives the plain "closer than the
        /// radius to an edge" rule.</param>
        public MapplsSceneSource(SceneTileCache cache, float overhangMarginM = DefaultOverhangMarginM)
        {
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _overhangMarginM = Math.Max(0f, overhangMarginM);
        }

        public SceneTileCache Cache { get { return _cache; } }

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

                var tiles = new SceneTile[count];
                for (int i = 0; i < count; i++) tiles[i] = await tasks[i].ConfigureAwait(false);

                // CPU part off the caller's thread.
                return await Task.Run(() =>
                {
                    var builder = new LocalSceneBuilder(radiusM);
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
                    return builder.Build(centre);
                }, ct).ConfigureAwait(false);
            }
            catch (MapplsException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                throw new MapplsException("The 3D map could not be loaded: " + e.Message, e);
            }
        }
    }
}
