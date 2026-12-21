// The `road` layer of a Mappls `base` vector tile. Pure .NET, no UnityEngine, no LINQ.
//
// Unlike the scene tile this format is documented: Mapbox Vector Tile (protobuf), schema
// mappls.v1, https://developers.mappls.world/docs/reference/tile-schema.md. Road features are
// lines with a `mid` (one per road segment), a `class` and an optional `structure`.
// Only what the road builder needs is read; every other layer and property is skipped unparsed.
// A layer version other than 1 or 2 is refused.
using System;
using System.Collections.Generic;
using System.Text;

namespace ArMap.Mappls
{
    public sealed class RoadTile
    {
        /// <summary>The zoom the roads are read at: the deepest stored zoom of the base tileset, and
        /// the only one with one unmerged, unthinned line per road segment (zoom 14 merges them).</summary>
        public const int Zoom = 15;

        /// <summary>Units per tile side (4096). Lines run a little past 0..Extent (the tile buffer).</summary>
        public int Extent = 4096;
        public RoadFeature[] Roads = new RoadFeature[0];
    }

    public sealed class RoadFeature
    {
        /// <summary>Mappls ID of the road segment (class R), or null.</summary>
        public string Mid;
        /// <summary>motorway, trunk, primary, secondary, tertiary, minor, service, path, track; or null.</summary>
        public string Class;
        /// <summary>bridge, tunnel, ford; or null for a road on the ground.</summary>
        public string Structure;
        /// <summary>One or more polylines; each is x,y pairs in tile units, y counted from the NORTH edge.</summary>
        public int[][] Lines;
    }

    public static class VectorTileReader
    {
        const string RoadLayer = "road";
        const int LineString = 2;

        /// <summary>Reads the road layer of a decompressed vector tile. A tile without a road layer
        /// gives an empty RoadTile. Throws MapplsException on damaged data or an unknown version.</summary>
        public static RoadTile ReadRoads(byte[] data)
        {
            var tile = new RoadTile();
            if (data == null || data.Length == 0) return tile;
            try
            {
                int p = 0, end = data.Length;
                while (p < end)
                {
                    ulong key = Varint(data, ref p, end);
                    int field = (int)(key >> 3), wire = (int)(key & 7);
                    if (field == 3 && wire == 2)
                    {
                        int length = Length(data, ref p, end);
                        if (ReadLayer(data, p, p + length, tile)) return tile;
                        p += length;
                    }
                    else Skip(data, ref p, end, wire);
                }
                return tile;
            }
            catch (IndexOutOfRangeException e)
            {
                throw new MapplsException("Road data is damaged (vector tile ends early).", e);
            }
        }

        /// <summary>True when this was the road layer (and it was read into <paramref name="tile"/>).</summary>
        static bool ReadLayer(byte[] d, int start, int end, RoadTile tile)
        {
            // Field order inside a layer is not guaranteed: note where things are, decode afterwards.
            string name = null;
            int version = 1, extent = 4096;
            var featureStart = new List<int>();
            var featureEnd = new List<int>();
            var keys = new List<string>();
            var values = new List<string>(); // string values only; anything else is null

            int p = start;
            while (p < end)
            {
                ulong key = Varint(d, ref p, end);
                int field = (int)(key >> 3), wire = (int)(key & 7);
                if (wire == 2)
                {
                    int length = Length(d, ref p, end);
                    switch (field)
                    {
                        case 1:
                            name = Encoding.UTF8.GetString(d, p, length);
                            if (name != RoadLayer) return false;
                            break;
                        case 2: featureStart.Add(p); featureEnd.Add(p + length); break;
                        case 3: keys.Add(Encoding.UTF8.GetString(d, p, length)); break;
                        case 4: values.Add(StringValue(d, p, p + length)); break;
                    }
                    p += length;
                }
                else if (wire == 0)
                {
                    ulong v = Varint(d, ref p, end);
                    if (field == 15) version = (int)v;
                    else if (field == 5) extent = (int)v;
                }
                else Skip(d, ref p, end, wire);
            }
            if (name != RoadLayer) return false;
            if (version != 1 && version != 2)
                throw new MapplsException("Unsupported vector tile version " + version + " in the road layer; refusing to decode it.");
            if (extent <= 0) throw new MapplsException("Road data is damaged (tile extent " + extent + ").");

            var roads = new List<RoadFeature>(featureStart.Count);
            var tags = new List<int>(16);
            var lines = new List<int[]>(2);
            var points = new List<int>(64);
            for (int f = 0; f < featureStart.Count; f++)
            {
                RoadFeature road = ReadFeature(d, featureStart[f], featureEnd[f], keys, values, tags, lines, points);
                if (road != null) roads.Add(road);
            }
            tile.Extent = extent;
            tile.Roads = roads.ToArray();
            return true;
        }

        static RoadFeature ReadFeature(byte[] d, int start, int end, List<string> keys, List<string> values,
            List<int> tags, List<int[]> lines, List<int> points)
        {
            tags.Clear();
            lines.Clear();
            int type = 0, geometryStart = -1, geometryEnd = -1;
            int p = start;
            while (p < end)
            {
                ulong key = Varint(d, ref p, end);
                int field = (int)(key >> 3), wire = (int)(key & 7);
                if (field == 2 && wire == 2)
                {
                    int length = Length(d, ref p, end);
                    int stop = p + length;
                    while (p < stop) tags.Add((int)Varint(d, ref p, stop));
                }
                else if (field == 3 && wire == 0) type = (int)Varint(d, ref p, end);
                else if (field == 4 && wire == 2)
                {
                    int length = Length(d, ref p, end);
                    geometryStart = p;
                    geometryEnd = p + length;
                    p = geometryEnd;
                }
                else Skip(d, ref p, end, wire);
            }
            if (type != LineString || geometryStart < 0) return null;

            // Geometry: command integers (id in the low 3 bits, repeat count above) followed by
            // zigzag-encoded deltas. 1 = MoveTo (starts a line), 2 = LineTo, 7 = ClosePath.
            int x = 0, y = 0;
            points.Clear();
            p = geometryStart;
            while (p < geometryEnd)
            {
                uint command = (uint)Varint(d, ref p, geometryEnd);
                int id = (int)(command & 7), count = (int)(command >> 3);
                if (id == 7) continue;
                if (id != 1 && id != 2) throw new MapplsException("Road data is damaged (unknown geometry command " + id + ").");
                for (int i = 0; i < count; i++)
                {
                    x += Zigzag(Varint(d, ref p, geometryEnd));
                    y += Zigzag(Varint(d, ref p, geometryEnd));
                    if (id == 1)
                    {
                        if (points.Count >= 4) lines.Add(points.ToArray());
                        points.Clear();
                    }
                    points.Add(x);
                    points.Add(y);
                }
            }
            if (points.Count >= 4) lines.Add(points.ToArray());
            if (lines.Count == 0) return null;

            var road = new RoadFeature { Lines = lines.ToArray() };
            for (int i = 0; i + 1 < tags.Count; i += 2)
            {
                int k = tags[i], v = tags[i + 1];
                if (k < 0 || k >= keys.Count || v < 0 || v >= values.Count) continue;
                switch (keys[k])
                {
                    case "mid": road.Mid = values[v]; break;
                    case "class": road.Class = values[v]; break;
                    case "structure": road.Structure = values[v]; break;
                }
            }
            return road;
        }

        /// <summary>The string of a Value message, or null when it holds another type.</summary>
        static string StringValue(byte[] d, int start, int end)
        {
            int p = start;
            while (p < end)
            {
                ulong key = Varint(d, ref p, end);
                int field = (int)(key >> 3), wire = (int)(key & 7);
                if (field == 1 && wire == 2)
                {
                    int length = Length(d, ref p, end);
                    return Encoding.UTF8.GetString(d, p, length);
                }
                Skip(d, ref p, end, wire);
            }
            return null;
        }

        // ---- protobuf wire format ---------------------------------------------------------------

        static ulong Varint(byte[] d, ref int p, int end)
        {
            ulong result = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                if (p >= end) throw new MapplsException("Road data is damaged (vector tile ends early).");
                byte b = d[p++];
                result |= (ulong)(b & 0x7f) << shift;
                if (b < 0x80) return result;
            }
            throw new MapplsException("Road data is damaged (number too long).");
        }

        static int Length(byte[] d, ref int p, int end)
        {
            ulong length = Varint(d, ref p, end);
            if (length > (ulong)(end - p)) throw new MapplsException("Road data is damaged (a field runs past the end of the tile).");
            return (int)length;
        }

        static void Skip(byte[] d, ref int p, int end, int wire)
        {
            switch (wire)
            {
                case 0: Varint(d, ref p, end); break;
                case 1: p += 8; break;
                case 2: p += Length(d, ref p, end); break;
                case 5: p += 4; break;
                default: throw new MapplsException("Road data is damaged (unknown protobuf wire type " + wire + ").");
            }
            if (p > end) throw new MapplsException("Road data is damaged (a field runs past the end of the tile).");
        }

        static int Zigzag(ulong value)
        {
            uint v = (uint)value;
            return (int)(v >> 1) ^ -(int)(v & 1);
        }
    }
}
