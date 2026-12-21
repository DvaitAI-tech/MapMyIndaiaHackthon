// Runs the real place search against the live API and lists the top matches.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace ArMap.Mappls.Harness
{
    static class SearchCheck
    {
        public static void Run(MapplsPlaceSearch search, List<string> queries, GeoPoint near)
        {
            Console.WriteLine();
            Console.WriteLine("--- place search, biased towards " + near);
            foreach (string query in queries)
            {
                int before = search.RequestCount;
                try
                {
                    IReadOnlyList<PlaceMatch> matches = search.SearchAsync(query, near, 3, CancellationToken.None).GetAwaiter().GetResult();
                    Console.WriteLine("\"" + query + "\": " + matches.Count + " matches, requests sent " + (search.RequestCount - before));
                    foreach (PlaceMatch m in matches)
                        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  {0,10:F6} {1,10:F6}  {2} | {3} | id {4}",
                            m.Position.Lat, m.Position.Lng, m.Name, m.Address ?? "<no address>", m.Id == null ? "<none>" : "present"));
                }
                catch (MapplsException e)
                {
                    Console.WriteLine("\"" + query + "\": MapplsException: " + e.Message);
                }
            }
        }
    }
}
