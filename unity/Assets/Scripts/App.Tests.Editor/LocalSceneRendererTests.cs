using System.Threading;
using ArMap.Mappls;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace ArMap.App.Tests
{
    public class LocalSceneRendererTests
    {
        GameObject _go;
        LocalSceneRenderer _renderer;

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("test map root");
            _renderer = _go.AddComponent<LocalSceneRenderer>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_go);
        }

        static LocalScene LoadFake(float radius = 50f)
        {
            return new FakeSceneSource().LoadAsync(new GeoPoint(28.550716, 77.268928), radius, CancellationToken.None).Result;
        }

        [Test]
        public void Build_MakesOneMeshPerLayerPlusGround()
        {
            LocalScene scene = LoadFake();
            _renderer.Build(scene);

            Assert.AreEqual(scene.Layers.Count + 1, _renderer.MeshCount);
            Assert.AreEqual(scene.Layers.Count + 1, _go.transform.childCount);

            // Child 0 is the ground disc, then the layers in order.
            for (int i = 0; i < scene.Layers.Count; i++)
            {
                LayerMesh layer = scene.Layers[i];
                Mesh mesh = _go.transform.GetChild(i + 1).GetComponent<MeshFilter>().sharedMesh;
                Assert.AreEqual(layer.VertexCount, mesh.vertexCount, layer.Layer);
                Assert.AreEqual((uint)layer.Indices.Length, mesh.GetIndexCount(0), layer.Layer);
                Assert.AreEqual(IndexFormat.UInt16, mesh.indexFormat, layer.Layer);
                Assert.IsTrue(mesh.HasVertexAttribute(VertexAttribute.Normal), layer.Layer);
            }
        }

        [Test]
        public void Build_KeepsLocalMetresWithoutFlippingAxes()
        {
            LocalScene scene = LoadFake();
            _renderer.Build(scene);

            Mesh walls = _go.transform.GetChild(1).GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(scene.MaxHeightM, walls.bounds.max.y, 1e-3f);
            Assert.AreEqual(0f, walls.bounds.min.y, 1e-3f);

            float[] p = scene.Layers[0].Positions;
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < p.Length; i += 3)
            {
                minX = Mathf.Min(minX, p[i]); maxX = Mathf.Max(maxX, p[i]);
                minZ = Mathf.Min(minZ, p[i + 2]); maxZ = Mathf.Max(maxZ, p[i + 2]);
            }
            // The fake is deliberately asymmetric, so a flipped axis would fail here.
            Assert.AreNotEqual(-minX, maxX);
            Assert.AreNotEqual(-minZ, maxZ);
            Assert.AreEqual(minX, walls.bounds.min.x, 1e-3f);
            Assert.AreEqual(maxX, walls.bounds.max.x, 1e-3f);
            Assert.AreEqual(minZ, walls.bounds.min.z, 1e-3f);
            Assert.AreEqual(maxZ, walls.bounds.max.z, 1e-3f);

            // Ground disc spans the radius.
            Mesh ground = _go.transform.GetChild(0).GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(50f, ground.bounds.extents.x, 0.1f);
            Assert.AreEqual(50f, ground.bounds.extents.z, 0.1f);
        }

        [Test]
        public void Build_SharesOneMaterialPerLayerType()
        {
            _renderer.Build(LoadFake());
            Material building = _go.transform.GetChild(1).GetComponent<MeshRenderer>().sharedMaterial;
            Material roof = _go.transform.GetChild(2).GetComponent<MeshRenderer>().sharedMaterial;
            Material road = _go.transform.GetChild(3).GetComponent<MeshRenderer>().sharedMaterial;
            Assert.IsNotNull(building);
            Assert.AreNotSame(building, roof);
            Assert.AreNotSame(roof, road);
            Assert.AreNotEqual(building.GetColor("_Color"), roof.GetColor("_Color"));

            // Rebuilding reuses the same material instances.
            _renderer.Build(LoadFake());
            Assert.AreSame(building, _go.transform.GetChild(1).GetComponent<MeshRenderer>().sharedMaterial);
        }

        [Test]
        public void Build_Uses32BitIndicesAbove65535Vertices()
        {
            const int quads = 17000; // 68,000 vertices
            var positions = new float[quads * 4 * 3];
            var indices = new int[quads * 6];
            for (int q = 0; q < quads; q++)
            {
                float x = q % 100, z = q / 100;
                int v = q * 4;
                Set(positions, v, x, 0, z);
                Set(positions, v + 1, x, 0, z + 0.5f);
                Set(positions, v + 2, x + 0.5f, 0, z + 0.5f);
                Set(positions, v + 3, x + 0.5f, 0, z);
                int i = q * 6;
                indices[i] = v; indices[i + 1] = v + 1; indices[i + 2] = v + 2;
                indices[i + 3] = v; indices[i + 4] = v + 2; indices[i + 5] = v + 3;
            }
            var scene = new LocalScene
            {
                RadiusM = 50f,
                Layers = new[] { new LayerMesh { Layer = "area", Material = "big", Positions = positions, Indices = indices } },
            };
            _renderer.Build(scene);

            Mesh mesh = _go.transform.GetChild(1).GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(IndexFormat.UInt32, mesh.indexFormat);
            Assert.AreEqual(quads * 4, mesh.vertexCount);
            Assert.AreEqual((uint)(quads * 6), mesh.GetIndexCount(0));
        }

        [Test]
        public void Clear_RemovesEverything()
        {
            _renderer.Build(LoadFake());
            _renderer.Clear();
            Assert.AreEqual(0, _renderer.MeshCount);
            Assert.AreEqual(0, _go.transform.childCount);
        }

        [Test]
        public void FakeScene_FrontFacesPointOutwards()
        {
            LocalScene scene = LoadFake();
            // Unity front face = clockwise = normal cross(b - a, c - a). Roofs and roads must face up.
            foreach (LayerMesh layer in scene.Layers)
            {
                for (int t = 0; t < layer.Indices.Length; t += 3)
                {
                    Vector3 a = Get(layer.Positions, layer.Indices[t]);
                    Vector3 b = Get(layer.Positions, layer.Indices[t + 1]);
                    Vector3 c = Get(layer.Positions, layer.Indices[t + 2]);
                    Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                    if (layer.Layer == "building") Assert.AreEqual(0f, n.y, 1e-4f, "walls are vertical");
                    else Assert.AreEqual(1f, n.y, 1e-4f, layer.Layer + " faces up");
                }
            }
        }

        [Test]
        public void ComputeMapRotation_PointsNorthAwayFromViewerAndStaysLevel()
        {
            Quaternion q = MapPlacementController.ComputeMapRotation(new Vector3(1f, 0f, 1f), new Vector3(0f, 1.4f, 0f));
            Vector3 north = q * Vector3.forward;
            Assert.AreEqual(0f, north.y, 1e-5f);
            Assert.AreEqual(Mathf.Sqrt(0.5f), north.x, 1e-5f);
            Assert.AreEqual(Mathf.Sqrt(0.5f), north.z, 1e-5f);
            Assert.AreEqual(1f, (q * Vector3.up).y, 1e-5f);
        }

        static void Set(float[] p, int vertex, float x, float y, float z)
        {
            p[vertex * 3] = x; p[vertex * 3 + 1] = y; p[vertex * 3 + 2] = z;
        }

        static Vector3 Get(float[] p, int vertex)
        {
            return new Vector3(p[vertex * 3], p[vertex * 3 + 1], p[vertex * 3 + 2]);
        }
    }
}
