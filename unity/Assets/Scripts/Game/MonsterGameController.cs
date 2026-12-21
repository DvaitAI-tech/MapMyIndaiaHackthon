// The entry point of the game layer (assembly ArMap.Game). It listens to the App's placement
// controller through its public events only (App never depends on Game) and keeps exactly one
// monster alive while a miniature is on the floor:
//   MapShown   -> (re)spawn the monster under the fresh map root. Fires on first placement and on
//                 every area change, when the meshes are rebuilt, so we despawn the old one first.
//   MapRemoved -> despawn.
// The monster is parented to the map root and positioned in local metres, so the Zoom controls and
// the AR anchor move and scale it automatically.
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

        [Header("Monster look (opaque, depth-writing — occlusion depends on it)")]
        [SerializeField] Material bodyMaterial;
        [SerializeField] Material eyeMaterial;

        [Header("Placement in the local frame (metres, x east, z north; origin = miniature centre)")]
        [Tooltip("Ground point where the monster stands. Default sits a few metres out so a building "
            + "can come between it and the camera and prove occlusion.")]
        [SerializeField] Vector2 groundOffsetXZ = new Vector2(10f, 10f);
        [Tooltip("Real-world height of the monster in local metres. Default ~15 m so a taller building "
            + "can hide it. It scales with the map root onto the table.")]
        [SerializeField] float heightMetres = 15f;
        [SerializeField] bool idleBob = true;

        MonsterController _monster;

        /// <summary>The live monster, or null when none is on the floor. Behind IMonster so a later
        /// milestone can swap in a networked monster.</summary>
        public IMonster Monster => _monster;

        /// <summary>Wires the controller from code (scene builder, tests).</summary>
        public void Configure(MapPlacementController placementController, Material body, Material eye)
        {
            placement = placementController;
            bodyMaterial = body;
            eyeMaterial = eye;
        }

        void OnEnable()
        {
            if (placement == null)
            {
                Debug.LogError("MonsterGameController: no MapPlacementController wired.", this);
                return;
            }
            placement.MapShown += OnMapShown;
            placement.MapRemoved += OnMapRemoved;
            // Robust to ordering: if a map is already on the floor when we enable, spawn now.
            if (placement.IsPlaced && placement.MapRoot != null) Spawn(placement.MapRoot);
        }

        void OnDisable()
        {
            if (placement != null)
            {
                placement.MapShown -= OnMapShown;
                placement.MapRemoved -= OnMapRemoved;
            }
            Despawn();
        }

        // `scene` is unused in M1 (fixed ground point); a later milestone will use it to hide the
        // monster behind a specific building.
        void OnMapShown(Transform mapRoot, LocalScene scene) => Spawn(mapRoot);

        void OnMapRemoved() => Despawn();

        void Spawn(Transform mapRoot)
        {
            Despawn();
            if (mapRoot == null) return;
            var go = new GameObject("Monster");
            go.transform.SetParent(mapRoot, false);
            _monster = go.AddComponent<MonsterController>();
            _monster.Initialize(new Vector3(groundOffsetXZ.x, 0f, groundOffsetXZ.y), heightMetres,
                bodyMaterial, eyeMaterial, idleBob);
        }

        void Despawn()
        {
            if (_monster == null) return;
            if (Application.isPlaying) Destroy(_monster.gameObject);
            else DestroyImmediate(_monster.gameObject);
            _monster = null;
        }
    }
}
