// Stand-in for the Mappls text search, for the fake-data mode and the Editor: a fixed list of
// Delhi places matched by "contains", nearest to `near` first. The fake scene source draws the
// same boxes at any centre, so every match can be loaded.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ArMap.Mappls;

namespace ArMap.App
{
    public sealed class FakePlaceSearch : IPlaceSearch
    {
        struct Entry
        {
            public string Name, Address;
            public double Lat, Lng;
            public Entry(string name, string address, double lat, double lng)
            {
                Name = name; Address = address; Lat = lat; Lng = lng;
            }
        }

        static readonly Entry[] Entries =
        {
            new Entry("MapmyIndia Head Office", "Okhla Phase 3, New Delhi", 28.550716, 77.268928),
            new Entry("Lotus Temple", "Bahapur, Kalkaji, New Delhi", 28.553492, 77.258826),
            new Entry("Nehru Place Market", "Nehru Place, New Delhi", 28.549507, 77.251633),
            new Entry("India Gate", "Kartavya Path, New Delhi", 28.612912, 77.229510),
            new Entry("Connaught Place", "New Delhi", 28.631451, 77.216667),
            new Entry("Red Fort", "Netaji Subhash Marg, Old Delhi", 28.656159, 77.241020),
            new Entry("Qutub Minar", "Mehrauli, New Delhi", 28.524428, 77.185456),
            new Entry("Delhi Haat", "INA, New Delhi", 28.573315, 77.208680),
        };

        public static int TotalCount => Entries.Length;

        public Task<IReadOnlyList<PlaceMatch>> SearchAsync(string query, GeoPoint near, int maxCount, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var matches = new List<PlaceMatch>();
            string text = query == null ? string.Empty : query.Trim();
            if (text.Length >= 2 && maxCount > 0)
            {
                for (int i = 0; i < Entries.Length; i++)
                {
                    Entry e = Entries[i];
                    if (e.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0
                        && e.Address.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    matches.Add(new PlaceMatch { Id = "fake-search-" + i, Name = e.Name, Address = e.Address, Position = new GeoPoint(e.Lat, e.Lng) });
                }
                matches.Sort((a, b) => DistanceSquared(a.Position, near).CompareTo(DistanceSquared(b.Position, near)));
                if (matches.Count > maxCount) matches.RemoveRange(maxCount, matches.Count - maxCount);
            }
            return Task.FromResult<IReadOnlyList<PlaceMatch>>(matches);
        }

        // Good enough to order a handful of points in one city.
        static double DistanceSquared(GeoPoint a, GeoPoint b)
        {
            double dLat = a.Lat - b.Lat;
            double dLng = (a.Lng - b.Lng) * Math.Cos(b.Lat * Math.PI / 180.0);
            return dLat * dLat + dLng * dLng;
        }
    }
}
