// Stand-in for the Mappls data layer: a few boxes and two road strips inside the radius.
// Geometry is authored directly in the contract's local frame (metres, x east, y up, z north,
// clockwise front faces) so it exercises the renderer exactly like real data. Also handy in the Editor.
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ArMap.Mappls;

namespace ArMap.App
{
    public sealed class FakeSceneSource : ILocalSceneSource
    {
        // centre x, centre z, width (x), depth (z), height — all metres.
        static readonly float[] Buildings =
        {
            -28f,  22f, 16f, 14f, 24f,
            -12f,  30f, 10f, 10f,  9f,
             14f,  26f, 18f, 12f, 36f,
             34f,   6f, 10f, 16f, 12f,
             20f, -24f, 20f, 14f, 18f,
             -8f, -30f, 12f, 12f,  6f,
            -30f, -18f, 14f, 18f, 45f,
        };

        const float RoadHalfWidth = 3.5f;
        const float RoadY = 0.05f;

        public Task<LocalScene> LoadAsync(GeoPoint centre, float radiusM, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var walls = new MeshBuilder();
            var roofs = new MeshBuilder();
            float maxHeight = 0f;
            for (int i = 0; i < Buildings.Length; i += 5)
            {
                float x0 = Buildings[i] - Buildings[i + 2] * 0.5f;
                float x1 = Buildings[i] + Buildings[i + 2] * 0.5f;
                float z0 = Buildings[i + 1] - Buildings[i + 3] * 0.5f;
                float z1 = Buildings[i + 1] + Buildings[i + 3] * 0.5f;
                float h = Buildings[i + 4];
                if (h > maxHeight) maxHeight = h;

                // Each quad is listed clockwise as seen from outside the box.
                walls.Quad(x0, 0, z0, x0, h, z0, x1, h, z0, x1, 0, z0); // south face
                walls.Quad(x1, 0, z1, x1, h, z1, x0, h, z1, x0, 0, z1); // north face
                walls.Quad(x0, 0, z1, x0, h, z1, x0, h, z0, x0, 0, z0); // west face
                walls.Quad(x1, 0, z0, x1, h, z0, x1, h, z1, x1, 0, z1); // east face
                roofs.Quad(x0, h, z0, x0, h, z1, x1, h, z1, x1, h, z0); // top
            }

            var roads = new MeshBuilder();
            float r = radiusM;
            float w = RoadHalfWidth;
            // East-west road through the centre, north-south road east of the centre.
            roads.Quad(-r, RoadY, -w, -r, RoadY, w, r, RoadY, w, r, RoadY, -w);
            roads.Quad(6f - w, RoadY, -r * 0.8f, 6f - w, RoadY, r * 0.8f, 6f + w, RoadY, r * 0.8f, 6f + w, RoadY, -r * 0.8f);

            var scene = new LocalScene
            {
                Centre = centre,
                RadiusM = radiusM,
                MaxHeightM = maxHeight,
                Layers = new List<LayerMesh>
                {
                    walls.ToLayer("building", "fake-wall"),
                    roofs.ToLayer("roof", "fake-roof"),
                    roads.ToLayer("road", "fake-road"),
                },
            };
            return Task.FromResult(scene);
        }

        sealed class MeshBuilder
        {
            readonly List<float> _positions = new List<float>();
            readonly List<int> _indices = new List<int>();

            public void Quad(float ax, float ay, float az, float bx, float by, float bz,
                             float cx, float cy, float cz, float dx, float dy, float dz)
            {
                int first = _positions.Count / 3;
                _positions.Add(ax); _positions.Add(ay); _positions.Add(az);
                _positions.Add(bx); _positions.Add(by); _positions.Add(bz);
                _positions.Add(cx); _positions.Add(cy); _positions.Add(cz);
                _positions.Add(dx); _positions.Add(dy); _positions.Add(dz);
                _indices.Add(first); _indices.Add(first + 1); _indices.Add(first + 2);
                _indices.Add(first); _indices.Add(first + 2); _indices.Add(first + 3);
            }

            public LayerMesh ToLayer(string layer, string material) => new LayerMesh
            {
                Layer = layer,
                Material = material,
                Positions = _positions.ToArray(),
                Indices = _indices.ToArray(),
            };
        }
    }
}
