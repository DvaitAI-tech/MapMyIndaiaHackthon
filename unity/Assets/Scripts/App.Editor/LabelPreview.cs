// Renders the fake box scene with its place labels to PNG files, without a device:
//   Unity.exe -batchmode -quit -projectPath unity -executeMethod ArMap.App.Editor.LabelPreview.Render
// (no -nographics: it needs a graphics device). Output: unity/Logs/LabelPreview-*.png.
// It is a look at layout and contrast only. The camera image, the phone's field of view and
// real place density are not in it.
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ArMap.Mappls;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ArMap.App.Editor
{
    public static class LabelPreview
    {
        const int Width = 1080, Height = 2400; // portrait phone
        const string OutputFolder = "Logs";

        [MenuItem("AR Map/Render Label Preview")]
        public static void Render()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            // radius (m), model width (m), camera height (m), camera distance back from the centre (m)
            RenderOne("area50-model2", 50f, 2f, 1.3f, 1.3f);
            RenderOne("area150-model2", 150f, 2f, 1.3f, 1.3f);
            RenderOne("area500-model2", 500f, 2f, 1.3f, 1.3f);
            RenderOne("area50-model6-close", 50f, 6f, 1.2f, 1.0f);
            RenderOne("area50-model12-close", 50f, 12f, 1.4f, 1.6f);
            RenderOne("area50-model2-topdown", 50f, 2f, 2.2f, 0.15f);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        static void RenderOne(string name, float radius, float modelWidth, float camHeight, float camBack)
        {
            var centre = new GeoPoint(28.550716, 77.268928);
            LocalScene scene = new FakeSceneSource().LoadAsync(centre, radius, CancellationToken.None).Result;
            IReadOnlyList<PlaceInfo> places = new FakePlaceSource().LoadNearbyAsync(centre, radius, 12, CancellationToken.None).Result;

            var mapGo = new GameObject("Map Root");
            var map = mapGo.AddComponent<LocalSceneRenderer>();
            foreach (string layer in LocalSceneRenderer.LayerNames)
                map.SetMaterial(layer, AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Map_" + layer + ".mat"));
            map.Build(scene);
            mapGo.transform.localScale = Vector3.one * MapViewMath.ScaleFor(radius, modelWidth);

            var camGo = new GameObject("Preview Camera");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.78f, 0.76f, 0.72f); // a bright floor
            cam.fieldOfView = 62f;
            cam.aspect = (float)Width / Height;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 30f;
            camGo.transform.position = new Vector3(0f, camHeight, -camBack);
            camGo.transform.LookAt(new Vector3(0f, 0.1f, 0f));

            var labelsGo = new GameObject("Place Labels");
            var labels = labelsGo.AddComponent<PlaceLabelLayer>();
            labels.Configure(cam, Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"),
                AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/PlaceLabel.mat"));
            labels.Show(mapGo.transform, places, SceneHeightLookup.HeightsFor(scene, places, 1.5f), radius);

            var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = target;
            labels.Refresh(true);
            Canvas.ForceUpdateCanvases();
            cam.Render();
            cam.Render(); // the dynamic font atlas is filled by the first pass

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            var image = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            image.Apply();
            RenderTexture.active = previous;

            Directory.CreateDirectory(OutputFolder);
            string path = OutputFolder + "/LabelPreview-" + name + ".png";
            File.WriteAllBytes(path, image.EncodeToPNG());
            int plates = 0;
            for (int i = 0; i < labels.Count; i++) if (labels.GetLabel(i).PlateVisible) plates++;
            Debug.Log($"[ArMap] label preview {name}: {labels.Count} labels, {plates} plates shown -> {Path.GetFullPath(path)}");

            cam.targetTexture = null;
            Object.DestroyImmediate(image);
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(labelsGo);
            Object.DestroyImmediate(camGo);
            Object.DestroyImmediate(mapGo);
        }
    }
}
