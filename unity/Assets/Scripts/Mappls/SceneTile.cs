// MST1 scene tile container. Pure .NET, no UnityEngine.
//
// Layout (little-endian): "MST1", uint32 jsonLength, JSON header, binary blob.
// Every offset `o` in the header is relative to the start of the blob.
// The format is undocumented and may change: `v` must be 1, anything else is refused.
// Only the header fields the decoder needs are read; everything else is skipped unparsed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace ArMap.Mappls
{
    /// <summary>A parsed tile: the header fields we use plus the raw bytes the offsets point into.</summary>
    public sealed class SceneTile
    {
        public const int SupportedVersion = 1;

        public int Version;
        public int Minor;
        /// <summary>Tile width in metres (same for x and z).</summary>
        public double ExtentM;
        public SceneBatch[] Batches;
        /// <summary>The whole decompressed tile.</summary>
        public byte[] Data;
        /// <summary>Index in Data where the binary blob starts.</summary>
        public int BlobOffset;
        public int BlobLength { get { return Data.Length - BlobOffset; } }
    }

    public sealed class SceneBatch
    {
        public string Layer;
        public string Material;
        /// <summary>True for bridges: y is elevation above sea level instead of height above terrain.</summary>
        public bool Absolute;
        public int VertexCount;
        public int IndexCount;
        public SceneAttribute Position;
        public SceneIndices Indices;
        /// <summary>Null unless the tile was parsed with features.</summary>
        public SceneFeature[] Features;
    }

    /// <summary>One vertex attribute array: metres = stored * Scale + Offset, per component.</summary>
    public sealed class SceneAttribute
    {
        public string Type;
        public int Components;
        public long ByteOffset = -1;
        /// <summary>Null = 1. One value (applies to all components) or one per component.</summary>
        public double[] Scale;
        /// <summary>Null = 0. One value or one per component.</summary>
        public double[] Offset;
    }

    public sealed class SceneIndices
    {
        public string Type;
        public long ByteOffset = -1;
        /// <summary>True: each stored value is a zigzag-encoded delta from the previous index.</summary>
        public bool Delta;
    }

    public struct SceneFeature
    {
        public string Mid;
        /// <summary>Height in metres.</summary>
        public double H;
        /// <summary>First index of this feature in the batch's index list.</summary>
        public int I0;
        /// <summary>Number of indices.</summary>
        public int In;
    }

    public static class Mst1Parser
    {
        /// <summary>Parses a decompressed MST1 tile. Throws MapplsException on anything unexpected,
        /// including a format version other than 1.</summary>
        public static SceneTile Parse(byte[] data, bool withFeatures = false)
        {
            if (data == null || data.Length < 8 ||
                data[0] != (byte)'M' || data[1] != (byte)'S' || data[2] != (byte)'T' || data[3] != (byte)'1')
                throw new MapplsException("Map data is not a Mappls scene tile (MST1 signature missing).");

            long jsonLength = (uint)(data[4] | data[5] << 8 | data[6] << 16 | data[7] << 24);
            if (jsonLength <= 0 || 8 + jsonLength > data.Length)
                throw new MapplsException("Map data is damaged (scene tile header length " + jsonLength + " does not fit the tile).");

            var tile = new SceneTile { Data = data, BlobOffset = 8 + (int)jsonLength, Version = int.MinValue };
            bool versionSeen = false;
            try
            {
                using (var stream = new MemoryStream(data, 8, (int)jsonLength, false))
                using (var text = new StreamReader(stream, Encoding.UTF8))
                using (var r = new JsonTextReader(text))
                {
                    r.DateParseHandling = DateParseHandling.None;
                    r.FloatParseHandling = FloatParseHandling.Double;
                    ReadHeader(r, tile, withFeatures, ref versionSeen);
                }
            }
            catch (Exception e) when (!(e is MapplsException))
            {
                // A different version may well have a different shape: report the version, not the symptom.
                if (versionSeen && tile.Version != SceneTile.SupportedVersion) throw UnsupportedVersion(tile.Version);
                throw new MapplsException("Map data is damaged (scene tile header could not be read: " + e.Message + ").", e);
            }

            if (!versionSeen) throw new MapplsException("Scene tile has no format version; refusing to decode it.");
            if (tile.Version != SceneTile.SupportedVersion) throw UnsupportedVersion(tile.Version);
            if (!(tile.ExtentM > 0) || double.IsInfinity(tile.ExtentM))
                throw new MapplsException("Scene tile has no valid extentM.");
            if (tile.Batches == null) tile.Batches = new SceneBatch[0];
            return tile;
        }

        static MapplsException UnsupportedVersion(int v)
        {
            return new MapplsException("Unsupported Mappls scene tile format version " + v +
                " (this app understands version " + SceneTile.SupportedVersion + "). The app needs an update.");
        }

        static void ReadHeader(JsonTextReader r, SceneTile tile, bool withFeatures, ref bool versionSeen)
        {
            Next(r);
            Require(r, JsonToken.StartObject);
            while (NextProperty(r, out string name))
            {
                switch (name)
                {
                    case "v": tile.Version = Int(r); versionSeen = true; break;
                    case "minor": tile.Minor = Int(r); break;
                    case "extentM": tile.ExtentM = Number(r); break;
                    case "batches":
                        Require(r, JsonToken.StartArray);
                        var batches = new List<SceneBatch>(40);
                        while (Next(r) != JsonToken.EndArray) batches.Add(ReadBatch(r, withFeatures));
                        tile.Batches = batches.ToArray();
                        break;
                    default: r.Skip(); break;
                }
            }
        }

        static SceneBatch ReadBatch(JsonTextReader r, bool withFeatures)
        {
            Require(r, JsonToken.StartObject);
            var b = new SceneBatch();
            while (NextProperty(r, out string name))
            {
                switch (name)
                {
                    case "layer": b.Layer = Text(r); break;
                    case "material": b.Material = Text(r); break;
                    case "absolute": b.Absolute = r.TokenType == JsonToken.Boolean && (bool)r.Value; r.Skip(); break;
                    case "vertexCount": b.VertexCount = Int(r); break;
                    case "indexCount": b.IndexCount = Int(r); break;
                    case "attributes":
                        Require(r, JsonToken.StartObject);
                        while (NextProperty(r, out string attribute))
                        {
                            if (attribute == "position") b.Position = ReadAttribute(r);
                            else r.Skip();
                        }
                        break;
                    case "indices": b.Indices = ReadIndices(r); break;
                    case "features":
                        if (withFeatures && r.TokenType == JsonToken.StartArray)
                        {
                            var features = new List<SceneFeature>(64);
                            while (Next(r) != JsonToken.EndArray) features.Add(ReadFeature(r));
                            b.Features = features.ToArray();
                        }
                        else r.Skip();
                        break;
                    default: r.Skip(); break;
                }
            }
            return b;
        }

        static SceneAttribute ReadAttribute(JsonTextReader r)
        {
            Require(r, JsonToken.StartObject);
            var a = new SceneAttribute();
            while (NextProperty(r, out string name))
            {
                switch (name)
                {
                    case "o": a.ByteOffset = Long(r); break;
                    case "t": a.Type = Text(r); break;
                    case "n": a.Components = Int(r); break;
                    case "scale": a.Scale = NumberOrArray(r); break;
                    case "offset": a.Offset = NumberOrArray(r); break;
                    default: r.Skip(); break;
                }
            }
            return a;
        }

        static SceneIndices ReadIndices(JsonTextReader r)
        {
            Require(r, JsonToken.StartObject);
            var ix = new SceneIndices();
            while (NextProperty(r, out string name))
            {
                switch (name)
                {
                    case "o": ix.ByteOffset = Long(r); break;
                    case "t": ix.Type = Text(r); break;
                    case "delta": ix.Delta = r.TokenType == JsonToken.Boolean && (bool)r.Value; r.Skip(); break;
                    default: r.Skip(); break;
                }
            }
            return ix;
        }

        static SceneFeature ReadFeature(JsonTextReader r)
        {
            Require(r, JsonToken.StartObject);
            var f = new SceneFeature();
            while (NextProperty(r, out string name))
            {
                switch (name)
                {
                    case "mid": f.Mid = r.TokenType == JsonToken.String ? (string)r.Value : null; r.Skip(); break;
                    case "h": f.H = r.TokenType == JsonToken.Null ? double.NaN : Number(r); break;
                    case "i0": f.I0 = Int(r); break;
                    case "in": f.In = Int(r); break;
                    default: r.Skip(); break;
                }
            }
            return f;
        }

        // ---- token helpers -------------------------------------------------------------------

        static JsonToken Next(JsonTextReader r)
        {
            if (!r.Read()) throw new JsonException("unexpected end of header");
            return r.TokenType;
        }

        /// <summary>Inside an object: advances to the next property and positions the reader on its
        /// value. Returns false at the end of the object.</summary>
        static bool NextProperty(JsonTextReader r, out string name)
        {
            if (Next(r) == JsonToken.EndObject) { name = null; return false; }
            Require(r, JsonToken.PropertyName);
            name = (string)r.Value;
            Next(r);
            return true;
        }

        static void Require(JsonTextReader r, JsonToken expected)
        {
            if (r.TokenType != expected)
                throw new JsonException("expected " + expected + " but found " + r.TokenType + " at " + r.Path);
        }

        static string Text(JsonTextReader r)
        {
            Require(r, JsonToken.String);
            return (string)r.Value;
        }

        static double Number(JsonTextReader r)
        {
            if (r.TokenType == JsonToken.Integer) return Convert.ToDouble(r.Value);
            if (r.TokenType == JsonToken.Float) return (double)r.Value;
            throw new JsonException("expected a number but found " + r.TokenType + " at " + r.Path);
        }

        static long Long(JsonTextReader r)
        {
            Require(r, JsonToken.Integer);
            return Convert.ToInt64(r.Value);
        }

        static int Int(JsonTextReader r)
        {
            long v = Long(r);
            if (v < int.MinValue || v > int.MaxValue) throw new JsonException("number out of range at " + r.Path);
            return (int)v;
        }

        static double[] NumberOrArray(JsonTextReader r)
        {
            if (r.TokenType != JsonToken.StartArray) return new[] { Number(r) };
            var values = new List<double>(4);
            while (Next(r) != JsonToken.EndArray) values.Add(Number(r));
            return values.ToArray();
        }
    }
}
