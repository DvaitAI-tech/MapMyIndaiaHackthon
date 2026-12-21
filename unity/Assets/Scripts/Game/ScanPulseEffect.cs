// The "something happened" feedback of the Reveal ability: a soft ring that grows from the map
// centre across the ground to the edge of the shown area. It is a child of the map root and sized
// in LOCAL METRES (x east, y up, z north), so the Zoom controls and the AR anchor apply to it like
// to everything else on the miniature. Nothing here flips an axis.
//
// One small mesh (built once), one material, one draw call while it plays, no per-frame
// allocations: the animation is a transform scale and one MaterialPropertyBlock colour. The
// material (ArMap/ScanPulse) is additive and does not write depth, so the ring cannot hide the
// monster or anything else. The component disables itself when the ring has finished.
using UnityEngine;
using UnityEngine.Rendering;

namespace ArMap.Game
{
    public sealed class ScanPulseEffect : MonoBehaviour
    {
        public const string ShaderName = "ArMap/ScanPulse";
        const int Segments = 48;
        // Ring profile on the unit disc: transparent at Inner, full at Peak, transparent at 1.
        public const float InnerRadius = 0.55f;
        public const float PeakRadius = 0.94f;
        // Height above the ground plane, local metres: clear of the flat layers at y = 0.
        const float LiftMetres = 0.4f;
        static readonly int ColorId = Shader.PropertyToID("_Color");

        Mesh _mesh;
        MeshRenderer _renderer;
        MaterialPropertyBlock _block;
        Material _owned;
        Color _baseColor = Color.white;
        float _started = -1f;
        float _seconds = 0.6f;
        float _radius = 1f;

        public bool IsPlaying => _started >= 0f;

        /// <summary>Builds the ring under this transform. The caller parents this transform to the
        /// map root first. A null material falls back to a runtime ArMap/ScanPulse material.</summary>
        public void Initialize(Material material)
        {
            if (_renderer != null) return;
            if (material == null) material = _owned = CreateFallback();
            _mesh = BuildRingMesh(Segments);
            _block = new MaterialPropertyBlock();
            gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = gameObject.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = material;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            if (material != null && material.HasProperty(ColorId)) _baseColor = material.GetColor(ColorId);
            transform.localPosition = new Vector3(0f, LiftMetres, 0f);
            transform.localRotation = Quaternion.identity;
            Stop();
        }

        /// <summary>Starts (or restarts) the ring: from the centre to `radiusMetres` (map-root local
        /// metres) in `seconds`.</summary>
        public void Play(float radiusMetres, float seconds)
        {
            if (_renderer == null) return;
            _radius = Mathf.Max(0.01f, radiusMetres);
            _seconds = Mathf.Max(0.05f, seconds);
            _started = Time.time;
            Apply(0f);
            _renderer.enabled = true;
            enabled = true;
        }

        /// <summary>Removes the ring at once.</summary>
        public void Stop()
        {
            _started = -1f;
            if (_renderer != null) _renderer.enabled = false;
            enabled = false;
        }

        void Update()
        {
            if (_started < 0f) return;
            float k = (Time.time - _started) / _seconds;
            if (k >= 1f)
            {
                Stop();
                return;
            }
            Apply(k);
        }

        void Apply(float k)
        {
            float r = Mathf.Max(1e-3f, RadiusFraction(k)) * _radius;
            transform.localScale = new Vector3(r, 1f, r);
            Color c = _baseColor;
            c.a *= Strength(k);
            _block.SetColor(ColorId, c);
            _renderer.SetPropertyBlock(_block);
        }

        /// <summary>Outer radius of the ring as a fraction of the full radius, for progress k in
        /// 0..1: fast at first, easing into the edge.</summary>
        public static float RadiusFraction(float k)
        {
            k = Mathf.Clamp01(k);
            return 1f - (1f - k) * (1f - k);
        }

        /// <summary>Brightness of the ring for progress k in 0..1: full, then fading out over the
        /// last 40 % so it does not pop off at the edge.</summary>
        public static float Strength(float k)
        {
            k = Mathf.Clamp01(k);
            return k < 0.6f ? 1f : (1f - k) / 0.4f;
        }

        /// <summary>A flat ring on the unit disc in the xz plane (y = 0), facing up: three loops of
        /// vertices at <see cref="InnerRadius"/>, <see cref="PeakRadius"/> and 1, with vertex alpha
        /// 0, 1, 0.</summary>
        public static Mesh BuildRingMesh(int segments)
        {
            segments = Mathf.Max(3, segments);
            var vertices = new Vector3[segments * 3];
            var colors = new Color32[segments * 3];
            var triangles = new int[segments * 12];
            var clear = new Color32(255, 255, 255, 0);
            var full = new Color32(255, 255, 255, 255);
            for (int i = 0; i < segments; i++)
            {
                float angle = i * Mathf.PI * 2f / segments;
                float x = Mathf.Sin(angle), z = Mathf.Cos(angle);
                vertices[i] = new Vector3(x * InnerRadius, 0f, z * InnerRadius);
                vertices[segments + i] = new Vector3(x * PeakRadius, 0f, z * PeakRadius);
                vertices[2 * segments + i] = new Vector3(x, 0f, z);
                colors[i] = clear;
                colors[segments + i] = full;
                colors[2 * segments + i] = clear;

                int next = (i + 1) % segments;
                int t = i * 12;
                for (int band = 0; band < 2; band++)
                {
                    int a = band * segments + i, b = band * segments + next;
                    int c = a + segments, d = b + segments;
                    // Clockwise seen from above = front face up in Unity.
                    triangles[t++] = a; triangles[t++] = c; triangles[t++] = d;
                    triangles[t++] = a; triangles[t++] = d; triangles[t++] = b;
                }
            }
            var mesh = new Mesh { name = "Scan pulse ring" };
            mesh.vertices = vertices;
            mesh.colors32 = colors;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            return mesh;
        }

        // Only used when no material asset is wired (tests, ad-hoc use). The built scene passes the
        // asset, which is also what keeps the shader in the player build.
        static Material CreateFallback()
        {
            Shader shader = Shader.Find(ShaderName);
            if (shader == null)
            {
                Debug.LogError("ScanPulseEffect: shader '" + ShaderName + "' not found.");
                return null;
            }
            return new Material(shader) { name = "Scan pulse (runtime)" };
        }

        void OnDestroy()
        {
            DestroyNow(_mesh);
            DestroyNow(_owned);
        }

        static void DestroyNow(Object target)
        {
            if (target == null) return;
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }
    }
}
