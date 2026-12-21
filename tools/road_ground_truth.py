"""Ground truth for the C# road builder (RoadNetworkBuilder.cs): road centre-lines around a point
from the zoom-15 `base` vector tiles, in the local frame of Contracts.cs, checked against the
road ribbons of the scene tile.

It is an independent implementation of the same steps, so the two can be diffed:
  1. read the `road` layer of every zoom-15 base tile the circle touches (documented MVT format,
     https://developers.mappls.world/docs/reference/tile-schema.md); skip bridges and tunnels,
     and every road the scene tiles do not draw as a ribbon in their `road` layer (same `mid`)
  2. cut each line at the tile square (drops the 64-unit buffer, so tiles do not overlap)
  3. to local metres with the projection of TileMath.GeoToLocal
  4. merge vertices closer than 0.4 m into nodes, cut lines at every node two vertices share
  5. drop dangling pieces shorter than 1.5 m (each line overshoots its junction by about 1 m)
  6. clip to the radius, then subdivide so no step is longer than 10 m
  7. width = area of the road's ribbon in the scene tiles / length of its line, for lines of
     15 m or more that no tile edge cuts; otherwise the median of its class in this load, else 0

Usage:  python tools/road_ground_truth.py lat lng radius_m [--tile-dir DIR]

--tile-dir DIR  read tiles named 15_<x>_<y>.mvt / 14_<x>_<y>.mst from DIR instead of fetching,
                and write fetched ones there (the C# harness uses the same names with --dump-dir).
                Delete DIR afterwards: responses must not outlive their cache lifetime.
The key is read from .env by scene_tile_to_glb.load_key and never printed.
"""
import gzip
import math
import os
import struct
import sys
import urllib.error
import urllib.request

import numpy as np

from scene_tile_to_glb import API, ZOOM, batch_mesh, fetch_tile, load_key, parse, tile_fraction

ROAD_ZOOM = 15
NODE_TOL = 0.4
STUB_MAX = 1.5
MAX_STEP = 10.0
MIN_PIECE = 0.25
MIN_WIDTH_LENGTH = 15.0
SKIP_STRUCTURES = ("bridge", "tunnel")


# ---- minimal Mapbox Vector Tile reader ---------------------------------------------------------

def varint(b, p):
    r = s = 0
    while True:
        c = b[p]
        p += 1
        r |= (c & 0x7F) << s
        s += 7
        if c < 0x80:
            return r, p


def fields(b):
    p, end = 0, len(b)
    while p < end:
        k, p = varint(b, p)
        f, w = k >> 3, k & 7
        if w == 0:
            v, p = varint(b, p)
        elif w == 2:
            n, p = varint(b, p)
            v = b[p:p + n]
            p += n
        elif w == 5:
            v = b[p:p + 4]
            p += 4
        elif w == 1:
            v = b[p:p + 8]
            p += 8
        else:
            raise SystemExit(f"vector tile: unsupported wire type {w}")
        yield f, w, v


def packed(b):
    out, p = [], 0
    while p < len(b):
        v, p = varint(b, p)
        out.append(v)
    return out


def value(b):
    for f, w, v in fields(b):
        if f == 1:
            return bytes(v).decode("utf-8")
        if f == 2:
            return struct.unpack("<f", v)[0]
        if f == 3:
            return struct.unpack("<d", v)[0]
        if f in (4, 5):
            return v
        if f == 6:
            return (v >> 1) ^ -(v & 1)
        if f == 7:
            return bool(v)
    return None


def road_layer(data):
    """[(properties, [line, ...])] and the layer extent; a line is a list of integer (x, y)."""
    for f, w, layer in fields(data):
        if f != 3:
            continue
        name, keys, vals, feats, extent, version = None, [], [], [], 4096, 1
        for f2, w2, v2 in fields(layer):
            if f2 == 1:
                name = bytes(v2).decode()
            elif f2 == 2:
                feats.append(v2)
            elif f2 == 3:
                keys.append(bytes(v2).decode())
            elif f2 == 4:
                vals.append(value(v2))
            elif f2 == 5:
                extent = v2
            elif f2 == 15:
                version = v2
        if name != "road":
            continue
        if version not in (1, 2):
            raise SystemExit(f"unsupported vector tile layer version {version}")
        out = []
        for fb in feats:
            tags, typ, geom = [], 0, []
            for f3, w3, v3 in fields(fb):
                if f3 == 2:
                    tags = packed(v3)
                elif f3 == 3:
                    typ = v3
                elif f3 == 4:
                    geom = packed(v3)
            if typ != 2:
                continue
            props = {keys[tags[i]]: vals[tags[i + 1]] for i in range(0, len(tags) - 1, 2)}
            lines, x, y, i, cur = [], 0, 0, 0, None
            while i < len(geom):
                cmd, n = geom[i] & 7, geom[i] >> 3
                i += 1
                if cmd == 7:
                    continue
                for _ in range(n):
                    x += (geom[i] >> 1) ^ -(geom[i] & 1)
                    y += (geom[i + 1] >> 1) ^ -(geom[i + 1] & 1)
                    i += 2
                    if cmd == 1:
                        cur = [(x, y)]
                        lines.append(cur)
                    else:
                        cur.append((x, y))
            out.append((props, lines))
        return out, extent
    return [], 4096


def fetch_base_tile(key, x, y):
    req = urllib.request.Request(f"{API}/v1/tiles/base/{ROAD_ZOOM}/{x}/{y}.mvt",
                                 headers={"X-Mappls-Key": key, "Accept-Encoding": "gzip"})
    with urllib.request.urlopen(req, timeout=60) as res:
        if res.status == 204:
            return b""
        data = res.read()
    return gzip.decompress(data) if data[:2] == b"\x1f\x8b" else data


def load(tile_dir, name, fetch):
    if tile_dir:
        path = os.path.join(tile_dir, name)
        if os.path.exists(path):
            with open(path, "rb") as f:
                return f.read()
    data = fetch()
    if tile_dir:
        with open(os.path.join(tile_dir, name), "wb") as f:
            f.write(data)
    return data


# ---- geometry ----------------------------------------------------------------------------------

def clip_to_box(line, lo, hi):
    """Parts of a polyline inside the square lo..hi (Liang-Barsky per segment)."""
    runs, cur = [], None
    for a, b in zip(line, line[1:]):
        t0, t1 = 0.0, 1.0
        dx, dy = b[0] - a[0], b[1] - a[1]
        ok = True
        for p, q in ((-dx, a[0] - lo), (dx, hi - a[0]), (-dy, a[1] - lo), (dy, hi - a[1])):
            if p == 0:
                if q < 0:
                    ok = False
                    break
            else:
                t = q / p
                if p < 0:
                    if t > t1:
                        ok = False
                        break
                    t0 = max(t0, t)
                else:
                    if t < t0:
                        ok = False
                        break
                    t1 = min(t1, t)
        if not ok:
            cur = None
            continue
        p0 = (a[0] + dx * t0, a[1] + dy * t0)
        p1 = (a[0] + dx * t1, a[1] + dy * t1)
        if cur is None or t0 > 0:
            cur = [p0]
            runs.append(cur)
        cur.append(p1)
        if t1 < 1:
            cur = None
    return [r for r in runs if len(r) >= 2]


def clip_to_circle(pts, radius):
    """Parts of a polyline (metres, centre at the origin) inside the circle."""
    out, cur = [], None
    for a, b in zip(pts, pts[1:]):
        dx, dz = b[0] - a[0], b[1] - a[1]
        qa = dx * dx + dz * dz
        if qa == 0:
            continue
        qb = 2 * (a[0] * dx + a[1] * dz)
        qc = a[0] * a[0] + a[1] * a[1] - radius * radius
        disc = qb * qb - 4 * qa * qc
        if disc <= 0:
            cur = None
            continue
        s = math.sqrt(disc)
        t0, t1 = max(0.0, (-qb - s) / (2 * qa)), min(1.0, (-qb + s) / (2 * qa))
        if t0 >= t1:
            cur = None
            continue
        p0 = (a[0] + dx * t0, a[1] + dz * t0)
        p1 = (a[0] + dx * t1, a[1] + dz * t1)
        if cur is None or t0 > 0:
            cur = [p0]
            out.append(cur)
        cur.append(p1)
        if t1 < 1:
            cur = None
    return out


def length(pts):
    return sum(math.hypot(b[0] - a[0], b[1] - a[1]) for a, b in zip(pts, pts[1:]))


def build_roads(tiles, fx, fy, extent, radius, drawn=None):
    """tiles: {(x, y): (features, layer_extent)} at ROAD_ZOOM. fx, fy: centre as zoom-14 tile
    fraction. drawn: {mid: ribbon area in m2} of the scene tiles' road layer, or None when unknown.
    Returns [(points, properties, width)] with points in LOCAL metres (x east, z NORTH)."""
    runs = []
    measured, by_class = {}, {}
    for (tx, ty), (features, ext) in sorted(tiles.items(), key=lambda kv: (kv[0][1], kv[0][0])):
        for props, lines in features:
            if props.get("structure") in SKIP_STRUCTURES:
                continue
            if drawn is not None and props.get("mid") not in drawn:
                continue
            if drawn is not None and all(0 < u < ext and 0 < v < ext for line in lines for u, v in line):
                metres = sum(length(line) for line in lines) * extent / 2 / ext
                if metres >= MIN_WIDTH_LENGTH:
                    w = round(drawn[props["mid"]] / metres, 1)
                    measured[props["mid"]] = w
                    by_class.setdefault(props.get("class"), []).append(w)
            for line in lines:
                for run in clip_to_box(line, 0, ext):
                    # tile frame of the centre: x east, z SOUTH
                    pts = [(((tx + u / ext) / 2 - fx) * extent, ((ty + v / ext) / 2 - fy) * extent) for u, v in run]
                    xs, zs = [p[0] for p in pts], [p[1] for p in pts]
                    nx = 0 if min(xs) <= 0 <= max(xs) else min(abs(min(xs)), abs(max(xs)))
                    nz = 0 if min(zs) <= 0 <= max(zs) else min(abs(min(zs)), abs(max(zs)))
                    if math.hypot(nx, nz) > radius:
                        continue  # the bounding box does not reach the circle
                    runs.append((pts, props))

    # nodes: vertices closer than NODE_TOL are one node (first one seen gives the position)
    nodes, grid = [], {}

    def node_of(p):
        cx, cz = math.floor(p[0] / NODE_TOL), math.floor(p[1] / NODE_TOL)
        best, best_d = -1, NODE_TOL * NODE_TOL
        for gx in (cx - 1, cx, cx + 1):
            for gz in (cz - 1, cz, cz + 1):
                for n in grid.get((gx, gz), ()):
                    d = (nodes[n][0] - p[0]) ** 2 + (nodes[n][1] - p[1]) ** 2
                    if d <= best_d:
                        best, best_d = n, d
        if best < 0:
            best = len(nodes)
            nodes.append(p)
            grid.setdefault((cx, cz), []).append(best)
        return best

    seqs, use = [], {}
    for pts, props in runs:
        seq = []
        for p in pts:
            n = node_of(p)
            if not seq or seq[-1] != n:
                seq.append(n)
        if len(seq) < 2:
            continue
        for n in seq:
            use[n] = use.get(n, 0) + 1
        seqs.append((seq, props))

    pieces = []
    for seq, props in seqs:
        start = 0
        for i in range(1, len(seq)):
            if i == len(seq) - 1 or use[seq[i]] >= 2:
                pieces.append((seq[start:i + 1], props))
                start = i

    ends = {}
    for seq, _ in pieces:
        ends[seq[0]] = ends.get(seq[0], 0) + 1
        ends[seq[-1]] = ends.get(seq[-1], 0) + 1
    kept = []
    for seq, props in pieces:
        pts = [nodes[n] for n in seq]
        if length(pts) < STUB_MAX and (ends[seq[0]] == 1 or ends[seq[-1]] == 1):
            continue
        kept.append((pts, props))

    roads = []
    for pts, props in kept:
        for part in clip_to_circle(pts, radius):
            if length(part) < MIN_PIECE:
                continue
            dense = [part[0]]
            for a, b in zip(part, part[1:]):
                n = max(1, math.ceil(math.hypot(b[0] - a[0], b[1] - a[1]) / MAX_STEP))
                for k in range(1, n + 1):
                    dense.append((a[0] + (b[0] - a[0]) * k / n, a[1] + (b[1] - a[1]) * k / n))
            width = measured.get(props.get("mid"))
            if width is None:
                ws = sorted(by_class.get(props.get("class"), []))
                width = ws[len(ws) // 2] if ws else 0.0
            roads.append(([(x, -z) for x, z in dense], props, width))  # THE z flip: tile z south -> local z north
    return roads


def road_tiles_for(fx, fy, extent, radius):
    """Zoom-15 tiles whose square the circle touches."""
    cx, cy = fx * 2, fy * 2
    reach = radius / (extent / 2)
    out = []
    for ty in range(math.floor(cy - reach), math.floor(cy + reach) + 1):
        for tx in range(math.floor(cx - reach), math.floor(cx + reach) + 1):
            gx = tx - cx if tx > cx else cx - (tx + 1) if tx + 1 < cx else 0.0
            gy = ty - cy if ty > cy else cy - (ty + 1) if ty + 1 < cy else 0.0
            if math.hypot(gx, gy) <= reach:
                out.append((tx, ty))
    return out


# ---- checks ------------------------------------------------------------------------------------

def dist_to_triangles(q, t):
    """Distance from points q (n,2) to the union of triangles t (m,3,2); 0 when inside one."""
    best = np.full(len(q), 1e9)
    sides = []
    for i in range(3):
        a, b = t[None, :, i, :], t[None, :, (i + 1) % 3, :]
        ab, ap = b - a, q[:, None, :] - a
        u = np.clip((ap * ab).sum(-1) / np.maximum((ab * ab).sum(-1), 1e-12), 0, 1)
        best = np.minimum(best, np.linalg.norm(ap - u[..., None] * ab, axis=-1).min(1))
        sides.append(ab[..., 0] * ap[..., 1] - ab[..., 1] * ap[..., 0])
    inside = ((sides[0] >= 0) & (sides[1] >= 0) & (sides[2] >= 0)) | ((sides[0] <= 0) & (sides[1] <= 0) & (sides[2] <= 0))
    best[inside.any(1)] = 0
    return best


def main():
    args = sys.argv[1:]
    tile_dir = None
    if "--tile-dir" in args:
        i = args.index("--tile-dir")
        tile_dir = args[i + 1]
        del args[i:i + 2]
    lat, lng, radius = (float(v) for v in args[:3])
    fx, fy = tile_fraction(lat, lng, ZOOM)
    n = 2 ** ZOOM
    centre_lat = math.atan(math.sinh(math.pi * (1 - 2 * (math.floor(fy) + 0.5) / n)))
    extent = 40075016.686 * math.cos(centre_lat) / n  # TileMath.TileExtentM

    key = None
    tiles = {}
    for tx, ty in road_tiles_for(fx, fy, extent, radius):
        def fetch(tx=tx, ty=ty):
            return fetch_base_tile(load_key(), tx, ty)
        data = load(tile_dir, f"{ROAD_ZOOM}_{tx}_{ty}.mvt", fetch)
        tiles[(tx, ty)] = road_layer(data) if data else ([], 4096)
    print("road tiles:", " ".join(f"{ROAD_ZOOM}/{x}/{y} ({len(tiles[(x, y)][0])} roads)" for x, y in tiles))

    # the drawn road ribbons of the scene tile(s): triangles for the alignment check, area per road
    tris, drawn = [], {}
    tx14, ty14 = int(fx), int(fy)
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            gx = (fx - tx14) * extent if dx < 0 else (tx14 + 1 - fx) * extent if dx > 0 else 0.0
            gy = (fy - ty14) * extent if dy < 0 else (ty14 + 1 - fy) * extent if dy > 0 else 0.0
            if math.hypot(gx, gy) > radius + 20:
                continue
            x, y = tx14 + dx, ty14 + dy
            header, blob = parse(load(tile_dir, f"{ZOOM}_{x}_{y}.mst", lambda: fetch_tile(load_key(), ZOOM, x, y)))
            e = header["extentM"]
            cx, cz = (fx - x) * e, (fy - y) * e
            for batch in header["batches"]:
                if batch["layer"] != "road":
                    continue
                pos, tri = batch_mesh(batch, blob)
                flat = pos[tri][:, :, [0, 2]]
                area = 0.5 * np.abs((flat[:, 1, 0] - flat[:, 0, 0]) * (flat[:, 2, 1] - flat[:, 0, 1]) -
                                    (flat[:, 2, 0] - flat[:, 0, 0]) * (flat[:, 1, 1] - flat[:, 0, 1]))
                for f in batch.get("features", []):
                    if f.get("mid") is not None:
                        drawn[f["mid"]] = drawn.get(f["mid"], 0.0) + float(area[f["i0"] // 3:(f["i0"] + f["in"]) // 3].sum())
                p = pos[tri][:, :, [0, 2]] - [cx, cz]
                p[:, :, 1] *= -1  # local frame, z north
                keep = np.hypot(p.mean(1)[:, 0], p.mean(1)[:, 1]) <= radius + 20
                tris.append(p[keep])
    roads = build_roads(tiles, fx, fy, extent, radius, drawn)
    points = sum(len(p) for p, _, _ in roads)
    total = sum(length(p) for p, _, _ in roads)
    step = max(math.hypot(b[0] - a[0], b[1] - a[1]) for p, _, _ in roads for a, b in zip(p, p[1:]))
    far = max(math.hypot(x, z) for p, _, _ in roads for x, z in p)
    print(f"ROADS {len(roads)} paths, {points} points, total length {total:.1f} m, longest step {step:.2f} m, "
          f"farthest point {far:.2f} m")

    # connectivity: how many path ends meet another path end
    ends = {}
    for p, _, _ in roads:
        for e in (p[0], p[-1]):
            k = (round(e[0] * 1000), round(e[1] * 1000))
            ends[k] = ends.get(k, 0) + 1
    shared = sum(c for c in ends.values() if c > 1)
    on_rim = sum(c for k, c in ends.items() if c == 1 and abs(math.hypot(k[0], k[1]) / 1000 - radius) < 0.01)
    print(f"path ends {2 * len(roads)}: {shared} shared with another path, {on_rim} on the crop circle, "
          f"{2 * len(roads) - shared - on_rim} dead ends")

    # alignment
    tris = np.concatenate(tris)
    q = np.array([pt for p, _, _ in roads for pt in p])
    cls = np.array([props.get("class") for p, props, _ in roads for _ in p])
    d = np.concatenate([dist_to_triangles(q[i:i + 400], tris) for i in range(0, len(q), 400)])
    print(f"ALIGNMENT against {len(tris)} road-layer triangles: {int((d == 0).sum())} of {len(d)} points on a ribbon "
          f"({(d == 0).mean() * 100:.1f}%), distance off the ribbon: median {np.median(d):.2f} m, "
          f"p99 {np.percentile(d, 99):.2f} m, max {d.max():.2f} m")
    for c in sorted(set(cls)):
        m = cls == c
        ws = sorted({w for _, props, w in roads if props.get("class") == c})
        print(f"  {c:<10} {int(m.sum()):>5} points, {(d[m] == 0).mean() * 100:5.1f}% on a ribbon, max off {d[m].max():.2f} m, "
              f"widths {ws[0]:.1f}..{ws[-1]:.1f} m")
    print("WIDTHS " + " ".join(f"{w:.1f}" for w in sorted(w for _, _, w in roads)[::max(1, len(roads) // 12)]))


if __name__ == "__main__":
    main()
