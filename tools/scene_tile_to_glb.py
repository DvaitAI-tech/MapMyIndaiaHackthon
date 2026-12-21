hey"""Reference decoder: Mappls World scene tile (MST1) -> GLB crop around a point.

This is the desktop proof that the tile can be decoded. The Unity C# decoder
must reproduce the same maths; use this script to produce ground truth.

Usage:  python tools/scene_tile_to_glb.py [lat lng radius_m out.glb]
Key:    MAPPLS_SECRET_KEY from the environment or from .env in the repo root.

Verified 2026-12-10 on tile 14/11708/6835 (Okhla, Delhi), format v1 minor 1.
The format is undocumented ("internal, may change without notice"), so always
check `v` and fail loudly on anything unexpected.
"""
import gzip
import json
import math
import os
import struct
import sys
import urllib.request

import numpy as np

API = "https://api.mappls.world"
ZOOM = 14  # the only full-detail scene zoom
LOOK = 14  # required query parameter; without it the tile answers 204
DTYPES = {"i8": "i1", "u8": "u1", "i16": "<i2", "u16": "<u2", "u32": "<u4", "f32": "<f4"}
MESH_LAYERS = ("building", "roof", "road", "bridge", "area", "water")


def load_key():
    key = os.environ.get("MAPPLS_SECRET_KEY")
    if key:
        return key
    env = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), ".env")
    with open(env, encoding="utf-8") as f:
        for line in f:
            if line.startswith("MAPPLS_SECRET_KEY="):
                return line.split("=", 1)[1].strip()
    raise SystemExit("MAPPLS_SECRET_KEY not found in environment or .env")


def tile_fraction(lat, lng, z):
    """Fractional XYZ tile coordinates (Web Mercator)."""
    n = 2 ** z
    x = (lng + 180) / 360 * n
    y = (1 - math.asinh(math.tan(math.radians(lat))) / math.pi) / 2 * n
    return x, y


def fetch_tile(key, z, x, y):
    req = urllib.request.Request(
        f"{API}/v1/tiles/scene/{z}/{x}/{y}.mst?look={LOOK}",
        headers={"X-Mappls-Key": key, "Accept-Encoding": "gzip"},
    )
    with urllib.request.urlopen(req, timeout=60) as res:
        if res.status == 204:
            raise SystemExit("204: no scene data for this tile")
        data = res.read()
    return gzip.decompress(data) if data[:2] == b"\x1f\x8b" else data


def parse(data):
    """Container: 'MST1', uint32 jsonLength, JSON header, then the binary blob.
    Every offset `o` in the header is relative to the start of the blob."""
    if data[:4] != b"MST1":
        raise SystemExit("not an MST1 tile")
    json_len = struct.unpack("<I", data[4:8])[0]
    header = json.loads(data[8:8 + json_len])
    if header.get("v") != 1:
        raise SystemExit(f"unsupported scene tile version {header.get('v')}")
    return header, memoryview(data)[8 + json_len:]


def batch_mesh(batch, blob):
    """Positions in tile-local metres (x east, y up, z south, origin NW corner)
    and a (triangles, 3) index array."""
    a = batch["attributes"]["position"]
    count = batch["vertexCount"]
    pos = np.frombuffer(blob, DTYPES[a["t"]], count * a["n"], a["o"]).reshape(count, a["n"])
    # stored = quantised integer; metres = stored * scale + offset
    pos = pos.astype(np.float64) * np.array(a.get("scale", 1)) + np.array(a.get("offset", 0))

    ix = batch["indices"]
    raw = np.frombuffer(blob, DTYPES[ix["t"]], batch["indexCount"], ix["o"]).astype(np.int64)
    if ix.get("delta"):
        # zigzag-decoded deltas, running sum
        raw = np.cumsum((raw >> 1) ^ -(raw & 1))
    if raw.min() < 0 or raw.max() >= count:
        raise SystemExit(f"index decode failed for batch {batch['layer']}/{batch['material']}")
    return pos, raw.reshape(-1, 3)


def write_glb(path, verts, tris):
    verts = verts.astype("<f4")
    tris = tris.astype("<u4")
    binary = verts.tobytes() + tris.tobytes()
    gltf = {
        "asset": {"version": "2.0"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"mesh": 0}],
        "meshes": [{"primitives": [{"attributes": {"POSITION": 0}, "indices": 1}]}],
        "buffers": [{"byteLength": len(binary)}],
        "bufferViews": [
            {"buffer": 0, "byteOffset": 0, "byteLength": verts.nbytes, "target": 34962},
            {"buffer": 0, "byteOffset": verts.nbytes, "byteLength": tris.nbytes, "target": 34963},
        ],
        "accessors": [
            {"bufferView": 0, "componentType": 5126, "count": len(verts), "type": "VEC3",
             "min": verts.min(0).tolist(), "max": verts.max(0).tolist()},
            {"bufferView": 1, "componentType": 5125, "count": tris.size, "type": "SCALAR"},
        ],
    }
    js = json.dumps(gltf).encode()
    js += b" " * (-len(js) % 4)
    binary += b"\0" * (-len(binary) % 4)
    with open(path, "wb") as f:
        f.write(struct.pack("<4sII", b"glTF", 2, 28 + len(js) + len(binary)))
        f.write(struct.pack("<I4s", len(js), b"JSON") + js)
        f.write(struct.pack("<I4s", len(binary), b"BIN\0") + binary)


def main():
    args = sys.argv[1:]
    lat, lng, radius = (float(v) for v in args[:3]) if len(args) >= 3 else (28.550716, 77.268928, 50.0)
    out = args[3] if len(args) >= 4 else "scene_crop.glb"

    fx, fy = tile_fraction(lat, lng, ZOOM)
    tx, ty = int(fx), int(fy)
    header, blob = parse(fetch_tile(load_key(), ZOOM, tx, ty))
    extent = header["extentM"]
    cx, cz = (fx - tx) * extent, (fy - ty) * extent
    print(f"tile {ZOOM}/{tx}/{ty}  extent {extent} m  centre at local ({cx:.1f}, {cz:.1f})")
    # NOTE: a point closer than `radius` to a tile edge also needs the neighbour tile.

    verts, tris, base = [], [], 0
    for batch in header["batches"]:
        if batch["layer"] not in MESH_LAYERS:
            continue
        pos, tri = batch_mesh(batch, blob)
        # `absolute` batches (bridges) carry y as elevation above sea level, the rest
        # are heights above terrain. Flatten absolute ones onto their own lowest point.
        if batch.get("absolute"):
            pos = pos - [0, pos[:, 1].min(), 0]
        centroid = pos[tri].mean(axis=1)
        keep = np.hypot(centroid[:, 0] - cx, centroid[:, 2] - cz) <= radius
        if not keep.any():
            continue
        used, remap = np.unique(tri[keep], return_inverse=True)
        verts.append(pos[used] - [cx, 0, cz])
        tris.append(remap.reshape(-1, 3) + base)
        base += len(used)
        print(f"  {batch['layer']:9s} {batch['material']:24s} {int(keep.sum())} triangles")

    if not verts:
        raise SystemExit("nothing inside the radius")
    verts, tris = np.concatenate(verts), np.concatenate(tris)
    write_glb(out, verts, tris)
    print(f"wrote {out}: {len(verts)} vertices, {len(tris)} triangles")


if __name__ == "__main__":
    main()
