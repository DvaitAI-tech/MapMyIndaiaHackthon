// EditMode tests for the place search (the list's state, the fake search) and for the rules of
// changing the map's centre.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ArMap.Mappls;
using NUnit.Framework;

namespace ArMap.App.Tests
{
    public class MapCentreStateTests
    {
        static readonly GeoPoint Okhla = new GeoPoint(28.550716, 77.268928);
        static readonly GeoPoint IndiaGate = new GeoPoint(28.612912, 77.229510);
        static readonly GeoPoint RedFort = new GeoPoint(28.656159, 77.241020);

        [Test]
        public void StartsOnTheStartPoint_WithNothingShown()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            Assert.IsTrue(MapCentreState.Same(Okhla, state.Selected));
            Assert.AreEqual("Okhla", state.SelectedName);
            Assert.IsFalse(state.HasShown);
            Assert.AreEqual(MapCentreState.FallbackName, new MapCentreState(Okhla, "  ").SelectedName);
            Assert.AreEqual(MapCentreState.FallbackName, new MapCentreState(Okhla, null).SelectedName);
        }

        [Test]
        public void Select_AnotherPointIsAChange_TheSamePointOnlyRenames()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            Assert.IsTrue(state.Select(IndiaGate, " India Gate "));
            Assert.IsTrue(MapCentreState.Same(IndiaGate, state.Selected));
            Assert.AreEqual("India Gate", state.SelectedName);

            Assert.IsFalse(state.Select(new GeoPoint(IndiaGate.Lat + 1e-8, IndiaGate.Lng), "India Gate (War Memorial)"));
            Assert.AreEqual("India Gate (War Memorial)", state.SelectedName);

            // 1e-5 degrees is about a metre: another point.
            Assert.IsTrue(state.Select(new GeoPoint(IndiaGate.Lat + 1e-5, IndiaGate.Lng), "Next door"));
        }

        [Test]
        public void Select_IgnoresUnusablePoints()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            Assert.IsFalse(state.Select(new GeoPoint(double.NaN, 77.0), "x"));
            Assert.IsFalse(state.Select(new GeoPoint(91.0, 77.0), "x"));
            Assert.IsFalse(state.Select(new GeoPoint(28.0, 181.0), "x"));
            Assert.IsFalse(state.Select(new GeoPoint(28.0, double.PositiveInfinity), "x"));
            Assert.IsTrue(MapCentreState.Same(Okhla, state.Selected));
            Assert.AreEqual("Okhla", state.SelectedName);
        }

        [Test]
        public void FirstPlacement_IsNotAReplacement()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            Assert.IsFalse(state.MarkShown(Okhla, "Okhla"));
            Assert.IsTrue(state.HasShown);
            Assert.AreEqual("Okhla", state.ShownName);
        }

        [Test]
        public void AreaChange_SameCentreAgain_IsNotAReplacement()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            state.MarkShown(Okhla, "Okhla");
            Assert.IsFalse(state.MarkShown(Okhla, "Okhla"));
            Assert.IsFalse(state.MarkShown(Okhla, "Okhla"));
        }

        [Test]
        public void AnotherPlaceOnTheFloor_IsAReplacement_EveryTime()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            state.MarkShown(Okhla, "Okhla");

            state.Select(IndiaGate, "India Gate");
            Assert.IsTrue(state.MarkShown(IndiaGate, "India Gate"));
            Assert.IsTrue(MapCentreState.Same(IndiaGate, state.Shown));
            Assert.AreEqual("India Gate", state.ShownName);
            Assert.IsFalse(state.MarkShown(IndiaGate, "India Gate"), "then an area change at the new place");

            state.Select(RedFort, "Red Fort");
            Assert.IsTrue(state.MarkShown(RedFort, "Red Fort"));
            state.Select(Okhla, "Okhla");
            Assert.IsTrue(state.MarkShown(Okhla, "Okhla"), "going back to the first place replaces too");
        }

        [Test]
        public void AfterReset_TheNextPlaceIsAFirstPlacement()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            state.MarkShown(Okhla, "Okhla");
            state.MarkRemoved();
            Assert.IsFalse(state.HasShown);

            // Picked in the search while nothing is on the floor: used by the next tap.
            Assert.IsTrue(state.Select(IndiaGate, "India Gate"));
            Assert.IsTrue(MapCentreState.Same(IndiaGate, state.Selected));
            Assert.IsFalse(state.MarkShown(IndiaGate, "India Gate"), "MapRemoved has already cleared everything");
        }

        [Test]
        public void FailedLoad_WithAMapOnTheFloor_GoesBackToThatMap()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            state.MarkShown(Okhla, "Okhla");
            state.Select(IndiaGate, "India Gate");

            Assert.IsTrue(state.Revert());
            Assert.IsTrue(MapCentreState.Same(Okhla, state.Selected));
            Assert.AreEqual("Okhla", state.SelectedName);
            Assert.IsFalse(state.Revert(), "nothing left to put back");

            // The place that failed can be picked again, and is a change again.
            Assert.IsTrue(state.Select(IndiaGate, "India Gate"));
        }

        [Test]
        public void FailedLoad_WithNothingOnTheFloor_KeepsTheSelection()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            state.Select(IndiaGate, "India Gate");
            Assert.IsFalse(state.Revert());
            Assert.IsTrue(MapCentreState.Same(IndiaGate, state.Selected), "a second tap retries the same place");
        }

        [Test]
        public void FailedAreaChange_AtTheShownPlace_ChangesNothing()
        {
            var state = new MapCentreState(Okhla, "Okhla");
            state.MarkShown(Okhla, "Okhla");
            Assert.IsFalse(state.Revert());
            Assert.IsTrue(MapCentreState.Same(Okhla, state.Selected));
        }

        [Test]
        public void HasGeometry_IsFalseForASceneWithNothingToDraw()
        {
            Assert.IsFalse(MapPlacementController.HasGeometry(null));
            Assert.IsFalse(MapPlacementController.HasGeometry(new LocalScene()));
            Assert.IsFalse(MapPlacementController.HasGeometry(new LocalScene { Layers = new List<LayerMesh>() }));
            Assert.IsFalse(MapPlacementController.HasGeometry(new LocalScene
            {
                Layers = new List<LayerMesh> { null, new LayerMesh { Layer = "road", Positions = new float[9], Indices = new int[0] } },
            }));
            Assert.IsTrue(MapPlacementController.HasGeometry(new LocalScene
            {
                Layers = new List<LayerMesh> { new LayerMesh { Layer = "road", Positions = new float[9], Indices = new[] { 0, 1, 2 } } },
            }));
            Assert.IsTrue(MapPlacementController.HasGeometry(new FakeSceneSource().LoadAsync(new GeoPoint(28.6, 77.2), 50f, CancellationToken.None).Result));
        }
    }

    public class PlaceSearchModelTests
    {
        static readonly GeoPoint Near = new GeoPoint(28.550716, 77.268928);

        // A search whose answers the test completes by hand, one pending call at a time.
        sealed class ManualSearch : IPlaceSearch
        {
            public sealed class Call
            {
                public string Query;
                public GeoPoint Near;
                public int MaxCount;
                public CancellationToken Token;
                public TaskCompletionSource<IReadOnlyList<PlaceMatch>> Completion = new TaskCompletionSource<IReadOnlyList<PlaceMatch>>();
            }

            public readonly List<Call> Calls = new List<Call>();
            public Exception ThrowOnCall;

            public Task<IReadOnlyList<PlaceMatch>> SearchAsync(string query, GeoPoint near, int maxCount, CancellationToken ct)
            {
                if (ThrowOnCall != null) throw ThrowOnCall;
                var call = new Call { Query = query, Near = near, MaxCount = maxCount, Token = ct };
                Calls.Add(call);
                return call.Completion.Task;
            }
        }

        static PlaceMatch Match(string name, string address = "Delhi", double lat = 28.6, double lng = 77.2)
        {
            return new PlaceMatch { Id = name, Name = name, Address = address, Position = new GeoPoint(lat, lng) };
        }

        SynchronizationContext _savedContext;
        ManualSearch _search;
        PlaceSearchModel _model;
        int _changes;

        [SetUp]
        public void SetUp()
        {
            // Without a context an awaited task continues inline when the test completes it, so
            // every step of the model can be checked synchronously. (On the phone Unity's context
            // brings the continuation back to the main thread.)
            _savedContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            _search = new ManualSearch();
            _model = new PlaceSearchModel(_search, 3);
            _changes = 0;
            _model.Changed += () => _changes++;
        }

        [TearDown]
        public void TearDown()
        {
            _model.Close();
            SynchronizationContext.SetSynchronizationContext(_savedContext);
        }

        [Test]
        public void StartsIdleAndClosed()
        {
            Assert.AreEqual(PlaceSearchState.Idle, _model.State);
            Assert.IsFalse(_model.IsOpen);
            Assert.IsNull(_model.Message);
            Assert.AreEqual(0, _model.Matches.Count);
        }

        [Test]
        public void Search_IsBusyUntilTheAnswer_ThenListsTheMatches()
        {
            Task task = _model.SearchAsync("  india gate ", Near);
            Assert.AreEqual(PlaceSearchState.Busy, _model.State);
            Assert.IsTrue(_model.IsOpen);
            Assert.AreEqual(PlaceSearchModel.BusyText, _model.Message);
            Assert.AreEqual(0, _model.Matches.Count);
            Assert.IsFalse(task.IsCompleted);

            Assert.AreEqual(1, _search.Calls.Count);
            Assert.AreEqual("india gate", _search.Calls[0].Query, "the text is trimmed");
            Assert.AreEqual(Near.Lat, _search.Calls[0].Near.Lat);
            Assert.AreEqual(Near.Lng, _search.Calls[0].Near.Lng);
            Assert.AreEqual(3, _search.Calls[0].MaxCount);

            _search.Calls[0].Completion.SetResult(new[] { Match("India Gate", "Kartavya Path"), Match("India Gate Metro") });
            Assert.IsTrue(task.IsCompleted);
            Assert.AreEqual(PlaceSearchState.Results, _model.State);
            Assert.IsNull(_model.Message);
            Assert.AreEqual(2, _model.Matches.Count);
            Assert.AreEqual("India Gate", _model.Matches[0].Name);
            Assert.AreEqual("Kartavya Path", _model.Matches[0].Address);
            Assert.AreEqual("india gate", _model.Query);
            Assert.AreEqual(2, _changes, "one change to busy, one to the results");
        }

        [Test]
        public void Results_AreCappedAndUnusableMatchesDropped()
        {
            _model.SearchAsync("cafe", Near);
            _search.Calls[0].Completion.SetResult(new[]
            {
                null,
                Match(" "),
                Match("No position", "x", double.NaN, 77.0),
                Match("One"), Match("Two"), Match("Three"), Match("Four"),
            });
            Assert.AreEqual(PlaceSearchState.Results, _model.State);
            Assert.AreEqual(3, _model.Matches.Count);
            Assert.AreEqual("One", _model.Matches[0].Name);
            Assert.AreEqual("Three", _model.Matches[2].Name);
        }

        [Test]
        public void NoMatches_SaysNoPlacesFound()
        {
            _model.SearchAsync("zzzz", Near);
            _search.Calls[0].Completion.SetResult(new PlaceMatch[0]);
            Assert.AreEqual(PlaceSearchState.Empty, _model.State);
            Assert.AreEqual(PlaceSearchModel.NoPlacesText, _model.Message);
            Assert.IsTrue(_model.IsOpen);
            Assert.AreEqual(0, _model.Matches.Count);

            _model.SearchAsync("yyyy", Near);
            _search.Calls[1].Completion.SetResult(null);
            Assert.AreEqual(PlaceSearchState.Empty, _model.State);

            _model.SearchAsync("xxxx", Near);
            _search.Calls[2].Completion.SetResult(new[] { Match(null) });
            Assert.AreEqual(PlaceSearchState.Empty, _model.State, "only unusable matches is the same as none");
            Assert.AreEqual(PlaceSearchModel.NoPlacesText, _model.Message);
        }

        [Test]
        public void TooShortText_AsksForMore_WithoutARequest()
        {
            _model.SearchAsync(" a ", Near);
            Assert.AreEqual(PlaceSearchState.Empty, _model.State);
            Assert.AreEqual(PlaceSearchModel.TooShortText, _model.Message);
            Assert.AreEqual(0, _search.Calls.Count);
        }

        [Test]
        public void EmptyText_ClosesTheList_WithoutARequest()
        {
            _model.SearchAsync("cafe", Near);
            _model.SearchAsync("   ", Near);
            Assert.AreEqual(PlaceSearchState.Idle, _model.State);
            Assert.AreEqual(1, _search.Calls.Count);
            Assert.IsTrue(_search.Calls[0].Token.IsCancellationRequested);
            _model.SearchAsync(null, Near);
            Assert.AreEqual(PlaceSearchState.Idle, _model.State);
        }

        [Test]
        public void Failure_ShowsTheMapplsMessage_AndAGenericOneOtherwise()
        {
            _model.SearchAsync("cafe", Near);
            _search.Calls[0].Completion.SetException(new MapplsException("The search service is busy. Try again in a minute."));
            Assert.AreEqual(PlaceSearchState.Failed, _model.State);
            Assert.AreEqual("The search service is busy. Try again in a minute.", _model.Message);
            Assert.AreEqual(0, _model.Matches.Count);
            Assert.IsTrue(_model.IsOpen);

            _model.SearchAsync("cafe", Near);
            _search.Calls[1].Completion.SetException(new InvalidOperationException("internal detail"));
            Assert.AreEqual(PlaceSearchState.Failed, _model.State);
            Assert.AreEqual(PlaceSearchModel.GenericErrorText, _model.Message);

            // A source that throws before it returns a task is handled the same way.
            _search.ThrowOnCall = new MapplsException("No key.");
            Task task = _model.SearchAsync("cafe", Near);
            Assert.IsTrue(task.IsCompleted);
            Assert.IsFalse(task.IsFaulted);
            Assert.AreEqual(PlaceSearchState.Failed, _model.State);
            Assert.AreEqual("No key.", _model.Message);
        }

        [Test]
        public void AfterAFailure_TheNextSearchWorks()
        {
            _model.SearchAsync("cafe", Near);
            _search.Calls[0].Completion.SetException(new MapplsException("Offline."));
            _model.SearchAsync("cafe", Near);
            Assert.AreEqual(PlaceSearchState.Busy, _model.State);
            _search.Calls[1].Completion.SetResult(new[] { Match("Cafe One") });
            Assert.AreEqual(PlaceSearchState.Results, _model.State);
            Assert.AreEqual(1, _model.Matches.Count);
        }

        [Test]
        public void ANewSearch_CancelsThePreviousOne_AndItsLateAnswerIsNeverShown()
        {
            Task first = _model.SearchAsync("india", Near);
            Task second = _model.SearchAsync("india gate", Near);
            Assert.AreEqual(2, _search.Calls.Count);
            Assert.IsTrue(_search.Calls[0].Token.IsCancellationRequested);
            Assert.IsFalse(_search.Calls[1].Token.IsCancellationRequested);
            Assert.AreEqual(PlaceSearchState.Busy, _model.State);
            Assert.AreEqual("india gate", _model.Query);

            // The first request answers anyway (it ignored the cancellation), and late.
            _search.Calls[0].Completion.SetResult(new[] { Match("Stale India") });
            Assert.IsTrue(first.IsCompleted);
            Assert.AreEqual(PlaceSearchState.Busy, _model.State, "still waiting for the second");
            Assert.AreEqual(0, _model.Matches.Count);

            _search.Calls[1].Completion.SetResult(new[] { Match("India Gate") });
            Assert.IsTrue(second.IsCompleted);
            Assert.AreEqual(PlaceSearchState.Results, _model.State);
            Assert.AreEqual(1, _model.Matches.Count);
            Assert.AreEqual("India Gate", _model.Matches[0].Name);
        }

        [Test]
        public void TheSecondAnswerFirst_ThenTheStaleOne_KeepsTheSecond()
        {
            _model.SearchAsync("india", Near);
            _model.SearchAsync("india gate", Near);
            _search.Calls[1].Completion.SetResult(new[] { Match("India Gate") });
            _search.Calls[0].Completion.SetResult(new[] { Match("Stale One"), Match("Stale Two") });
            Assert.AreEqual(PlaceSearchState.Results, _model.State);
            Assert.AreEqual(1, _model.Matches.Count);
            Assert.AreEqual("India Gate", _model.Matches[0].Name);

            // The same for a stale failure and a stale cancellation.
            _model.SearchAsync("red", Near);
            _model.SearchAsync("red fort", Near);
            _model.SearchAsync("red fort delhi", Near);
            _search.Calls[4].Completion.SetResult(new[] { Match("Red Fort") });
            _search.Calls[2].Completion.SetException(new MapplsException("Stale failure."));
            _search.Calls[3].Completion.SetCanceled();
            Assert.AreEqual(PlaceSearchState.Results, _model.State);
            Assert.AreEqual("Red Fort", _model.Matches[0].Name);
        }

        [Test]
        public void Close_DropsTheSearchInFlight_AndHidesTheList()
        {
            Task task = _model.SearchAsync("cafe", Near);
            int before = _changes;
            _model.Close();
            Assert.AreEqual(PlaceSearchState.Idle, _model.State);
            Assert.IsFalse(_model.IsOpen);
            Assert.IsNull(_model.Query);
            Assert.IsTrue(_search.Calls[0].Token.IsCancellationRequested);
            Assert.AreEqual(before + 1, _changes);

            _search.Calls[0].Completion.SetResult(new[] { Match("Late Cafe") });
            Assert.IsTrue(task.IsCompleted);
            Assert.AreEqual(PlaceSearchState.Idle, _model.State, "a closed list stays closed");
            Assert.AreEqual(0, _model.Matches.Count);

            _model.Close();
            Assert.AreEqual(before + 1, _changes, "closing a closed list changes nothing");
        }

        [Test]
        public void Close_AfterResults_EmptiesTheList()
        {
            _model.SearchAsync("cafe", Near);
            _search.Calls[0].Completion.SetResult(new[] { Match("Cafe One") });
            _model.Close();
            Assert.AreEqual(PlaceSearchState.Idle, _model.State);
            Assert.AreEqual(0, _model.Matches.Count);
        }

        [Test]
        public void ARequestCancelledByTheSourceItself_ClosesTheList()
        {
            _model.SearchAsync("cafe", Near);
            _search.Calls[0].Completion.SetCanceled();
            Assert.AreEqual(PlaceSearchState.Idle, _model.State);
        }
    }

    public class FakePlaceSearchTests
    {
        static readonly GeoPoint Okhla = new GeoPoint(28.550716, 77.268928);

        static IReadOnlyList<PlaceMatch> Search(string text, int max = 6)
        {
            return new FakePlaceSearch().SearchAsync(text, Okhla, max, CancellationToken.None).Result;
        }

        [Test]
        public void Matches_ByNameOrAddress_IgnoringCase()
        {
            IReadOnlyList<PlaceMatch> gate = Search("india GATE");
            Assert.AreEqual(1, gate.Count);
            Assert.AreEqual("India Gate", gate[0].Name);
            Assert.IsFalse(string.IsNullOrEmpty(gate[0].Address));
            Assert.IsTrue(MapCentreState.IsValid(gate[0].Position));

            Assert.Greater(Search("new delhi", 20).Count, 3, "the address counts too");
            Assert.AreEqual(0, Search("zzzz").Count);
        }

        [Test]
        public void Matches_AreNearestFirstAndCapped()
        {
            IReadOnlyList<PlaceMatch> all = Search("delhi", 20);
            Assert.Greater(all.Count, 3);
            Assert.AreEqual("MapmyIndia Head Office", all[0].Name, "the search is centred on it");
            Assert.AreEqual(2, Search("delhi", 2).Count);
            Assert.AreEqual(all[1].Name, Search("delhi", 2)[1].Name);
        }

        [Test]
        public void ShortOrEmptyText_GivesNothing()
        {
            Assert.AreEqual(0, Search("d").Count);
            Assert.AreEqual(0, Search("").Count);
            Assert.AreEqual(0, Search(null).Count);
            Assert.AreEqual(0, Search("delhi", 0).Count);
        }

        [Test]
        public void EveryFakePlace_CanBeLoadedByTheFakeScene()
        {
            foreach (PlaceMatch match in Search("e", 20)) { Assert.Fail("one letter must not match: " + match.Name); }
            foreach (PlaceMatch match in Search("de", 20))
            {
                LocalScene scene = new FakeSceneSource().LoadAsync(match.Position, 150f, CancellationToken.None).Result;
                Assert.IsTrue(MapPlacementController.HasGeometry(scene), match.Name);
            }
        }
    }
}
