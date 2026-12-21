// What the search list shows, and the rules for getting there. A plain class (unit-tested);
// PlaceSearchView only draws it.
//   Idle     nothing to show (list closed)
//   Busy     a search is running
//   Results  Matches has 1..maxCount entries
//   Empty    the search matched nothing, or the text is too short; Message says which
//   Failed   the search threw; Message is the exception's text (MapplsException) or a generic one
// A new search cancels the one in flight, and the answer of a cancelled search is never shown,
// whenever it arrives. Close() cancels and goes back to Idle.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ArMap.Mappls;

namespace ArMap.App
{
    public enum PlaceSearchState { Idle, Busy, Results, Empty, Failed }

    public sealed class PlaceSearchModel
    {
        public const int MinQueryLength = 2;
        public const string BusyText = "Searching…";
        public const string NoPlacesText = "No places found";
        public const string TooShortText = "Type at least 2 letters";
        public const string GenericErrorText = "Search failed. Try again.";

        static readonly PlaceMatch[] NoMatches = new PlaceMatch[0];

        readonly IPlaceSearch _search;
        readonly int _maxCount;
        readonly List<PlaceMatch> _matches = new List<PlaceMatch>();
        CancellationTokenSource _cts;

        public PlaceSearchState State { get; private set; }
        /// <summary>The text of the last search, trimmed. Null when closed.</summary>
        public string Query { get; private set; }
        /// <summary>Line to show for Busy, Empty and Failed. Null otherwise.</summary>
        public string Message { get; private set; }
        /// <summary>Usable matches, best first. Never null; empty unless State is Results.</summary>
        public IReadOnlyList<PlaceMatch> Matches => State == PlaceSearchState.Results ? _matches : (IReadOnlyList<PlaceMatch>)NoMatches;
        /// <summary>True while anything is shown (the list is open).</summary>
        public bool IsOpen => State != PlaceSearchState.Idle;

        /// <summary>Raised after every change of State.</summary>
        public event Action Changed;

        public PlaceSearchModel(IPlaceSearch search, int maxCount)
        {
            _search = search ?? throw new ArgumentNullException(nameof(search));
            _maxCount = Math.Max(1, maxCount);
        }

        /// <summary>Starts a search and cancels the previous one. The returned task ends when this
        /// search has been shown or dropped; it never faults.</summary>
        public async Task SearchAsync(string query, GeoPoint near)
        {
            Cancel();
            string text = query == null ? string.Empty : query.Trim();
            if (text.Length == 0)
            {
                Set(PlaceSearchState.Idle, null, null);
                return;
            }
            if (text.Length < MinQueryLength)
            {
                Set(PlaceSearchState.Empty, text, TooShortText);
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            Set(PlaceSearchState.Busy, text, BusyText);
            try
            {
                IReadOnlyList<PlaceMatch> found = await _search.SearchAsync(text, near, _maxCount, cts.Token);
                if (_cts != cts) return; // a newer search or Close() has taken over
                _matches.Clear();
                int count = found == null ? 0 : found.Count;
                for (int i = 0; i < count && _matches.Count < _maxCount; i++)
                {
                    PlaceMatch match = found[i];
                    if (match == null || string.IsNullOrWhiteSpace(match.Name) || !MapCentreState.IsValid(match.Position)) continue;
                    _matches.Add(match);
                }
                if (_matches.Count > 0) Set(PlaceSearchState.Results, text, null);
                else Set(PlaceSearchState.Empty, text, NoPlacesText);
            }
            catch (OperationCanceledException)
            {
                // Only our own Cancel() cancels the token, and that has already set the new state.
                if (_cts == cts) Set(PlaceSearchState.Idle, null, null);
            }
            catch (Exception e)
            {
                if (_cts != cts) return;
                Set(PlaceSearchState.Failed, text, e is MapplsException && !string.IsNullOrEmpty(e.Message) ? e.Message : GenericErrorText);
            }
            finally
            {
                if (_cts == cts) _cts = null;
                cts.Dispose();
            }
        }

        /// <summary>Closes the list and drops a search in flight.</summary>
        public void Close()
        {
            Cancel();
            if (State != PlaceSearchState.Idle) Set(PlaceSearchState.Idle, null, null);
        }

        void Cancel()
        {
            CancellationTokenSource cts = _cts;
            _cts = null;
            if (cts != null) cts.Cancel();
        }

        void Set(PlaceSearchState state, string query, string message)
        {
            State = state;
            Query = query;
            Message = message;
            if (state != PlaceSearchState.Results) _matches.Clear();
            Changed?.Invoke();
        }
    }
}
