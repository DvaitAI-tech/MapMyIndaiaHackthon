// Edit-mode tests for the typed place search. No network: the answer is a hand-written fixture in
// the shape of GET /v1/search/text (not a stored API response).
// The same file runs under plain NUnit outside Unity (tools/mappls-harness/tests).
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ArMap.Mappls.Tests
{
    public class PlaceSearchTests
    {
        static readonly GeoPoint Okhla = new GeoPoint(28.550716, 77.268928);

        // Best first, as the API ranks them (NOT by distance), with fields the parser must ignore
        // and with five items that must be dropped (no name, blank name, no location, null
        // latitude, latitude out of range).
        const string Fixture = @"{
          ""items"": [
            { ""id"": ""MPTESTGATE0001"", ""pin"": ""ABC123"", ""kind"": ""poi"", ""name"": ""  Test Gate  "",
              ""category"": ""sight.monument"", ""categoryLabel"": ""Monument"",
              ""location"": { ""lat"": 28.612933, ""lng"": 77.229525 },
              ""access"": { ""kind"": ""entry"", ""location"": { ""lat"": 28.7, ""lng"": 77.3 } },
              ""address"": { ""formatted"": ""C Hexagon, New Delhi, Delhi 110001"", ""where"": ""New Delhi, Delhi"", ""city"": ""New Delhi"" },
              ""distanceM"": 7916, ""distanceText"": ""7.9 km"", ""openNow"": true, ""somethingNew"": { ""a"": [1, null] } },
            { ""id"": ""MPTESTNONAME01"", ""location"": { ""lat"": 28.6, ""lng"": 77.2 } },
            { ""id"": ""MPTESTBLANK001"", ""name"": ""   "", ""location"": { ""lat"": 28.6, ""lng"": 77.2 } },
            { ""id"": ""MPTESTNOLOC001"", ""name"": ""Nowhere"", ""address"": { ""formatted"": ""Somewhere"" } },
            { ""id"": ""MPTESTNULLLAT1"", ""name"": ""Null Island"", ""location"": { ""lat"": null, ""lng"": 77.2 } },
            { ""id"": ""MPTESTBADLAT01"", ""name"": ""Off The Globe"", ""location"": { ""lat"": 128.6, ""lng"": 77.2 } },
            { ""id"": ""MGTESTHEXAGON1"", ""kind"": ""street"", ""name"": ""Test Hexagon"",
              ""location"": { ""lat"": 28.610406, ""lng"": 77.233365 },
              ""address"": { ""formatted"": """", ""where"": ""New Delhi, Delhi"", ""state"": ""Delhi"" } },
            { ""kind"": ""locality"", ""name"": ""Test Colony"", ""location"": { ""lat"": 13.001775, ""lng"": 77.498597 },
              ""address"": { ""locality"": ""Test Colony"", ""city"": ""Bengaluru"", ""district"": ""Bengaluru"", ""state"": ""Karnataka"", ""pincode"": ""560091"" } },
            { ""id"": ""MPTESTBARE0001"", ""name"": ""Bare Place"", ""location"": { ""lat"": 18.921961, ""lng"": 72.834582 }, ""address"": null },
            { ""id"": 12345, ""name"": ""Numeric Id"", ""location"": { ""lat"": 18, ""lng"": 72 }, ""address"": { ""pincode"": ""400001"" } },
            ""not an object""
          ],
          ""nextCursor"": ""abc""
        }";

        sealed class FakeJsonFetcher : IJsonFetcher
        {
            public readonly List<string> Urls = new List<string>();
            public long Status = 200;
            public string Body = Fixture;
            public double MaxAge;
            public Exception Failure;

            public Task<JsonFetchResult> GetJsonAsync(string url, CancellationToken ct)
            {
                lock (Urls) Urls.Add(url);
                if (ct.IsCancellationRequested) return Task.FromCanceled<JsonFetchResult>(ct);
                if (Failure != null) return Task.FromException<JsonFetchResult>(Failure);
                return Task.FromResult(new JsonFetchResult(Status, Body == null ? null : Encoding.UTF8.GetBytes(Body), MaxAge));
            }
        }

        /// <summary>Answers only when told to, so a test can cancel a request that is in flight.</summary>
        sealed class PendingJsonFetcher : IJsonFetcher
        {
            public readonly TaskCompletionSource<JsonFetchResult> Answer =
                new TaskCompletionSource<JsonFetchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly ManualResetEventSlim Started = new ManualResetEventSlim();

            public Task<JsonFetchResult> GetJsonAsync(string url, CancellationToken ct)
            {
                ct.Register(() => Answer.TrySetCanceled(ct));
                Started.Set();
                return Answer.Task;
            }
        }

        static IReadOnlyList<PlaceMatch> Search(IPlaceSearch search, string query, int maxCount = 10)
        {
            return Search(search, query, Okhla, maxCount);
        }

        static IReadOnlyList<PlaceMatch> Search(IPlaceSearch search, string query, GeoPoint near, int maxCount)
        {
            // Off the test thread so nothing depends on Unity's synchronization context.
            return Task.Run(() => search.SearchAsync(query, near, maxCount, CancellationToken.None)).GetAwaiter().GetResult();
        }

        static string[] Names(IReadOnlyList<PlaceMatch> matches)
        {
            var names = new string[matches.Count];
            for (int i = 0; i < names.Length; i++) names[i] = matches[i].Name;
            return names;
        }

        // ---- parsing -------------------------------------------------------------------------------

        [Test]
        public void Parse_ReadsTheMatchFields_InTheApisOrder_AndDropsUnusableItems()
        {
            List<PlaceMatch> matches = PlaceSearchParser.Parse(Encoding.UTF8.GetBytes(Fixture));
            Assert.That(Names(matches), Is.EqualTo(new[] { "Test Gate", "Test Hexagon", "Test Colony", "Bare Place", "Numeric Id" }));

            PlaceMatch gate = matches[0];
            Assert.That(gate.Id, Is.EqualTo("MPTESTGATE0001"));
            Assert.That(gate.Address, Is.EqualTo("C Hexagon, New Delhi, Delhi 110001"));
            Assert.That(gate.Position.Lat, Is.EqualTo(28.612933));
            Assert.That(gate.Position.Lng, Is.EqualTo(77.229525), "the place's own location, not its access point");

            Assert.That(matches[1].Address, Is.EqualTo("New Delhi, Delhi"), "no formatted line: the API's short `where`");

            PlaceMatch colony = matches[2];
            Assert.That(colony.Id, Is.Null, "a match without an id is kept");
            Assert.That(colony.Address, Is.EqualTo("Bengaluru, Karnataka"),
                "built from the parts; the locality repeats the name and the district repeats the city");

            Assert.That(matches[3].Address, Is.Null, "null is treated like absent");
            Assert.That(matches[4].Id, Is.Null, "an id that is not text is not an id");
            Assert.That(matches[4].Address, Is.Null, "an address with nothing to show");
            Assert.That(matches[4].Position.Lat, Is.EqualTo(18.0), "whole-number coordinates are numbers too");
        }

        [Test]
        public void Parse_NothingMatched_IsAnEmptyList()
        {
            Assert.That(PlaceSearchParser.Parse(Encoding.UTF8.GetBytes("{\"items\":[]}")), Is.Empty);
        }

        [Test]
        public void Parse_RefusesWhatIsNotASearchAnswer()
        {
            Assert.Throws<MapplsException>(() => PlaceSearchParser.Parse(null));
            Assert.Throws<MapplsException>(() => PlaceSearchParser.Parse(new byte[0]));
            Assert.Throws<MapplsException>(() => PlaceSearchParser.Parse(Encoding.UTF8.GetBytes("<html>busy</html>")));
            Assert.Throws<MapplsException>(() => PlaceSearchParser.Parse(Encoding.UTF8.GetBytes("{\"items\":[{\"id\":")));
            Assert.Throws<MapplsException>(() => PlaceSearchParser.Parse(Encoding.UTF8.GetBytes("[]")));
            Assert.Throws<MapplsException>(() => PlaceSearchParser.Parse(Encoding.UTF8.GetBytes("{\"error\":{\"code\":\"internal\"}}")));
            Assert.Throws<MapplsException>(() => PlaceSearchParser.Parse(Encoding.UTF8.GetBytes("{\"items\":{}}")));
        }

        // ---- the request ---------------------------------------------------------------------------

        [Test]
        public void Query_IsTidiedBeforeItIsSent()
        {
            Assert.That(PlacesHttp.TidyQuery(null), Is.EqualTo(""));
            Assert.That(PlacesHttp.TidyQuery("   "), Is.EqualTo(""));
            Assert.That(PlacesHttp.TidyQuery("  India \t  Gate\r\n"), Is.EqualTo("India Gate"));
            Assert.That(PlacesHttp.TidyQuery(new string('a', 300)).Length, Is.EqualTo(PlacesHttp.MaxQueryLength));
            // 199 letters and then a two-unit character: the cut must not leave half of it.
            string cut = PlacesHttp.TidyQuery(new string('a', 199) + "\U0001F600" + "b");
            Assert.That(cut.Length, Is.EqualTo(199));
            Assert.That(() => Uri.EscapeDataString(cut), Throws.Nothing);
        }

        [Test]
        public void Search_BuildsTheRequest_Escaped_Biased_AndWithoutAKey()
        {
            var fetcher = new FakeJsonFetcher();
            var search = new MapplsPlaceSearch(fetcher);

            Search(search, "  India   Gate ", 5);
            Assert.That(fetcher.Urls[0], Is.EqualTo("https://api.mappls.world/v1/search/text?q=India%20Gate&near=28.550716%2C77.268928&limit=5"));
            Assert.That(fetcher.Urls[0], Does.Not.Contain("key"));

            Search(search, "a&b=c #1/2?d+e", 500);
            Assert.That(fetcher.Urls[1], Does.Contain("?q=a%26b%3Dc%20%231%2F2%3Fd%2Be&near="), "nothing typed can add a parameter");
            Assert.That(fetcher.Urls[1], Does.EndWith("&limit=50"), "the API returns at most 50");

            Search(search, "\u0926\u093F\u0932\u094D\u0932\u0940", 5); // Hindi: Dilli
            Assert.That(fetcher.Urls[2], Does.Contain("?q=%E0%A4%A6%E0%A4%BF%E0%A4%B2%E0%A5%8D%E0%A4%B2%E0%A5%80&"));

            // A bias point that is not a position is left out; the search still runs.
            Search(search, "India Gate", new GeoPoint(double.NaN, 77), 5);
            Search(search, "India Gate", new GeoPoint(95, 77), 5);
            Assert.That(fetcher.Urls[3], Is.EqualTo("https://api.mappls.world/v1/search/text?q=India%20Gate&limit=5"));
            Assert.That(fetcher.Urls[4], Is.EqualTo(fetcher.Urls[3]));
        }

        // ---- the search ----------------------------------------------------------------------------

        [Test]
        public void Search_BestFirst_AtMostMaxCount()
        {
            var fetcher = new FakeJsonFetcher();
            var search = new MapplsPlaceSearch(fetcher);

            IReadOnlyList<PlaceMatch> all = Search(search, "test");
            Assert.That(Names(all), Is.EqualTo(new[] { "Test Gate", "Test Hexagon", "Test Colony", "Bare Place", "Numeric Id" }),
                "the API's ranking is kept: Test Colony is 1,700 km away and still third");
            foreach (PlaceMatch m in all) Assert.That(m.Name, Is.Not.Null.And.Not.Empty);

            Assert.That(Names(Search(search, "test", 2)), Is.EqualTo(new[] { "Test Gate", "Test Hexagon" }));
            Assert.That(search.RequestCount, Is.EqualTo(2));
        }

        [Test]
        public void Search_ShortText_IsEmptyWithoutARequest()
        {
            var fetcher = new FakeJsonFetcher();
            var search = new MapplsPlaceSearch(fetcher);

            Assert.That(Search(search, null), Is.Empty);
            Assert.That(Search(search, ""), Is.Empty);
            Assert.That(Search(search, "a"), Is.Empty);
            Assert.That(Search(search, "  a \t "), Is.Empty, "white space does not count");
            Assert.That(Search(search, "India Gate", 0), Is.Empty, "maxCount 0 needs no request");
            Assert.That(Search(search, "India Gate", -3), Is.Empty);
            Assert.That(fetcher.Urls, Is.Empty);
            Assert.That(search.RequestCount, Is.EqualTo(0));

            Assert.That(Search(search, "ab").Count, Is.EqualTo(5), "two characters are searched");
            Assert.That(fetcher.Urls.Count, Is.EqualTo(1));
        }

        [Test]
        public void Search_NothingMatched_IsAnEmptyList()
        {
            var fetcher = new FakeJsonFetcher { Body = "{\"items\":[]}" };
            Assert.That(Search(new MapplsPlaceSearch(fetcher), "zzqxqzzq"), Is.Empty);
            Assert.That(fetcher.Urls.Count, Is.EqualTo(1));
        }

        [Test]
        public void Search_Failures_AreMapplsExceptionsWithReadableText()
        {
            const string typed = "Secret Hideout";
            var fetcher = new FakeJsonFetcher();
            var search = new MapplsPlaceSearch(fetcher);
            var messages = new List<string>();

            fetcher.Status = 403; fetcher.Body = "{\"error\":{\"code\":\"forbidden\",\"message\":\"x\"}}";
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);
            Assert.That(messages[0], Does.Contain("key").And.Contain("403"));
            fetcher.Status = 401;
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);
            fetcher.Status = 429;
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);
            Assert.That(messages[2], Does.Contain("429").And.Contain("Wait"));
            fetcher.Status = 400;
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);
            Assert.That(messages[3], Does.Contain("400"));
            fetcher.Status = 503;
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);
            Assert.That(messages[4], Does.Contain("503").And.Contain("search"));
            fetcher.Status = 204; fetcher.Body = null;
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);
            fetcher.Status = 200; fetcher.Body = "not json " + typed;
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);
            fetcher.Body = null;
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);

            // A transport that throws something of its own (with a URL in it) is still wrapped.
            fetcher.Failure = new InvalidOperationException("GET https://api.mappls.world/v1/search/text?q=Secret%20Hideout failed");
            MapplsException wrapped = Assert.Throws<MapplsException>(() => Search(search, typed));
            messages.Add(wrapped.Message);
            Assert.That(wrapped.InnerException, Is.SameAs(fetcher.Failure));
            // What the transport itself words for the user passes through unchanged.
            fetcher.Failure = new MapplsException("Could not reach the Mappls place service. Check the internet connection.");
            messages.Add(Assert.Throws<MapplsException>(() => Search(search, typed)).Message);
            Assert.That(messages[messages.Count - 1], Does.Contain("internet"));

            foreach (string message in messages)
            {
                Assert.That(message, Is.Not.Empty);
                Assert.That(message, Does.Not.Contain("://").And.Not.Contain("mappls.world").And.Not.Contain("/v1/"), "no URL");
                Assert.That(message, Does.Not.Contain("mpk_").And.Not.Contain("msk_"), "no key");
                Assert.That(message, Does.Not.Contain("Hideout").And.Not.Contain("Secret%20"), "not what was typed");
            }

            fetcher.Failure = null; fetcher.Body = Fixture;
            Assert.That(Search(search, typed).Count, Is.EqualTo(5), "a failure is not remembered");
        }

        [Test]
        public void Search_Cancelled_IsOperationCanceled()
        {
            var fetcher = new FakeJsonFetcher();
            var search = new MapplsPlaceSearch(fetcher);
            var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.That(() => Task.Run(() => search.SearchAsync("India Gate", Okhla, 5, cancelled.Token)).GetAwaiter().GetResult(),
                Throws.InstanceOf<OperationCanceledException>());
            Assert.That(() => Task.Run(() => search.SearchAsync("a", Okhla, 5, cancelled.Token)).GetAwaiter().GetResult(),
                Throws.InstanceOf<OperationCanceledException>(), "also when no request would be needed");
            Assert.That(fetcher.Urls, Is.Empty, "nothing is sent for a search that is already cancelled");
        }

        [Test]
        public void Search_CancelledInFlight_IsOperationCanceled_AndTheNextSearchWorks()
        {
            var pending = new PendingJsonFetcher();
            var search = new MapplsPlaceSearch(pending);
            var source = new CancellationTokenSource();
            Task<IReadOnlyList<PlaceMatch>> running = Task.Run(() => search.SearchAsync("India Gate", Okhla, 5, source.Token));
            Assert.That(pending.Started.Wait(5000), Is.True);
            source.Cancel();
            Assert.That(() => running.GetAwaiter().GetResult(), Throws.InstanceOf<OperationCanceledException>());

            Assert.That(Search(new MapplsPlaceSearch(new FakeJsonFetcher()), "India Gate").Count, Is.EqualTo(5));
        }

        [Test]
        public void Cache_HoldsAnAnswerForItsMaxAge_AndNoLonger()
        {
            double now = 1000;
            var fetcher = new FakeJsonFetcher { MaxAge = 0 };
            var search = new MapplsPlaceSearch(fetcher, () => now);

            Search(search, "India Gate");
            Search(search, "India Gate");
            Assert.That(fetcher.Urls.Count, Is.EqualTo(2), "no Cache-Control lifetime (the live API today): the answer may not be kept");

            fetcher.MaxAge = 60;
            IReadOnlyList<PlaceMatch> first = Search(search, "India Gate");
            now = 1059;
            IReadOnlyList<PlaceMatch> again = Search(search, " India  Gate ");
            Assert.That(fetcher.Urls.Count, Is.EqualTo(3), "a held answer is not requested again");
            Assert.That(again[0], Is.Not.SameAs(first[0]), "callers get their own objects");
            Assert.That(again[0].Id, Is.EqualTo(first[0].Id));
            Search(search, "India Gate", 3);
            Assert.That(fetcher.Urls.Count, Is.EqualTo(4), "another limit is another request");

            now = 1061;
            Search(search, "India Gate");
            Assert.That(fetcher.Urls.Count, Is.EqualTo(5), "an expired answer is dropped and requested again");
            Assert.That(search.RequestCount, Is.EqualTo(5));
        }
    }
}
