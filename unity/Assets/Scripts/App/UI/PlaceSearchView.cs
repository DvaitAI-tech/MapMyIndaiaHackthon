// The search bar at the top of the overlay: a text field, a Search button and, under them, the
// list of matches. Draws a PlaceSearchModel; picking a match hands its position to
// MapPlacementController.SetCentre, which loads the map of that place.
//
// Nothing typed or tapped here may reach the map or the game:
//   * the bar and the list are raycast targets, and TouchGestureInput drops touches that start on UI;
//   * while the field has focus (keyboard up) or the list is open, a full-screen `blocker` is
//     switched on BEHIND all other overlay UI. Every touch outside the search then lands on it
//     (and only closes the search), while the buttons drawn above it keep working.
//
// The field's placeholder names the place the map is centred on, so it is visible whenever the
// field is empty (it is emptied when a match is picked).
//
// Nothing here runs per frame except one focus check (two bools). Text is written on state changes.
// Phase 2 note: on glasses there is no touch keyboard; this view is then fed by voice or a
// world-space keyboard through Submit(text) and Pick(index), which is all the input it has.
using ArMap.Mappls;
using UnityEngine;
using UnityEngine.UI;

namespace ArMap.App
{
    public sealed class PlaceSearchView : MonoBehaviour
    {
        public const string PlaceholderPrefix = "Search place · now: ";

        [Header("Wiring")]
        [SerializeField] MapPlacementController controller;
        [SerializeField] InputField field;
        [SerializeField] Text placeholder;
        [SerializeField] Button searchButton;
        [Tooltip("Full-screen raycast target behind the rest of the overlay; on while the search is in use.")]
        [SerializeField] Button blocker;
        [Tooltip("The panel under the bar. Its height follows the number of rows shown.")]
        [SerializeField] RectTransform listPanel;
        [Tooltip("One line for 'Searching…', 'No places found' and errors.")]
        [SerializeField] Text message;
        [SerializeField] Button[] rows = new Button[0];
        [SerializeField] Text[] rowNames = new Text[0];
        [SerializeField] Text[] rowAddresses = new Text[0];

        [Header("Layout (canvas units)")]
        [SerializeField] float rowHeight = 124f;
        [SerializeField] float listPadding = 10f;

        [Header("Look")]
        [SerializeField] Color messageColor = Color.white;
        [SerializeField] Color errorColor = new Color(1f, 0.55f, 0.5f);

        PlaceSearchModel _model;
        bool _blockerOn;

        /// <summary>For tests and other drivers. Null until Awake.</summary>
        public PlaceSearchModel Model => _model;

        /// <summary>Wires the view from code (scene builder, tests).</summary>
        public void Configure(MapPlacementController mapController, InputField input, Text placeholderText,
            Button search, Button screenBlocker, RectTransform list, Text messageText,
            Button[] rowButtons, Text[] names, Text[] addresses)
        {
            controller = mapController;
            field = input;
            placeholder = placeholderText;
            searchButton = search;
            blocker = screenBlocker;
            listPanel = list;
            message = messageText;
            rows = rowButtons;
            rowNames = names;
            rowAddresses = addresses;
        }

        void Awake()
        {
            bool fake = controller != null && controller.UseFakeData;
            _model = new PlaceSearchModel(PlaceSearchFactory.Create(fake), Mathf.Max(1, rows.Length));
            _model.Changed += Render;

            if (field != null) field.onSubmit.AddListener(Submit);
            if (searchButton != null) searchButton.onClick.AddListener(SubmitField);
            if (blocker != null) blocker.onClick.AddListener(Dismiss);
            for (int i = 0; i < rows.Length; i++)
            {
                int index = i; // one closure per row, made once
                if (rows[i] != null) rows[i].onClick.AddListener(() => Pick(index));
            }
        }

        void OnEnable()
        {
            if (controller != null) controller.CentreChanged += RefreshPlaceholder;
            RefreshPlaceholder();
            Render();
            SetBlocker(false);
        }

        void OnDisable()
        {
            if (controller != null) controller.CentreChanged -= RefreshPlaceholder;
            if (_model != null) _model.Close();
            SetBlocker(false);
        }

        void OnDestroy()
        {
            if (_model == null) return;
            _model.Changed -= Render;
            _model.Close();
        }

        void Update()
        {
            bool wanted = (_model != null && _model.IsOpen) || (field != null && field.isFocused);
            if (wanted != _blockerOn) SetBlocker(wanted);
        }

        // ---- Input ---------------------------------------------------------------------------

        void SubmitField()
        {
            if (field != null) Submit(field.text);
        }

        /// <summary>Searches for the text near the current map centre. The keyboard's Done key and
        /// the Search button both end here.</summary>
        public void Submit(string text)
        {
            if (_model == null) return;
            GeoPoint near = controller != null ? controller.Centre : default;
            // The model catches everything; the task only exists so tests can wait for it.
            _ = _model.SearchAsync(text, near);
        }

        /// <summary>Loads the map of the index-th match and closes the search.</summary>
        public void Pick(int index)
        {
            if (_model == null || index < 0 || index >= _model.Matches.Count) return;
            PlaceMatch match = _model.Matches[index];
            Dismiss();
            if (field != null) field.text = string.Empty; // the placeholder (the place name) shows again
            if (controller != null) controller.SetCentre(match.Position, match.Name);
        }

        /// <summary>Closes the list and the keyboard. The typed text stays in the field.</summary>
        public void Dismiss()
        {
            if (_model != null) _model.Close();
            if (field != null && field.isFocused) field.DeactivateInputField();
        }

        // ---- Drawing -------------------------------------------------------------------------

        void RefreshPlaceholder()
        {
            if (placeholder == null) return;
            placeholder.text = PlaceholderPrefix + (controller != null ? controller.PlaceName : MapCentreState.FallbackName);
        }

        void SetBlocker(bool on)
        {
            _blockerOn = on;
            if (blocker != null && blocker.gameObject.activeSelf != on) blocker.gameObject.SetActive(on);
        }

        void Render()
        {
            if (_model == null || listPanel == null) return;
            PlaceSearchState state = _model.State;
            bool open = state != PlaceSearchState.Idle;
            if (listPanel.gameObject.activeSelf != open) listPanel.gameObject.SetActive(open);
            if (!open) return;

            int shown = state == PlaceSearchState.Results ? Mathf.Min(_model.Matches.Count, rows.Length) : 0;
            for (int i = 0; i < rows.Length; i++)
            {
                bool on = i < shown;
                if (rows[i] == null) continue;
                if (rows[i].gameObject.activeSelf != on) rows[i].gameObject.SetActive(on);
                if (!on) continue;
                PlaceMatch match = _model.Matches[i];
                if (i < rowNames.Length && rowNames[i] != null) rowNames[i].text = match.Name;
                if (i < rowAddresses.Length && rowAddresses[i] != null)
                    rowAddresses[i].text = string.IsNullOrWhiteSpace(match.Address) ? string.Empty : match.Address;
            }

            bool hasMessage = shown == 0;
            if (message != null)
            {
                if (message.gameObject.activeSelf != hasMessage) message.gameObject.SetActive(hasMessage);
                if (hasMessage)
                {
                    message.text = _model.Message ?? string.Empty;
                    message.color = state == PlaceSearchState.Failed ? errorColor : messageColor;
                }
            }

            // Rows and the message share the same slots from the top of the panel.
            int slots = Mathf.Max(1, shown);
            Vector2 size = listPanel.sizeDelta;
            size.y = 2f * listPadding + slots * rowHeight;
            listPanel.sizeDelta = size;
        }
    }
}
