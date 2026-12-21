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
//
// M2: it can be hurt and killed through IMonster.ApplyDamage. Feedback is its own business:
//   hit   -> white flash fading back to the body colour, plus a quick squash;
//   death -> a short pop, then it shrinks to nothing and destroys its own GameObject.
// The flash uses one MaterialPropertyBlock on the part renderers, so the shared material assets are
// never modified. All animation is on the "Visual" child: LocalPosition and the target bound stay put.
//
// M3: SetRevealed shows a see-through silhouette. Each part gets one child renderer that shares the
// part's mesh and draws it with the ArMap/XRay material (ZTest Greater, no depth write), so it only
// appears where something hides the monster. The children are built on the first reveal, follow
// every animation because they hang under the parts, and die with the monster's GameObject. The
// body materials write stencil 1 so the silhouette never tints the visible creature.
//
// M4: MoveTo / SetEmerged. The monster does not decide where it goes: MonsterBrain (or later a
// server) does, and the controller copies the result here every frame.
using System;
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

        // Target bound (IMonster.RadiusMetres) as a fraction of the height: covers body and arms.
        const float BoundRadius = 0.28f;
        // The head top is at HeadY + HeadDiameter / 2 = 1.03 of the nominal height.
        const float BoundHeight = 1.03f;

        const float HitSeconds = 0.22f;
        const float HitSquash = 0.22f;
        const float DeathSeconds = 0.45f;
        static readonly Color FlashColor = Color.white;
        static readonly int ColorId = Shader.PropertyToID("_Color");
        public const string RevealShaderName = "ArMap/XRay";

        float _height = 15f;
        float _bobAmplitude;
        float _bobSpeed = 1.8f;
        float _bobPhase;
        Transform _visual;
        Material _ownedBody;
        Material _ownedEye;
        MonsterHealth _health = new MonsterHealth(1f);
        // Part renderers and their material colours, filled once in Initialize.
        MeshRenderer[] _renderers = Array.Empty<MeshRenderer>();
        Color[] _baseColors = Array.Empty<Color>();
        int _partCount;
        MaterialPropertyBlock _block;
        float _hitStarted = -1f;     // Time.time of the last hit, negative when no hit effect runs
        float _deathStarted = -1f;   // Time.time of death, negative while alive
        Material _revealMaterial;
        Material _ownedReveal;
        // One silhouette renderer per part, built on the first reveal; null until then.
        MeshRenderer[] _revealRenderers;
        bool _revealed;
        float _emerged = 1f;

        public Vector3 LocalPosition => transform.localPosition;
        public float HeightMetres => _height * BoundHeight * _emerged;
        public float RadiusMetres => _height * BoundRadius;
        public float Emerged => _emerged;

        /// <summary>Radius of the target bound of a monster this tall (for placing it clear of walls
        /// before it exists).</summary>
        public static float BoundRadiusFor(float heightMetres) => Mathf.Max(0f, heightMetres) * BoundRadius;
        public float Health => _health.Current;
        public float MaxHealth => _health.Max;
        public bool IsAlive => _health.IsAlive;
        public Transform Transform => transform;
        public bool IsRevealed => _revealed;

        public event Action<IMonster> Damaged;
        public event Action<IMonster> Died;

        public void ApplyDamage(float amount)
        {
            if (!_health.ApplyDamage(amount)) return;
            if (_health.IsAlive)
            {
                _hitStarted = Time.time;
                Damaged?.Invoke(this);
            }
            else
            {
                _hitStarted = -1f;
                _deathStarted = Time.time;
                Damaged?.Invoke(this);
                Died?.Invoke(this);
            }
        }

        // M4. Position and heading are on the root, so the "Visual" animations (bob, squash, death)
        // and the silhouette children simply come along.
        public void MoveTo(Vector3 localPosition, float headingDegrees)
        {
            transform.localPosition = localPosition;
            transform.localRotation = Quaternion.Euler(0f, headingDegrees, 0f);
        }

        // Burrowing shrinks the whole creature into its ground point: nothing is drawn below the
        // floor (there is no floor mesh to hide it), and it costs one scale write.
        public void SetEmerged(float fraction)
        {
            fraction = Mathf.Clamp01(fraction);
            if (fraction == _emerged) return;
            _emerged = fraction;
            transform.localScale = new Vector3(fraction, fraction, fraction);
        }

        public void SetRevealed(bool revealed)
        {
            if (revealed && !_health.IsAlive) return;
            if (revealed == _revealed) return;
            if (revealed && _revealRenderers == null && !BuildRevealRenderers()) return;
            _revealed = revealed;
            if (_revealRenderers == null) return;
            for (int i = 0; i < _revealRenderers.Length; i++) _revealRenderers[i].enabled = revealed;
        }

        /// <summary>Builds the creature under this transform and places it at the given local ground
        /// point. The caller parents this transform to the map root first. `bodyMaterial` and
        /// `eyeMaterial` must be opaque and depth-writing (occlusion depends on it); null falls back
        /// to a runtime ArMap/Flat material. `revealMaterial` (ArMap/XRay) draws the see-through
        /// silhouette; null falls back to a runtime one on the first reveal.</summary>
        public void Initialize(Vector3 localGroundPosition, float heightMetres, Material bodyMaterial,
            Material eyeMaterial, bool idleBob, float maxHealth = 3f, Material revealMaterial = null)
        {
            _revealMaterial = revealMaterial;
            _height = Mathf.Max(0.01f, heightMetres);
            _health = new MonsterHealth(maxHealth);
            _renderers = new MeshRenderer[10];
            _baseColors = new Color[10];
            _partCount = 0;
            _block = new MaterialPropertyBlock();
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
            _bobPhase = UnityEngine.Random.value * Mathf.PI * 2f;
        }

        void Update()
        {
            if (_visual == null) return;
            float now = Time.time;

            if (_deathStarted >= 0f)
            {
                float k = (now - _deathStarted) / DeathSeconds;
                if (k >= 1f)
                {
                    Destroy(gameObject);
                    return;
                }
                // Pop to 1.25x in the first quarter, then shrink to nothing while spinning.
                float scale = k < 0.25f ? Mathf.Lerp(1f, 1.25f, k / 0.25f) : Mathf.Lerp(1.25f, 0f, (k - 0.25f) / 0.75f);
                _visual.localScale = new Vector3(scale, scale, scale);
                _visual.localRotation = Quaternion.Euler(0f, k * 540f, 0f);
                SetFlash(1f - k);
                return;
            }

            if (_bobAmplitude > 0f)
            {
                Vector3 p = _visual.localPosition;
                p.y = Mathf.Sin(now * _bobSpeed + _bobPhase) * _bobAmplitude;
                _visual.localPosition = p;
            }

            if (_hitStarted >= 0f)
            {
                float k = (now - _hitStarted) / HitSeconds;
                if (k >= 1f)
                {
                    _hitStarted = -1f;
                    _visual.localScale = Vector3.one;
                    ClearFlash();
                }
                else
                {
                    // Squash down and out, springing back; the feet stay on the ground.
                    float squash = HitSquash * (1f - k);
                    _visual.localScale = new Vector3(1f + squash, 1f - squash, 1f + squash);
                    SetFlash(1f - k);
                }
            }
        }

        // One extra renderer per part, sharing the part's mesh. False when there is no shader to
        // draw them with (then the reveal simply shows nothing).
        bool BuildRevealRenderers()
        {
            if (_revealMaterial == null) _revealMaterial = _ownedReveal = CreateRevealFallback();
            if (_revealMaterial == null || _partCount == 0) return false;
            var built = new MeshRenderer[_partCount];
            for (int i = 0; i < _partCount; i++)
            {
                var go = new GameObject("XRay");
                go.transform.SetParent(_renderers[i].transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = _renderers[i].GetComponent<MeshFilter>().sharedMesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = _revealMaterial;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                renderer.enabled = false;
                built[i] = renderer;
            }
            _revealRenderers = built;
            return true;
        }

        // amount 1 = full flash colour, 0 = the part's own colour.
        void SetFlash(float amount)
        {
            for (int i = 0; i < _partCount; i++)
            {
                _block.SetColor(ColorId, Color.Lerp(_baseColors[i], FlashColor, amount));
                _renderers[i].SetPropertyBlock(_block);
            }
        }

        void ClearFlash()
        {
            for (int i = 0; i < _partCount; i++) _renderers[i].SetPropertyBlock(null);
        }

        void AddPart(string partName, PrimitiveType type, Vector3 localPos, Vector3 localScale,
            Quaternion localRot, Material material)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = partName;
            // No physics on a decorative creature: strip the collider CreatePrimitive adds.
            var collider = go.GetComponent<Collider>();
            if (collider != null)
            {
                if (Application.isPlaying) Destroy(collider);
                else DestroyImmediate(collider);
            }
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

            if (_partCount < _renderers.Length)
            {
                _renderers[_partCount] = renderer;
                _baseColors[_partCount] = material != null && material.HasProperty(ColorId) ? material.GetColor(ColorId) : Color.white;
                _partCount++;
            }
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
            material.SetFloat("_StencilRef", 1f);       // "the monster is visible here", for ArMap/XRay
            material.renderQueue = (int)RenderQueue.Geometry;
            return material;
        }

        static Material CreateRevealFallback()
        {
            Shader shader = Shader.Find(RevealShaderName);
            if (shader == null)
            {
                Debug.LogError("MonsterController: shader '" + RevealShaderName + "' not found.");
                return null;
            }
            return new Material(shader) { name = "Monster x-ray (runtime)" };
        }

        void OnDestroy()
        {
            DestroyNow(_ownedBody);
            DestroyNow(_ownedEye);
            DestroyNow(_ownedReveal);
        }

        static void DestroyNow(UnityEngine.Object target)
        {
            if (target == null) return;
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }
    }
}
