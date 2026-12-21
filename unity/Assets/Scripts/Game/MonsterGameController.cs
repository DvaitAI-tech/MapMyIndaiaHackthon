// The entry point of the game layer (assembly ArMap.Game). It listens to the App's placement
// controller through its public events only (App never depends on Game) and runs ROUNDS of the
// monster hunt on the miniature while a map is on the floor.
//
// M5, a round (the rules are MonsterRound, a plain class; this component only carries them out):
//   MapShown, no round  -> a round starts: `monstersPerRound` monsters at once, each with its own
//                          MonsterBrain, behind different buildings and `minSpawnSeparationMetres`
//                          apart where the scene allows (RoundSpawner). They differ in colour and
//                          size (`looks`). There is no respawn inside a round.
//   MapShown, round on  -> the area changed. Count and timer carry on. A live monster still inside
//                          the new area stays with its health (the brain re-hides it per the M4
//                          rules); one left outside is put on a new spot inside, health kept.
//   last monster killed -> the round is won: win panel with the time and the session's best, and
//                          "Play again" (PlayAgain) starts a new round on the same map.
//   MapPlaceChanged     -> the map of ANOTHER place replaced the one on the floor (place search).
//                          Nothing carries over: every monster goes and the round ends, whatever
//                          its phase (also a won one); the MapShown that follows starts a new round
//                          on the new place. The session's best time and kill count stay.
//   MapRemoved (Reset)  -> everything goes: monsters, bursts, HUD, win panel. No round.
// The monsters are children of the map root, positioned in local metres, so the Zoom controls and
// the AR anchor move and scale them automatically.
//
// The fight (M2): select (tap now, ray on glasses later) -> ray into the map-root local frame ->
// MonsterHitTest.Select: of the live monsters the ray reaches without a building in front, the
// nearest -> IMonster.ApplyDamage(1). Taps arrive through ISelectInput, which already drops taps
// that start on UI (the buttons, the win panel's blocker). The placement controller listens to the
// same event but only acts on it before a map is placed, so a game tap can never re-place the map.
//
// Hide and run (M4): each monster's MonsterBrain decides where it stands, when it runs (a hit, a
// Reveal) and how (along the roads, or a burrow). This class gives the brains the frame time, the
// camera position in the map-root local frame and the events, and copies each brain's pose to its
// IMonster every frame. Scenes without Buildings and Roads still work: free ground and burrows.
//
// Network seam: MonsterRound is the shared state of a multiplayer round (a server would own it and
// call the same Begin / RegisterKill), IMonster is the shared monster (ApplyDamage becomes a
// request, MoveTo / SetEmerged are fed from the server instead of a local MonsterBrain), and the
// list behind `Monsters` is what a networked spawner fills. HUD, feedback and Reveal only read
// `Monsters`, `Round` and the events below.
using System;
using System.Collections.Generic;
using ArMap.App;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.Game
{
    /// <summary>How one monster of a round looks next to the others.</summary>
    [Serializable]
    public struct MonsterLook
    {
        public Color colour;
        [Tooltip("Height relative to the controller's Height Metres.")]
        [Range(0.6f, 1.5f)] public float size;

        public MonsterLook(Color colour, float size)
        {
            this.colour = colour;
            this.size = size;
        }
    }

    public sealed class MonsterGameController : MonoBehaviour
    {
        [Header("Wiring")]
        [Tooltip("The App's MapPlacementController. Set by the scene builder.")]
        [SerializeField] MapPlacementController placement;
        [Tooltip("Component implementing ISelectInput (TouchGestureInput in phase 1).")]
        [SerializeField] MonoBehaviour selectInputProvider;
        [Tooltip("Camera that turns a screen tap into a ray. Not used when the input supplies a ray itself.")]
        [SerializeField] Camera viewCamera;
        [Tooltip("Optional. The shared status line, for the 'got one' message.")]
        [SerializeField] StatusView status;
        [Tooltip("Optional. HUD line and win panel.")]
        [SerializeField] RoundHudView hud;
        [Tooltip("Optional. Bursts, haptics and sound.")]
        [SerializeField] GameFeedback feedback;

        [Header("Monster look (opaque, depth-writing — occlusion depends on it)")]
        [Tooltip("ArMap/Flat with stencil 1. Each look below gets a runtime copy of it in its colour.")]
        [SerializeField] Material bodyMaterial;
        [SerializeField] Material eyeMaterial;
        [Tooltip("ArMap/XRay material for the see-through silhouette of the Reveal ability.")]
        [SerializeField] Material revealMaterial;
        [Tooltip("The monsters of a round take these in order (and start over when there are more monsters).")]
        [SerializeField] MonsterLook[] looks =
        {
            new MonsterLook(new Color(0.30f, 0.82f, 0.28f), 1f),      // the M1 "Godzilla-toy" green
            new MonsterLook(new Color(1.00f, 0.55f, 0.12f), 0.85f),   // orange, smaller
            new MonsterLook(new Color(0.62f, 0.36f, 0.95f), 1.15f),   // purple, bigger
            new MonsterLook(new Color(0.16f, 0.72f, 0.92f), 0.93f),   // blue
            new MonsterLook(new Color(0.96f, 0.84f, 0.18f), 1.07f),   // yellow
        };

        [Header("Placement in the local frame (metres, x east, z north; origin = miniature centre)")]
        [Tooltip("Ground point of the first monster when the scene lists no buildings to hide behind.")]
        [SerializeField] Vector2 groundOffsetXZ = new Vector2(10f, 10f);
        [Tooltip("Real-world height of a size-1 monster in local metres. Default ~15 m so a taller building "
            + "can hide it. It scales with the map root onto the table.")]
        [SerializeField] float heightMetres = 15f;
        [SerializeField] bool idleBob = true;

        [Header("Round (M5)")]
        [Tooltip("Monsters out at the same time. No respawn inside a round.")]
        [SerializeField, Range(1, 8)] int monstersPerRound = 3;
        [Tooltip("The monsters of a round start at least this far apart (local metres), when the area allows.")]
        [SerializeField, Min(0f)] float minSpawnSeparationMetres = 25f;
        [Tooltip("Seconds the 'got one' message stays on the status line.")]
        [SerializeField, Min(0f)] float killMessageSeconds = 2.5f;

        [Header("Fight")]
        [Tooltip("Taps on a visible monster needed to kill it.")]
        [SerializeField, Min(1)] int hitsToKill = 3;
        [Tooltip("A tap may miss the monster by this angle and still count. A fingertip covers a few "
            + "degrees; the far-away monster often covers less.")]
        [SerializeField, Range(0f, 5f)] float aimAssistDegrees = 1.5f;

        [Header("Hide and run (M4)")]
        [SerializeField] MonsterBrainSettings brain = new MonsterBrainSettings();

        // One live monster of the round. _slots and _live run in parallel (same index).
        sealed class Slot
        {
            public MonsterController Monster;
            public MonsterBrain Brain;
            public bool WasRevealed;
            public Color Colour;
            public float Height;
            // Scratch for an area change: still inside the new area.
            public bool Stays;
        }

        ISelectInput _selectInput;
        readonly MonsterRound _round = new MonsterRound();
        readonly List<Slot> _slots = new List<Slot>(8);
        readonly List<IMonster> _live = new List<IMonster>(8);
        // The brains already standing, while a round is being placed or re-placed.
        readonly List<MonsterBrain> _placed = new List<MonsterBrain>(8);
        // Dead monsters still playing their death effect: they remove themselves, but a Reset or a
        // new round inside that half second must not leave them on the map root.
        readonly List<MonsterController> _dying = new List<MonsterController>(8);
        Material[] _lookMaterials;
        LocalScene _scene;
        RoadGraph _roads;
        readonly System.Random _random = new System.Random();
        int _kills;
        // The 'got one' message while it may still be on the status line, so only our own text is hidden.
        string _shownMessage;
        float _messageUntil = -1f;
        // Monsters never take the select that put them on the floor (the placement tap).
        int _spawnFrame = -1;

        /// <summary>The live monsters of the round (empty when none). Behind IMonster so a later
        /// milestone can fill it with networked monsters. Do not keep it across frames' changes:
        /// a monster leaves the list the moment it dies.</summary>
        public IReadOnlyList<IMonster> Monsters => _live;

        /// <summary>The round: phase, count, timer, best time. Read-only use.</summary>
        public MonsterRound Round => _round;

        /// <summary>Monsters killed since the app started, over all rounds.</summary>
        public int Kills => _kills;

        /// <summary>Raised when a round starts (first placement or Play again).</summary>
        public event Action RoundStarted;
        /// <summary>Raised when the last monster of a round dies.</summary>
        public event Action RoundWon;

        /// <summary>Wires the controller from code (scene builder, tests).</summary>
        public void Configure(MapPlacementController placementController, Material body, Material eye,
            MonoBehaviour selectInput = null, Camera camera = null, StatusView statusView = null,
            Material reveal = null, RoundHudView hudView = null, GameFeedback gameFeedback = null)
        {
            revealMaterial = reveal;
            placement = placementController;
            bodyMaterial = body;
            eyeMaterial = eye;
            selectInputProvider = selectInput;
            viewCamera = camera;
            status = statusView;
            hud = hudView;
            feedback = gameFeedback;
        }

        void OnEnable()
        {
            if (placement == null)
            {
                Debug.LogError("MonsterGameController: no MapPlacementController wired.", this);
                return;
            }
            _selectInput = selectInputProvider as ISelectInput;
            if (_selectInput == null)
                Debug.LogError("MonsterGameController: selectInputProvider must implement ISelectInput; the monsters cannot be hit.", this);
            else
                _selectInput.Selected += OnSelected;
            placement.MapShown += OnMapShown;
            placement.MapRemoved += OnMapRemoved;
            placement.MapPlaceChanged += OnMapPlaceChanged;
            if (hud != null) hud.HideAll();
            // Robust to ordering: if a map is already on the floor when we enable, start now. The
            // scene is not known then, so the monsters stand on free ground and taps are tested
            // against the monsters alone until the next MapShown.
            if (placement.IsPlaced && placement.MapRoot != null) StartRound(placement.MapRoot);
        }

        void OnDisable()
        {
            if (_selectInput != null) _selectInput.Selected -= OnSelected;
            _selectInput = null;
            if (placement != null)
            {
                placement.MapShown -= OnMapShown;
                placement.MapRemoved -= OnMapRemoved;
                placement.MapPlaceChanged -= OnMapPlaceChanged;
            }
            StopGame();
        }

        void OnDestroy()
        {
            if (_lookMaterials == null) return;
            for (int i = 0; i < _lookMaterials.Length; i++)
            {
                if (_lookMaterials[i] != null) Destroy(_lookMaterials[i]);
            }
            _lookMaterials = null;
        }

        // Per frame: the round's clock, every brain, and the HUD (which only rewrites its text when
        // the shown value changes). No allocation: value types and index loops only.
        void Update()
        {
            if (_messageUntil >= 0f && Time.time >= _messageUntil) HideOwnMessage();
            if (!_round.IsRunning) return;

            float deltaTime = Time.deltaTime;
            _round.Tick(deltaTime);
            Transform mapRoot = placement != null ? placement.MapRoot : null;
            if (mapRoot != null)
            {
                Vector2? viewer = ViewerOnMap(mapRoot);
                for (int i = 0; i < _slots.Count; i++) TickSlot(_slots[i], deltaTime, viewer);
            }
            if (hud != null) hud.ShowRound(_round.Left, _round.Total, MonsterRound.WholeSeconds(_round.ElapsedSeconds));
        }

        void TickSlot(Slot slot, float deltaTime, Vector2? viewer)
        {
            IMonster monster = slot.Monster;
            if (slot.Monster == null || !monster.IsAlive) return;

            // Reveal used on it: seen through IMonster, so the game needs no link to the ability.
            bool revealed = monster.IsRevealed;
            if (revealed && !slot.WasRevealed) slot.Brain.NotifyRevealed();
            slot.WasRevealed = revealed;

            slot.Brain.Tick(deltaTime, viewer);
            ApplyPose(slot);
        }

        static void ApplyPose(Slot slot)
        {
            IMonster monster = slot.Monster;
            Vector2 p = slot.Brain.Position;
            monster.MoveTo(new Vector3(p.x, 0f, p.y), slot.Brain.HeadingDegrees);
            monster.SetEmerged(slot.Brain.Emerged);
        }

        // The camera in the map-root local frame, on the ground plane (x east, y = z north); null
        // when there is no camera. The map root's inverse transform is the one conversion, as for
        // the select ray (MonsterHitTest.ToMapLocal).
        Vector2? ViewerOnMap(Transform mapRoot)
        {
            if (viewCamera == null) viewCamera = Camera.main;
            if (viewCamera == null || mapRoot == null) return null;
            Vector3 local = mapRoot.InverseTransformPoint(viewCamera.transform.position);
            return new Vector2(local.x, local.z);
        }

        // ---- Map lifecycle -------------------------------------------------------------------

        void OnMapShown(Transform mapRoot, LocalScene scene)
        {
            if (mapRoot == null)
            {
                StopGame();
                return;
            }
            SetScene(scene);
            switch (_round.Phase)
            {
                case RoundPhase.Running:
                    KeepMonstersOnNewArea(mapRoot);
                    break;
                case RoundPhase.Won:
                    break; // the win panel stays until Play again or Reset
                default:
                    StartRound(mapRoot);
                    break;
            }
        }

        void OnMapRemoved() => StopGame();

        // Always followed by MapShown for the new place, which finds no round and starts one.
        void OnMapPlaceChanged()
        {
            Debug.Log("[ArMap] place changed, the round starts over");
            StopGame();
        }

        // The scene every brain works on. The road graph is built once here and shared.
        void SetScene(LocalScene scene)
        {
            _scene = scene;
            float radius = placement != null ? placement.RadiusMetres : 0f;
            _roads = MonsterBrain.BuildRoads(scene, radius);
            for (int i = 0; i < _slots.Count; i++) _slots[i].Brain.SetScene(scene, radius, _roads);
        }

        // The area changed under a running round (the brains already have the new scene).
        void KeepMonstersOnNewArea(Transform mapRoot)
        {
            Vector2? viewer = ViewerOnMap(mapRoot);
            float radius = _scene != null ? _scene.RadiusM : placement.RadiusMetres;
            _placed.Clear();
            // First the ones that stay: same monster, same health, same real-world spot, unless a
            // building of the new scene covers that spot (then the brain moves it out) or it was on
            // the move (then it heads for a spot of the new scene).
            for (int i = 0; i < _slots.Count; i++)
            {
                Slot slot = _slots[i];
                if (slot.Monster == null) continue;
                slot.Stays = slot.Monster.transform.parent == mapRoot
                    && SpawnPointPicker.IsInside(XZ(slot.Monster.LocalPosition), radius);
                if (!slot.Stays) continue;
                slot.Brain.SceneChanged(viewer);
                ApplyPose(slot);
                _placed.Add(slot.Brain);
            }
            // Then the ones the new area left outside: a new spot inside, apart from the others.
            for (int i = 0; i < _slots.Count; i++)
            {
                Slot slot = _slots[i];
                if (slot.Monster == null || slot.Stays) continue;
                if (slot.Monster.transform.parent != mapRoot) slot.Monster.transform.SetParent(mapRoot, false);
                RoundSpawner.Place(slot.Brain, _placed, viewer, minSpawnSeparationMetres);
                ApplyPose(slot);
                _placed.Add(slot.Brain);
            }
            _placed.Clear();
        }

        void StopGame()
        {
            _round.Reset();
            _scene = null;
            _roads = null;
            HideOwnMessage();
            DespawnAll();
            if (feedback != null) feedback.Clear();
            if (hud != null) hud.HideAll();
        }

        // ---- Round ---------------------------------------------------------------------------

        /// <summary>"Play again": a new round on the map that is on the floor. Only after a win.
        /// The HUD button calls it on the phone; on glasses any other trigger calls the same.</summary>
        public void PlayAgain()
        {
            if (_round.Phase != RoundPhase.Won) return;
            Transform mapRoot = placement != null && placement.IsPlaced ? placement.MapRoot : null;
            if (mapRoot == null) return;
            StartRound(mapRoot);
        }

        void StartRound(Transform mapRoot)
        {
            DespawnAll();
            HideOwnMessage();
            if (hud != null) hud.HideWin();
            if (mapRoot == null) return;

            int count = Mathf.Max(1, monstersPerRound);
            float radius = placement.RadiusMetres;
            Vector2? viewer = ViewerOnMap(mapRoot);
            _placed.Clear();
            for (int i = 0; i < count; i++)
            {
                MonsterLook look = LookFor(i);
                float height = Mathf.Max(0.01f, heightMetres * Mathf.Clamp(look.size, 0.6f, 1.5f));
                var slot = new Slot { Brain = new MonsterBrain(brain, _random), Colour = look.colour, Height = height };
                slot.Brain.SetScene(_scene, radius, _roads);
                slot.Brain.SetBody(height, MonsterController.BoundRadiusFor(height));
                // Every monster hides behind a building when the scene lists buildings. Without
                // them the first one stands on the fixed offset when that is inside the shown area,
                // as in M1, and the others get free ground points.
                Vector2 point = RoundSpawner.Place(slot.Brain, _placed, viewer, minSpawnSeparationMetres,
                    i == 0 ? groundOffsetXZ : (Vector2?)null);
                _placed.Add(slot.Brain);

                var go = new GameObject("Monster " + (i + 1));
                go.transform.SetParent(mapRoot, false);
                slot.Monster = go.AddComponent<MonsterController>();
                slot.Monster.Initialize(new Vector3(point.x, 0f, point.y), height, MaterialFor(i), eyeMaterial,
                    idleBob, Mathf.Max(1, hitsToKill), revealMaterial);
                slot.Monster.Died += OnMonsterDied;
                ApplyPose(slot);
                _slots.Add(slot);
                _live.Add(slot.Monster);
            }
            _placed.Clear();
            _spawnFrame = Time.frameCount;
            _round.Begin(_slots.Count);
            if (hud != null) hud.ShowRound(_round.Left, _round.Total, 0);
            Debug.Log($"[ArMap] round started, {_slots.Count} monsters");
            RoundStarted?.Invoke();
        }

        MonsterLook LookFor(int index)
            => looks != null && looks.Length > 0 ? looks[index % looks.Length] : new MonsterLook(new Color(0.30f, 0.82f, 0.28f), 1f);

        // A runtime copy of the body material per look: same shader and settings (opaque, depth
        // write, stencil 1), another colour. Made once, shared by every round, destroyed with us.
        // Without a body material MonsterController falls back to its own green one.
        Material MaterialFor(int index)
        {
            if (bodyMaterial == null || looks == null || looks.Length == 0) return bodyMaterial;
            if (_lookMaterials == null || _lookMaterials.Length != looks.Length) _lookMaterials = new Material[looks.Length];
            int k = index % looks.Length;
            if (_lookMaterials[k] == null)
            {
                _lookMaterials[k] = new Material(bodyMaterial) { name = bodyMaterial.name + " look " + k };
                _lookMaterials[k].SetColor("_Color", looks[k].colour);
            }
            return _lookMaterials[k];
        }

        void DespawnAll()
        {
            for (int i = 0; i < _slots.Count; i++)
            {
                MonsterController monster = _slots[i].Monster;
                if (monster == null) continue;
                monster.Died -= OnMonsterDied;
                DestroyNow(monster.gameObject);
            }
            _slots.Clear();
            _live.Clear();
            for (int i = 0; i < _dying.Count; i++)
            {
                if (_dying[i] != null) DestroyNow(_dying[i].gameObject);
            }
            _dying.Clear();
        }

        static void DestroyNow(GameObject go)
        {
            if (Application.isPlaying) Destroy(go);
            else DestroyImmediate(go);
        }

        // ---- Fight ---------------------------------------------------------------------------

        void OnSelected(SelectArgs args)
        {
            if (!_round.IsRunning || _live.Count == 0 || Time.frameCount == _spawnFrame) return;
            Transform mapRoot = placement != null ? placement.MapRoot : null;
            if (mapRoot == null) return;

            Ray worldRay;
            if (args.HasScreenPoint)
            {
                Camera cam = viewCamera != null ? viewCamera : Camera.main;
                if (cam == null) return;
                worldRay = cam.ScreenPointToRay(args.ScreenPoint);
            }
            else
            {
                worldRay = args.Ray;
            }

            MonsterHitTest.ToMapLocal(mapRoot, worldRay, out Vector3 origin, out Vector3 direction);

            int index = MonsterHitTest.Select(origin, direction, _live, Mathf.Tan(aimAssistDegrees * Mathf.Deg2Rad),
                _scene != null ? _scene.Layers : null, out TapResult result);
            if (index < 0)
            {
                if (result == TapResult.Blocked) Debug.Log("[ArMap] monster tap blocked by a building");
                return;
            }

            // The killing hit takes the slot out of the lists (OnMonsterDied), so hold on to it.
            Slot slot = _slots[index];
            IMonster monster = slot.Monster;
            monster.ApplyDamage(1f);
            Debug.Log($"[ArMap] monster hit, health {monster.Health:0.#}/{monster.MaxHealth:0.#}");
            if (!monster.IsAlive) return;

            if (feedback != null) feedback.Hit(mapRoot, monster.LocalPosition, slot.Height, slot.Colour);
            slot.Brain.NotifyHit(ViewerOnMap(mapRoot));
            Debug.Log(slot.Brain.Move == MoveKind.Walk ? "[ArMap] monster flees along the road" : "[ArMap] monster burrows away");
        }

        void OnMonsterDied(IMonster monster)
        {
            int index = _live.IndexOf(monster);
            if (index < 0) return;
            Slot slot = _slots[index];
            _slots.RemoveAt(index);
            _live.RemoveAt(index);
            slot.Monster.Died -= OnMonsterDied;
            for (int i = _dying.Count - 1; i >= 0; i--)
            {
                if (_dying[i] == null) _dying.RemoveAt(i);
            }
            _dying.Add(slot.Monster);

            _kills++;
            Transform mapRoot = slot.Monster.transform.parent;
            if (feedback != null) feedback.Kill(mapRoot, monster.LocalPosition, slot.Height, slot.Colour);

            if (_round.RegisterKill())
            {
                Debug.Log($"[ArMap] round won in {_round.ElapsedSeconds:0.0} s, best {_round.BestSeconds:0.0} s");
                HideOwnMessage();
                if (feedback != null) feedback.Win();
                if (hud != null)
                {
                    hud.HideRound();
                    hud.ShowWin(_round.ElapsedSeconds, _round.BestSeconds, _round.LastWinWasBest);
                }
                RoundWon?.Invoke();
                return;
            }

            Debug.Log($"[ArMap] monster defeated, {_round.Left} of {_round.Total} left");
            if (hud != null) hud.ShowRound(_round.Left, _round.Total, MonsterRound.WholeSeconds(_round.ElapsedSeconds));
            if (status != null && killMessageSeconds > 0f)
            {
                _shownMessage = MonsterRound.KillText(_round.Left);
                _messageUntil = Time.time + killMessageSeconds;
                status.ShowMessage(_shownMessage);
            }
        }

        // Hides the 'got one' message unless something else has taken the status line since.
        void HideOwnMessage()
        {
            string message = _shownMessage;
            _shownMessage = null;
            _messageUntil = -1f;
            if (message != null && status != null && status.IsVisible && status.CurrentText == message) status.Hide();
        }

        static Vector2 XZ(Vector3 v) => new Vector2(v.x, v.z);
    }
}
