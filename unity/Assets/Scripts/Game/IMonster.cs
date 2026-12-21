// The game layer's view of a monster. Kept thin on purpose: a later milestone swaps a local
// monster for a networked one, so nothing outside the monster should reach for a concrete class.
// Everything a caller needs to find it (position + target bound), hurt it (ApplyDamage) and react
// to it (Damaged / Died) is here; how it looks and animates is the implementation's business.
using System;
using UnityEngine;

namespace ArMap.Game
{
    public interface IMonster
    {
        /// <summary>Position in the map-root local frame (metres, x east, y up, z north,
        /// origin = miniature centre). Feet are at local y = 0.</summary>
        Vector3 LocalPosition { get; }

        /// <summary>Target bound for aiming, in map-root local metres: an upright capsule standing on
        /// <see cref="LocalPosition"/>, this tall. Shrinks while the monster is burrowed.</summary>
        float HeightMetres { get; }

        /// <summary>Radius of the target capsule, in map-root local metres.</summary>
        float RadiusMetres { get; }

        /// <summary>Current health, between 0 and <see cref="MaxHealth"/>.</summary>
        float Health { get; }

        /// <summary>Full health.</summary>
        float MaxHealth { get; }

        /// <summary>False once health reaches zero.</summary>
        bool IsAlive { get; }

        /// <summary>The monster's root transform (a child of the map root), for distance and aim
        /// queries. The map root's scale/rotation apply to it automatically. Do not hold on to it
        /// after <see cref="Died"/>: a dead monster removes itself.</summary>
        Transform Transform { get; }

        /// <summary>Takes health away. Amounts that are zero, negative or NaN are ignored, and so is
        /// any damage to a dead monster. Raises <see cref="Damaged"/>, then <see cref="Died"/> if
        /// this was the killing hit.</summary>
        void ApplyDamage(float amount);

        /// <summary>True while the monster shows its see-through silhouette (M3 Reveal).</summary>
        bool IsRevealed { get; }

        /// <summary>Shows or hides the monster's silhouette through whatever stands in front of it.
        /// Purely a local visual: it changes nothing about where the monster is or whether a select
        /// can reach it. Turning it on for a dead monster is ignored; the silhouette of a monster
        /// that dies goes away with the monster.</summary>
        void SetRevealed(bool revealed);

        /// <summary>M4: puts the monster on a point of the map-root local frame, facing
        /// <paramref name="headingDegrees"/> (yaw about local y: 0 = north / +z, 90 = east / +x).
        /// Where it goes is decided outside the monster (a local brain now, a server later); the
        /// monster only shows it. <see cref="LocalPosition"/> reads back the same point.</summary>
        void MoveTo(Vector3 localPosition, float headingDegrees);

        /// <summary>M4: how much of the monster is above ground, 1 = standing, 0 = fully burrowed.
        /// The target bound shrinks with it: <see cref="HeightMetres"/> is scaled by this value, so
        /// a burrowed monster cannot be hit.</summary>
        float Emerged { get; }

        /// <summary>Sets <see cref="Emerged"/> (clamped to 0..1).</summary>
        void SetEmerged(float fraction);

        /// <summary>Raised after every hit that took health away, the killing one included.</summary>
        event Action<IMonster> Damaged;

        /// <summary>Raised once, when health reaches zero. The monster plays its own death effect
        /// and then removes itself.</summary>
        event Action<IMonster> Died;
    }
}
