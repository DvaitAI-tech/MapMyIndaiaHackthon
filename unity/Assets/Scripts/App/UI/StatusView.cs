// One status line on the overlay. Only touched on state changes, never per frame.
using UnityEngine;
using UnityEngine.UI;

namespace ArMap.App
{
    public sealed class StatusView : MonoBehaviour
    {
        [SerializeField] Text label;
        [SerializeField] GameObject panel;
        [SerializeField] Color normalColor = Color.white;
        [SerializeField] Color errorColor = new Color(1f, 0.55f, 0.5f);

        public string CurrentText => label != null ? label.text : null;
        public bool IsVisible => panel != null && panel.activeSelf;

        public void Configure(Text statusLabel, GameObject statusPanel)
        {
            label = statusLabel;
            panel = statusPanel;
        }

        public void ShowMessage(string message) => Show(message, normalColor);

        public void ShowError(string message) => Show(message, errorColor);

        public void Hide()
        {
            if (panel != null) panel.SetActive(false);
        }

        void Show(string message, Color color)
        {
            if (label != null)
            {
                label.text = message;
                label.color = color;
            }
            if (panel != null) panel.SetActive(true);
        }
    }
}
