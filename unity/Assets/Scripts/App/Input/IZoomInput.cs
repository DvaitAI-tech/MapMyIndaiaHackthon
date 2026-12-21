// Abstract continuous zoom input: a two-finger pinch on a phone now; glasses supply something
// else later (hand pinch-drag, controller thumbstick). Sits alongside ISelectInput.
using System;

namespace ArMap.App
{
    public interface IZoomInput
    {
        /// <summary>Raised while the user zooms. The argument is a multiplicative factor since the
        /// previous event: above 1 makes the model bigger, below 1 smaller.</summary>
        event Action<float> ZoomBy;
    }
}
