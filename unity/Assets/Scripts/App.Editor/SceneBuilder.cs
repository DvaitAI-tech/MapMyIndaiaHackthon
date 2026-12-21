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
            UiParts ui = CreateUi();
            PlaceLabelLayer labels = CreatePlaceLabels(camera, ui.Reticle);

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

            CreateGame(controller, input, camera, ui);

            // The search goes on top of everything made so far (the game's win panel included):
            // its list may cover the middle of the screen and must take the taps there.
            CreateSearch(controller, ui);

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
        // M5 adds the round HUD and win panel (CreateRoundHud) and the feedback (bursts, haptics,
        // generated sound). The AudioListener sits on the Game object: the sound is 2D, so where the
        // listener is does not matter, and the scene has no other one.
        static void CreateGame(MapPlacementController controller, MonoBehaviour selectInput, Camera camera, UiParts ui)
        {
            StatusView status = ui.Status;
            Button revealButton = ui.Reveal;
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

            var reveal = go.AddComponent<RevealAbility>();
            reveal.Configure(controller, game, revealButton, revealButton.GetComponentInChildren<Text>(true), scan);
            UnityEventTools.AddPersistentListener(revealButton.onClick, reveal.Activate);
            revealButton.gameObject.SetActive(false);

            // M5 feedback. The material asset keeps the ArMap/Confetti shader in the player build.
            Material fx = LoadOrCreateMaterial("Monster_fx", BurstEffect.ShaderName);
            fx.SetColor("_Color", Color.white);
            fx.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
            EditorUtility.SetDirty(fx);

            go.AddComponent<AudioListener>();
            var audio = go.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.loop = false;
            audio.spatialBlend = 0f;     // 2D
            audio.dopplerLevel = 0f;
            var feedback = go.AddComponent<GameFeedback>();
            feedback.Configure(fx, audio, reveal);

            RoundHudView hud = CreateRoundHud(go, ui, out Button playAgain);
            game.Configure(controller, body, eye, selectInput, camera, status, xray, hud, feedback);
            UnityEventTools.AddPersistentListener(playAgain.onClick, game.PlayAgain);
        }

        // M5 overlay of the game, all saved inactive (the game shows it):
        //   Round Panel  the last of the top bars (search, status, info, round; see the Top
        //                constants): "Monsters left: 2 / 3   0:42". It ends 466 units below the top
        //                of the safe area, far above the buttons (344 units from the bottom).
        //   Win Blocker  full screen, FIRST child of the canvas: it is drawn and hit-tested behind
        //                everything else, so Reset / Area / Zoom / Reveal still take their taps while
        //                every other touch lands on it and never reaches the game.
        //   Win Panel    a card in the middle of the safe area, last child (on top).
        static RoundHudView CreateRoundHud(GameObject gameGo, UiParts ui, out Button playAgain)
        {
            GameObject roundPanel = CreateTopBar(ui.Root, "Round Panel", RoundTop, RoundHeight);
            Text roundText = CreateLabel(roundPanel.transform, "Round Text", ui.Font, 38, new Color(1f, 0.9f, 0.35f), 16f);
            roundText.resizeTextForBestFit = true;
            roundText.resizeTextMinSize = 22;
            roundText.resizeTextMaxSize = 38;
            roundText.text = MonsterRound.HudText(3, 3, 0);
            roundPanel.SetActive(false);

            var blocker = new GameObject("Win Blocker", typeof(RectTransform));
            blocker.transform.SetParent(ui.Canvas, false);
            blocker.transform.SetAsFirstSibling();
            var blockerRect = (RectTransform)blocker.transform;
            blockerRect.anchorMin = Vector2.zero;
            blockerRect.anchorMax = Vector2.one;
            blockerRect.offsetMin = Vector2.zero;
            blockerRect.offsetMax = Vector2.zero;
            var blockerImage = blocker.AddComponent<Image>();
            blockerImage.color = new Color(0f, 0f, 0f, 0.35f);
            blockerImage.raycastTarget = true;
            blocker.SetActive(false);

            var winPanel = new GameObject("Win Panel", typeof(RectTransform));
            winPanel.transform.SetParent(ui.Root, false);
            var winRect = (RectTransform)winPanel.transform;
            winRect.anchorMin = winRect.anchorMax = winRect.pivot = new Vector2(0.5f, 0.5f);
            winRect.anchoredPosition = new Vector2(0f, 60f);
            winRect.sizeDelta = new Vector2(840f, 660f);
            var winImage = winPanel.AddComponent<Image>();
            winImage.color = new Color(0.07f, 0.08f, 0.12f, 0.93f);
            winImage.raycastTarget = true;

            Text title = CreateLabel(winPanel.transform, "Win Title", ui.Font, 96, new Color(1f, 0.86f, 0.2f), 24f);
            SetBand(title, 0.66f, 0.97f);
            title.fontStyle = FontStyle.Bold;
            title.resizeTextForBestFit = true;
            title.resizeTextMinSize = 40;
            title.resizeTextMaxSize = 96;
            title.text = MonsterRound.WinTitle;

            Text body = CreateLabel(winPanel.transform, "Win Body", ui.Font, 58, Color.white, 24f);
            SetBand(body, 0.33f, 0.66f);
            body.resizeTextForBestFit = true;
            body.resizeTextMinSize = 30;
            body.resizeTextMaxSize = 58;
            body.text = MonsterRound.WinBody(0f, 0f, true);

            playAgain = CreateButton(winPanel.transform, "Play Again Button", "Play again", ui.Font, 0.5f, 0f, 44f, 480f);
            playAgain.GetComponent<Image>().color = new Color(0.16f, 0.52f, 0.22f, 0.96f); // toy green
            winPanel.SetActive(false);

            var hud = gameGo.AddComponent<RoundHudView>();
            hud.Configure(roundPanel, roundText, winPanel, blocker, title, body);
            return hud;
        }

        // Keeps a stretched label inside a horizontal band of its parent (fractions of the height).
        static void SetBand(Text label, float bottom, float top)
        {
            var rect = (RectTransform)label.transform;
            rect.anchorMin = new Vector2(0f, bottom);
            rect.anchorMax = new Vector2(1f, top);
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
        static PlaceLabelLayer CreatePlaceLabels(Camera camera, GameObject reticle)
        {
            // A material asset is what keeps the label shader in the player build.
            Material material = LoadOrCreateMaterial("PlaceLabel", LabelShaderName);
            EditorUtility.SetDirty(material);

            var go = new GameObject("Place Labels");
            var labels = go.AddComponent<PlaceLabelLayer>();
            // Same built-in dynamic font as the overlay UI: nothing to import, it is in every build.
            labels.Configure(camera, Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), material, reticle);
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
            // For the game's own overlay (CreateRoundHud) and the search (CreateSearch).
            public Transform Canvas, Root;
            public Font Font;
            // The centre mark of the "label where you look"; shown by PlaceLabelLayer.
            public GameObject Reticle;
        }

        // Canvas units: the scaler maps the screen width to 1080 units, so on a ~411 dp wide phone
        // one dp is about 2.6 units and a 48 dp touch target is about 126 units. Buttons are 150 high.
        const float ButtonHeight = 150f;
        const float ButtonWidth = 236f;
        const float Margin = 30f;
        const float Gap = 14f;
        // The top of the safe area, downwards, in canvas units from its top edge:
        //    30..142  search bar (field + Search button); its result list opens over the bars below
        //   156..286  status banner
        //   300..376  info line
        //   390..466  round HUD (game)
        const float SearchTop = Margin, SearchHeight = 112f;
        const float StatusTop = SearchTop + SearchHeight + Gap, StatusHeight = 130f;
        const float InfoTop = StatusTop + StatusHeight + Gap, InfoHeight = 76f;
        const float RoundTop = InfoTop + InfoHeight + Gap, RoundHeight = 76f;
        const float SearchButtonWidth = 200f;
        const int SearchRows = 6;
        const float SearchRowHeight = 124f, SearchListPadding = 10f;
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

            // Before the safe area in the hierarchy, so every bar and button draws over it. It marks
            // the middle of the SCREEN (the gaze ray), not of the safe area.
            ui.Reticle = CreateReticle(canvasGo.transform);
            ui.Reticle.transform.SetAsFirstSibling();

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            ui.Canvas = canvasGo.transform;
            ui.Root = root;
            ui.Font = font;

            // Top: (search bar, added by CreateSearch,) status banner, then the always-visible info line.
            GameObject statusPanel = CreateTopBar(root, "Status Panel", StatusTop, StatusHeight);
            Text statusText = CreateLabel(statusPanel.transform, "Status Text", font, 44, Color.white, 24f);
            statusText.resizeTextForBestFit = true;
            statusText.resizeTextMinSize = 24;
            statusText.resizeTextMaxSize = 44;
            statusText.text = MapPlacementController.SearchingText;

            GameObject infoPanel = CreateTopBar(root, "Info Panel", InfoTop, InfoHeight);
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

        // A plus sign in the middle of the screen, 56 units across, with a dark backing so it reads
        // on a bright floor. Saved inactive; never a raycast target.
        static GameObject CreateReticle(Transform canvas)
        {
            var go = new GameObject("Gaze Reticle", typeof(RectTransform));
            go.transform.SetParent(canvas, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(56f, 56f);
            AddReticleBar(go.transform, "Bar H", 56f, 6f);
            AddReticleBar(go.transform, "Bar V", 6f, 56f);
            go.SetActive(false);
            return go;
        }

        static void AddReticleBar(Transform parent, string name, float width, float height)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, height);
            var image = go.AddComponent<Image>();
            image.color = new Color(1f, 1f, 1f, 0.75f);
            image.raycastTarget = false;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.6f);
            outline.effectDistance = new Vector2(2f, -2f);
        }

        // The place search (PlaceSearchView):
        //   Search Blocker  full screen, first child of the canvas like the win blocker: behind all
        //                   other UI, on only while the field has focus or the list is open.
        //   Search Bar      the first top bar: the text field and the Search button.
        //   Search Results  a panel that opens under the bar, over the status / info / round bars:
        //                   one message line or up to SearchRows rows (name + address).
        // Bar and list are the LAST children of the safe area, so they draw and hit-test over the
        // win panel. All of it is opaque to touches, and TouchGestureInput drops touches on UI.
        static void CreateSearch(MapPlacementController controller, UiParts ui)
        {
            Font font = ui.Font;

            var blockerGo = new GameObject("Search Blocker", typeof(RectTransform));
            blockerGo.transform.SetParent(ui.Canvas, false);
            blockerGo.transform.SetAsFirstSibling();
            var blockerRect = (RectTransform)blockerGo.transform;
            blockerRect.anchorMin = Vector2.zero;
            blockerRect.anchorMax = Vector2.one;
            blockerRect.offsetMin = Vector2.zero;
            blockerRect.offsetMax = Vector2.zero;
            var blockerImage = blockerGo.AddComponent<Image>();
            blockerImage.color = new Color(0f, 0f, 0f, 0.25f);
            blockerImage.raycastTarget = true;
            var blocker = blockerGo.AddComponent<Button>();
            blocker.targetGraphic = blockerImage;
            blocker.transition = Selectable.Transition.None;
            NoNavigation(blocker);
            blockerGo.SetActive(false);

            // The bar. Its own image takes touches, so the gap between field and button is not a hole.
            GameObject bar = CreateTopBar(ui.Root, "Search Bar", SearchTop, SearchHeight);
            bar.GetComponent<Image>().raycastTarget = true;

            var fieldGo = new GameObject("Search Field", typeof(RectTransform));
            fieldGo.transform.SetParent(bar.transform, false);
            var fieldRect = (RectTransform)fieldGo.transform;
            fieldRect.anchorMin = Vector2.zero;
            fieldRect.anchorMax = Vector2.one;
            fieldRect.offsetMin = new Vector2(8f, 8f);
            fieldRect.offsetMax = new Vector2(-(SearchButtonWidth + Gap + 8f), -8f);
            var fieldImage = fieldGo.AddComponent<Image>();
            fieldImage.color = new Color(0.16f, 0.18f, 0.22f, 0.95f);
            var field = fieldGo.AddComponent<InputField>();
            field.targetGraphic = fieldImage;
            NoNavigation(field);

            Text typed = CreateLabel(fieldGo.transform, "Text", font, 40, Color.white, 20f);
            typed.alignment = TextAnchor.MiddleLeft;
            typed.supportRichText = false; // what the user types is text, not markup
            typed.text = string.Empty;
            Text placeholder = CreateLabel(fieldGo.transform, "Placeholder", font, 34, new Color(0.8f, 0.84f, 0.9f, 0.8f), 20f);
            placeholder.alignment = TextAnchor.MiddleLeft;
            placeholder.fontStyle = FontStyle.Italic;
            placeholder.horizontalOverflow = HorizontalWrapMode.Overflow;
            placeholder.resizeTextForBestFit = true;
            placeholder.resizeTextMinSize = 22;
            placeholder.resizeTextMaxSize = 34;
            placeholder.text = PlaceSearchView.PlaceholderPrefix + controller.PlaceName;

            field.textComponent = typed;
            field.placeholder = placeholder;
            field.lineType = InputField.LineType.SingleLine;   // the keyboard's action key submits
            field.contentType = InputField.ContentType.Standard;
            field.characterLimit = 60;
            field.customCaretColor = true;
            field.caretColor = Color.white;
            field.selectionColor = new Color(0.35f, 0.55f, 0.95f, 0.6f);

            var searchGo = new GameObject("Search Button", typeof(RectTransform));
            searchGo.transform.SetParent(bar.transform, false);
            var searchRect = (RectTransform)searchGo.transform;
            searchRect.anchorMin = new Vector2(1f, 0f);
            searchRect.anchorMax = new Vector2(1f, 1f);
            searchRect.pivot = new Vector2(1f, 0.5f);
            searchRect.offsetMin = new Vector2(-(SearchButtonWidth + 8f), 8f);
            searchRect.offsetMax = new Vector2(-8f, -8f);
            var searchImage = searchGo.AddComponent<Image>();
            searchImage.color = new Color(0.13f, 0.36f, 0.72f, 0.96f);
            var search = searchGo.AddComponent<Button>();
            search.targetGraphic = searchImage;
            NoNavigation(search);
            CreateLabel(searchGo.transform, "Label", font, 40, Color.white, 4f).text = "Search";

            // The list. Rows and the message line share slots counted from the top; the view sets
            // the panel's height to the slots in use.
            var listGo = new GameObject("Search Results", typeof(RectTransform));
            listGo.transform.SetParent(ui.Root, false);
            var listRect = (RectTransform)listGo.transform;
            listRect.anchorMin = new Vector2(0f, 1f);
            listRect.anchorMax = new Vector2(1f, 1f);
            listRect.pivot = new Vector2(0.5f, 1f);
            listRect.anchoredPosition = new Vector2(0f, -(SearchTop + SearchHeight + 6f));
            listRect.sizeDelta = new Vector2(-2f * Margin, 2f * SearchListPadding + SearchRowHeight);
            var listImage = listGo.AddComponent<Image>();
            listImage.color = new Color(0.05f, 0.06f, 0.08f, 0.96f);
            listImage.raycastTarget = true;

            Text message = CreateLabel(listGo.transform, "Message", font, 38, Color.white, 20f);
            SetRowSlot((RectTransform)message.transform, 0);
            message.resizeTextForBestFit = true;
            message.resizeTextMinSize = 24;
            message.resizeTextMaxSize = 38;
            message.text = PlaceSearchModel.BusyText;

            var rows = new Button[SearchRows];
            var names = new Text[SearchRows];
            var addresses = new Text[SearchRows];
            for (int i = 0; i < SearchRows; i++)
            {
                var rowGo = new GameObject("Result " + (i + 1), typeof(RectTransform));
                rowGo.transform.SetParent(listGo.transform, false);
                SetRowSlot((RectTransform)rowGo.transform, i);
                var rowImage = rowGo.AddComponent<Image>();
                rowImage.color = new Color(0.14f, 0.16f, 0.2f, 0.95f);
                rows[i] = rowGo.AddComponent<Button>();
                rows[i].targetGraphic = rowImage;
                ColorBlock colors = rows[i].colors;
                colors.pressedColor = new Color(0.55f, 0.75f, 1f, 1f);
                rows[i].colors = colors;
                NoNavigation(rows[i]);

                names[i] = CreateLabel(rowGo.transform, "Name", font, 38, Color.white, 18f);
                SetBand(names[i], 0.44f, 1f);
                names[i].alignment = TextAnchor.MiddleLeft;
                names[i].fontStyle = FontStyle.Bold;
                names[i].horizontalOverflow = HorizontalWrapMode.Wrap;
                names[i].supportRichText = false; // place names are data, not markup
                names[i].resizeTextForBestFit = true;
                names[i].resizeTextMinSize = 26;
                names[i].resizeTextMaxSize = 38;

                addresses[i] = CreateLabel(rowGo.transform, "Address", font, 28, new Color(0.74f, 0.86f, 1f, 1f), 18f);
                SetBand(addresses[i], 0f, 0.46f);
                addresses[i].alignment = TextAnchor.MiddleLeft;
                addresses[i].supportRichText = false;
                rowGo.SetActive(false);
            }
            listGo.SetActive(false);

            bar.transform.SetAsLastSibling();
            listGo.transform.SetAsLastSibling();

            var view = ui.Canvas.gameObject.AddComponent<PlaceSearchView>();
            view.Configure(controller, field, placeholder, search, blocker, listRect, message, rows, names, addresses);
        }

        // Slot `index` of the result list, counted from the top, inset from the panel's edges.
        static void SetRowSlot(RectTransform rect, int index)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -(SearchListPadding + index * SearchRowHeight + 3f));
            rect.sizeDelta = new Vector2(-2f * SearchListPadding, SearchRowHeight - 6f);
        }

        static void NoNavigation(Selectable selectable)
        {
            Navigation navigation = selectable.navigation;
            navigation.mode = Navigation.Mode.None;
            selectable.navigation = navigation;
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
