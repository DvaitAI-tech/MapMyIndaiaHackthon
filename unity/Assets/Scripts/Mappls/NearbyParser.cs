// Reads the answer of GET /v1/search/nearby. Pure .NET, no UnityEngine.
//
// Shape (live API, 2026-12-10): { "items": [ { "id", "name", "category", "categoryLabel",
// "location": { "lat", "lng" }, "address": { "formatted", ... }, "hoursToday", "distanceM", ... } ] }
// A field the API does not know is ABSENT, not null; both are treated as "not there".
// Only the fields PlaceInfo needs are read; everything else is ignored, so added fields are harmless.
// Linq-to-JSON only (no reflection-based deserialisation), which is safe under IL2CPP.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ArMap.Mappls
{
    public static class NearbyParser
    {
        /// <summary>Places in the order the API gave them (nearest first), with Id, Name, Category,
        /// Address, Hours and Position set; X, Z and DistanceM are left for the caller, who knows
        /// the centre. An item without an id, a name or a usable location is dropped.
        /// Throws MapplsException when the body is not a nearby answer at all.</summary>
        public static List<PlaceInfo> Parse(byte[] body)
        {
            if (body == null || body.Length == 0)
                throw new MapplsException("Mappls sent an empty answer to the place search.");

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
                throw new MapplsException("The place search answer could not be read (" + e.Message + ").", e);
            }

            JArray items = root is JObject rootObject ? rootObject["items"] as JArray : null;
            if (items == null)
                throw new MapplsException("The place search answer has no list of places; the Mappls API may have changed.");

            var places = new List<PlaceInfo>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                if (!(items[i] is JObject item)) continue;
                string id = Text(item["id"]);
                string name = Text(item["name"]);
                if (id == null || name == null) continue;
                if (!(item["location"] is JObject location)) continue;
                if (!Number(location["lat"], out double lat) || !Number(location["lng"], out double lng)) continue;
                if (Math.Abs(lat) > 90.0 || Math.Abs(lng) > 180.0) continue;

                places.Add(new PlaceInfo
                {
                    Id = id,
                    Name = name,
                    Category = Text(item["categoryLabel"]) ?? TidyCategoryKey(Text(item["category"])),
                    Address = item["address"] is JObject address ? Text(address["formatted"]) : null,
                    Hours = Text(item["hoursToday"]),
                    Position = new GeoPoint(lat, lng),
                });
            }
            return places;
        }

        /// <summary>Display text from a category key when the API sends no label:
        /// "food.fast_food" becomes "Fast food". Null stays null.</summary>
        public static string TidyCategoryKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            string last = key.Substring(key.LastIndexOf('.') + 1).Replace('_', ' ').Trim();
            if (last.Length == 0) return null;
            return char.ToUpperInvariant(last[0]) + last.Substring(1);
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
