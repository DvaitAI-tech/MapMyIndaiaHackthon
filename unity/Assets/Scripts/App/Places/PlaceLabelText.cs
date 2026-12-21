// Text of a place label. Pure string work, unit-tested; nothing here touches Unity objects.
using System.Globalization;

namespace ArMap.App
{
    public static class PlaceLabelText
    {
        public const string Ellipsis = "…";
        public const string Separator = " · ";

        /// <summary>Cuts text to at most maxChars characters, the last one being an ellipsis when
        /// something was removed. Never splits a surrogate pair. Null gives an empty string.</summary>
        public static string Truncate(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            text = text.Trim();
            if (maxChars < 1) maxChars = 1;
            if (text.Length <= maxChars) return text;
            int keep = maxChars - 1;
            if (keep > 0 && char.IsHighSurrogate(text[keep - 1])) keep--;
            return text.Substring(0, keep).TrimEnd() + Ellipsis;
        }

        /// <summary>"35 m", "950 m", "1.2 km". Negative or NaN input counts as 0.</summary>
        public static string Distance(float metres)
        {
            if (!(metres > 0f)) metres = 0f;
            CultureInfo c = CultureInfo.InvariantCulture;
            // 999.5 and up would round to "1000 m".
            if (metres < 999.5f) return metres.ToString("F0", c) + " m";
            return (metres / 1000f).ToString("F1", c) + " km";
        }

        /// <summary>The secondary line: "Cafe · 35 m", or just "35 m" when there is no category.
        /// Only the category is shortened, the distance always stays whole.</summary>
        public static string Detail(string category, float distanceM, int maxCategoryChars)
        {
            string distance = Distance(distanceM);
            if (string.IsNullOrWhiteSpace(category)) return distance;
            return Truncate(category, maxCategoryChars) + Separator + distance;
        }
    }
}
