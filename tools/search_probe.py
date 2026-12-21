"""Probe of the Mappls World typed search: which endpoint, with which key, ranks what.

Usage:  python tools/search_probe.py [--key msk|mpk] [--bundle ID] [--near lat,lng] [--limit N]
                                     [--endpoint text|autosuggest|geocode] [--fields] [QUERY ...]

Per query: HTTP status, cache and rate-limit headers, the item count and the top matches
(name, lat, lng, address line). --fields also prints the union of the field paths of the items.
One request per query; nothing is written to disk. The key is read from .env, never printed,
and any echo of it in a response is masked.
"""
import json
import sys

from places_probe import SHOWN_HEADERS, get, load_key, mask, walk

DEFAULT_QUERIES = ["India Gate", "Connaught Place", "Gateway of India Mumbai", "MapmyIndia Head Office"]
PATHS = {"text": "/v1/search/text", "autosuggest": "/v1/search/autosuggest", "geocode": "/v1/geocode"}


def main():
    args = sys.argv[1:]

    def option(name, default=None):
        if name in args:
            i = args.index(name)
            value = args[i + 1]
            del args[i:i + 2]
            return value
        return default

    which = option("--key", "mpk")
    bundle = option("--bundle")
    near = option("--near", "28.550716,77.268928")
    limit = option("--limit", "3")
    endpoint = option("--endpoint", "text")
    fields = "--fields" in args
    if fields:
        args.remove("--fields")
    queries = args or DEFAULT_QUERIES

    key = load_key("MAPPLS_SECRET_KEY" if which == "msk" else "MAPPLS_PUBLISHABLE_KEY")
    print(f"key type {key[:4]}*** (masked), bundle header: {bundle or '<not sent>'}, endpoint {PATHS[endpoint]}, near {near}")

    for query in queries:
        params = {"q": query, "limit": limit}
        if near and near != "none":
            params["near"] = near
        status, headers, body, text = get(PATHS[endpoint], params, key, bundle)
        print(f"\n=== {query!r} -> HTTP {status}")
        for name in SHOWN_HEADERS:
            if name in headers:
                print(f"  {name}: {mask(headers[name])}")
        if status != 200 or not isinstance(body, dict):
            print("  body:", mask(text[:400]))
            continue
        print("  top-level keys:", sorted(body.keys()))
        items = body.get("items")
        if not isinstance(items, list):
            print("  no items[]:", mask(text[:400]))
            continue
        print(f"  items: {len(items)}")
        for item in items:
            loc = item.get("location") or {}
            address = item.get("address") or {}
            line = address.get("formatted") if isinstance(address, dict) else address
            print("   ", mask(json.dumps([item.get("name"), loc.get("lat"), loc.get("lng"), item.get("kind"),
                                          item.get("distanceM"), line], ensure_ascii=False)))
        if fields:
            seen = {}
            for item in items:
                walk(item, "", seen)
            for path in sorted(p for p in seen if p):
                e = seen[path]
                sample = "" if e["sample"] is None else "  e.g. " + mask(json.dumps(e["sample"], ensure_ascii=False))[:90]
                print(f"    {path:<28} {'/'.join(sorted(e['types'])):<14} in {e['count']:>3}{sample}")


if __name__ == "__main__":
    main()
