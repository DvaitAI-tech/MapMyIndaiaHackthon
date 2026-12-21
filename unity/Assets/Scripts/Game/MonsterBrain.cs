// M4: where the monster is and what it is doing. A plain class (no MonoBehaviour, no Transform):
// MonsterGameController feeds it time, the viewer's position and the events "hit" / "revealed",
// and copies Position, HeadingDegrees and Emerged onto the IMonster every frame. A networked
// monster replaces this class with positions from the server and keeps the same IMonster calls.
//
// Map-root local frame throughout (metres, x east, z north); Vector2 is (x, z). Speeds are real
// metres per second in that frame, so zoom and the anchor do not change them.
//
//   Hiding     stands on its spot behind a building, now and then sways sideways (peek).
//              hit                         -> Fleeing at once
//              revealed                    -> Fleeing after revealFleeDelaySeconds
//              undisturbed for patrolAfter -> Patrolling, when the roads lead somewhere
//   Fleeing    goes to a new spot fast.   arrival -> Hiding
//   Patrolling goes to a new spot slowly, roads only.  hit / revealed -> Fleeing;  arrival -> Hiding
//
// How it travels (MoveKind):
//   Walk    roads exist and reach from here to the new spot: straight to the nearest road point,
//           along the road graph, straight off the road to the spot. The two straight legs are at
//           most maxStepOffMetres each and may cross a building.
//   Burrow  no usable road: shrinks into the ground (Emerged 1 -> 0), reappears on the new spot
//           (0 -> 1). While Emerged is below 1 the target bound shrinks with it.
//
// Fallbacks: no Buildings -> spots come from SpawnPointPicker (any free ground point, as in M2);
// no Roads -> every move is a burrow and there is no patrol.
//
// Per frame (Tick) nothing allocates and nothing scans the buildings; the picker, the route search
// and the peek's "is that side free" check run only when a move or a peek starts.
using System;
using System.Collections.Generic;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.Game
{
    public enum MonsterState { Hiding, Fleeing, Patrolling }

    public enum MoveKind { None, Walk, Burrow }

    [Serializable]
    public sealed class MonsterBrainSettings
    {
        [Tooltip("Real metres per second while running from a hit or a reveal.")]
        [Min(0.1f)] public float fleeSpeed = 12f;
        [Tooltip("Real metres per second while wandering along a road.")]
        [Min(0.1f)] public float patrolSpeed = 5f;
        [Tooltip("Seconds of hiding undisturbed before it wanders to another spot. 0 = never.")]
        [Min(0f)] public float patrolAfterSeconds = 20f;
        [Tooltip("A new hiding spot is at least this far from the current one, when the area allows.")]
        [Min(0f)] public float minMoveMetres = 25f;
        [Tooltip("Gap between the monster's bound and the wall it hides behind.")]
        [Min(0f)] public float standOffMetres = 1.5f;
        [Tooltip("Longest straight leg between a spot and the road. Further than this: burrow.")]
        [Min(0f)] public float maxStepOffMetres = 45f;
        [Tooltip("Longest road route it will walk. Longer: burrow.")]
        [Min(0f)] public float maxRouteMetres = 300f;
        [Tooltip("Seconds to sink into the ground, and again to come up.")]
        [Min(0.05f)] public float burrowSeconds = 0.45f;
        [Tooltip("Seconds between the Reveal showing it and it running away.")]
        [Min(0f)] public float revealFleeDelaySeconds = 1.2f;
        [Tooltip("Sideways sway while hiding, in metres. 0 = stands still.")]
        [Min(0f)] public float peekMetres = 4f;
        [Tooltip("Average seconds between two peeks.")]
        [Min(0.5f)] public float peekEverySeconds = 6f;
        [Tooltip("Seconds one peek takes, out and back.")]
        [Min(0.1f)] public float peekSeconds = 2.4f;
    }

    public sealed class MonsterBrain
    {
        /// <summary>Roads are used up to this fraction of the shown radius, so a walking monster
        /// keeps its whole body on the model.</summary>
        public const float RoadRadiusFraction = 0.95f;

        readonly MonsterBrainSettings _settings;
        readonly System.Random _random;
        readonly HidingSpotPicker _picker = new HidingSpotPicker();
        readonly PathWalker _walker = new PathWalker();

        IReadOnlyList<BuildingInfo> _buildings;
        IReadOnlyList<LayerMesh> _layers;
        RoadGraph _roads;
        float _radius;
        float _height = 15f;
        float _bodyRadius = 4.2f;

        Vector2 _position;
        float _heading;
        float _emerged = 1f;
        // The spot it hides on, or is travelling to.
        Vector2 _spot;
        Vector2 _away;
        BuildingInfo _building;
        float _speed;
        float _hidingFor;
        float _fleeIn = -1f;        // seconds until a reveal makes it run; negative = not pending
        float _burrowTime;
        bool _burrowMoved;
        float _nextPeekIn;
        float _peekTime = -1f;      // negative = not peeking
        float _peekSign;

        public MonsterBrain(MonsterBrainSettings settings, System.Random random)
        {
            _settings = settings ?? new MonsterBrainSettings();
            _random = random ?? new System.Random();
        }

        public MonsterState State { get; private set; }
        public MoveKind Move { get; private set; }
        /// <summary>Ground point (x east, y = z north).</summary>
        public Vector2 Position => _position;
        /// <summary>Yaw about local y, 0 = facing north (+z), 90 = east.</summary>
        public float HeadingDegrees => _heading;
        /// <summary>1 = standing on the ground, 0 = fully burrowed.</summary>
        public float Emerged => _emerged;
        /// <summary>The spot it hides on, or is travelling to.</summary>
        public Vector2 Spot => _spot;
        /// <summary>The building it hides behind; null when the spot is plain free ground.</summary>
        public BuildingInfo SpotBuilding => _building;
        /// <summary>Unit vector from the viewer through the building to the spot at the moment of
        /// the pick; zero when the spot is plain free ground.</summary>
        public Vector2 SpotAway => _away;
        public bool HasRoads => _roads != null;
        public RoadGraph Roads => _roads;

        /// <summary>Size of the creature, for clearances.</summary>
        public void SetBody(float heightMetres, float radiusMetres)
        {
            _height = Mathf.Max(0.01f, heightMetres);
            _bodyRadius = Mathf.Max(0f, radiusMetres);
        }

        /// <summary>The shown scene. Builds the road graph (allocates; once per scene). A null
        /// scene, or one without Buildings / Roads, is fine.</summary>
        public void SetScene(LocalScene scene, float fallbackRadiusM)
            => SetScene(scene, fallbackRadiusM, BuildRoads(scene, fallbackRadiusM));

        /// <summary>M5: the same with a road graph built once by the caller
        /// (<see cref="BuildRoads"/>) and shared by all the monsters of a round. The graph is only
        /// read and searched from the main thread, one search at a time.</summary>
        public void SetScene(LocalScene scene, float fallbackRadiusM, RoadGraph roads)
        {
            _radius = scene != null ? scene.RadiusM : fallbackRadiusM;
            _layers = scene != null ? scene.Layers : null;
            _buildings = scene != null ? scene.Buildings : null;
            _roads = scene != null ? roads : null;
        }

        /// <summary>The road graph of a scene, as SetScene builds it. Null without a scene.</summary>
        public static RoadGraph BuildRoads(LocalScene scene, float fallbackRadiusM)
            => scene != null ? RoadGraph.Build(scene.Roads, scene.RadiusM * RoadRadiusFraction) : null;

        /// <summary>M5: starts Hiding on a spot chosen by the caller (the round's spawner keeps the
        /// best of several <see cref="Begin"/> picks). <paramref name="away"/> is the unit vector
        /// from the viewer through the building to the spot, zero on plain free ground.</summary>
        public Vector2 BeginAt(Vector2 spot, Vector2 away, BuildingInfo building)
        {
            _spot = spot;
            _away = away;
            _building = building;
            _heading = 0f;
            Arrive();
            return _position;
        }

        /// <summary>A new monster: picks where it stands and starts Hiding there.</summary>
        /// <param name="viewer">The camera on the ground plane, or null.</param>
        /// <param name="avoid">Where the previous monster died, or null.</param>
        /// <param name="preferredWithoutBuildings">Used as it is when the scene has no usable
        /// building and the point is inside the area (the M1 fixed offset).</param>
        public Vector2 Begin(Vector2? viewer, Vector2? avoid, float minSeparation, Vector2? preferredWithoutBuildings = null)
        {
            _building = null;
            if (!TryPickBehindBuilding(viewer, avoid, minSeparation))
            {
                _away = Vector2.zero;
                _spot = preferredWithoutBuildings.HasValue && SpawnPointPicker.IsInside(preferredWithoutBuildings.Value, _radius)
                    ? preferredWithoutBuildings.Value
                    : PickFreeGround(avoid, minSeparation);
            }
            _heading = 0f;
            Arrive();
            return _position;
        }

        /// <summary>A select reached the monster and it survived.</summary>
        public void NotifyHit(Vector2? viewer)
        {
            if (State == MonsterState.Fleeing) return; // already running
            StartMove(MonsterState.Fleeing, viewer);
        }

        /// <summary>The Reveal ability has just shown the monster.</summary>
        public void NotifyRevealed()
        {
            if (State == MonsterState.Fleeing || _fleeIn >= 0f) return;
            _fleeIn = Mathf.Max(0f, _settings.revealFleeDelaySeconds);
        }

        /// <summary>The area changed under a live monster (call after <see cref="SetScene"/>).
        /// A monster on the move heads for a spot of the new scene; a hiding one stays, unless a
        /// building of the new scene now covers it, then it is put on a new spot at once.</summary>
        public void SceneChanged(Vector2? viewer)
        {
            _building = null; // belonged to the old scene's list
            if (Move != MoveKind.None)
            {
                // Its route was made of the old scene's roads. A patrol becomes a flee, so a move
                // always exists (a burrow needs no roads).
                StartMove(MonsterState.Fleeing, viewer);
                return;
            }
            _peekTime = -1f;
            _position = _spot;
            if (HidingSpotPicker.FindContaining(_buildings, _spot, 0f) < 0) return;
            if (!TryPickBehindBuilding(viewer, null, 0f))
            {
                _away = Vector2.zero;
                _spot = PickFreeGround(null, 0f);
            }
            Arrive();
        }

        /// <summary>Advances by <paramref name="dt"/> seconds.</summary>
        public void Tick(float dt, Vector2? viewer)
        {
            if (!(dt > 0f)) return;
            // A reveal makes it run a moment later, whether it was hiding or on patrol.
            if (_fleeIn >= 0f)
            {
                _fleeIn -= dt;
                if (_fleeIn <= 0f)
                {
                    _fleeIn = -1f;
                    if (State != MonsterState.Fleeing) StartMove(MonsterState.Fleeing, viewer);
                    return;
                }
            }
            switch (Move)
            {
                case MoveKind.Walk:
                    _walker.Advance(_speed * dt);
                    _position = _walker.Position;
                    FaceAlong(_walker.Direction);
                    if (_walker.Done) Arrive();
                    break;

                case MoveKind.Burrow:
                {
                    float half = Mathf.Max(0.05f, _settings.burrowSeconds);
                    _burrowTime += dt;
                    if (_burrowTime < half)
                    {
                        _emerged = 1f - _burrowTime / half;
                        break;
                    }
                    if (!_burrowMoved)
                    {
                        _burrowMoved = true;
                        _position = _spot;
                        FaceAlong(-_away);
                    }
                    float up = (_burrowTime - half) / half;
                    if (up >= 1f) Arrive();
                    else _emerged = up;
                    break;
                }

                default:
                    _hidingFor += dt;
                    if (_settings.patrolAfterSeconds > 0f && _roads != null && _hidingFor >= _settings.patrolAfterSeconds)
                    {
                        // No road route from here: stay, and ask again after the same wait.
                        if (!StartMove(MonsterState.Patrolling, viewer)) _hidingFor = 0f;
                        break;
                    }
                    TickPeek(dt);
                    break;
            }
            ClampToRadius();
        }

        // ---- Moves ---------------------------------------------------------------------------

        // Picks the next spot and the way there. False only for a patrol without a road route.
        bool StartMove(MonsterState state, Vector2? viewer)
        {
            Vector2 from = _position;
            Vector2 oldSpot = _spot, oldAway = _away;
            BuildingInfo oldBuilding = _building;
            if (!TryPickBehindBuilding(viewer, from, _settings.minMoveMetres))
            {
                _building = null;
                _away = Vector2.zero;
                _spot = PickFreeGround(from, _settings.minMoveMetres);
            }

            bool walk = _roads != null && _roads.TryFindRoute(from, _spot, _settings.maxStepOffMetres,
                _settings.maxRouteMetres, _walker.Points);
            if (!walk && state == MonsterState.Patrolling)
            {
                _spot = oldSpot;
                _away = oldAway;
                _building = oldBuilding;
                return false;
            }

            State = state;
            _fleeIn = -1f;
            _peekTime = -1f;
            if (walk)
            {
                Move = MoveKind.Walk;
                _walker.Restart();
                _speed = state == MonsterState.Fleeing ? _settings.fleeSpeed : _settings.patrolSpeed;
                _emerged = 1f;
            }
            else
            {
                Move = MoveKind.Burrow;
                _burrowTime = 0f;
                _burrowMoved = false;
            }
            return true;
        }

        void Arrive()
        {
            Move = MoveKind.None;
            State = MonsterState.Hiding;
            _position = _spot;
            _emerged = 1f;
            _hidingFor = 0f;
            _fleeIn = -1f;
            _peekTime = -1f;
            _nextPeekIn = _settings.peekEverySeconds * (0.5f + 0.5f * (float)_random.NextDouble());
            FaceAlong(-_away); // looks back at the viewer over (or round) its building
            ClampToRadius();
        }

        bool TryPickBehindBuilding(Vector2? viewer, Vector2? avoidPoint, float minSeparation)
        {
            if (_buildings == null || _buildings.Count == 0) return false;
            if (!_picker.TryPick(_buildings, _radius, viewer, _building, avoidPoint, minSeparation, _height,
                    _bodyRadius, _settings.standOffMetres, _random, out HidingSpot spot)) return false;
            _spot = spot.Point;
            _away = spot.Away;
            _building = spot.Building;
            return true;
        }

        // The fallback when no building offers a spot: any ground point, as in M2. SpawnPointPicker
        // keeps off the drawn building triangles; the few tries here also keep it out of the
        // building boxes (which are larger than the buildings), when there are any.
        Vector2 PickFreeGround(Vector2? avoid, float minSeparation)
        {
            Vector2 point = default;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                point = SpawnPointPicker.Pick(_layers, _radius, avoid, minSeparation, _height * 0.3f, _random);
                if (HidingSpotPicker.FindContaining(_buildings, point, 0f) < 0) break;
            }
            return point;
        }

        // ---- Peek ----------------------------------------------------------------------------

        // Slides sideways along the wall and back. The position really moves, so what the user
        // sees is what a select can hit.
        void TickPeek(float dt)
        {
            if (_settings.peekMetres <= 0f || _away == Vector2.zero) return;
            if (_peekTime < 0f)
            {
                _nextPeekIn -= dt;
                if (_nextPeekIn > 0f) return;
                _nextPeekIn = _settings.peekEverySeconds * (0.6f + 0.8f * (float)_random.NextDouble());
                float sign = _random.NextDouble() < 0.5 ? 1f : -1f;
                if (!PeekIsFree(sign))
                {
                    sign = -sign;
                    if (!PeekIsFree(sign)) return; // boxed in on both sides: stand still
                }
                _peekSign = sign;
                _peekTime = 0f;
            }
            _peekTime += dt;
            float k = _peekTime / Mathf.Max(0.1f, _settings.peekSeconds);
            if (k >= 1f)
            {
                _peekTime = -1f;
                _position = _spot;
                return;
            }
            _position = _spot + PeekOffset(_peekSign) * Mathf.Sin(k * Mathf.PI);
        }

        Vector2 PeekOffset(float sign) => new Vector2(-_away.y, _away.x) * (sign * _settings.peekMetres);

        bool PeekIsFree(float sign)
        {
            Vector2 target = _spot + PeekOffset(sign);
            return target.sqrMagnitude <= _radius * _radius
                && HidingSpotPicker.FindContaining(_buildings, target, 0f) < 0;
        }

        // ---- Helpers -------------------------------------------------------------------------

        void FaceAlong(Vector2 direction)
        {
            if (direction.sqrMagnitude < 1e-8f) return;
            _heading = Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg;
        }

        // Nothing above should put it outside; this is the guarantee.
        void ClampToRadius()
        {
            float sqr = _position.sqrMagnitude;
            if (_radius > 0f && sqr > _radius * _radius) _position *= _radius / Mathf.Sqrt(sqr);
        }
    }
}
