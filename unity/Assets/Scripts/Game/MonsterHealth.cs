// Health of one monster as plain state, so the rules are unit-tested without a scene:
// damage only ever lowers health, never below zero, and a dead monster stays dead.
namespace ArMap.Game
{
    public sealed class MonsterHealth
    {
        public float Max { get; }
        public float Current { get; private set; }
        public bool IsAlive => Current > 0f;

        public MonsterHealth(float max)
        {
            // A monster always starts alive: anything that is not a positive number becomes 1.
            Max = max > 0f && !float.IsInfinity(max) ? max : 1f;
            Current = Max;
        }

        /// <summary>Takes <paramref name="amount"/> away. Returns true when health changed. Zero,
        /// negative and NaN amounts, and any damage once dead, change nothing.</summary>
        public bool ApplyDamage(float amount)
        {
            if (!IsAlive || !(amount > 0f)) return false;
            float next = Current - amount;
            // A sliver of slack for rounding, so three hits of 1/3 kill a monster of 1.
            Current = next > Max * 1e-4f ? next : 0f;
            return true;
        }
    }
}
