// M5 feedback: a burst of small coloured bits (sparks on a hit, confetti on a kill).
//
// BurstSim is the motion, a plain class on preallocated arrays (unit-tested): bits fly out from a
// point, fall under gravity, bounce once or twice on the ground plane (y = 0) and shrink to nothing
// over the burst's lifetime. Everything is in MAP-ROOT LOCAL METRES (x east, y up, z north).
//
// BurstEffect shows one BurstSim: a child of the map root with one dynamic mesh (an octahedron per
// bit, vertex-coloured) and one shared material (ArMap/Confetti), so a burst is ONE draw call and it
// scales and moves with the miniature like everything else. Per frame it rewrites a preallocated
// vertex array and hands it to the mesh: no allocation. When the burst is over the GameObject
// switches itself off; GameFeedback reuses it for the next burst and destroys it on Reset.
using UnityEngine;
using UnityEngine.Rendering;

namespace ArMap.Game
{
    public sealed class BurstSim
    {
        public const int MaxBits = 32;

        readonly Vector3[] _position = new Vector3[MaxBits];
        readonly Vector3[] _velocity = new Vector3[MaxBits];
        readonly float[] _size = new float[MaxBits];
        float _gravity;
        float _seconds;
        float _age;

        public int Count { get; private set; }
        /// <summary>True from Start until the lifetime has passed.</summary>
        public bool Alive { get; private set; }
        /// <summary>0 at the start, 1 at the end.</summary>
        public float Progress => _seconds > 0f ? Mathf.Clamp01(_age / _seconds) : 1f;

        public Vector3 Position(int index) => _position[index];

        /// <summary>Half-size of a bit now (it shrinks to nothing over the lifetime).</summary>
        public float SizeNow(int index) => Alive ? _size[index] * (1f - Progress) : 0f;

        /// <summary>Starts a burst at <paramref name="centre"/>. Speeds in metres per second,
        /// <paramref name="gravity"/> in metres per second squared (downwards), <paramref name="size"/>
        /// the half-size of a bit in metres. Directions are spread over the upper hemisphere with a
        /// little downward spill, so the burst reads as "out and up".</summary>
        public void Start(Vector3 centre, int count, float speed, float gravity, float seconds, float size,
            System.Random random)
        {
            Count = Mathf.Clamp(count, 0, MaxBits);
            _gravity = Mathf.Max(0f, gravity);
            _seconds = Mathf.Max(0.01f, seconds);
            _age = 0f;
            Alive = Count > 0;
            if (centre.y < 0f) centre.y = 0f;
            for (int i = 0; i < Count; i++)
            {
                float angle = (float)(random.NextDouble() * 2.0 * System.Math.PI);
                float up = -0.2f + 1.2f * (float)random.NextDouble();              // -0.2 .. 1
                float flat = Mathf.Sqrt(Mathf.Max(0f, 1f - Mathf.Min(1f, up * up)));
                float s = speed * (0.55f + 0.45f * (float)random.NextDouble());
                _position[i] = centre;
                _velocity[i] = new Vector3(Mathf.Sin(angle) * flat, up, Mathf.Cos(angle) * flat) * s;
                _size[i] = size * (0.6f + 0.4f * (float)random.NextDouble());
            }
        }

        /// <summary>Advances by <paramref name="dt"/> seconds. Returns <see cref="Alive"/>.</summary>
        public bool Step(float dt)
        {
            if (!Alive) return false;
            if (!(dt > 0f)) return true;
            _age += dt;
            if (_age >= _seconds)
            {
                Alive = false;
                return false;
            }
            for (int i = 0; i < Count; i++)
            {
                Vector3 v = _velocity[i];
                v.y -= _gravity * dt;
                Vector3 p = _position[i] + v * dt;
                if (p.y < 0f)
                {
                    // A toy bounce on the ground plane, losing most of the energy.
                    p.y = -p.y * 0.4f;
                    v.y = -v.y * 0.4f;
                    v.x *= 0.6f;
                    v.z *= 0.6f;
                }
                _position[i] = p;
                _velocity[i] = v;
            }
            return true;
        }

        public void Stop()
        {
            Alive = false;
        }
    }

    public sealed class BurstEffect : MonoBehaviour
    {
        public const string ShaderName = "ArMap/Confetti";
        const int VertsPerBit = 6;
        const int IndicesPerBit = 24;

        // Octahedron faces over the vertices +x, -x, +y, -y, +z, -z.
        static readonly int[] Faces =
        {
            2, 4, 0,  2, 0, 5,  2, 5, 1,  2, 1, 4,
            3, 0, 4,  3, 5, 0,  3, 1, 5,  3, 4, 1,
        };

        // Bright toy colours for the confetti; the monster's own colour is mixed in by the caller.
        static readonly Color32[] Confetti =
        {
            new Color32(255, 214, 51, 255), new Color32(255, 92, 138, 255), new Color32(77, 208, 255, 255),
            new Color32(255, 255, 255, 255), new Color32(255, 140, 43, 255), new Color32(140, 230, 90, 255),
        };

        readonly BurstSim _sim = new BurstSim();
        readonly Vector3[] _vertices = new Vector3[BurstSim.MaxBits * VertsPerBit];
        readonly Color32[] _colors = new Color32[BurstSim.MaxBits * VertsPerBit];
        Mesh _mesh;
        MeshRenderer _renderer;
        Material _owned;

        public bool IsPlaying => _sim.Alive;
        public BurstSim Sim => _sim;

        /// <summary>Builds the mesh and renderer under this transform (a child of the map root, at
        /// its origin). A null material falls back to a runtime ArMap/Confetti material.</summary>
        public void Initialize(Material material)
        {
            if (_renderer != null) return;
            if (material == null) material = _owned = CreateFallback();
            _mesh = new Mesh { name = "Burst" };
            _mesh.MarkDynamic();
            var indices = new int[BurstSim.MaxBits * IndicesPerBit];
            for (int bit = 0; bit < BurstSim.MaxBits; bit++)
            {
                for (int k = 0; k < IndicesPerBit; k++) indices[bit * IndicesPerBit + k] = bit * VertsPerBit + Faces[k];
            }
            _mesh.SetVertices(_vertices);
            _mesh.SetColors(_colors);
            _mesh.SetTriangles(indices, 0, false);
            // Never recomputed: large enough for any burst on any shown area (local metres).
            _mesh.bounds = new Bounds(Vector3.zero, new Vector3(2000f, 2000f, 2000f));

            gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = gameObject.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = material;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;
            transform.localScale = Vector3.one;
            gameObject.SetActive(false);
        }

        /// <summary>Starts (or restarts) the burst at a point of the map-root local frame.
        /// <paramref name="confetti"/>: many colours with <paramref name="main"/> among them;
        /// otherwise <paramref name="main"/>, white and yellow sparks.</summary>
        public void Play(Vector3 localCentre, int count, float speed, float gravity, float seconds, float size,
            Color32 main, bool confetti, System.Random random)
        {
            if (_renderer == null) return;
            _sim.Start(localCentre, count, speed, gravity, seconds, size, random);
            for (int bit = 0; bit < BurstSim.MaxBits; bit++)
            {
                Color32 c;
                if (confetti) c = bit % 3 == 0 ? main : Confetti[bit % Confetti.Length];
                else c = bit % 3 == 0 ? new Color32(255, 255, 255, 255) : bit % 3 == 1 ? main : new Color32(255, 225, 80, 255);
                int v = bit * VertsPerBit;
                // A fixed "lit from above" look baked into the colours: top light, bottom dark.
                _colors[v] = _colors[v + 1] = c;
                _colors[v + 2] = Scale(c, 1.2f);
                _colors[v + 3] = Scale(c, 0.6f);
                _colors[v + 4] = _colors[v + 5] = Scale(c, 0.85f);
            }
            _mesh.SetColors(_colors);
            WriteVertices();
            gameObject.SetActive(true);
        }

        /// <summary>Ends the burst now and hides it.</summary>
        public void Stop()
        {
            _sim.Stop();
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }

        void Update()
        {
            if (!_sim.Step(Time.deltaTime))
            {
                gameObject.SetActive(false);
                return;
            }
            WriteVertices();
        }

        void WriteVertices()
        {
            int count = _sim.Count;
            for (int bit = 0; bit < BurstSim.MaxBits; bit++)
            {
                int v = bit * VertsPerBit;
                if (bit >= count)
                {
                    // Unused bits collapse to a point: degenerate triangles, nothing drawn.
                    _vertices[v] = _vertices[v + 1] = _vertices[v + 2] = _vertices[v + 3] = _vertices[v + 4] = _vertices[v + 5] = Vector3.zero;
                    continue;
                }
                Vector3 p = _sim.Position(bit);
                float s = _sim.SizeNow(bit);
                _vertices[v] = new Vector3(p.x + s, p.y, p.z);
                _vertices[v + 1] = new Vector3(p.x - s, p.y, p.z);
                _vertices[v + 2] = new Vector3(p.x, p.y + s, p.z);
                _vertices[v + 3] = new Vector3(p.x, p.y - s, p.z);
                _vertices[v + 4] = new Vector3(p.x, p.y, p.z + s);
                _vertices[v + 5] = new Vector3(p.x, p.y, p.z - s);
            }
            _mesh.SetVertices(_vertices);
        }

        static Color32 Scale(Color32 c, float k)
            => new Color32((byte)Mathf.Min(255f, c.r * k), (byte)Mathf.Min(255f, c.g * k), (byte)Mathf.Min(255f, c.b * k), 255);

        static Material CreateFallback()
        {
            Shader shader = Shader.Find(ShaderName);
            if (shader == null)
            {
                Debug.LogError("BurstEffect: shader '" + ShaderName + "' not found.");
                return null;
            }
            return new Material(shader) { name = "Burst (runtime)" };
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
