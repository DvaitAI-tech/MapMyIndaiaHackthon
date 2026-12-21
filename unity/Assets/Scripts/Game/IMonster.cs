// The game layer's view of a monster. Kept thin on purpose: a later milestone swaps a local
// monster for a networked one, so nothing outside the monster should reach for a concrete class.
// M1 only needs "where is it" and "does it exist"; health/alive are here so M2+ abilities have a
// target contract without reshaping this interface.
using UnityEngine;

namespace ArMap.Game
{
    public interface IMonster
    {
        /// <summary>Position in the map-root local frame (metres, x east, y up, z north,
        /// origin = miniature centre). Feet are at local y = 0.</summary>
        Vector3 LocalPosition { get; }

        /// <summary>Current health. M1 keeps it at <see cref="MaxHealth"/>.</summary>
        float Health { get; }

        /// <summary>Full health.</summary>
        float MaxHealth { get; }

        /// <summary>False once health reaches zero (M2+); always true in M1.</summary>
        bool IsAlive { get; }

        /// <summary>The monster's root transform (a child of the map root), for distance and aim
        /// queries. The map root's scale/rotation apply to it automatically.</summary>
        Transform Transform { get; }
    }
}
