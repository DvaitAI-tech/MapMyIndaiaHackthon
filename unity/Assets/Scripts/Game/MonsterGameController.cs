// The entry point of the game layer (assembly ArMap.Game). It listens to the App's placement
// controller through its public events only (App never depends on Game) and keeps exactly one
// monster on the miniature while a map is on the floor:
//   MapShown   -> first placement, or the area changed. A live monster that is still inside the new
//                 area stays where it is with its health (the map root is the same transform and the
//                 renderer only rebuilds its own mesh children); otherwise a fresh one is spawned.
//   MapRemoved -> despawn and cancel any pending respawn.
// The monster is parented to the map root and positioned in local metres, so the Zoom controls and
// the AR anchor move and scale it automatically.
//
// M2, the loop find -> hit -> kill:
//   select (tap now, ray on glasses later) -> ray into the map-root local frame -> MonsterHitTest
//   against the monster's bound and the scene's solid triangles -> IMonster.ApplyDamage(1).
//   Died -> kill counter, message on the status line, and after a delay a new monster at another
//   ground point.
// Taps arrive through ISelectInput, which already drops taps that start on UI. The placement
// controller listens to the same event but only acts on it before a map is placed, so a game tap
// can never re-place the map.
using ArMap.App;
using ArMap.Mappls;
using UnityEngine;

namespace ArMap.Game
{
    public sealed class MonsterGameController : MonoBehaviour
    {
        [Header("Wiring")]
        [Tooltip("The App's MapPlacementController. Set by the scene builder.")]
        [SerializeField] MapPlacementController placement;
        [Tooltip("Component implementing ISelectInput (TouchGestureInput in phase 1).")]
        [SerializeField] MonoBehaviour selectInputProvider;
        [Tooltip("Camera that turns a screen tap into a ray. Not used when the input supplies a ray itself.")]
        [SerializeField] Camera viewCamera;
        [Tooltip("Optional. The shared status line, for the win message.")]
        [SerializeField] StatusView status;

        [Header("Monster look (opaque, depth-writing — occlusion depends on it)")]
        [SerializeField] Material bodyMaterial;
        [SerializeField] Material eyeMaterial;
        [Tooltip("ArMap/XRay material for the see-through silhouette of the Reveal ability.")]
        [SerializeField] Material revealMaterial;

        [Header("Placement in the local frame (metres, x east, z north; origin = miniature centre)")]
        [Tooltip("Ground point where the first monster stands. Default sits a few metres out so a building "
            + "can come between it and the camera and prove occlusion.")]
        [SerializeField] Vector2 groundOffsetXZ = new Vector2(10f, 10f);
        [Tooltip("Real-world height of the monster in local metres. Default ~15 m so a taller building "
            + "can hide it. It scales with the map root onto the table.")]
        [SerializeField] float heightMetres = 15f;
        [SerializeField] bool idleBob = true;

        [Header("Fight")]
        [Tooltip("Taps on the visible monster needed to kill it.")]
        [SerializeField, Min(1)] int hitsToKill = 3;
        [Tooltip("A tap may miss the monster by this angle and still count. A fingertip covers a few "
            + "degrees; the far-away monster often covers less.")]
        [SerializeField, Range(0f, 5f)] float aimAssistDegrees = 1.5f;

        [Header("Respawn")]
        [Tooltip("Seconds between a kill and the next monster.")]
        [SerializeField, Min(0f)] float respawnDelaySeconds = 3f;
        [Tooltip("The next monster stands at least this far (local metres) from where the last one died.")]
        [SerializeField, Min(0f)] float minRespawnDistanceMetres = 25f;

        ISelectInput _selectInput;
        MonsterController _monster;
        LocalScene _scene;
        readonly System.Random _random = new System.Random();
        int _kills;
        // Time.time at which the next monster appears; negative when no respawn is pending.
        float _respawnAt = -1f;
        Vector2 _lastPoint;
        // The win message while it may still be on the status line, so only our own text is hidden.
        string _shownMessage;
        // A monster never takes the select that put it on the floor (the placement tap).
        int _spawnFrame = -1;

        /// <summary>The live monster, or null when none is on the floor. Behind IMonster so a later
        /// milestone can swap in a networked monster.</summary>
        public IMonster Monster => _monster != null ? _monster : null;

        /// <summary>Monsters killed since the app started.</summary>
        public int Kills => _kills;

        public static string DefeatedText(int kills) => "Monster defeated! Kills: " + kills;

        /// <summary>Wires the controller from code (scene builder, tests).</summary>
        public void Configure(MapPlacementController placementController, Material body, Material eye,
            MonoBehaviour selectInput = null, Camera camera = null, StatusView statusView = null,
            Material reveal = null)
        {
            revealMaterial = reveal;
            placement = placementController;
            bodyMaterial = body;
            eyeMaterial = eye;
            selectInputProvider = selectInput;
            viewCamera = camera;
            status = statusView;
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
                Debug.LogError("MonsterGameController: selectInputProvider must implement ISelectInput; the monster cannot be hit.", this);
            else
                _selectInput.Selected += OnSelected;
            placement.MapShown += OnMapShown;
            placement.MapRemoved += OnMapRemoved;
            // Robust to ordering: if a map is already on the floor when we enable, spawn now. The
            // scene is not known then, so taps are tested against the monster alone until the next
            // MapShown.
            if (placement.IsPlaced && placement.MapRoot != null) SpawnFirst(placement.MapRoot);
        }

        void OnDisable()
        {
            if (_selectInput != null) _selectInput.Selected -= OnSelected;
            _selectInput = null;
            if (placement != null)
            {
                placement.MapShown -= OnMapShown;
                placement.MapRemoved -= OnMapRemoved;
            }
            StopGame();
        }

        void Update()
        {
            if (_respawnAt < 0f || Time.time < _respawnAt) return;
            _respawnAt = -1f;
            HideOwnMessage();
            Transform mapRoot = placement != null ? placement.MapRoot : null;
            if (mapRoot == null || !mapRoot.gameObject.activeInHierarchy) return;

            float radius = _scene != null ? _scene.RadiusM : placement.RadiusMetres;
            Vector2 point = SpawnPointPicker.Pick(_scene != null ? _scene.Layers : null, radius, _lastPoint,
                minRespawnDistanceMetres, heightMetres * 0.3f, _random);
            Spawn(mapRoot, point);
        }

        // ---- Map lifecycle -------------------------------------------------------------------

        void OnMapShown(Transform mapRoot, LocalScene scene)
        {
            _scene = scene;
            if (mapRoot == null)
            {
                StopGame();
                return;
            }
            // Between a kill and the respawn: the timer carries on and will use the new scene.
            if (_respawnAt >= 0f) return;

            if (_monster != null && _monster.IsAlive && _monster.transform.parent == mapRoot
                && scene != null && SpawnPointPicker.IsInside(XZ(_monster.LocalPosition), scene.RadiusM))
                return; // same monster, same real-world spot, same health

            SpawnFirst(mapRoot);
        }

        void OnMapRemoved() => StopGame();

        void StopGame()
        {
            _respawnAt = -1f;
            _scene = null;
            HideOwnMessage();
            Despawn();
        }

        // ---- Spawning ------------------------------------------------------------------------

        // The first monster of a map stands on the fixed offset when that is inside the shown area,
        // as in M1; later ones (after a kill) get a picked point.
        void SpawnFirst(Transform mapRoot)
        {
            float radius = _scene != null ? _scene.RadiusM : placement.RadiusMetres;
            Vector2 point = SpawnPointPicker.IsInside(groundOffsetXZ, radius)
                ? groundOffsetXZ
                : SpawnPointPicker.Pick(_scene != null ? _scene.Layers : null, radius, null, 0f, heightMetres * 0.3f, _random);
            Spawn(mapRoot, point);
        }

        void Spawn(Transform mapRoot, Vector2 point)
        {
            Despawn();
            if (mapRoot == null) return;
            var go = new GameObject("Monster");
            go.transform.SetParent(mapRoot, false);
            _monster = go.AddComponent<MonsterController>();
            _monster.Initialize(new Vector3(point.x, 0f, point.y), heightMetres, bodyMaterial, eyeMaterial,
                idleBob, Mathf.Max(1, hitsToKill), revealMaterial);
            _monster.Died += OnMonsterDied;
            _lastPoint = point;
            _spawnFrame = Time.frameCount;
        }

        void Despawn()
        {
            if (_monster == null)
            {
                _monster = null; // drop a reference to a monster that removed itself
                return;
            }
            _monster.Died -= OnMonsterDied;
            if (Application.isPlaying) Destroy(_monster.gameObject);
            else DestroyImmediate(_monster.gameObject);
            _monster = null;
        }

        // ---- Fight ---------------------------------------------------------------------------

        void OnSelected(SelectArgs args)
        {
            IMonster monster = Monster;
            if (monster == null || !monster.IsAlive || Time.frameCount == _spawnFrame) return;
            Transform mapRoot = monster.Transform != null ? monster.Transform.parent : null;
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

            TapResult result = MonsterHitTest.Evaluate(origin, direction, monster.LocalPosition,
                monster.HeightMetres, monster.RadiusMetres, Mathf.Tan(aimAssistDegrees * Mathf.Deg2Rad),
                _scene != null ? _scene.Layers : null);
            if (result == TapResult.Miss) return;
            if (result == TapResult.Blocked)
            {
                Debug.Log("[ArMap] monster tap blocked by a building");
                return;
            }

            monster.ApplyDamage(1f);
            Debug.Log($"[ArMap] monster hit, health {monster.Health:0.#}/{monster.MaxHealth:0.#}");
        }

        void OnMonsterDied(IMonster monster)
        {
            _kills++;
            _lastPoint = XZ(monster.LocalPosition);
            _respawnAt = Time.time + Mathf.Max(0f, respawnDelaySeconds);
            Debug.Log($"[ArMap] monster defeated, kills {_kills}");
            if (status != null)
            {
                _shownMessage = DefeatedText(_kills);
                status.ShowMessage(_shownMessage);
            }
        }

        // Hides the win message unless something else has taken the status line since.
        void HideOwnMessage()
        {
            string message = _shownMessage;
            _shownMessage = null;
            if (message != null && status != null && status.IsVisible && status.CurrentText == message) status.Hide();
        }

        static Vector2 XZ(Vector3 v) => new Vector2(v.x, v.z);
    }
}
