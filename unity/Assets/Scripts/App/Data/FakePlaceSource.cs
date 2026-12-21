// Stand-in for the Mappls places call, matching FakeSceneSource: every place but one sits on
// one of its boxes, three share a box (crowding), one is on the road (ground level), one has a
// long name and two have no category. Positions are in the contract's local frame.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ArMap.Mappls;

namespace ArMap.App
{
    public sealed class FakePlaceSource : IPlaceSource
    {
        struct Entry
        {
            public string Name, Category, Hours;
            public float X, Z;
            public Entry(string name, string category, float x, float z, string hours = null)
            {
                Name = name; Category = category; X = x; Z = z; Hours = hours;
            }
        }

        static readonly Entry[] Entries =
        {
            new Entry("Metro Gate 2", null, 6f, -10f),                                  // on the road
            new Entry("City ATM", "ATM", 11f, 23f, "Open 24 hours"),                    // box at (14, 26), 36 m
            new Entry("Skyline Co-working", "Office", 14f, 26f, "9 am – 8 pm"),         // same box
            new Entry("Rooftop Bistro", "Restaurant", 17f, 28f, "12 pm – 11 pm"),       // same box
            new Entry("Okhla Chai Point", "Cafe", -12f, 30f, "8 am – 9 pm"),            // box 9 m
            new Entry("Book Nook", "Bookshop", -8f, -30f),                              // box 6 m
            new Entry("Print & Copy Hub", null, 20f, -24f),                             // box 18 m
            new Entry("Corner Pharmacy", "Pharmacy", 34f, 6f, "Open 24 hours"),         // box 12 m
            new Entry("Tower Dental Clinic", "Clinic", -30f, -18f, "10 am – 6 pm"),     // box 45 m
            new Entry("Green Grocer", "Grocery", -30f, 24f),                            // box 24 m
            new Entry("Shri Balaji Electronics and Mobile Repair Centre Pvt Ltd", "Electronics and appliance store", -24f, 19f), // same box as Green Grocer
        };

        public static int TotalCount => Entries.Length;

        public Task<IReadOnlyList<PlaceInfo>> LoadNearbyAsync(GeoPoint centre, float radiusM, int maxCount, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var places = new List<PlaceInfo>(Entries.Length);
            double metresPerDegLat = 111320.0;
            double metresPerDegLng = 111320.0 * Math.Cos(centre.Lat * Math.PI / 180.0);
            for (int i = 0; i < Entries.Length; i++)
            {
                Entry e = Entries[i];
                float distance = (float)Math.Sqrt(e.X * e.X + e.Z * e.Z);
                if (distance > radiusM) continue;
                places.Add(new PlaceInfo
                {
                    Id = "fake-" + i,
                    Name = e.Name,
                    Category = e.Category,
                    Address = "Okhla Phase 3, New Delhi",
                    Hours = e.Hours,
                    Position = new GeoPoint(centre.Lat + e.Z / metresPerDegLat, centre.Lng + e.X / metresPerDegLng),
                    X = e.X,
                    Z = e.Z,
                    DistanceM = distance,
                });
            }
            places.Sort((a, b) => a.DistanceM.CompareTo(b.DistanceM));
            if (maxCount < 0) maxCount = 0;
            if (places.Count > maxCount) places.RemoveRange(maxCount, places.Count - maxCount);
            return Task.FromResult<IReadOnlyList<PlaceInfo>>(places);
        }
    }
}
