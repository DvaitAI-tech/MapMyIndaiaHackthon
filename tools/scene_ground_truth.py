"""Ground truth for the C# scene decoder: per layer+material triangle and vertex counts of a
crop, including neighbour tiles, plus a building-height check.

Built on the verified functions of scene_tile_to_glb.py (parse, batch_mesh, tile_fraction);
only the multi-tile loop is new. Output has the same shape as the C# harness
(tools/mappls-harness) so the two can be diffed.

Usage:  python tools/scene_ground_truth.py lat lng radius_m [--tile-dir DIR] [--margin M]

--margin M      a neighbour tile is used when the centre is closer than radius + M to the shared
                edge. Default 80, the same as MapplsSceneSource.DefaultOverhangMarginM: buildings
                are stored whole in one tile and hang over the edge. 0 = plain radius rule.

--tile-dir DIR  read decompressed tiles named 14_<x>_<y>.mst from DIR instead of fetching
                (the C# harness writes them with --dump-dir, so both decode the same bytes
                and no extra request is spent). A tile missing from DIR is fetched.
                Delete DIR afterwards: responses must not outlive their cache lifetime.
"""
import math
import os
import sys

import numpy as np

from scene_tile_to_glb import MESH_LAYERS, ZOOM, batch_mesh, fetch_tile, load_key, parse, tile_fraction


def load_tile(tile_dir, x, y):
    if tile_dir:
        path = os.path.join(tile_dir, f"{ZOOM}_{x}_{y}.mst")
        if os.path.exists(path):
            with open(path, "rb") as f:
                return parse(f.read())
    return parse(fetch_tile(load_key(), ZOOM, x, y))


def main():
    args = sys.argv[1:]
    tile_dir = None
    if "--tile-dir" in args:
        i = args.index("--tile-dir")
        tile_dir = args[i + 1]
        del args[i:i + 2]
    margin = 80.0
    if "--margin" in args:
        i = args.index("--margin")
        margin = float(args[i + 1])
        del args[i:i + 2]
    lat, lng, radius = (float(v) for v in args[:3])

    fx, fy = tile_fraction(lat, lng, ZOOM)
    tx, ty = int(fx), int(fy)
    header, blob = load_tile(tile_dir, tx, ty)
    extent = header["extentM"]
    print(f"centre tile {ZOOM}/{tx}/{ty} v{header['v']}.{header.get('minor')} extent {extent} m, "
          f"centre at local ({(fx - tx) * extent:.2f}, {(fy - ty) * extent:.2f})")

    # Tiles of the 3x3 neighbourhood whose square lies within radius + margin of the centre
    # (distance measured in metres with the centre tile's extent).
    tiles = []
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            gx = (fx - tx) * extent if dx < 0 else (tx + 1 - fx) * extent if dx > 0 else 0.0
            gy = (fy - ty) * extent if dy < 0 else (ty + 1 - fy) * extent if dy > 0 else 0.0
            if math.hypot(gx, gy) <= radius + margin:
                tiles.append((tx + dx, ty + dy))
    print("tiles:", " ".join(f"{x}/{y}" for x, y in tiles))

    tri_count, vert_count, max_h = {}, {}, 0.0
    for x, y in tiles:
        h, b = (header, blob) if (x, y) == (tx, ty) else load_tile(tile_dir, x, y)
        e = h["extentM"]
        cx, cz = (fx - x) * e, (fy - y) * e  # the centre in this tile's own frame
        for batch in h["batches"]:
            if batch["layer"] not in MESH_LAYERS:
                continue
            pos, tri = batch_mesh(batch, b)
            if batch.get("absolute"):
                pos = pos - [0, pos[:, 1].min(), 0]
            centroid = pos[tri].mean(axis=1)
            keep = np.hypot(centroid[:, 0] - cx, centroid[:, 2] - cz) <= radius
            if not keep.any():
                continue
            used = np.unique(tri[keep])
            key = (batch["layer"], batch["material"])
            tri_count[key] = tri_count.get(key, 0) + int(keep.sum())
            vert_count[key] = vert_count.get(key, 0) + len(used)
            max_h = max(max_h, float(pos[used][:, 1].max()))

    for line in sorted(f"{k[0]:<9} {k[1]:<24} {tri_count[k]:>6} triangles {vert_count[k]:>6} vertices" for k in tri_count):
        print(line)
    print(f"TOTAL {sum(vert_count.values())} vertices, {sum(tri_count.values())} triangles, {len(tri_count)} layer meshes")
    print(f"MaxHeightM {np.float32(max_h):.2f}")

    # Building heights in the centre tile: top y of each feature's index range against header h.
    checked = equal = 0
    worst = 0.0
    for batch in header["batches"]:
        if batch["layer"] != "building":
            continue
        pos, tri = batch_mesh(batch, blob)
        flat = tri.reshape(-1)
        for f in batch.get("features", []):
            if f.get("in", 0) <= 0 or f.get("h") is None:
                continue
            top = pos[flat[f["i0"]:f["i0"] + f["in"]], 1].max()
            checked += 1
            equal += abs(top - f["h"]) < 1e-6
            worst = max(worst, abs(top - f["h"]))
    print(f"building heights in centre tile: {checked} features checked, {equal} with top y == h "
          f"(within 1e-6 m), worst difference {worst:.4f} m")


if __name__ == "__main__":
    main()
