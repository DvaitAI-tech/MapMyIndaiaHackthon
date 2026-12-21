// Timing rules of the Reveal ability as plain state, so they are unit-tested without a scene.
// The caller supplies the clock (seconds, any monotonic source), nothing here reads UnityEngine.Time.
//   TryActivate(now) -> the reveal window runs for RevealSeconds and the ability is locked for
//                       CooldownSeconds, both counted from the press.
//   EndReveal()      -> closes the reveal window early (map taken off the floor); the lock stays.
namespace ArMap.Game
{
    public sealed class RevealCooldown
    {
        float _revealUntil = float.NegativeInfinity;
        float _readyAt = float.NegativeInfinity;

        /// <summary>How long one use shows the monster, seconds.</summary>
        public float RevealSeconds { get; }

        /// <summary>How long after a use the ability stays locked, seconds, counted from the press.</summary>
        public float CooldownSeconds { get; }

        public RevealCooldown(float revealSeconds, float cooldownSeconds)
        {
            RevealSeconds = Sanitize(revealSeconds);
            CooldownSeconds = Sanitize(cooldownSeconds);
        }

        /// <summary>True when the ability can be used.</summary>
        public bool IsReady(float now) => !(now < _readyAt);

        /// <summary>True while the monster should be shown.</summary>
        public bool IsRevealActive(float now) => now < _revealUntil;

        /// <summary>Seconds until the ability can be used again; 0 when it is ready.</summary>
        public float CooldownRemaining(float now) => IsReady(now) ? 0f : _readyAt - now;

        /// <summary>The whole number to show on the button: the remaining time rounded up, so it
        /// reads 10 right after the press and never shows 0 while still locked.</summary>
        public int SecondsToShow(float now)
        {
            float remaining = CooldownRemaining(now);
            if (remaining <= 0f) return 0;
            int whole = (int)remaining;
            // A sliver of slack so 10.0 computed as 9.9999995 + rounding still reads 10, not 11.
            return remaining - whole > 1e-3f ? whole + 1 : (whole < 1 ? 1 : whole);
        }

        /// <summary>Uses the ability. Returns false, changing nothing, while it is locked.</summary>
        public bool TryActivate(float now)
        {
            if (!IsReady(now)) return false;
            _revealUntil = now + RevealSeconds;
            _readyAt = now + CooldownSeconds;
            return true;
        }

        /// <summary>Closes the reveal window now. The lock keeps running.</summary>
        public void EndReveal() => _revealUntil = float.NegativeInfinity;

        /// <summary>Back to the initial state: nothing revealed, ready to use.</summary>
        public void Reset()
        {
            _revealUntil = float.NegativeInfinity;
            _readyAt = float.NegativeInfinity;
        }

        // Anything that is not a positive, finite number becomes 0.
        static float Sanitize(float seconds) => seconds > 0f && !float.IsInfinity(seconds) ? seconds : 0f;
    }
}
