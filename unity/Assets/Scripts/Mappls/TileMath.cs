// Web Mercator tile maths for scene tiles. Pure .NET, no UnityEngine.
using System;

namespace ArMap.Mappls
{
    public static class TileMath
    {
        /// <summary>The only zoom that carries full-detail scene tiles.</summary>
        public const int SceneZoom = 14;

        /// <summary>Latitude limit of the Web Mercator square.</summary>
        public const double MaxLatitude = 85.05112878;

        const double EquatorM = 40075016.686;

        /// <summary>Fractional XYZ tile coordinates. The integer part is the tile, the fraction is the
        /// position inside it (x from the west edge, y from the NORTH edge). Same formula as
        /// tile_fraction() in tools/scene_tile_to_glb.py.</summary>
        public static void TileFraction(double lat, double lng, int zoom, out double x, out double y)
        {
            double n = 1 << zoom;
            x = (lng + 180.0) / 360.0 * n;
            y = (1.0 - Math.Asinh(Math.Tan(lat * Math.PI / 180.0)) / Math.PI) / 2.0 * n;
        }

        /// <summary>Ground width in metres of one tile at this latitude. Used only to decide which
        /// neighbour tiles to request before any header is known, and as a sanity check on the
        /// header's extentM; geometry always uses the header value.</summary>
        public static double ApproxTileExtentM(double lat, int zoom)
        {
            return EquatorM * Math.Cos(lat * Math.PI / 180.0) / (1 << zoom);
        }

        /// <summary>Width in metres of the tiles in row <paramref name="tileY"/>, as a scene tile's
        /// header states it in extentM: the ground width at the tile's CENTRE latitude (documented
        /// in the Mappls scene-tile reference; the Okhla tile 14/11708/6835 computes to 2148.637
        /// and its header says 2148.64).</summary>
        public static double TileExtentM(int tileY, int zoom)
        {
            double n = 1 << zoom;
            double centreLatRad = Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * (tileY + 0.5) / n)));
            return EquatorM * Math.Cos(centreLatRad) / n;
        }

        /// <summary>A WGS84 point in the LOCAL FRAME of Contracts.cs for <paramref name="centre"/>:
        /// metres east and north of the centre. This is the projection the scene meshes go through
        /// (MapplsSceneSource + LocalSceneBuilder): Web Mercator tile fractions at the scene zoom,
        /// scaled by the width of the centre's tile, z negated because tile z runs south. Anything
        /// that must land on the meshes (place labels) uses this and no other formula.</summary>
        public static void GeoToLocal(GeoPoint centre, GeoPoint point, out double eastM, out double northM)
        {
            const int zoom = SceneZoom;
            int tilesPerAxis = 1 << zoom;
            TileFraction(centre.Lat, centre.Lng, zoom, out double cx, out double cy);
            TileFraction(point.Lat, point.Lng, zoom, out double px, out double py);
            int tileY = (int)Math.Floor(cy);
            if (tileY < 0) tileY = 0;
            if (tileY >= tilesPerAxis) tileY = tilesPerAxis - 1;
            double extent = TileExtentM(tileY, zoom);
            double dx = px - cx;
            if (dx > tilesPerAxis / 2.0) dx -= tilesPerAxis;       // the short way across the antimeridian
            else if (dx < -tilesPerAxis / 2.0) dx += tilesPerAxis;
            eastM = dx * extent;
            northM = -(py - cy) * extent;
        }
    }
}
