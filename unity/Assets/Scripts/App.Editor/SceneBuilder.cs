// Builds Assets/Scenes/Main.unity and the assets it needs from code, so the scene is reproducible:
//   Unity.exe -batchmode -quit -projectPath unity -executeMethod ArMap.App.Editor.SceneBuilder.BuildMainScene
// Re-running overwrites the scene; do not hand-edit it, change this file instead.
using System.IO;
using ArMap.App.ArFoundation;
using ArMap.Game;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.InputSystem.XR;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace ArMap.App.Editor
{
    public static class SceneBuilder
    {
        public const string ScenePath = "Assets/Scenes/Main.unity";
        const string MaterialFolder = "Assets/Materials";
        const string PrefabFolder = "Assets/Prefabs";
        const string PlanePrefabPath = PrefabFolder + "/ArPlane.prefab";
        const string PlaneShaderName = "ArMap/Plane";
        const string LabelShaderName = "ArMap/LabelUI";

        [MenuItem("AR Map/Build Main Scene")]
        public static void BuildMainScene()
        {
            Directory.CreateDirectory("Assets/Scenes");
            Directory.CreateDirectory(MaterialFolder);
            Directory.CreateDirectory(PrefabFolder);
            AssetDatabase.Refresh();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            CreateLight();
            CreateArSession();
            CreateXrOrigin(out ARPlaneManager planes, out ARRaycastManager raycasts, out ARAnchorManager anchors, out Camera camera);
            LocalSceneRenderer mapRenderer = CreateMapRoot();
            PlaceLabelLayer labels = CreatePlaceLabels(camera);
            UiParts ui = CreateUi();

            var app = new GameObject("App");
            var placement = app.AddComponent<ArFoundationPlacement>();
            placement.Configure(planes, raycasts, anchors, camera.transform);
            var input = app.AddComponent<TouchGestureInput>();
            var controller = app.AddComponent<MapPlacementController>();
            controller.Configure(placement, input, input, mapRenderer, ui.Status, labels);

            UnityEventTools.AddPersistentListener(ui.Reset.onClick, controller.ResetPlacement);
            UnityEventTools.AddPersistentListener(ui.AreaSmaller.onClick, controller.ShrinkArea);
            UnityEventTools.AddPersistentListener(ui.AreaLarger.onClick, controller.GrowArea);
            UnityEventTools.AddPersistentListener(ui.ZoomOut.onClick, controller.ZoomOut);
            UnityEventTools.AddPersistentListener(ui.ZoomIn.onClick, controller.ZoomIn);
            ui.Controls.Configure(controller, ui.Info, ui.AreaSmaller, ui.AreaLarger, ui.ZoomOut, ui.ZoomIn);

            CreateGame(controller, input, camera, ui.Status, ui.Reveal);

            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene, ScenePath))
                throw new System.InvalidOperationException("Could not save " + ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.SaveAssets();
            Debug.Log("[ArMap] Scene built and added to Build Settings: " + ScenePath);
        }

        static void CreateLight()
        {
            // The map shader has its own fixed sun; this light is for lit content added later (landmark models).
            var go = new GameObject("Directional Light");
            go.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            var light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            light.shadows = LightShadows.None;
        }

        static void CreateArSession()
        {
            var go = new GameObject("AR Session");
            go.AddComponent<ARSession>();
            go.AddComponent<ARInputManager>();
        }

        static void CreateXrOrigin(out ARPlaneManager planes, out ARRaycastManager raycasts, out ARAnchorManager anchors, out Camera camera)
        {
            var originGo = new GameObject("XR Origin");
            var origin = originGo.AddComponent<XROrigin>();

            var offset = new GameObject("Camera Offset");
            offset.transform.SetParent(originGo.transform, false);

            var cameraGo = new GameObject("Main Camera") { tag = "MainCamera" };
            cameraGo.transform.SetParent(offset.transform, false);
            camera = cameraGo.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 30f;
            cameraGo.AddComponent<ARCameraManager>();
            cameraGo.AddComponent<ARCameraBackground>();

            var driver = cameraGo.AddComponent<TrackedPoseDriver>();
            var position = new InputAction("Position", InputActionType.Value, expectedControlType: "Vector3");
            position.AddBinding("<XRHMD>/centerEyePosition");
            position.AddBinding("<HandheldARInputDevice>/devicePosition");
            var rotation = new InputAction("Rotation", InputActionType.Value, expectedControlType: "Quaternion");
            rotation.AddBinding("<XRHMD>/centerEyeRotation");
            rotation.AddBinding("<HandheldARInputDevice>/deviceRotation");
            driver.positionInput = new InputActionProperty(position);
            driver.rotationInput = new InputActionProperty(rotation);
            driver.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;
            driver.updateType = TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;

            origin.Camera = camera;
            origin.CameraFloorOffsetObject = offset;
            origin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Device;

            planes = originGo.AddComponent<ARPlaneManager>();
            planes.requestedDetectionMode = PlaneDetectionMode.Horizontal;
            planes.planePrefab = CreatePlanePrefab();
            raycasts = originGo.AddComponent<ARRaycastManager>();
            anchors = originGo.AddComponent<ARAnchorManager>();
        }

        static GameObject CreatePlanePrefab()
        {
            Material material = LoadOrCreateMaterial("ArPlane", PlaneShaderName);
            material.SetColor("_Color", new Color(0.2f, 0.8f, 1f, 0.25f));
            EditorUtility.SetDirty(material);

            var go = new GameObject("ArPlane");
            go.AddComponent<ARPlane>();
            go.AddComponent<MeshFilter>();
            var meshRenderer = go.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            go.AddComponent<ARPlaneMeshVisualizer>();
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(go, PlanePrefabPath);
            Object.DestroyImmediate(go);
            return prefab;
        }

        // The game layer (assembly ArMap.Game). Lives in the scene so it persists across rebuilds,
        // and is wired to the placement controller through its public events only. It shares the
        // App's select input (taps), the AR camera (tap -> ray) and the status line (win message).
        // The Reveal button is part of the HUD but belongs to the game: RevealAbility shows it only
        // while a map is placed, so it is saved inactive.
        static void CreateGame(MapPlacementController controller, MonoBehaviour selectInput, Camera camera,
            StatusView status, Button revealButton)
        {
            Material body = LoadOrCreateMaterial("Monster_body", LocalSceneRenderer.ShaderName);
            body.SetColor("_Color", new Color(0.30f, 0.82f, 0.28f));   // bright "Godzilla-toy" green
            body.SetFloat("_ZWrite", 1f);                               // opaque + depth -> occluded by buildings
            body.SetFloat("_Shade", 0.45f);
            body.SetFloat("_StencilRef", 1f);                           // "monster visible here", read by ArMap/XRay
            body.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
            EditorUtility.SetDirty(body);

            Material eye = LoadOrCreateMaterial("Monster_eye", LocalSceneRenderer.ShaderName);
            eye.SetColor("_Color", new Color(0.97f, 0.97f, 0.95f));
            eye.SetFloat("_ZWrite", 1f);
            eye.SetFloat("_Shade", 0.2f);
            eye.SetFloat("_StencilRef", 1f);
            eye.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
            EditorUtility.SetDirty(eye);

            var go = new GameObject("Game");
            var game = go.AddComponent<MonsterGameController>();

            // M3 Reveal. These two material assets are also what keeps the ArMap/XRay and
            // ArMap/ScanPulse shaders in the player build (the scene references them).
            Material xray = LoadOrCreateMaterial("Monster_xray", MonsterController.RevealShaderName);
            xray.SetColor("_Color", new Color(1f, 0.18f, 0.5f, 0.85f)); // hot pink: unlike the map and the green body
            xray.SetFloat("_PulseSpeed", 9f);
            xray.SetFloat("_PulseDepth", 0.4f);
            xray.renderQueue = -1;                                      // from the shader: after all opaque map geometry
            EditorUtility.SetDirty(xray);

            Material scan = LoadOrCreateMaterial("Monster_scan", ScanPulseEffect.ShaderName);
            scan.SetColor("_Color", new Color(1f, 0.35f, 0.65f, 0.9f));
            scan.renderQueue = -1;
            EditorUtility.SetDirty(scan);

            game.Configure(controller, body, eye, selectInput, camera, status, xray);

            var reveal = go.AddComponent<RevealAbility>();
            reveal.Configure(controller, game, revealButton, revealButton.GetComponentInChildren<Text>(true), scan);
            UnityEventTools.AddPersistentListener(revealButton.onClick, reveal.Activate);
            revealButton.gameObject.SetActive(false);
        }

        static LocalSceneRenderer CreateMapRoot()
        {
            var go = new GameObject("Map Root");
            var mapRenderer = go.AddComponent<LocalSceneRenderer>();
            foreach (string layer in LocalSceneRenderer.LayerNames)
            {
                Material material = LoadOrCreateMaterial("Map_" + layer, LocalSceneRenderer.ShaderName);
                LocalSceneRenderer.ApplyDefaultLook(material, layer);
                EditorUtility.SetDirty(material);
                mapRenderer.SetMaterial(layer, material);
            }
            return mapRenderer;
        }

        // The labels live beside the map root, not under it: they must not take the model's scale,
        // and they stay usable when the model is hidden or absent (life-size overlay).
        static PlaceLabelLayer CreatePlaceLabels(Camera camera)
        {
            // A material asset is what keeps the label shader in the player build.
            Material material = LoadOrCreateMaterial("PlaceLabel", LabelShaderName);
            EditorUtility.SetDirty(material);

            var go = new GameObject("Place Labels");
            var labels = go.AddComponent<PlaceLabelLayer>();
            // Same built-in dynamic font as the overlay UI: nothing to import, it is in every build.
            labels.Configure(camera, Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), material);
            return labels;
        }

        static Material LoadOrCreateMaterial(string name, string shaderName)
        {
            string path = MaterialFolder + "/" + name + ".mat";
            Shader shader = Shader.Find(shaderName);
            if (shader == null) throw new System.InvalidOperationException("Shader not found: " + shaderName);
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }
            else
            {
                material.shader = shader;
            }
            return material;
        }

        sealed class UiParts
        {
            public StatusView Status;
            public MapControlsView Controls;
            public Text Info;
            public Button Reset, AreaSmaller, AreaLarger, ZoomOut, ZoomIn, Reveal;
        }

        // Canvas units: the scaler maps the screen width to 1080 units, so on a ~411 dp wide phone
        // one dp is about 2.6 units and a 48 dp touch target is about 126 units. Buttons are 150 high.
        const float ButtonHeight = 150f;
        const float ButtonWidth = 236f;
        const float Margin = 30f;
        const float Gap = 14f;
        static readonly Color PanelColor = new Color(0f, 0f, 0f, 0.62f);   // dark, readable over a bright camera feed
        static readonly Color ButtonColor = new Color(0.08f, 0.09f, 0.11f, 0.82f);
        static readonly Color RevealButtonColor = new Color(0.55f, 0.10f, 0.30f, 0.88f); // the silhouette's pink, darkened

        // Phase 2 note: this canvas is Screen Space Overlay, which has no meaning on glasses. There
        // it must become a world-space (or head-locked) canvas driven by ray / hand input.
        static UiParts CreateUi()
        {
            var ui = new UiParts();

            var eventSystem = new GameObject("EventSystem");
            eventSystem.AddComponent<EventSystem>();
            eventSystem.AddComponent<InputSystemUIInputModule>().AssignDefaultActions();

            var canvasGo = new GameObject("UI");
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 1920f);
            scaler.matchWidthOrHeight = 0f;
            canvasGo.AddComponent<GraphicRaycaster>();

            // Everything sits inside the safe area (status bar, camera cut-out, gesture bar).
            var safeGo = new GameObject("Safe Area", typeof(RectTransform));
            safeGo.transform.SetParent(canvasGo.transform, false);
            var safeRect = (RectTransform)safeGo.transform;
            safeRect.anchorMin = Vector2.zero;
            safeRect.anchorMax = Vector2.one;
            safeRect.offsetMin = Vector2.zero;
            safeRect.offsetMax = Vector2.zero;
            safeGo.AddComponent<SafeAreaFitter>();
            Transform root = safeGo.transform;

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            // Top: status banner, then the always-visible info line under it.
            const float statusHeight = 150f, infoHeight = 76f;
            GameObject statusPanel = CreateTopBar(root, "Status Panel", Margin, statusHeight);
            Text statusText = CreateLabel(statusPanel.transform, "Status Text", font, 44, Color.white, 24f);
            statusText.resizeTextForBestFit = true;
            statusText.resizeTextMinSize = 24;
            statusText.resizeTextMaxSize = 44;
            statusText.text = MapPlacementController.SearchingText;

            GameObject infoPanel = CreateTopBar(root, "Info Panel", Margin + statusHeight + Gap, infoHeight);
            ui.Info = CreateLabel(infoPanel.transform, "Info Text", font, 34, Color.white, 16f);
            ui.Info.resizeTextForBestFit = true;
            ui.Info.resizeTextMinSize = 22;
            ui.Info.resizeTextMaxSize = 34;
            ui.Info.text = MapViewMath.FormatInfo(MapViewMath.DefaultRadiusM, MapViewMath.DefaultModelWidthM);

            ui.Status = canvasGo.AddComponent<StatusView>();
            ui.Status.Configure(statusText, statusPanel);

            // Bottom, thumb reach: [Area −][Area +] ........ [Zoom −][Zoom +], Reset centred below,
            // and the game's Reveal in the bottom-right corner (right thumb), clear of Reset:
            // on the 1080-wide canvas Reset spans 380..700 and Reveal 730..1050.
            float resetY = Margin;
            float rowY = resetY + ButtonHeight + Gap;
            ui.Reset = CreateButton(root, "Reset Button", "Reset", font, 0.5f, 0f, resetY, 320f);
            ui.AreaSmaller = CreateButton(root, "Area Smaller Button", "Area −", font, 0f, Margin, rowY, ButtonWidth);
            ui.AreaLarger = CreateButton(root, "Area Larger Button", "Area +", font, 0f, Margin + ButtonWidth + Gap, rowY, ButtonWidth);
            ui.ZoomIn = CreateButton(root, "Zoom In Button", "Zoom +", font, 1f, -Margin, rowY, ButtonWidth);
            ui.ZoomOut = CreateButton(root, "Zoom Out Button", "Zoom −", font, 1f, -(Margin + ButtonWidth + Gap), rowY, ButtonWidth);
            ui.Reveal = CreateButton(root, "Reveal Button", "Reveal", font, 1f, -Margin, resetY, 320f);
            ui.Reveal.GetComponent<Image>().color = RevealButtonColor;

            ui.Controls = canvasGo.AddComponent<MapControlsView>();
            return ui;
        }

        // A dark bar across the top, inset by the margin, `top` units below the safe-area top.
        static GameObject CreateTopBar(Transform parent, string name, float top, float height)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -top);
            rect.sizeDelta = new Vector2(-2f * Margin, height);
            var image = go.AddComponent<Image>();
            image.color = PanelColor;
            image.raycastTarget = false;
            return go;
        }

        static Text CreateLabel(Transform parent, string name, Font font, int size, Color color, float padding)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(padding, 6f);
            rect.offsetMax = new Vector2(-padding, -6f);
            var text = go.AddComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = color;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.raycastTarget = false;
            return text;
        }

        // anchorX: 0 = from the left edge, 1 = from the right edge, 0.5 = centred. x is the offset of
        // that edge of the button from the anchor; y is the gap above the safe-area bottom.
        static Button CreateButton(Transform parent, string name, string caption, Font font, float anchorX, float x, float y, float width)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(anchorX, 0f);
            rect.anchorMax = new Vector2(anchorX, 0f);
            rect.pivot = new Vector2(anchorX, 0f);
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, ButtonHeight);
            var image = go.AddComponent<Image>();
            image.color = ButtonColor;
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            ColorBlock colors = button.colors;
            colors.pressedColor = new Color(0.55f, 0.75f, 1f, 1f);
            button.colors = colors;
            go.AddComponent<CanvasGroup>(); // MapControlsView fades the whole button at a limit
            var navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            Text label = CreateLabel(go.transform, "Label", font, 46, Color.white, 4f);
            label.text = caption;
            return button;
        }
    }
}
