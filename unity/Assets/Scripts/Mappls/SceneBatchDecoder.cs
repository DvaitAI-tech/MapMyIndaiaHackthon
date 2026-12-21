// Decodes one batch of an MST1 tile into tile-frame metres and plain indices.
// Mirrors batch_mesh() in tools/scene_tile_to_glb.py. Pure .NET, no UnityEngine, no LINQ.
using System;

namespace ArMap.Mappls
{
    public static class SceneBatchDecoder
    {
        /// <summary>Layers that carry triangle geometry (same list as MESH_LAYERS in the reference).
        /// Batches of any other layer are skipped.</summary>
        public static bool IsMeshLayer(string layer)
        {
            switch (layer)
            {
                case "building":
                case "roof":
                case "road":
                case "bridge":
                case "area":
                case "water":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Writes x,y,z triples in tile-frame metres (x east, y up, z SOUTH, origin at the
        /// tile's north-west corner) into <paramref name="xyz"/>, growing it if needed.
        /// metres = stored * scale + offset. No `absolute` handling here.</summary>
        public static void DecodePositions(SceneTile tile, SceneBatch batch, ref double[] xyz)
        {
            SceneAttribute a = batch.Position;
            if (a == null) throw Bad(batch, "has no position attribute");
            if (a.Components != 3) throw Bad(batch, "position has " + a.Components + " components, expected 3");
            int count = batch.VertexCount;
            if (count < 0) throw Bad(batch, "has a negative vertex count");

            int size;
            switch (a.Type)
            {
                case "i16": case "u16": size = 2; break;
                case "f32": size = 4; break;
                default: throw Bad(batch, "position type '" + a.Type + "' is not supported");
            }
            int start = Range(tile, batch, a.ByteOffset, (long)count * 3 * size, "position");

            double sx = Component(a.Scale, 0, 1.0, batch), sy = Component(a.Scale, 1, 1.0, batch), sz = Component(a.Scale, 2, 1.0, batch);
            double ox = Component(a.Offset, 0, 0.0, batch), oy = Component(a.Offset, 1, 0.0, batch), oz = Component(a.Offset, 2, 0.0, batch);

            if (xyz == null || xyz.Length < count * 3) xyz = new double[Math.Max(count * 3, 3072)];
            byte[] d = tile.Data;
            int p = start;
            if (a.Type == "i16")
            {
                for (int i = 0, o = 0; i < count; i++, o += 3, p += 6)
                {
                    xyz[o] = (short)(d[p] | d[p + 1] << 8) * sx + ox;
                    xyz[o + 1] = (short)(d[p + 2] | d[p + 3] << 8) * sy + oy;
                    xyz[o + 2] = (short)(d[p + 4] | d[p + 5] << 8) * sz + oz;
                }
            }
            else if (a.Type == "u16")
            {
                for (int i = 0, o = 0; i < count; i++, o += 3, p += 6)
                {
                    xyz[o] = (d[p] | d[p + 1] << 8) * sx + ox;
                    xyz[o + 1] = (d[p + 2] | d[p + 3] << 8) * sy + oy;
                    xyz[o + 2] = (d[p + 4] | d[p + 5] << 8) * sz + oz;
                }
            }
            else
            {
                for (int i = 0, o = 0; i < count; i++, o += 3, p += 12)
                {
                    xyz[o] = ReadSingle(d, p) * sx + ox;
                    xyz[o + 1] = ReadSingle(d, p + 4) * sy + oy;
                    xyz[o + 2] = ReadSingle(d, p + 8) * sz + oz;
                }
            }
        }

        /// <summary>Writes the triangle-list indices into <paramref name="indices"/>, growing it if
        /// needed. With `delta`, each stored value is zigzag-decoded and added to a running sum.
        /// Every index is checked against the vertex count.</summary>
        public static void DecodeIndices(SceneTile tile, SceneBatch batch, ref int[] indices)
        {
            SceneIndices ix = batch.Indices;
            if (ix == null) throw Bad(batch, "has no index list");
            int count = batch.IndexCount;
            if (count < 0 || count % 3 != 0) throw Bad(batch, "index count " + count + " is not a triangle list");

            int size;
            switch (ix.Type)
            {
                case "u16": size = 2; break;
                case "u32": size = 4; break;
                default: throw Bad(batch, "index type '" + ix.Type + "' is not supported");
            }
            int start = Range(tile, batch, ix.ByteOffset, (long)count * size, "index");

            if (indices == null || indices.Length < count) indices = new int[Math.Max(count, 4096)];
            byte[] d = tile.Data;
            int vertexCount = batch.VertexCount;
            long running = 0;
            int p = start;
            for (int i = 0; i < count; i++, p += size)
            {
                long raw = size == 2
                    ? (long)(d[p] | d[p + 1] << 8)
                    : (long)(uint)(d[p] | d[p + 1] << 8 | d[p + 2] << 16 | d[p + 3] << 24);
                long value;
                if (ix.Delta)
                {
                    running += (raw >> 1) ^ -(raw & 1); // zigzag -> signed delta
                    value = running;
                }
                else value = raw;
                if (value < 0 || value >= vertexCount)
                    throw Bad(batch, "index " + value + " at position " + i + " is outside 0.." + (vertexCount - 1));
                indices[i] = (int)value;
            }
        }

        static double Component(double[] values, int i, double fallback, SceneBatch batch)
        {
            if (values == null) return fallback;
            if (values.Length == 1) return values[0];
            if (values.Length == 3) return values[i];
            throw Bad(batch, "position scale/offset has " + values.Length + " values, expected 1 or 3");
        }

        static int Range(SceneTile tile, SceneBatch batch, long offset, long length, string what)
        {
            if (offset < 0 || length < 0 || offset + length > tile.BlobLength)
                throw Bad(batch, what + " data lies outside the tile");
            return tile.BlobOffset + (int)offset;
        }

        static float ReadSingle(byte[] d, int p)
        {
            return BitConverter.Int32BitsToSingle(d[p] | d[p + 1] << 8 | d[p + 2] << 16 | d[p + 3] << 24);
        }

        static MapplsException Bad(SceneBatch batch, string problem)
        {
            return new MapplsException("Scene tile could not be decoded: batch " + batch.Layer + "/" + batch.Material + " " + problem + ".");
        }
    }
}
