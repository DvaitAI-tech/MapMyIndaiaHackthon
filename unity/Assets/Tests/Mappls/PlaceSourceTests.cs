// Edit-mode tests for the place source. No network: the answer is a hand-written fixture in the
// shape of GET /v1/search/nearby (not a stored API response).
// The same file runs under plain NUnit outside Unity (tools/mappls-harness/tests).
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ArMap.Mappls.Tests
{
    public class PlaceSourceTests
    {
        static readonly GeoPoint Okhla = new GeoPoint(28.550716, 77.268928);

        // Deliberately NOT in distance order, with fields the parser must ignore, and with five
        // items that must be dropped (no name, blank name, no location, null location, no id).
        // Distances from Okhla in the local frame: Alpha 0, Bravo 30.12, Delta 38.73, Charlie 53.71,
        // Echo 1042.9 (reference projection, tools/scene_tile_to_glb.py with the tile's extentM).
        const string Fixture = @"{
          ""items"": [
            { ""id"": ""MPTESTCHARLIE1"", ""pin"": ""ABC123"", ""kind"": ""poi"", ""name"": ""Charlie Works"",
              ""category"": ""auto.repair"", ""location"": { ""lat"": 28.551186, ""lng"": 77.268804 },
              ""address"": { ""locality"": ""Test Estate"" }, ""distanceM"": 54 },
            { ""id"": ""MPTESTALPHA001"", ""pin"": ""ABC124"", ""digipin"": ""39J-000-0000"", ""kind"": ""poi"",
              ""name"": ""  Alpha Office  "", ""category"": ""office.company"", ""categoryLabel"": ""Office"",
              ""location"": { ""lat"": 28.550716, ""lng"": 77.268928 },
              ""address"": { ""formatted"": ""1 Test Road, Test Estate, New Delhi 110020"", ""city"": ""New Delhi"" },
              ""access"": { ""kind"": ""entry"", ""location"": { ""lat"": 28.6, ""lng"": 77.3 } },
              ""openNow"": true, ""hoursToday"": ""Open · closes 6 pm"", ""distanceM"": 0,
              ""rating"": { ""value"": 4.5, ""count"": 2 }, ""badges"": [""ev""], ""somethingNew"": { ""a"": [1, null] } },
            { ""id"": ""MPTESTNONAME01"", ""location"": { ""lat"": 28.5507, ""lng"": 77.2689 } },
            { ""id"": ""MPTESTBLANK001"", ""name"": ""   "", ""location"": { ""lat"": 28.5507, ""lng"": 77.2689 } },
            { ""id"": ""MPTESTNOLOC001"", ""name"": ""Nowhere"" },
            { ""id"": ""MPTESTNULLLOC1"", ""name"": ""Null Island Cafe"", ""location"": { ""lat"": null, ""lng"": 77.2689 } },
            { ""name"": ""No Id"", ""location"": { ""lat"": 28.5507, ""lng"": 77.2689 } },
            { ""id"": ""MPTESTBRAVO001"", ""name"": ""Bravo Centre"", ""category"": ""civic.government"",
              ""categoryLabel"": ""Government office"", ""location"": { ""lat"": 28.550716, ""lng"": 77.269236 },
              ""address"": { ""formatted"": """" }, ""openNow"": null, ""hoursToday"": null, ""distanceM"": 30 },
            { ""id"": ""MPTESTECHO0001"", ""name"": ""Echo Temple"", ""category"": ""sight.place_of_worship"",
              ""location"": { ""lat"": 28.553302, ""lng"": 77.258677 }, ""address"": { ""formatted"": ""Far Away"" } },
            { ""id"": ""MPTESTDELTA001"", ""name"": ""Delta Pharma"", ""categoryLabel"": ""Office"",
              ""location"": { ""lat"": 28.550493, ""lng"": 77.268624 } },
            ""not an object""
          ]
        }";

        sealed class FakeJsonFetcher : IJsonFetcher
        {
            public readonly List<string> Urls = new List<string>();
            public long Status = 200;
            public string Body = Fixture;
            public double MaxAge;

            public Task<JsonFetchResult> GetJsonAsync(string url, CancellationToken ct)
            {
                lock (Urls) Urls.Add(url);
                if (ct.IsCancellationRequested) return Task.FromCanceled<JsonFetchResult>(ct);
                return Task.FromResult(new JsonFetchResult(Status, Body == null ? null : Encoding.UTF8.GetBytes(Body), MaxAge));
            }
        }

        static IReadOnlyList<PlaceInfo> Load(IPlaceSource source, GeoPoint centre, float radius, int maxCount)
        {
            // Off the test thread so nothing depends on Unity's synchronization context.
            return Task.Run(() => source.LoadNearbyAsync(centre, radius, maxCount, CancellationToken.None)).GetAwaiter().GetResult();
        }

        static string[] Names(IReadOnlyList<PlaceInfo> places)
        {
            var names = new string[places.Count];
            for (int i = 0; i < names.Length; i++) names[i] = places[i].Name;
            return names;
        }

        // ---- parsing -------------------------------------------------------------------------------

        [Test]
        public void Parse_ReadsThePlaceFields_AndDropsUnusableItems()
        {
            List<PlaceInfo> places = NearbyParser.Parse(Encoding.UTF8.GetBytes(Fixture));
            Assert.That(Names(places), Is.EqualTo(new[] { "Charlie Works", "Alpha Office", "Bravo Centre", "Echo Temple", "Delta Pharma" }));

            PlaceInfo alpha = places[1];
            Assert.That(alpha.Id, Is.EqualTo("MPTESTALPHA001"));
            Assert.That(alpha.Category, Is.EqualTo("Office"));
            Assert.That(alpha.Address, Is.EqualTo("1 Test Road, Test Estate, New Delhi 110020"));
            Assert.That(alpha.Hours, Is.EqualTo("Open · closes 6 pm"));
            Assert.That(alpha.Position.Lat, Is.EqualTo(28.550716));
            Assert.That(alpha.Position.Lng, Is.EqualTo(77.268928), "the place's own location, not its access point");

            PlaceInfo charlie = places[0];
            Assert.That(charlie.Category, Is.EqualTo("Repair"), "no label: tidied from the key auto.repair");
            Assert.That(charlie.Address, Is.Null, "an address without a formatted line");
            Assert.That(charlie.Hours, Is.Null, "absent");

            PlaceInfo bravo = places[2];
            Assert.That(bravo.Address, Is.Null, "an empty formatted line");
            Assert.That(bravo.Hours, Is.Null, "null is treated like absent");
            Assert.That(places[4].Category, Is.EqualTo("Office"));
            Assert.That(places[4].Address, Is.Null);
        }

        [Test]
        public void Parse_AnEmptyArea_IsAnEmptyList()
        {
            Assert.That(NearbyParser.Parse(Encoding.UTF8.GetBytes("{\"items\":[]}")), Is.Empty);
        }

        [Test]
        public void Parse_RefusesWhatIsNotANearbyAnswer()
        {
            Assert.Throws<MapplsException>(() => NearbyParser.Parse(null));
            Assert.Throws<MapplsException>(() => NearbyParser.Parse(new byte[0]));
            Assert.Throws<MapplsException>(() => NearbyParser.Parse(Encoding.UTF8.GetBytes("<html>busy</html>")));
            Assert.Throws<MapplsException>(() => NearbyParser.Parse(Encoding.UTF8.GetBytes("{\"items\":[{\"id\":")));
            Assert.Throws<MapplsException>(() => NearbyParser.Parse(Encoding.UTF8.GetBytes("[]")));
            Assert.Throws<MapplsException>(() => NearbyParser.Parse(Encoding.UTF8.GetBytes("{\"error\":{\"code\":\"internal\"}}")));
            Assert.Throws<MapplsException>(() => NearbyParser.Parse(Encoding.UTF8.GetBytes("{\"items\":{}}")));
        }

        [Test]
        public void CategoryKey_IsTidiedIntoDisplayText()
        {
            Assert.That(NearbyParser.TidyCategoryKey("food.fast_food"), Is.EqualTo("Fast food"));
            Assert.That(NearbyParser.TidyCategoryKey("food.cafe"), Is.EqualTo("Cafe"));
            Assert.That(NearbyParser.TidyCategoryKey("atm"), Is.EqualTo("Atm"));
            Assert.That(NearbyParser.TidyCategoryKey("food."), Is.Null);
            Assert.That(NearbyParser.TidyCategoryKey(""), Is.Null);
            Assert.That(NearbyParser.TidyCategoryKey(null), Is.Null);
        }

        // ---- frame ---------------------------------------------------------------------------------

        [Test]
        public void TileExtent_IsTheWidthAtTheTilesCentreLatitude()
        {
            // The Okhla tile's header says extentM 2148.64 (north edge would be 2148.44, south 2148.83).
            Assert.That(TileMath.TileExtentM(6835, 14), Is.EqualTo(2148.637).Within(0.001));
        }

        [Test]
        public void GeoToLocal_MatchesTheReferenceProjection()
        {
            // Expected values: tile_fraction() of tools/scene_tile_to_glb.py times the header's extentM.
            TileMath.GeoToLocal(Okhla, Okhla, out double east, out double north);
            Assert.That(east, Is.EqualTo(0).Within(1e-9));
            Assert.That(north, Is.EqualTo(0).Within(1e-9));

            TileMath.GeoToLocal(Okhla, new GeoPoint(28.550716, 77.269236), out east, out north);
            Assert.That(east, Is.EqualTo(30.118).Within(0.005), "due east is +x");
            Assert.That(north, Is.EqualTo(0).Within(0.005));

            TileMath.GeoToLocal(Okhla, new GeoPoint(28.551186, 77.268804), out east, out north);
            Assert.That(east, Is.EqualTo(-12.126).Within(0.005));
            Assert.That(north, Is.EqualTo(52.323).Within(0.005), "north is +z");

            TileMath.GeoToLocal(Okhla, new GeoPoint(28.553302, 77.258677), out east, out north);
            Assert.That(east, Is.EqualTo(-1002.414).Within(0.01));
            Assert.That(north, Is.EqualTo(287.889).Within(0.01));
        }

        [Test]
        public void GeoToLocal_TakesTheShortWayAcrossTheAntimeridian()
        {
            TileMath.GeoToLocal(new GeoPoint(0, 179.9995), new GeoPoint(0, -179.9995), out double east, out double north);
            Assert.That(east, Is.EqualTo(111.3).Within(0.5), "0.001 degrees of longitude at the equator, eastwards");
            Assert.That(north, Is.EqualTo(0).Within(0.01));
        }

        [Test]
        public void Place_LandsOnTheSameSpotAsTheSceneGeometry()
        {
            // A ground triangle whose first vertex sits exactly at `spot`, in a tile whose header
            // states the documented extentM. The place source must put a place at `spot` on that vertex.
            GeoPoint centre = SceneDecodeTests.PointInTile(0.60, 0.25);
            GeoPoint spot = SceneDecodeTests.PointInTile(0.62, 0.23);
            double e = Math.Round(TileMath.TileExtentM(SceneDecodeTests.TY, TileMath.SceneZoom), 2); // headers carry 2 decimals
            double x = 0.62 * e, z = 0.23 * e;
            var tiles = new SceneDecodeTests.FakeFetcher();
            tiles.Put(SceneDecodeTests.TX, SceneDecodeTests.TY, SceneDecodeTests.Tile(1, e,
                new SceneDecodeTests.Batch { Xyz = new[] { x, 0, z, x, 0, z + 4, x + 4, 0, z }, Indices = new[] { 0, 1, 2 } }));
            LocalScene scene = SceneDecodeTests.Load(new MapplsSceneSource(tiles), centre, 100f);
            float[] positions = scene.Layers[0].Positions;

            var fetcher = new FakeJsonFetcher
            {
                Body = "{\"items\":[{\"id\":\"MPTESTSPOT0001\",\"name\":\"Spot\",\"location\":{\"lat\":" +
                       spot.Lat.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ",\"lng\":" +
                       spot.Lng.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "}}]}",
            };
            PlaceInfo place = Load(new MapplsPlaceSource(fetcher), centre, 100f, 10)[0];

            Assert.That(place.X, Is.EqualTo(positions[0]).Within(0.06), "east: within the tile's 0.1 m position quantum");
            Assert.That(place.Z, Is.EqualTo(positions[2]).Within(0.06), "north");
            Assert.That(place.X, Is.EqualTo(0.02 * e).Within(0.01));
            Assert.That(place.Z, Is.EqualTo(0.02 * e).Within(0.01), "the spot is north of the centre: +z");
        }

        // ---- the source ----------------------------------------------------------------------------

        [Test]
        public void Load_NearestFirst_WithinTheRadius_AtMostMaxCount()
        {
            var fetcher = new FakeJsonFetcher();
            var source = new MapplsPlaceSource(fetcher);

            IReadOnlyList<PlaceInfo> places = Load(source, Okhla, 150f, 20);
            Assert.That(Names(places), Is.EqualTo(new[] { "Alpha Office", "Bravo Centre", "Delta Pharma", "Charlie Works" }),
                "sorted by distance; Echo Temple is 1,043 m away");
            Assert.That(places[0].DistanceM, Is.EqualTo(0f).Within(0.01));
            Assert.That(places[1].DistanceM, Is.EqualTo(30.12f).Within(0.01));
            Assert.That(places[1].X, Is.EqualTo(30.12f).Within(0.01));
            Assert.That(places[1].Z, Is.EqualTo(0f).Within(0.01));
            Assert.That(places[2].X, Is.EqualTo(-29.73f).Within(0.01));
            Assert.That(places[2].Z, Is.EqualTo(-24.83f).Within(0.01));
            Assert.That(places[2].DistanceM, Is.EqualTo(38.73f).Within(0.01));
            Assert.That(places[3].DistanceM, Is.EqualTo(53.71f).Within(0.01));

            Assert.That(Names(Load(source, Okhla, 150f, 2)), Is.EqualTo(new[] { "Alpha Office", "Bravo Centre" }));
            Assert.That(Names(Load(source, Okhla, 35f, 20)), Is.EqualTo(new[] { "Alpha Office", "Bravo Centre" }));
            Assert.That(Load(source, Okhla, 2000f, 20).Count, Is.EqualTo(5));
        }

        [Test]
        public void Load_BuildsTheRequest_WithinTheApiLimits_AndWithoutAKey()
        {
            var fetcher = new FakeJsonFetcher();
            var source = new MapplsPlaceSource(fetcher);

            Load(source, Okhla, 150f, 20);
            Assert.That(fetcher.Urls[0], Is.EqualTo("https://api.mappls.world/v1/search/nearby?near=28.550716%2C77.268928&radius=151&limit=20"));
            Assert.That(fetcher.Urls[0], Does.Not.Contain("key"));

            Load(source, Okhla, 149.2f, 500);
            Assert.That(fetcher.Urls[1], Does.EndWith("&radius=151&limit=50"), "whole metres, padded; the API returns at most 50");

            // Below the API minimum: ask for 10 m, then cut to the radius that was asked for.
            IReadOnlyList<PlaceInfo> tiny = Load(source, Okhla, 3f, 20);
            Assert.That(fetcher.Urls[2], Does.EndWith("&radius=10&limit=20"));
            Assert.That(Names(tiny), Is.EqualTo(new[] { "Alpha Office" }));

            Load(source, Okhla, 80000f, 20);
            Assert.That(fetcher.Urls[3], Does.EndWith("&radius=50000&limit=20"));
        }

        [Test]
        public void Load_NothingThere_IsAnEmptyList_AndZeroCountSendsNothing()
        {
            var fetcher = new FakeJsonFetcher { Body = "{\"items\":[]}" };
            var source = new MapplsPlaceSource(fetcher);
            Assert.That(Load(source, Okhla, 50f, 20), Is.Empty);
            Assert.That(fetcher.Urls.Count, Is.EqualTo(1));
            Assert.That(Load(source, Okhla, 50f, 0), Is.Empty);
            Assert.That(fetcher.Urls.Count, Is.EqualTo(1), "maxCount 0 needs no request");
        }

        [Test]
        public void Load_Failures_AreMapplsExceptionsWithReadableText()
        {
            var fetcher = new FakeJsonFetcher();
            var source = new MapplsPlaceSource(fetcher);

            Assert.Throws<MapplsException>(() => Load(source, new GeoPoint(95, 0), 50f, 20));
            Assert.Throws<MapplsException>(() => Load(source, Okhla, 0f, 20));
            Assert.Throws<MapplsException>(() => Load(source, Okhla, float.NaN, 20));
            Assert.That(fetcher.Urls, Is.Empty, "bad input never reaches the network");

            fetcher.Status = 403; fetcher.Body = "{\"error\":{\"code\":\"forbidden\",\"message\":\"x\"}}";
            Assert.That(Assert.Throws<MapplsException>(() => Load(source, Okhla, 50f, 20)).Message, Does.Contain("key").And.Contain("403"));
            fetcher.Status = 429;
            Assert.That(Assert.Throws<MapplsException>(() => Load(source, Okhla, 50f, 20)).Message, Does.Contain("429"));
            fetcher.Status = 400;
            Assert.That(Assert.Throws<MapplsException>(() => Load(source, Okhla, 50f, 20)).Message, Does.Contain("400"));
            fetcher.Status = 503;
            Assert.That(Assert.Throws<MapplsException>(() => Load(source, Okhla, 50f, 20)).Message, Does.Contain("503"));
            fetcher.Status = 204; fetcher.Body = null;
            Assert.Throws<MapplsException>(() => Load(source, Okhla, 50f, 20));
            fetcher.Status = 200; fetcher.Body = "not json";
            Assert.Throws<MapplsException>(() => Load(source, Okhla, 50f, 20));

            fetcher.Body = Fixture;
            Assert.That(Load(source, Okhla, 50f, 20).Count, Is.EqualTo(3), "a failure is not remembered");
        }

        [Test]
        public void Load_Cancelled_IsOperationCanceled()
        {
            var source = new MapplsPlaceSource(new FakeJsonFetcher());
            var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.That(() => Task.Run(() => source.LoadNearbyAsync(Okhla, 50f, 20, cancelled.Token)).GetAwaiter().GetResult(),
                Throws.InstanceOf<OperationCanceledException>());
        }

        [Test]
        public void Cache_HoldsAnAnswerForItsMaxAge_AndNoLonger()
        {
            double now = 1000;
            var fetcher = new FakeJsonFetcher { MaxAge = 0 };
            var source = new MapplsPlaceSource(fetcher, () => now);

            Load(source, Okhla, 150f, 20);
            Load(source, Okhla, 150f, 20);
            Assert.That(fetcher.Urls.Count, Is.EqualTo(2), "no Cache-Control lifetime: the answer may not be kept");

            fetcher.MaxAge = 60;
            IReadOnlyList<PlaceInfo> first = Load(source, Okhla, 150f, 20);
            Load(source, Okhla, 50f, 20);    // another radius is another request
            now = 1059;
            IReadOnlyList<PlaceInfo> again = Load(source, Okhla, 150f, 20);
            Load(source, Okhla, 50f, 20);
            Assert.That(fetcher.Urls.Count, Is.EqualTo(4), "held answers are not requested again (Area + then - then +)");
            Assert.That(again[0], Is.Not.SameAs(first[0]), "callers get their own objects");
            Assert.That(again[0].Id, Is.EqualTo(first[0].Id));

            now = 1061;
            Load(source, Okhla, 150f, 20);
            Assert.That(fetcher.Urls.Count, Is.EqualTo(5), "an expired answer is dropped and requested again");
            Assert.That(source.RequestCount, Is.EqualTo(5));
        }
    }
}
