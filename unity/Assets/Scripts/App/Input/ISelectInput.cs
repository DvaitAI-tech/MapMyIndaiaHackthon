// Abstract "select" input: a tap on a phone now, a controller / hand / gaze ray on glasses later.
using System;
using UnityEngine;

namespace ArMap.App
{
    public readonly struct SelectArgs
    {
        /// <summary>True when the select came from a screen position (handheld). Otherwise use Ray.</summary>
        public readonly bool HasScreenPoint;
        public readonly Vector2 ScreenPoint;
        public readonly Ray Ray;

        SelectArgs(bool hasScreenPoint, Vector2 screenPoint, Ray ray)
        {
            HasScreenPoint = hasScreenPoint;
            ScreenPoint = screenPoint;
            Ray = ray;
        }

        public static SelectArgs FromScreenPoint(Vector2 screenPoint) => new SelectArgs(true, screenPoint, default);
        public static SelectArgs FromRay(Ray worldRay) => new SelectArgs(false, default, worldRay);
    }

    public interface ISelectInput
    {
        /// <summary>Raised once per completed select gesture that did not land on UI.</summary>
        event Action<SelectArgs> Selected;
    }
}
