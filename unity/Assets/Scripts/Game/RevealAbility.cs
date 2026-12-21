// M3, the Reveal ability: one press shows the live monster through the buildings for a few seconds
// and sends a ring across the ground, then the ability is locked for a cooldown.
//
// Reveal only SHOWS the monster (IMonster.SetRevealed). It does not touch the fight: a select that
// is blocked by a building is still blocked while the silhouette is up.
//
// Input stays abstract: the HUD button calls Activate() on the phone; on glasses any other trigger
// (ray on a world-space button, a hand gesture) calls the same method.
//
// Rules, all in one place:
//   * The button is visible only while a map is on the floor (MapShown .. MapRemoved).
//   * The cooldown counts from the press and keeps running through area changes and Reset, so
//     taking the map off the floor is no way around it.
//   * The reveal applies to the monster that was alive at the press. One that respawns inside the
//     window is not revealed (unless `revealRespawned` is switched on).
//   * No live monster at the press: the ring still plays and the cooldown still starts.
//   * Reset: the silhouette and the ring go at once. Area change: the ring goes (the radius
//     changed); a monster that survives the change keeps its silhouette until the window ends.
// The timing itself is RevealCooldown (plain class, unit-tested).
using ArMap.App;
using ArMap.Mappls;
using UnityEngine;
using UnityEngine.UI;

namespace ArMap.Game
{
    public sealed class RevealAbility : MonoBehaviour
    {
        [Header("Wiring")]
        [Tooltip("The App's MapPlacementController. Set by the scene builder.")]
        [SerializeField] MapPlacementController placement;
        [SerializeField] MonsterGameController game;
        [Tooltip("The HUD button. Shown only while a map is placed; its onClick calls Activate().")]
        [SerializeField] Button button;
        [SerializeField] Text buttonLabel;
        [Tooltip("ArMap/ScanPulse material for the ring on the ground.")]
        [SerializeField] Material pulseMaterial;

        [Header("Timing (seconds)")]
        [Tooltip("How long the monster stays visible through buildings.")]
        [SerializeField, Min(0f)] float revealSeconds = 3f;
        [Tooltip("How long after a press the ability stays locked, counted from the press.")]
        [SerializeField, Min(0f)] float cooldownSeconds = 10f;
        [Tooltip("How long the ring takes from the map centre to the edge.")]
        [SerializeField, Min(0.05f)] float pulseSeconds = 0.6f;

        [Header("Rules")]
        [Tooltip("On: a monster that appears while the reveal window is open is revealed too.")]
        [SerializeField] bool revealRespawned;
        [SerializeField] string readyCaption = "Reveal";

        RevealCooldown _cooldown;
        ScanPulseEffect _pulse;
        Transform _mapRoot;
        float _radius;
        bool _mapShown;
        bool _revealing;
        IMonster _revealed;
        // What the button shows now: -1 nothing yet, 0 the ready caption, n the seconds left.
        int _shownSeconds = -1;

        /// <summary>True while the reveal window is open.</summary>
        public bool IsRevealing => _revealing;

        /// <summary>Wires the ability from code (scene builder, tests).</summary>
        public void Configure(MapPlacementController placementController, MonsterGameController gameController,
            Button revealButton, Text revealLabel, Material pulse)
        {
            placement = placementController;
            game = gameController;
            button = revealButton;
            buttonLabel = revealLabel;
            pulseMaterial = pulse;
        }

        void OnEnable()
        {
            if (_cooldown == null) _cooldown = new RevealCooldown(revealSeconds, cooldownSeconds);
            if (placement == null)
            {
                Debug.LogError("RevealAbility: no MapPlacementController wired.", this);
                SetMapShown(false);
                return;
            }
            placement.MapShown += OnMapShown;
            placement.MapRemoved += OnMapRemoved;
            _mapRoot = placement.IsPlaced ? placement.MapRoot : null;
            _radius = placement.RadiusMetres;
            SetMapShown(_mapRoot != null);
        }

        void OnDisable()
        {
            if (placement != null)
            {
                placement.MapShown -= OnMapShown;
                placement.MapRemoved -= OnMapRemoved;
            }
            EndReveal();
            StopPulse();
            SetMapShown(false);
        }

        void OnDestroy()
        {
            if (_pulse != null) Destroy(_pulse.gameObject);
        }

        /// <summary>Uses the ability. Does nothing while no map is placed or the cooldown runs.</summary>
        public void Activate()
        {
            if (!_mapShown || _cooldown == null) return;
            float now = Time.time;
            if (!_cooldown.TryActivate(now)) return;

            EndRevealVisual();
            _revealing = true;
            IMonster monster = game != null ? game.Monster : null;
            if (monster != null && monster.IsAlive) Reveal(monster);
            PlayPulse();
            RefreshButton(now);
            Debug.Log(_revealed != null ? "[ArMap] reveal used" : "[ArMap] reveal used, no live monster");
        }

        void Update()
        {
            float now = Time.time;
            if (_revealing)
            {
                if (!_cooldown.IsRevealActive(now))
                {
                    EndReveal();
                }
                else if (revealRespawned && game != null)
                {
                    IMonster monster = game.Monster;
                    if (monster != null && monster.IsAlive && !ReferenceEquals(monster, _revealed))
                    {
                        EndRevealVisual();
                        Reveal(monster);
                    }
                }
            }
            if (_mapShown) RefreshButton(now);
        }

        // ---- Map lifecycle -------------------------------------------------------------------

        void OnMapShown(Transform mapRoot, LocalScene scene)
        {
            _mapRoot = mapRoot;
            _radius = scene != null ? scene.RadiusM : placement.RadiusMetres;
            // A ring sized for the previous area would be wrong on the new one.
            StopPulse();
            SetMapShown(mapRoot != null);
        }

        void OnMapRemoved()
        {
            EndReveal();
            StopPulse();
            _mapRoot = null;
            SetMapShown(false);
        }

        void SetMapShown(bool shown)
        {
            _mapShown = shown;
            _shownSeconds = -1;
            if (button != null && button.gameObject.activeSelf != shown) button.gameObject.SetActive(shown);
            if (shown) RefreshButton(Time.time);
        }

        // ---- Reveal --------------------------------------------------------------------------

        void Reveal(IMonster monster)
        {
            monster.SetRevealed(true);
            _revealed = monster;
        }

        // Closes the window (the cooldown keeps running) and takes the silhouette away.
        void EndReveal()
        {
            _revealing = false;
            if (_cooldown != null) _cooldown.EndReveal();
            EndRevealVisual();
        }

        void EndRevealVisual()
        {
            IMonster monster = _revealed;
            _revealed = null;
            // A monster that was killed or replaced has already destroyed itself, silhouette included.
            if (monster == null || (monster is Object unityObject && unityObject == null)) return;
            monster.SetRevealed(false);
        }

        // ---- Ring ----------------------------------------------------------------------------

        void PlayPulse()
        {
            if (_mapRoot == null) return;
            if (_pulse == null)
            {
                var go = new GameObject("Scan Pulse");
                go.transform.SetParent(_mapRoot, false);
                _pulse = go.AddComponent<ScanPulseEffect>();
                _pulse.Initialize(pulseMaterial);
            }
            else if (_pulse.transform.parent != _mapRoot)
            {
                _pulse.transform.SetParent(_mapRoot, false);
            }
            _pulse.Play(_radius, pulseSeconds);
        }

        void StopPulse()
        {
            if (_pulse != null) _pulse.Stop();
        }

        // ---- Button --------------------------------------------------------------------------

        // Called every frame while the button is visible; touches the UI only when the whole
        // second shown changes, so there is no per-frame allocation or canvas rebuild.
        void RefreshButton(float now)
        {
            int seconds = _cooldown != null ? _cooldown.SecondsToShow(now) : 0;
            if (seconds == _shownSeconds) return;
            _shownSeconds = seconds;
            bool ready = seconds == 0;
            if (buttonLabel != null) buttonLabel.text = ready ? readyCaption : seconds + " s";
            if (button != null)
            {
                button.interactable = ready;
                // Dimmed while locked, but the countdown stays readable.
                var group = button.GetComponent<CanvasGroup>();
                if (group != null) group.alpha = ready ? 1f : 0.6f;
            }
        }
    }
}
