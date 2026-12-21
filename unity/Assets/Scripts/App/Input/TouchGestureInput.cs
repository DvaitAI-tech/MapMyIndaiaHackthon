// Phone gestures: tap = select, two-finger pinch = zoom. (In the Editor: click and scroll wheel.)
// One component owns both so they can never fire together: as soon as a second finger is down the
// pending tap is cancelled and stays cancelled until every finger has lifted.
// Touches that start on UI are ignored for both gestures. No allocations per frame.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;

namespace ArMap.App
{
    public sealed class TouchGestureInput : MonoBehaviour, ISelectInput, IZoomInput
    {
        [Tooltip("A press that moves further than this (in pixels) is a drag, not a tap.")]
        [SerializeField] float maxTapMovePixels = 40f;
        [Tooltip("Fingers closer together than this (in pixels) do not drive the pinch; avoids huge ratios.")]
        [SerializeField] float minPinchDistancePixels = 40f;
        [Tooltip("Editor only: zoom factor per scroll-wheel notch.")]
        [SerializeField] float scrollZoomFactor = 1.1f;

        public event Action<SelectArgs> Selected;
        public event Action<float> ZoomBy;

        readonly List<RaycastResult> _uiHits = new List<RaycastResult>(8);
        PointerEventData _pointerData;
        EventSystem _pointerDataOwner;

        // Tap state.
        Vector2 _pressPosition;
        bool _pressTracked;
        float _maxMovedSqr;

        // Pinch state.
        bool _pinching;
        bool _pinchBlocked;
        bool _multiTouchSeen;
        float _lastPinchDistance;

        void Update()
        {
            Touchscreen touch = Touchscreen.current;
            if (touch != null)
            {
                UpdatePinch(touch);
                UpdateTap(touch.primaryTouch.press, touch.primaryTouch.position.ReadValue());
                return;
            }

            Mouse mouse = Mouse.current;
            if (mouse == null) return;
            UpdateTap(mouse.leftButton, mouse.position.ReadValue());
            float scroll = mouse.scroll.ReadValue().y;
            if (scroll != 0f && !IsOverUi(mouse.position.ReadValue()))
                ZoomBy?.Invoke(scroll > 0f ? scrollZoomFactor : 1f / scrollZoomFactor);
        }

        void UpdatePinch(Touchscreen touch)
        {
            // First two fingers that are down, in slot order (a finger keeps its slot while held).
            ReadOnlyArray<TouchControl> touches = touch.touches;
            int pressed = 0;
            Vector2 a = default, b = default;
            for (int i = 0; i < touches.Count; i++)
            {
                TouchControl t = touches[i];
                if (!t.press.isPressed) continue;
                if (pressed == 0) a = t.position.ReadValue();
                else if (pressed == 1) b = t.position.ReadValue();
                pressed++;
            }

            if (pressed == 0)
            {
                _multiTouchSeen = false;
                _pinching = false;
                _pinchBlocked = false;
                return;
            }

            if (pressed < 2)
            {
                _pinching = false;
                _pinchBlocked = false;
                return;
            }

            // Two or more fingers: this gesture can no longer be a tap.
            _multiTouchSeen = true;
            _pressTracked = false;

            float distance = (a - b).magnitude;
            if (!_pinching)
            {
                _pinching = true;
                _pinchBlocked = IsOverUi(a) || IsOverUi(b);
                _lastPinchDistance = distance;
                return;
            }
            if (_pinchBlocked) return;
            if (distance < minPinchDistancePixels || _lastPinchDistance < minPinchDistancePixels)
            {
                _lastPinchDistance = distance;
                return;
            }

            float factor = distance / _lastPinchDistance;
            // Ignore sensor jitter; accumulate until the change is worth applying.
            if (Mathf.Abs(factor - 1f) < 0.01f) return;
            _lastPinchDistance = distance;
            ZoomBy?.Invoke(factor);
        }

        void UpdateTap(ButtonControl press, Vector2 position)
        {
            if (press.wasPressedThisFrame)
            {
                _pressPosition = position;
                _pressTracked = !_multiTouchSeen && !IsOverUi(position);
                _maxMovedSqr = 0f;
            }

            if (_pressTracked && press.isPressed)
            {
                // Remember the furthest drift while the finger is down; the position reported on
                // the release frame is not reliable on every device.
                float moved = (position - _pressPosition).sqrMagnitude;
                if (moved > _maxMovedSqr) _maxMovedSqr = moved;
            }

            if (press.wasReleasedThisFrame && _pressTracked)
            {
                _pressTracked = false;
                if (_maxMovedSqr <= maxTapMovePixels * maxTapMovePixels)
                    Selected?.Invoke(SelectArgs.FromScreenPoint(_pressPosition));
            }
        }

        bool IsOverUi(Vector2 screenPoint)
        {
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null) return false;
            if (_pointerData == null || _pointerDataOwner != eventSystem)
            {
                _pointerData = new PointerEventData(eventSystem);
                _pointerDataOwner = eventSystem;
            }
            _pointerData.position = screenPoint;
            _uiHits.Clear();
            eventSystem.RaycastAll(_pointerData, _uiHits);
            bool over = _uiHits.Count > 0;
            _uiHits.Clear();
            return over;
        }
    }
}
