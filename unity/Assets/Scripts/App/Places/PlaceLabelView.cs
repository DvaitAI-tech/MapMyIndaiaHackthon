// One place label: a small world-space canvas whose origin is the place's point (ground, or the
// roof above it). In its own units, bottom to top: a dot on the point, a pin, a dark plate with
// the name and one secondary line. PlaceLabelLayer positions, turns and scales the canvas; this
// class only builds it and changes it when the content or the level changes.
using System;
using UnityEngine;
using UnityEngine.UI;

namespace ArMap.App
{
    /// <summary>Look of the labels, in label units (see LabelLayout). Tuned on the scene object.</summary>
    [Serializable]
    public sealed class PlaceLabelStyle
    {
        [Tooltip("Dynamic font for the text. The scene builder sets Unity's built-in LegacyRuntime font.")]
        public Font font;
        [Tooltip("UI material using ArMap/LabelUI, so labels draw over the model. Empty = Unity's UI default (hidden behind buildings).")]
        public Material material;

        [Header("Size in the view")]
        [Tooltip("Label units along the shorter side of the view. 1080 = one unit per pixel on a 1080 px wide phone. Smaller = bigger labels.")]
        public float shortSideUnits = 1080f;
        public int nameFontSize = 38;
        public int detailFontSize = 28;
        public float plateMinWidth = 120f;
        public float plateMaxWidth = 400f;
        public float paddingX = 16f;
        public float paddingY = 9f;
        public float border = 2f;

        [Header("Text limits")]
        public int maxNameChars = 28;
        public int maxCategoryChars = 18;

        [Header("Pin")]
        [Tooltip("Pin length of the lowest level: gap between the point and the plate.")]
        public float pinLength = 36f;
        public float pinWidth = 5f;
        public float dotSize = 16f;

        [Header("Crowding")]
        [Tooltip("How many heights a plate may take to get out of the way of another one. Beyond that the lower-priority label shrinks to its dot.")]
        [Range(1, 6)] public int maxLevels = 3;
        [Tooltip("Gap between two staggered plates. Kept above the appear margin, or stacked plates would block each other.")]
        public float levelGap = 12f;
        [Tooltip("Clear space a plate needs around it before it appears or moves to another level.")]
        public float appearMargin = 10f;
        [Tooltip("Overlap a shown plate tolerates before it gives way. With the margin this is the hysteresis band.")]
        public float keepOverlap = 6f;

        [Header("Colours")]
        public Color plateColor = new Color(0.05f, 0.06f, 0.08f, 0.9f);
        public Color borderColor = new Color(1f, 1f, 1f, 0.55f);
        public Color nameColor = Color.white;
        public Color detailColor = new Color(0.74f, 0.86f, 1f, 1f);
        public Color pinColor = new Color(0.05f, 0.06f, 0.08f, 1f);
        public Color dotColor = new Color(1f, 0.42f, 0.16f, 1f);

        public float NameLineHeight => Mathf.Ceil(nameFontSize * 1.2f);
        public float DetailLineHeight => Mathf.Ceil(detailFontSize * 1.2f);
        public float PlateHeight => 2f * (paddingY + border) + NameLineHeight + DetailLineHeight;
        public float LevelStep => PlateHeight + Mathf.Max(levelGap, appearMargin + 1f);

        /// <summary>The look of the one label for the place being looked at: larger, with a
        /// yellow rim and dot, so it reads as "this one" next to the plain dots.</summary>
        public static PlaceLabelStyle Highlighted()
        {
            return new PlaceLabelStyle
            {
                nameFontSize = 50,
                detailFontSize = 36,
                plateMinWidth = 180f,
                plateMaxWidth = 640f,
                paddingX = 22f,
                paddingY = 12f,
                border = 4f,
                maxNameChars = 36,
                maxCategoryChars = 24,
                pinLength = 64f,
                pinWidth = 6f,
                dotSize = 26f,
                plateColor = new Color(0.04f, 0.05f, 0.07f, 0.95f),
                borderColor = new Color(1f, 0.86f, 0.2f, 1f),
                detailColor = new Color(1f, 0.93f, 0.6f, 1f),
                pinColor = new Color(1f, 0.86f, 0.2f, 1f),
                dotColor = new Color(1f, 0.86f, 0.2f, 1f),
            };
        }
    }

    public sealed class PlaceLabelView
    {
        public readonly GameObject Root;
        public readonly Transform Transform;
        public readonly Canvas Canvas;

        readonly PlaceLabelStyle _style;
        readonly RectTransform _pin;
        readonly RectTransform _plate;
        readonly Text _name;
        readonly Text _detail;
        int _level = int.MinValue;

        /// <summary>Position in the place frame: metres east, up, north.</summary>
        public Vector3 LocalPoint;
        public float PlateWidth { get; private set; }
        /// <summary>LabelLayout level being shown; LabelLayout.Collapsed = dot only.</summary>
        public int Level => _level;
        public string NameText => _name.text;
        public string DetailText => _detail.text;
        public bool PlateVisible => _plate.gameObject.activeSelf;

        public PlaceLabelView(Transform parent, PlaceLabelStyle style)
        {
            _style = style;

            Root = new GameObject("Place Label", typeof(RectTransform));
            Root.transform.SetParent(parent, false);
            Transform = Root.transform;
            var rootRect = (RectTransform)Transform;
            rootRect.pivot = new Vector2(0.5f, 0f); // the canvas origin is the place's point
            rootRect.sizeDelta = new Vector2(style.plateMaxWidth, style.pinLength + style.PlateHeight);
            Canvas = Root.AddComponent<Canvas>();
            Canvas.renderMode = RenderMode.WorldSpace;
            // No GraphicRaycaster: picking a label (stage "details on tap") goes through
            // ISelectInput rays, not through touch-only uGUI events.

            // Order matters for batching: the untextured parts first, then the two texts.
            _pin = AddImage(Transform, "Pin", style.pinColor);
            SetBottomCentre(_pin, 0f, style.pinWidth, style.pinLength);

            RectTransform rim = AddImage(Transform, "Dot Rim", style.pinColor);
            SetCentred(rim, style.dotSize + 6f);
            RectTransform dot = AddImage(Transform, "Dot", style.dotColor);
            SetCentred(dot, style.dotSize);

            _plate = AddImage(Transform, "Plate", style.borderColor);
            RectTransform fill = AddImage(_plate, "Fill", style.plateColor);
            fill.anchorMin = Vector2.zero;
            fill.anchorMax = Vector2.one;
            fill.offsetMin = new Vector2(style.border, style.border);
            fill.offsetMax = new Vector2(-style.border, -style.border);

            float top = style.border + style.paddingY;
            _name = AddText(_plate, "Name", style.nameFontSize, FontStyle.Bold, style.nameColor, top, style.NameLineHeight);
            _detail = AddText(_plate, "Detail", style.detailFontSize, FontStyle.Normal, style.detailColor, top + style.NameLineHeight, style.DetailLineHeight);
        }

        /// <summary>Sets both lines and sizes the plate to them. Long text is shortened with an
        /// ellipsis until it fits the widest plate. Called once per load, not per frame.</summary>
        public void SetContent(string name, string category, float distanceM)
        {
            float inner = _style.plateMaxWidth - 2f * (_style.paddingX + _style.border);

            int chars = _style.maxNameChars;
            string nameText = PlaceLabelText.Truncate(name, chars);
            float nameWidth = Measure(_name, nameText);
            while (nameWidth > inner && chars > 4)
            {
                chars--;
                nameText = PlaceLabelText.Truncate(name, chars);
                nameWidth = Measure(_name, nameText);
            }

            chars = _style.maxCategoryChars;
            string detailText = PlaceLabelText.Detail(category, distanceM, chars);
            float detailWidth = Measure(_detail, detailText);
            while (detailWidth > inner && chars > 4)
            {
                chars--;
                detailText = PlaceLabelText.Detail(category, distanceM, chars);
                detailWidth = Measure(_detail, detailText);
            }

            _name.text = nameText;
            _detail.text = detailText;
            float width = Mathf.Max(nameWidth, detailWidth) + 2f * (_style.paddingX + _style.border);
            PlateWidth = Mathf.Clamp(Mathf.Ceil(width), _style.plateMinWidth, _style.plateMaxWidth);
            Root.name = "Place Label: " + nameText;

            _level = int.MinValue; // force the next SetLevel to lay the plate out at the new width
        }

        /// <summary>Moves the plate to a level or hides it. Touches the canvas only on a change.</summary>
        public void SetLevel(int level)
        {
            if (level == _level) return;
            _level = level;
            bool shown = level >= 0;
            if (_plate.gameObject.activeSelf != shown) _plate.gameObject.SetActive(shown);
            if (_pin.gameObject.activeSelf != shown) _pin.gameObject.SetActive(shown);
            if (!shown) return;
            float lift = LabelLayout.PlateBottom(_style.pinLength, _style.LevelStep, level);
            SetBottomCentre(_pin, 0f, _style.pinWidth, lift);
            SetBottomCentre(_plate, lift, PlateWidth, _style.PlateHeight);
        }

        RectTransform AddImage(Transform parent, string name, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            if (_style.material != null) image.material = _style.material;
            return (RectTransform)go.transform;
        }

        Text AddText(Transform parent, string name, int size, FontStyle fontStyle, Color color, float top, float height)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -top);
            rect.sizeDelta = new Vector2(0f, height);
            var text = go.AddComponent<Text>();
            text.font = _style.font;
            text.fontSize = size;
            text.fontStyle = fontStyle;
            text.color = color;
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.supportRichText = false; // place names are data, not markup
            text.raycastTarget = false;
            if (_style.material != null) text.material = _style.material;
            return text;
        }

        static void SetBottomCentre(RectTransform rect, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
            rect.pivot = new Vector2(0.5f, 0f);
            rect.anchoredPosition = new Vector2(0f, y);
            rect.sizeDelta = new Vector2(width, height);
        }

        // A square turned 45 degrees, centred on the canvas origin: reads as a marker without a sprite.
        static void SetCentred(RectTransform rect, float size)
        {
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(size, size);
            rect.localRotation = Quaternion.Euler(0f, 0f, 45f);
        }

        // Width of one line in label units. Falls back to an estimate when there is no font
        // (a bare test object), so the layout still has sensible numbers.
        static float Measure(Text text, string value)
        {
            if (string.IsNullOrEmpty(value)) return 0f;
            float width = 0f;
            if (text.font != null)
            {
                TextGenerationSettings settings = text.GetGenerationSettings(Vector2.zero);
                settings.resizeTextForBestFit = false;
                float ppu = text.pixelsPerUnit;
                width = text.cachedTextGeneratorForLayout.GetPreferredWidth(value, settings) / (ppu > 0f ? ppu : 1f);
            }
            if (!(width > 0f)) width = value.Length * text.fontSize * 0.55f;
            return width;
        }
    }
}
