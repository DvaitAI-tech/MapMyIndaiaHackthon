// Reads the answer of GET /v1/search/text. Pure .NET, no UnityEngine.
//
// Shape (live API, 2026-12-21): { "items": [ { "id", "name", "kind" (poi, locality, street),
// "location": { "lat", "lng" }, "address": { "formatted", "where", "locality", "city", "district",
// "state", ... }, "distanceM", ... } ], "nextCursor" }. Nothing matched: { "items": [] }.
// The items have the shape of the nearby search. A field the API does not know is ABSENT, not
// null; both are treated as "not there". Only what PlaceMatch needs is read.
// `location` is the place itself; `access.location` (its entrance) is deliberately not used.
// Linq-to-JSON only (no reflection-based deserialisation), which is safe under IL2CPP.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ArMap.Mappls
{
    public static class PlaceSearchParser
    {
        /// <summary>Matches in the order the API gave them (best first). An item without a name or
        /// without a usable location is dropped; an item without an id is kept with Id null.
        /// Throws MapplsException when the body is not a search answer at all.</summary>
        public static List<PlaceMatch> Parse(byte[] body)
        {
            if (body == null || body.Length == 0)
                throw new MapplsException("Mappls sent an empty answer to the search.");

            JToken root;
            try
            {
                using (var stream = new MemoryStream(body, false))
                using (var text = new StreamReader(stream, Encoding.UTF8))
                using (var reader = new JsonTextReader(text))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    reader.FloatParseHandling = FloatParseHandling.Double;
                    root = JToken.ReadFrom(reader);
                }
            }
            catch (Exception e) when (!(e is MapplsException))
            {
                throw new MapplsException("The search answer could not be read.", e);
            }

            JArray items = root is JObject rootObject ? rootObject["items"] as JArray : null;
            if (items == null)
                throw new MapplsException("The search answer has no list of places; the Mappls API may have changed.");

            var matches = new List<PlaceMatch>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                if (!(items[i] is JObject item)) continue;
                string name = Text(item["name"]);
                if (name == null) continue;
                if (!(item["location"] is JObject location)) continue;
                if (!Number(location["lat"], out double lat) || !Number(location["lng"], out double lng)) continue;
                if (Math.Abs(lat) > 90.0 || Math.Abs(lng) > 180.0) continue;

                matches.Add(new PlaceMatch
                {
                    Id = Text(item["id"]),
                    Name = name,
                    Address = AddressLine(item["address"] as JObject, name),
                    Position = new GeoPoint(lat, lng),
                });
            }
            return matches;
        }

        /// <summary>The formatted address; without one, the API's short `where` line; without that,
        /// the locality, city, district and state that are there, joined with commas (a part equal
        /// to the name or to the part before it is left out).
        /// Null when the item gives nothing.</summary>
        static string AddressLine(JObject address, string name)
        {
            if (address == null) return null;
            string formatted = Text(address["formatted"]);
            if (formatted != null) return formatted;
            string where = Text(address["where"]); // "New Delhi, Delhi": the API's own short form
            if (where != null) return where;

            StringBuilder line = null;
            string previous = name;
            string[] keys = { "locality", "city", "district", "state" };
            for (int i = 0; i < keys.Length; i++)
            {
                string part = Text(address[keys[i]]);
                if (part == null || string.Equals(part, previous, StringComparison.OrdinalIgnoreCase)) continue;
                if (line == null) line = new StringBuilder();
                else line.Append(", ");
                line.Append(part);
                previous = part;
            }
            return line == null ? null : line.ToString();
        }

        /// <summary>The trimmed string, or null when the token is absent, null, not a string or blank.</summary>
        static string Text(JToken token)
        {
            if (token == null || token.Type != JTokenType.String) return null;
            string value = ((string)token).Trim();
            return value.Length == 0 ? null : value;
        }

        static bool Number(JToken token, out double value)
        {
            value = 0;
            if (token == null || (token.Type != JTokenType.Float && token.Type != JTokenType.Integer)) return false;
            value = (double)token;
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
