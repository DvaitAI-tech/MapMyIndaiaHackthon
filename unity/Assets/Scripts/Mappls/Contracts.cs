// Contract between the data layer (ArMap.Mappls) and the AR app (ArMap.App).
// Owned by the orchestrator: neither side changes this file without asking.
//
// LOCAL FRAME (the only frame the AR side ever sees):
//   metres, origin = the requested centre point at ground level,
//   x = east, y = up, z = NORTH. This is Unity's left-handed frame with +z pointing north.
// The tile frame (x east, y up, z SOUTH) is converted to the local frame in exactly one
// place: the data layer's scene builder (negate z, flip triangle winding). The AR side
// never flips an axis; it only scales and rotates the map root.
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ArMap.Mappls
{
    /// <summary>WGS84 position in degrees.</summary>
    public readonly struct GeoPoint
    {
        public readonly double Lat;
        public readonly double Lng;
        public GeoPoint(double lat, double lng) { Lat = lat; Lng = lng; }
        public override string ToString() => $"{Lat:F6},{Lng:F6}";
    }

    /// <summary>One draw call worth of geometry, in the local frame. Plain arrays so it can be
    /// built off the main thread and tested without Unity.</summary>
    public sealed class LayerMesh
    {
        /// <summary>building, roof, road, bridge, water or area.</summary>
        public string Layer;
        /// <summary>Material name from the tile (free text; map it to a colour, do not parse it).</summary>
        public string Material;
        /// <summary>x,y,z triples in local metres. Length = 3 * vertex count.</summary>
        public float[] Positions;
        /// <summary>Triangle list, clockwise front faces (Unity convention). May exceed 65,535 vertices.</summary>
        public int[] Indices;

        public int VertexCount => Positions == null ? 0 : Positions.Length / 3;
        public int TriangleCount => Indices == null ? 0 : Indices.Length / 3;
    }

    /// <summary>Everything within RadiusM of Centre, ready to turn into meshes.</summary>
    public sealed class LocalScene
    {
        public GeoPoint Centre;
        public float RadiusM;
        /// <summary>One entry per layer+material, already merged across tiles.</summary>
        public IReadOnlyList<LayerMesh> Layers;
        /// <summary>Tallest point in metres above ground, for framing and label height.</summary>
        public float MaxHeightM;
        /// <summary>One entry per building that has geometry inside the radius. Never null; empty
        /// when the tile carries no per-building data. Same local frame as Layers.</summary>
        public IReadOnlyList<BuildingInfo> Buildings = System.Array.Empty<BuildingInfo>();
        /// <summary>Road centre-lines clipped to the radius. Never null; EMPTY when the data layer
        /// cannot provide them, so every consumer must work without roads.</summary>
        public IReadOnlyList<RoadPath> Roads = System.Array.Empty<RoadPath>();
    }

    /// <summary>One building, as a ground-plane box in the local frame. The box is the bounds of
    /// the building's geometry that survived the crop to the radius, so it always lies on drawn
    /// geometry. It is axis-aligned: a rotated or L-shaped building is smaller than its box.</summary>
    public sealed class BuildingInfo
    {
        /// <summary>Mappls feature id (mid), or null when the tile gives none.</summary>
        public string Id;
        /// <summary>Local metres: x east, z north.</summary>
        public float MinX, MinZ, MaxX, MaxZ;
        /// <summary>Top of the building in metres above ground.</summary>
        public float HeightM;

        public float CentreX => (MinX + MaxX) * 0.5f;
        public float CentreZ => (MinZ + MaxZ) * 0.5f;
    }

    /// <summary>One road centre-line on the ground (y = 0), in the local frame.</summary>
    public sealed class RoadPath
    {
        /// <summary>x,z pairs in local metres, in travel order. Length = 2 * point count, at least
        /// 2 points. Consecutive points are at most about 10 m apart. Paths that meet share an
        /// end point to within 0.5 m, so a walker can change path there.</summary>
        public float[] Points;
        /// <summary>Road width in metres, or 0 when unknown.</summary>
        public float WidthM;

        public int PointCount => Points == null ? 0 : Points.Length / 2;
    }

    /// <summary>The AR side depends on this and nothing else from the data layer.</summary>
    public interface ILocalSceneSource
    {
        /// <summary>Fetches and decodes the surroundings. Safe to call from the main thread; heavy work
        /// must not block it. Throws MapplsException with a user-presentable message on failure.</summary>
        Task<LocalScene> LoadAsync(GeoPoint centre, float radiusM, CancellationToken ct);
    }

    /// <summary>One nearby place, positioned in the same local frame as the LocalScene loaded
    /// for the same centre, so a label at (X, Z) sits on the matching building.</summary>
    public sealed class PlaceInfo
    {
        /// <summary>Mappls place id, for a later details call. Never null.</summary>
        public string Id;
        /// <summary>Display name. Never null or empty (places without a name are dropped).</summary>
        public string Name;
        /// <summary>Human-readable category ("Cafe", "ATM"), or null when the API gives none.</summary>
        public string Category;
        /// <summary>One-line address, or null.</summary>
        public string Address;
        /// <summary>Opening hours as display text, or null.</summary>
        public string Hours;
        public GeoPoint Position;
        /// <summary>Local metres east of the centre.</summary>
        public float X;
        /// <summary>Local metres north of the centre.</summary>
        public float Z;
        /// <summary>Straight-line ground distance from the centre, metres.</summary>
        public float DistanceM;
    }

    /// <summary>The AR side's only way to get places.</summary>
    public interface IPlaceSource
    {
        /// <summary>Places within radiusM of centre, nearest first, at most maxCount. Safe to call
        /// from the main thread. An area with no places gives an empty list, not an error.
        /// Throws MapplsException with a user-presentable message on failure.</summary>
        Task<IReadOnlyList<PlaceInfo>> LoadNearbyAsync(GeoPoint centre, float radiusM, int maxCount, CancellationToken ct);
    }

    /// <summary>One answer to a typed place search: enough to show in a list and to load the map there.</summary>
    public sealed class PlaceMatch
    {
        /// <summary>Mappls id of the place, or null when the API gives none.</summary>
        public string Id;
        /// <summary>Display name. Never null or empty.</summary>
        public string Name;
        /// <summary>One-line address or locality, for telling same-named places apart. May be null.</summary>
        public string Address;
        /// <summary>Where to centre the map. Matches without a position are dropped.</summary>
        public GeoPoint Position;
    }

    /// <summary>The AR side's only way to turn typed text into a place. Created by
    /// MapplsServices.CreatePlaceSearch().</summary>
    public interface IPlaceSearch
    {
        /// <summary>Places matching the text, best first, at most maxCount, biased towards `near`
        /// (the centre of the map on screen). Safe to call from the main thread. Text that matches
        /// nothing, or is shorter than 2 characters, gives an empty list, not an error.
        /// Throws MapplsException with a user-presentable message on failure.</summary>
        Task<IReadOnlyList<PlaceMatch>> SearchAsync(string query, GeoPoint near, int maxCount, CancellationToken ct);
    }

    public class MapplsException : System.Exception
    {
        public MapplsException(string message, System.Exception inner = null) : base(message, inner) { }
    }
}
