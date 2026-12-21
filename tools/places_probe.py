"""Probe of the Mappls World nearby search: response shape, headers, limits, key types.

Usage:  python tools/places_probe.py [lat lng] [--radius 50,150,500] [--key msk|mpk] [--bundle ID]
                                     [--limit N] [--category KEY] [--items]
        python tools/places_probe.py --get "/v1/places/<id>" [--key msk|mpk] [--bundle ID] [--full]

--get PATH  one GET of any JSON endpoint (query string allowed) instead of the nearby calls:
            status, headers and the field paths of the answer; --full prints the (masked) body.

Prints, per radius: HTTP status, the cache and rate-limit headers, the item count, and the union
of every field path seen with its JSON type and one sample value. --items also lists each place
(name, category, lat/lng, distanceM). Nothing is written to disk: responses must not outlive
their cache lifetime. The key is read from .env and never printed; any echo of it in a response
is masked before printing.
"""
import gzip
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request

API = "https://api.mappls.world"
KEY_PATTERN = re.compile(r"m[sp]k_[A-Za-z0-9_\-]+")
SHOWN_HEADERS = ("cache-control", "age", "etag", "vary", "content-type", "content-encoding",
                 "x-ratelimit-limit", "x-ratelimit-remaining", "x-ratelimit-reset", "retry-after",
                 "x-mappls-release", "x-request-id")


def mask(text):
    return KEY_PATTERN.sub(lambda m: m.group(0)[:4] + "***", text)


def load_key(name):
    value = os.environ.get(name)
    if value:
        return value.strip()
    env = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), ".env")
    with open(env, encoding="utf-8") as f:
        for line in f:
            if line.startswith(name + "="):
                return line.split("=", 1)[1].strip()
    raise SystemExit(f"{name} not found in environment or .env")


def get(path, params, key, bundle=None):
    """Returns (status, headers dict lower-cased, parsed JSON or None, raw text)."""
    url = f"{API}{path}" + (f"?{urllib.parse.urlencode(params)}" if params else "")
    headers = {"X-Mappls-Key": key, "Accept-Encoding": "gzip", "Accept": "application/json"}
    if bundle:
        headers["X-Mappls-Bundle-Id"] = bundle
    req = urllib.request.Request(url, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=30) as res:
            status, hdrs, data = res.status, res.headers, res.read()
    except urllib.error.HTTPError as e:
        status, hdrs, data = e.code, e.headers, e.read()
    if data[:2] == b"\x1f\x8b":
        data = gzip.decompress(data)
    text = data.decode("utf-8", "replace")
    try:
        body = json.loads(text)
    except ValueError:
        body = None
    return status, {k.lower(): v for k, v in hdrs.items()}, body, text


def walk(value, path, seen):
    kind = ("null" if value is None else "bool" if isinstance(value, bool) else
            "number" if isinstance(value, (int, float)) else "string" if isinstance(value, str) else
            "array" if isinstance(value, list) else "object")
    entry = seen.setdefault(path, {"types": set(), "count": 0, "sample": None})
    entry["types"].add(kind)
    entry["count"] += 1
    if kind in ("bool", "number", "string") and entry["sample"] is None:
        entry["sample"] = value
    if isinstance(value, dict):
        for k, v in value.items():
            walk(v, f"{path}.{k}" if path else k, seen)
    elif isinstance(value, list):
        for v in value:
            walk(v, path + "[]", seen)


def main():
    args = sys.argv[1:]

    def option(name, default=None):
        if name in args:
            i = args.index(name)
            value = args[i + 1]
            del args[i:i + 2]
            return value
        return default

    radii = [int(v) for v in option("--radius", "50,150,500").split(",")]
    which = option("--key", "msk")
    bundle = option("--bundle")
    limit = option("--limit")
    category = option("--category")
    path = option("--get")
    full = "--full" in args
    if full:
        args.remove("--full")
    show_items = "--items" in args
    if show_items:
        args.remove("--items")
    lat, lng = (float(args[0]), float(args[1])) if len(args) >= 2 else (28.550716, 77.268928)

    key = load_key("MAPPLS_SECRET_KEY" if which == "msk" else "MAPPLS_PUBLISHABLE_KEY")
    print(f"key type {key[:4]}*** (masked), bundle header: {bundle or '<not sent>'}")

    if path:
        route, _, query = path.partition("?")
        status, headers, body, text = get(route, dict(urllib.parse.parse_qsl(query)), key, bundle)
        print()
        print(f"=== GET {mask(path)} -> HTTP {status}")
        for name in SHOWN_HEADERS:
            if name in headers:
                print(f"  {name}: {mask(headers[name])}")
        if body is None or status != 200:
            print("  body:", mask(text[:600]))
            return
        if full:
            print(mask(json.dumps(body, ensure_ascii=False, indent=1)))
            return
        seen = {}
        walk(body, "", seen)
        for p in sorted(x for x in seen if x):
            e = seen[p]
            sample = "" if e["sample"] is None else "  e.g. " + mask(json.dumps(e["sample"], ensure_ascii=False))[:90]
            print(f"    {p:<34} {'/'.join(sorted(e['types'])):<14}{sample}")
        return

    for radius in radii:
        params = {"near": f"{lat},{lng}", "radius": radius}
        if limit:
            params["limit"] = limit
        if category:
            params["category"] = category
        status, headers, body, text = get("/v1/search/nearby", params, key, bundle)
        print(f"\n=== nearby near={lat},{lng} radius={radius}"
              f"{' limit=' + limit if limit else ''}{' category=' + category if category else ''} -> HTTP {status}")
        for name in SHOWN_HEADERS:
            if name in headers:
                print(f"  {name}: {mask(headers[name])}")
        if status != 200 or not isinstance(body, dict):
            print("  body:", mask(text[:600]))
            continue
        print("  top-level keys:", sorted(body.keys()))
        items = body.get("items") or []
        print(f"  items: {len(items)}")
        seen = {}
        for item in items:
            walk(item, "", seen)
        for path in sorted(p for p in seen if p):
            e = seen[path]
            sample = "" if e["sample"] is None else "  e.g. " + mask(json.dumps(e["sample"], ensure_ascii=False))[:90]
            print(f"    {path:<28} {'/'.join(sorted(e['types'])):<14} in {e['count']:>3}{sample}")
        if show_items:
            for item in items:
                loc = item.get("location") or {}
                print("   ", mask(json.dumps([item.get("name"), item.get("category"), item.get("categoryLabel"),
                                              loc.get("lat"), loc.get("lng"), item.get("distanceM"),
                                              item.get("hoursToday"), item.get("id")], ensure_ascii=False)))


if __name__ == "__main__":
    main()
