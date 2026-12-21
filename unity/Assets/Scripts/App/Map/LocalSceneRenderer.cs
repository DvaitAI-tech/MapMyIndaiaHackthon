// Turns a LocalScene into meshes under this transform: one Mesh + MeshRenderer per LayerMesh,
// one shared material per layer type, plus a ground disc of the scene radius.
//
// Positions arrive in the contract's local frame (metres, x east, y up, z north) which already is
// Unity's frame. NOTHING here flips an axis or a winding; the tile-frame conversion lives in the
// data layer. This component only uploads the arrays. Scale and heading belong to the parent.
using System.Collections.Generic;
using ArMap.Mappls;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace ArMap.App
{
    public sealed class LocalSceneRenderer : MonoBehaviour
    {
        public const string ShaderName = "ArMap/Flat";
        public const string GroundLayer = "ground";

        /// <summary>Layer names of the contract, in draw order of the flat ones.</summary>
        public static readonly string[] LayerNames = { "building", "roof", "road", "bridge", "water", "area", GroundLayer };

        [Header("One shared material per layer type (built by the scene builder)")]
        [SerializeField] Material buildingMaterial;
        [SerializeField] Material roofMaterial;
        [SerializeField] Material roadMaterial;
        [SerializeField] Material bridgeMaterial;
        [SerializeField] Material waterMaterial;
        [SerializeField] Material areaMaterial;
        [SerializeField] Material groundMaterial;

        [Header("Ground disc")]
        [SerializeField] bool drawGroundDisc = true;
        [SerializeField, Range(12, 128)] int groundDiscSegments = 64;

        [Tooltip("Free the CPU copy of each mesh after upload. Saves memory on the phone.")]
        [SerializeField] bool releaseCpuCopy = true;

        readonly List<Mesh> _meshes = new List<Mesh>();
        readonly List<GameObject> _objects = new List<GameObject>();
        readonly List<Material> _ownedMaterials = new List<Material>();

        public int MeshCount => _meshes.Count;
        public IReadOnlyList<Mesh> Meshes => _meshes;

        public void SetMaterial(string layer, Material material)
        {
            switch (layer)
            {
                case "building": buildingMaterial = material; break;
                case "roof": roofMaterial = material; break;
                case "road": roadMaterial = material; break;
                case "bridge": bridgeMaterial = material; break;
                case "water": waterMaterial = material; break;
                case "area": areaMaterial = material; break;
                case GroundLayer: groundMaterial = material; break;
            }
        }

        /// <summary>Flat colour used for a layer type. Unknown layers get the area colour.</summary>
        public static Color DefaultColor(string layer)
        {
            switch (layer)
            {
                case "building": return new Color(0.87f, 0.85f, 0.80f);
                case "roof": return new Color(0.78f, 0.50f, 0.42f);
                case "road": return new Color(0.34f, 0.36f, 0.41f);
                case "bridge": return new Color(0.62f, 0.55f, 0.40f);
                case "water": return new Color(0.27f, 0.55f, 0.86f);
                case GroundLayer: return new Color(0.93f, 0.91f, 0.85f);
                default: return new Color(0.56f, 0.74f, 0.50f);
            }
        }

        /// <summary>Depth bias per layer so coplanar flat layers do not z-fight: roads over water over
        /// areas over the ground disc (which is pushed back).</summary>
        public static float DefaultDepthBias(string layer)
        {
            switch (layer)
            {
                case "road": return -3f;
                case "water": return -2f;
                case "area": return -1f;
                case GroundLayer: return 1f;
                default: return 0f;
            }
        }

        /// <summary>Applies the shared look of a layer to a material using the ArMap/Flat shader.</summary>
        public static void ApplyDefaultLook(Material material, string layer)
        {
            bool ground = layer == GroundLayer;
            material.SetColor("_Color", DefaultColor(layer));
            material.SetFloat("_DepthBias", DefaultDepthBias(layer));
            // The ground is opaque and writes depth: real walls reach 0.75 m below y = 0 and the
            // disc hides that part when the model is seen from above.
            material.SetFloat("_ZWrite", 1f);
            material.SetFloat("_Shade", ground ? 0f : 0.55f);
            material.renderQueue = (int)RenderQueue.Geometry;
        }

        /// <summary>Replaces whatever is shown with the given scene. Call on the main thread.</summary>
        public void Build(LocalScene scene)
        {
            Clear();
            if (scene == null) return;

            if (drawGroundDisc && scene.RadiusM > 0f)
                AddObject("Ground", BuildDisc(scene.RadiusM, groundDiscSegments), MaterialFor(GroundLayer));

            IReadOnlyList<LayerMesh> layers = scene.Layers;
            if (layers == null) return;
            for (int i = 0; i < layers.Count; i++)
            {
                LayerMesh layer = layers[i];
                if (layer == null || layer.VertexCount == 0 || layer.TriangleCount == 0) continue;
                if (layer.Positions.Length % 3 != 0 || layer.Indices.Length % 3 != 0)
                {
                    Debug.LogWarning("LocalSceneRenderer: skipped malformed layer '" + layer.Layer + "'.");
                    continue;
                }
                AddObject(layer.Layer + " (" + layer.Material + ")", BuildMesh(layer), MaterialFor(layer.Layer));
            }
        }

        public void Clear()
        {
            for (int i = 0; i < _objects.Count; i++) DestroyNow(_objects[i]);
            for (int i = 0; i < _meshes.Count; i++) DestroyNow(_meshes[i]);
            _objects.Clear();
            _meshes.Clear();
        }

        void OnDestroy()
        {
            Clear();
            for (int i = 0; i < _ownedMaterials.Count; i++) DestroyNow(_ownedMaterials[i]);
            _ownedMaterials.Clear();
        }

        Mesh BuildMesh(LayerMesh layer)
        {
            int vertexCount = layer.VertexCount;
            var mesh = new Mesh { name = layer.Layer };
            mesh.indexFormat = vertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;

            // float[3n] -> Vector3[n] view without a managed copy.
            var floats = new NativeArray<float>(layer.Positions, Allocator.Temp);
            mesh.SetVertices(floats.Reinterpret<Vector3>(sizeof(float)));
            floats.Dispose();

            mesh.SetIndices(layer.Indices, MeshTopology.Triangles, 0, false);
            Finish(mesh);
            return mesh;
        }

        Mesh BuildDisc(float radius, int segments)
        {
            var vertices = new Vector3[segments + 1];
            var indices = new int[segments * 3];
            vertices[0] = Vector3.zero;
            for (int i = 0; i < segments; i++)
            {
                // Increasing angle from +z towards +x is clockwise seen from above: front face up.
                float a = i * Mathf.PI * 2f / segments;
                vertices[i + 1] = new Vector3(Mathf.Sin(a) * radius, 0f, Mathf.Cos(a) * radius);
                indices[i * 3] = 0;
                indices[i * 3 + 1] = i + 1;
                indices[i * 3 + 2] = (i + 1) % segments + 1;
            }
            var mesh = new Mesh { name = GroundLayer };
            mesh.SetVertices(vertices);
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            Finish(mesh);
            return mesh;
        }

        void Finish(Mesh mesh)
        {
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            if (releaseCpuCopy) mesh.UploadMeshData(true);
        }

        void AddObject(string objectName, Mesh mesh, Material material)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var meshRenderer = go.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            meshRenderer.lightProbeUsage = LightProbeUsage.Off;
            meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            meshRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            _meshes.Add(mesh);
            _objects.Add(go);
        }

        Material MaterialFor(string layer)
        {
            switch (layer)
            {
                case "building": return buildingMaterial != null ? buildingMaterial : buildingMaterial = CreateFallback(layer);
                case "roof": return roofMaterial != null ? roofMaterial : roofMaterial = CreateFallback(layer);
                case "road": return roadMaterial != null ? roadMaterial : roadMaterial = CreateFallback(layer);
                case "bridge": return bridgeMaterial != null ? bridgeMaterial : bridgeMaterial = CreateFallback(layer);
                case "water": return waterMaterial != null ? waterMaterial : waterMaterial = CreateFallback(layer);
                case GroundLayer: return groundMaterial != null ? groundMaterial : groundMaterial = CreateFallback(layer);
                default: return areaMaterial != null ? areaMaterial : areaMaterial = CreateFallback("area");
            }
        }

        // Only used when a material slot was left empty (tests, ad-hoc objects). In the built scene
        // the materials are assets, which is also what keeps the shader in the player build.
        Material CreateFallback(string layer)
        {
            Shader shader = Shader.Find(ShaderName);
            if (shader == null)
            {
                Debug.LogError("LocalSceneRenderer: shader '" + ShaderName + "' not found.");
                return null;
            }
            var material = new Material(shader) { name = "ArMap " + layer + " (runtime)" };
            ApplyDefaultLook(material, layer);
            _ownedMaterials.Add(material);
            return material;
        }

        static void DestroyNow(Object target)
        {
            if (target == null) return;
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }
    }
}
