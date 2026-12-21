// One monster on the miniature. It is a child of the map root, so the Zoom controls' scale and the
// AR anchor's pose apply to it for free (the same seam the place labels use). The whole creature is
// built in LOCAL METRES at `heightMetres` tall with its feet at local y = 0; the map root's tiny
// scale then shrinks it onto the table. Nothing here flips an axis (the map root is already in the
// contract's local frame: x east, y up, z north).
//
// Occlusion is the make-or-break mechanic and needs no code here: the body is OPAQUE and writes
// depth (ArMap/Flat, ZWrite On), and the buildings are opaque and write depth too, so the z-buffer
// hides whichever is behind. Move the phone and the monster appears/disappears behind buildings.
//
// Built from primitives for M1 (a bright "Godzilla-toy", readable, not horror). Parts share two
// materials (body, eyes) to keep draw calls and allocations low on a mid-range phone.
using UnityEngine;
using UnityEngine.Rendering;

namespace ArMap.Game
{
    public sealed class MonsterController : MonoBehaviour, IMonster
    {
        // Fraction-of-height layout, so the creature keeps its proportions at any `heightMetres`.
        const float LegHeight = 0.45f, LegDiameter = 0.18f, LegX = 0.15f;
        const float BodyY = 0.52f;
        const float HeadY = 0.86f, HeadDiameter = 0.34f, HeadZ = 0.10f;
        const float EyeY = 0.92f, EyeDiameter = 0.10f, EyeX = 0.08f;
        const float ArmHeight = 0.30f, ArmDiameter = 0.12f, ArmY = 0.58f, ArmX = 0.27f;

        float _height = 15f;
        float _bobAmplitude;
        float _bobSpeed = 1.8f;
        float _bobPhase;
        Transform _visual;
        Material _ownedBody;
        Material _ownedEye;

        public Vector3 LocalPosition => transform.localPosition;
        public float Health { get; private set; } = 100f;
        public float MaxHealth { get; private set; } = 100f;
        public bool IsAlive => Health > 0f;
        public Transform Transform => transform;

        /// <summary>Builds the creature under this transform and places it at the given local ground
        /// point. The caller parents this transform to the map root first. `bodyMaterial` and
        /// `eyeMaterial` must be opaque and depth-writing (occlusion depends on it); null falls back
        /// to a runtime ArMap/Flat material.</summary>
        public void Initialize(Vector3 localGroundPosition, float heightMetres, Material bodyMaterial,
            Material eyeMaterial, bool idleBob)
        {
            _height = Mathf.Max(0.01f, heightMetres);
            transform.localPosition = localGroundPosition;
            transform.localRotation = Quaternion.identity;

            Material body = bodyMaterial != null ? bodyMaterial : _ownedBody = CreateFallback(new Color(0.30f, 0.82f, 0.28f));
            Material eye = eyeMaterial != null ? eyeMaterial : _ownedEye = CreateFallback(new Color(0.97f, 0.97f, 0.95f));

            // All parts live under this child so the idle bob never moves the reported LocalPosition.
            var visualGo = new GameObject("Visual");
            _visual = visualGo.transform;
            _visual.SetParent(transform, false);

            float h = _height;
            // Legs (capsules span their full height; a capsule's local height is 2 units).
            AddPart("Leg L", PrimitiveType.Capsule, new Vector3(-LegX * h, LegHeight * h * 0.5f, -0.02f * h),
                new Vector3(LegDiameter * h, LegHeight * h * 0.5f, LegDiameter * h), Quaternion.identity, body);
            AddPart("Leg R", PrimitiveType.Capsule, new Vector3(LegX * h, LegHeight * h * 0.5f, -0.02f * h),
                new Vector3(LegDiameter * h, LegHeight * h * 0.5f, LegDiameter * h), Quaternion.identity, body);
            // Body.
            AddPart("Body", PrimitiveType.Sphere, new Vector3(0f, BodyY * h, 0f),
                new Vector3(0.50f * h, 0.58f * h, 0.46f * h), Quaternion.identity, body);
            // Arms (tilted outward).
            AddPart("Arm L", PrimitiveType.Capsule, new Vector3(-ArmX * h, ArmY * h, 0.02f * h),
                new Vector3(ArmDiameter * h, ArmHeight * h * 0.5f, ArmDiameter * h), Quaternion.Euler(0f, 0f, 35f), body);
            AddPart("Arm R", PrimitiveType.Capsule, new Vector3(ArmX * h, ArmY * h, 0.02f * h),
                new Vector3(ArmDiameter * h, ArmHeight * h * 0.5f, ArmDiameter * h), Quaternion.Euler(0f, 0f, -35f), body);
            // Tail (points back and down).
            AddPart("Tail", PrimitiveType.Capsule, new Vector3(0f, 0.28f * h, -0.30f * h),
                new Vector3(0.12f * h, 0.26f * h, 0.12f * h), Quaternion.Euler(55f, 0f, 0f), body);
            // Head and eyes.
            AddPart("Head", PrimitiveType.Sphere, new Vector3(0f, HeadY * h, HeadZ * h),
                new Vector3(HeadDiameter * h, HeadDiameter * h, HeadDiameter * h), Quaternion.identity, body);
            float eyeZ = (HeadZ + HeadDiameter * 0.45f) * h;
            AddPart("Eye L", PrimitiveType.Sphere, new Vector3(-EyeX * h, EyeY * h, eyeZ),
                Vector3.one * (EyeDiameter * h), Quaternion.identity, eye);
            AddPart("Eye R", PrimitiveType.Sphere, new Vector3(EyeX * h, EyeY * h, eyeZ),
                Vector3.one * (EyeDiameter * h), Quaternion.identity, eye);

            _bobAmplitude = idleBob ? 0.03f * h : 0f;
            _bobPhase = Random.value * Mathf.PI * 2f;
        }

        void Update()
        {
            if (_bobAmplitude <= 0f || _visual == null) return;
            float y = Mathf.Sin(Time.time * _bobSpeed + _bobPhase) * _bobAmplitude;
            Vector3 p = _visual.localPosition;
            p.y = y;
            _visual.localPosition = p;
        }

        void AddPart(string partName, PrimitiveType type, Vector3 localPos, Vector3 localScale,
            Quaternion localRot, Material material)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = partName;
            // No physics on a decorative creature: strip the collider CreatePrimitive adds.
            var collider = go.GetComponent<Collider>();
            if (collider != null) Destroy(collider);
            Transform t = go.transform;
            t.SetParent(_visual, false);
            t.localPosition = localPos;
            t.localRotation = localRot;
            t.localScale = localScale;

            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        }

        // Only used when a material slot is left empty (tests, ad-hoc spawns). The built scene passes
        // material assets, which is also what keeps the shader in the player build.
        static Material CreateFallback(Color color)
        {
            Shader shader = Shader.Find("ArMap/Flat");
            if (shader == null)
            {
                Debug.LogError("MonsterController: shader 'ArMap/Flat' not found.");
                return null;
            }
            var material = new Material(shader) { name = "Monster (runtime)" };
            material.SetColor("_Color", color);
            material.SetFloat("_ZWrite", 1f);           // opaque, writes depth -> occluded by buildings
            material.SetFloat("_Shade", 0.45f);
            material.renderQueue = (int)RenderQueue.Geometry;
            return material;
        }

        void OnDestroy()
        {
            if (_ownedBody != null) Destroy(_ownedBody);
            if (_ownedEye != null) Destroy(_ownedEye);
        }
    }
}
